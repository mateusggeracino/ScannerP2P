using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ScannerP2P.Data;
using ScannerP2P.Models;

namespace ScannerP2P.Services;

public class ExecutionEngine : BackgroundService
{
    private readonly MarketStateService _market;
    private readonly ExecutionStateService _execState;
    private readonly IBrokerClient _broker;
    private readonly IDestinationClient _dest;
    private readonly ActivityLogService _activity;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptionsMonitor<ExecutionOptions> _opts;
    private readonly IOptionsMonitor<ScannerOptions> _scannerOpts;
    private readonly ILogger<ExecutionEngine> _log;

    public ExecutionEngine(
        MarketStateService market,
        ExecutionStateService execState,
        IBrokerClient broker,
        IDestinationClient dest,
        ActivityLogService activity,
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<ExecutionOptions> opts,
        IOptionsMonitor<ScannerOptions> scannerOpts,
        ILogger<ExecutionEngine> log)
    {
        _market = market;
        _execState = execState;
        _broker = broker;
        _dest = dest;
        _activity = activity;
        _scopeFactory = scopeFactory;
        _opts = opts;
        _scannerOpts = scannerOpts;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "ExecutionEngine tick failed");
                _activity.Error("EXEC", "tick falhou", ex.Message);
            }

            try { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); } catch { }
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        if (!_execState.Armed) return;
        if (_execState.Active is not null) return;
        if (await DailyLimitReachedAsync(ct))
        {
            _activity.Warn("EXEC", $"limite diário atingido ({_opts.CurrentValue.DailyMaxExecutions} execuções)");
            _execState.SetArmed(false);
            return;
        }

        var opps = _market.GetActiveOpportunities();
        if (opps.Count == 0) return;

        var top = opps[0];
        var opts = _opts.CurrentValue;
        if (top.SpreadPercent < opts.ExecutionThresholdPercent) return;

        await RunPipelineAsync(top, ct);
    }

    private async Task<bool> DailyLimitReachedAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var since = DateTime.UtcNow.Date;
        var count = await db.Executions.CountAsync(e => e.StartedAt >= since, ct);
        return count >= _opts.CurrentValue.DailyMaxExecutions;
    }

    private async Task RunPipelineAsync(Opportunity opp, CancellationToken ct)
    {
        var opts = _opts.CurrentValue;
        var capital = Math.Min(opts.MaxCapitalPerTradeBRL, opp.MaxVolumeBRL);

        var exec = new Execution
        {
            StartedAt = DateTime.UtcNow,
            DryRun = _broker.IsDryRun,
            State = ExecutionState.Idle,
            SpotPriceAtStart = opp.BuyPrice,
            P2PPriceAtStart = opp.SellPrice,
            ExpectedSpreadPercent = opp.SpreadPercent,
            ExpectedProfitBRL = opp.EstimatedProfitBRL * (capital / 5000m),
            CapitalBRL = capital,
            WithdrawNetwork = opts.WithdrawNetwork
        };

        await PersistAsync(exec, ct);
        _execState.SetActive(exec);

        _activity.Hit("EXEC",
            $"{(_broker.IsDryRun ? "[DRY] " : "")}execução #{exec.Id} INICIADA · capital R$ {capital:N2} · spread esperado {opp.SpreadPercent.ToString("+0.00", CultureInfo.InvariantCulture)}%",
            $"merchant alvo: {opp.MerchantName} @ R$ {opp.SellPrice:F3}");

        try
        {
            // 1) Verifica saldo
            await Transition(exec, ExecutionState.Buying, ct);
            var balance = await _broker.GetBrlBalanceAsync(ct);
            if (balance < capital)
            {
                throw new InvalidOperationException(
                    $"saldo BRL insuficiente · disponível R$ {balance:N2} · necessário R$ {capital:N2}");
            }
            _activity.Info("EXEC", $"saldo BRL OK: R$ {balance:N2} ≥ R$ {capital:N2}");

            // 2) Compra spot
            var order = await _broker.BuyUsdtMarketAsync(capital, ct);
            exec.BuyPriceExecuted = order.ExecutedPrice;
            exec.QtyUsdtBought = order.QtyUsdt;
            exec.BuyFeeBRL = order.FeeBRL;
            exec.BinanceOrderId = order.OrderId;
            await PersistAsync(exec, ct);
            _execState.Notify();

            // 3) Saque on-chain
            await Transition(exec, ExecutionState.Withdrawing, ct);
            var address = opts.OkxUsdtAddress;
            if (string.IsNullOrEmpty(address))
            {
                address = "DRY-RUN-OKX-ADDRESS-PLACEHOLDER";
                _activity.Warn("EXEC", "endereço OKX não configurado · usando placeholder em dry-run");
            }
            var wr = await _broker.WithdrawUsdtAsync(order.QtyUsdt, opts.WithdrawNetwork, address, ct);
            exec.WithdrawTxId = wr.TxId;
            exec.WithdrawFeeUsdt = wr.FeeUsdt;
            exec.WithdrawRequestedAt = wr.RequestedAt;
            await PersistAsync(exec, ct);
            _execState.Notify();

            // 4) Polling do saque até confirmar
            await Transition(exec, ExecutionState.AwaitingDeposit, ct);
            var depositTimeout = TimeSpan.FromMinutes(10);
            var depositStart = DateTime.UtcNow;
            while (DateTime.UtcNow - depositStart < depositTimeout)
            {
                var status = await _broker.GetWithdrawStatusAsync(wr.TxId, ct);
                if (status == WithdrawStatus.Confirmed) break;
                if (status == WithdrawStatus.Failed)
                    throw new InvalidOperationException("saque falhou no broker");
                try { await Task.Delay(TimeSpan.FromSeconds(2), ct); } catch { break; }
            }
            exec.DepositConfirmedAt = DateTime.UtcNow;
            _activity.Collected("EXEC",
                $"USDT confirmado na OKX após {(exec.DepositConfirmedAt - exec.WithdrawRequestedAt)!.Value.TotalSeconds:F0}s");
            await PersistAsync(exec, ct);
            _execState.Notify();

            // 5) Vende automaticamente no destino escolhido pelo SpreadEngine
            await Transition(exec, ExecutionState.Selling, ct);
            var destSource = opp.SellSource;
            var destName = MarketSources.Pretty(destSource);

            // Em dry-run: força saldo no destino
            if (_dest is DryRunDestinationClient drd)
                drd.SimulateDeposit(destSource, order.QtyUsdt - wr.FeeUsdt);

            var available = await _dest.GetUsdtBalanceAsync(destSource, ct);
            var qtyToSell = Math.Min(available, order.QtyUsdt - wr.FeeUsdt);
            if (qtyToSell <= 0)
                throw new InvalidOperationException($"saldo USDT no destino {destName} insuficiente: {available}");

            _activity.Info("EXEC", $"saldo USDT em {destName}: {available:F4} · vendendo {qtyToSell:F4}");

            var sell = await _dest.SellUsdtMarketAsync(destSource, qtyToSell, ct);
            exec.SellPriceExecuted = sell.ExecutedPrice;
            exec.SellFeeBRL = sell.FeeBRL;
            exec.SellRevenueBRL = qtyToSell * sell.ExecutedPrice - sell.FeeBRL;
            exec.DestOrderId = sell.OrderId;

            var profit = (exec.SellRevenueBRL ?? 0m) - exec.CapitalBRL;
            exec.ActualProfitBRL = profit;
            exec.State = ExecutionState.Completed;
            exec.FinishedAt = DateTime.UtcNow;
            await PersistAsync(exec, ct);

            _activity.Hit("EXEC",
                $"execução #{exec.Id} CONCLUÍDA · revenue R$ {exec.SellRevenueBRL:F2} · lucro R$ {profit.ToString("+0.00;-0.00", CultureInfo.InvariantCulture)}",
                $"esperado R$ {exec.ExpectedProfitBRL:F2} · diferença R$ {(profit - exec.ExpectedProfitBRL).ToString("+0.00;-0.00", CultureInfo.InvariantCulture)}");

            _execState.SetActive(null);
        }
        catch (Exception ex)
        {
            exec.State = ExecutionState.Failed;
            exec.FailureReason = ex.Message;
            exec.FinishedAt = DateTime.UtcNow;
            await PersistAsync(exec, ct);
            _activity.Error("EXEC", $"execução #{exec.Id} FALHOU", ex.Message);
            _execState.SetActive(null);
        }
    }

    private async Task Transition(Execution exec, ExecutionState to, CancellationToken ct)
    {
        var from = exec.State;
        exec.State = to;
        await PersistAsync(exec, ct);
        _execState.Notify();
        _activity.Info("EXEC", $"execução #{exec.Id} · {from} → {to}");
    }

    private async Task PersistAsync(Execution exec, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (exec.Id == 0) db.Executions.Add(exec);
        else db.Executions.Update(exec);
        await db.SaveChangesAsync(ct);
    }

    public async Task CancelAsync(string reason, CancellationToken ct = default)
    {
        var exec = _execState.Active;
        if (exec is null) return;
        exec.State = ExecutionState.Cancelled;
        exec.FailureReason = reason;
        exec.FinishedAt = DateTime.UtcNow;
        await PersistAsync(exec, ct);
        _activity.Warn("EXEC", $"execução #{exec.Id} cancelada · {reason}");
        _execState.SetActive(null);
    }
}
