using Microsoft.Extensions.Options;
using ScannerP2P.Models;

namespace ScannerP2P.Services;

/// <summary>
/// Broker client de mentirinha. Simula latências realistas e gera respostas plausíveis
/// usando o preço spot atual do MarketStateService. Não chama nenhuma API externa.
/// </summary>
public class DryRunBrokerClient : IBrokerClient
{
    private readonly MarketStateService _state;
    private readonly ActivityLogService _activity;
    private readonly IOptionsMonitor<ExecutionOptions> _opts;
    private readonly Dictionary<string, (DateTime sentAt, decimal feeUsdt)> _withdraws = new();

    public DryRunBrokerClient(
        MarketStateService state,
        ActivityLogService activity,
        IOptionsMonitor<ExecutionOptions> opts)
    {
        _state = state;
        _activity = activity;
        _opts = opts;
    }

    public bool IsDryRun => true;

    public Task<decimal> GetBrlBalanceAsync(CancellationToken ct = default)
    {
        _activity.Probe("BROKER", "[DRY] GET binance.com /api/v3/account");
        return Task.FromResult(10_000m);
    }

    public async Task<SpotOrderResult> BuyUsdtMarketAsync(decimal capitalBrl, CancellationToken ct = default)
    {
        var spot = _state.GetLatest(MarketSources.BinanceSpot)
            ?? throw new InvalidOperationException("Spot snapshot indisponível");

        _activity.Probe("BROKER",
            $"[DRY] POST binance.com /api/v3/order · BUY USDTBRL MARKET · quoteOrderQty={capitalBrl:N2}");

        // simula latência da ordem
        await Task.Delay(TimeSpan.FromSeconds(_opts.CurrentValue.SimSpotOrderLatencySec), ct);

        var ask = ParseAsk(spot.Metadata) ?? spot.Price;
        var executedPrice = ask;
        var feeBrl = capitalBrl * 0.001m; // 0,1% taker
        var qty = Math.Round((capitalBrl - feeBrl) / executedPrice, 6);
        var orderId = "SIM-" + Guid.NewGuid().ToString("N")[..10].ToUpper();

        _activity.Collected("BROKER",
            $"[DRY] order filled · id={orderId} · {qty} USDT @ R$ {executedPrice:F4} · fee R$ {feeBrl:F2}");

        return new SpotOrderResult(orderId, executedPrice, qty, feeBrl);
    }

    public Task<WithdrawResult> WithdrawUsdtAsync(decimal qty, string network, string address, CancellationToken ct = default)
    {
        _activity.Probe("BROKER",
            $"[DRY] POST binance.com /sapi/v1/capital/withdraw/apply · {qty} USDT via {network} → {Mask(address)}");

        var feeUsdt = network.ToUpperInvariant() switch
        {
            "TRX" or "TRC20" => 1m,
            "BSC" or "BEP20" => 0.3m,
            "ETH" or "ERC20" => 6m,
            _ => 1m
        };

        var txId = "0x" + Guid.NewGuid().ToString("N");
        _withdraws[txId] = (DateTime.UtcNow, feeUsdt);

        _activity.Collected("BROKER",
            $"[DRY] withdraw submitted · tx={txId[..18]}… · fee {feeUsdt} USDT · status=pending");

        return Task.FromResult(new WithdrawResult(txId, feeUsdt, DateTime.UtcNow));
    }

    public Task<WithdrawStatus> GetWithdrawStatusAsync(string txId, CancellationToken ct = default)
    {
        if (!_withdraws.TryGetValue(txId, out var info)) return Task.FromResult(WithdrawStatus.Failed);
        var elapsed = DateTime.UtcNow - info.sentAt;
        var threshold = TimeSpan.FromSeconds(_opts.CurrentValue.SimDepositLatencySec);

        var status = elapsed switch
        {
            { TotalSeconds: < 2 } => WithdrawStatus.Pending,
            var t when t < threshold => WithdrawStatus.Sent,
            _ => WithdrawStatus.Confirmed
        };
        return Task.FromResult(status);
    }

    private static decimal? ParseAsk(string? metadata)
    {
        if (string.IsNullOrEmpty(metadata)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(metadata);
            if (doc.RootElement.TryGetProperty("ask", out var a))
                return a.GetDecimal();
        }
        catch { }
        return null;
    }

    private static string Mask(string s) =>
        s.Length <= 10 ? s : s[..6] + "…" + s[^4..];
}

/// <summary>
/// Destination client de mentirinha. Usa o bid atual do destino escolhido pra simular venda.
/// </summary>
public class DryRunDestinationClient : IDestinationClient
{
    private readonly MarketStateService _state;
    private readonly ActivityLogService _activity;
    private readonly IOptionsMonitor<ExecutionOptions> _opts;

    private readonly Dictionary<string, decimal> _simulatedBalances = new();

    public DryRunDestinationClient(
        MarketStateService state,
        ActivityLogService activity,
        IOptionsMonitor<ExecutionOptions> opts)
    {
        _state = state;
        _activity = activity;
        _opts = opts;
    }

    public bool IsDryRun => true;

    public Task<decimal> GetUsdtBalanceAsync(string destinationSource, CancellationToken ct = default)
    {
        var name = MarketSources.Pretty(destinationSource);
        _activity.Probe($"{name}", $"[DRY] GET saldo USDT");
        _simulatedBalances.TryGetValue(destinationSource, out var bal);
        return Task.FromResult(bal);
    }

    /// <summary>Simula USDT chegando após o saque on-chain.</summary>
    public void SimulateDeposit(string destinationSource, decimal qty)
    {
        if (!_simulatedBalances.ContainsKey(destinationSource))
            _simulatedBalances[destinationSource] = 0;
        _simulatedBalances[destinationSource] += qty;
    }

    public async Task<SpotOrderResult> SellUsdtMarketAsync(string destinationSource, decimal qty, CancellationToken ct = default)
    {
        var snap = _state.GetLatest(destinationSource)
            ?? throw new InvalidOperationException($"snapshot indisponível pro destino {destinationSource}");

        var name = MarketSources.Pretty(destinationSource);
        _activity.Probe(name,
            $"[DRY] POST orders · SELL USDT-BRL MARKET · qty={qty:F4}");

        await Task.Delay(TimeSpan.FromSeconds(_opts.CurrentValue.SimSpotOrderLatencySec), ct);

        var bid = snap.Price;
        var executedPrice = bid * 0.9995m; // slippage
        var feeRate = destinationSource switch
        {
            MarketSources.MercadoBitcoinSpot => 0.003m,  // 0,3% MB taker
            MarketSources.FoxbitSpot => 0.0025m,         // 0,25% Foxbit taker
            MarketSources.NovaDAXSpot => 0.005m,         // 0,5% NovaDAX
            MarketSources.BitsoSpot => 0.0065m,          // 0,65% Bitso
            _ => 0.005m
        };
        var feeBrl = qty * executedPrice * feeRate;
        var revenue = qty * executedPrice - feeBrl;
        var orderId = name.ToUpper()[..Math.Min(3, name.Length)] + "-" + Guid.NewGuid().ToString("N")[..10].ToUpper();

        if (_simulatedBalances.ContainsKey(destinationSource))
            _simulatedBalances[destinationSource] = Math.Max(0, _simulatedBalances[destinationSource] - qty);

        _activity.Collected(name,
            $"[DRY] sell filled · id={orderId} · {qty:F4} USDT @ R$ {executedPrice:F4} → R$ {revenue:F2} (fee R$ {feeBrl:F2})");

        return new SpotOrderResult(orderId, executedPrice, qty, feeBrl);
    }
}
