using System.Globalization;
using Microsoft.Extensions.Options;
using ScannerP2P.Data;
using ScannerP2P.Models;

namespace ScannerP2P.Services;

public class SpreadEngine : BackgroundService
{
    private readonly MarketStateService _state;
    private readonly SpreadCalculator _calc;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptionsMonitor<ScannerOptions> _options;
    private readonly ActivityLogService _activity;
    private readonly ILogger<SpreadEngine> _log;

    private const string PairKey = "spot_to_p2p_binance";
    private decimal? _lastSpreadLogged;

    public SpreadEngine(
        MarketStateService state,
        SpreadCalculator calc,
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<ScannerOptions> options,
        ActivityLogService activity,
        ILogger<SpreadEngine> log)
    {
        _state = state;
        _calc = calc;
        _scopeFactory = scopeFactory;
        _options = options;
        _activity = activity;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // small grace period for first snapshots
        try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); } catch { }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await EvaluateAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "SpreadEngine evaluation failed");
                _activity.Error("ENGINE", "falha ao avaliar spread", ex.Message);
            }

            var delay = TimeSpan.FromSeconds(_options.CurrentValue.RefreshIntervalSeconds);
            try { await Task.Delay(delay, stoppingToken); } catch (TaskCanceledException) { }
        }
    }

    private async Task EvaluateAsync(CancellationToken ct)
    {
        var opts = _options.CurrentValue;
        var spot = _state.GetLatest(MarketSources.BinanceSpot);

        if (spot is null)
        {
            _activity.Info("ENGINE", "aguardando dados · binance=—");
            return;
        }

        var binanceAsk = ParseAsk(spot.Metadata) ?? spot.Price;
        var binanceBid = ParseBid(spot.Metadata) ?? spot.Price;

        // Pra cada destino calcula AMBAS direções:
        //   A→B: comprar Binance ask, vender BR bid                 → spread = (br_bid - bin_ask)/bin_ask
        //   B→A: comprar BR ask, vender Binance bid                 → spread = (bin_bid - br_ask)/br_ask
        var ranking = new List<DestinationQuote>();
        foreach (var dest in MarketSources.BrazilianDestinations)
        {
            var snap = _state.GetLatest(dest);
            if (snap is null) continue;
            var brBid = snap.Price;
            var brAsk = ParseAskMetadata(snap.Metadata) ?? snap.Price;
            var vol = ParseVolume(snap.Metadata) ?? 50_000m;

            var aToB = _calc.Calculate(binanceAsk, brBid, opts.SimulatedCapital);
            var bToA = _calc.Calculate(brAsk, binanceBid, opts.SimulatedCapital);

            ranking.Add(new DestinationQuote(
                Source: dest,
                Bid: brBid,
                Ask: brAsk,
                SpreadAtoBPercent: aToB.SpreadPercent,
                ProfitAtoBBRL: aToB.EstimatedProfitBRL,
                SpreadBtoAPercent: bToA.SpreadPercent,
                ProfitBtoABRL: bToA.EstimatedProfitBRL,
                Volume24hBRL: vol));
        }

        if (ranking.Count == 0)
        {
            _activity.Info("ENGINE", "aguardando dados de destinos BR");
            return;
        }

        ranking = ranking.OrderByDescending(r => r.SpreadAtoBPercent).ToList();
        var winner = ranking[0]; // melhor A→B
        var bestReverse = ranking.OrderByDescending(r => r.SpreadBtoAPercent).First();

        _state.AddSpreadPoint(winner.SpreadAtoBPercent);
        _state.UpdateDestinationRanking(ranking);

        var calc = _calc.Calculate(binanceAsk, winner.Bid, opts.SimulatedCapital);
        var rankingDetail = string.Join(" · ",
            ranking.Take(4).Select(r =>
                $"{MarketSources.Pretty(r.Source)} {r.SpreadAtoBPercent.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)}%"));

        _activity.Compute("ENGINE",
            $"A→B melhor: {MarketSources.Pretty(winner.Source)} bid {Fmt3(winner.Bid)} vs Binance ask {Fmt3(binanceAsk)} = " +
            $"{winner.SpreadAtoBPercent.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)}% · " +
            $"B→A melhor: {MarketSources.Pretty(bestReverse.Source)} {bestReverse.SpreadBtoAPercent.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)}%",
            $"ranking A→B: {rankingDetail}");

        // Alerta B→A quando spread reverso passa o threshold (monitor only por enquanto)
        if (bestReverse.SpreadBtoAPercent >= opts.MinSpreadPercent)
        {
            _activity.Hit("ENGINE",
                $"⇄ REVERSO disponível: {MarketSources.Pretty(bestReverse.Source)} → Binance · " +
                $"{bestReverse.SpreadBtoAPercent.ToString("+0.00", CultureInfo.InvariantCulture)}% · " +
                $"lucro est. R$ {bestReverse.ProfitBtoABRL.ToString("F2", CultureInfo.InvariantCulture).Replace('.', ',')}",
                "execução B→A ainda não implementada · monitor only");
        }

        var active = _state.SnapshotActive();
        var existing = active.Values.FirstOrDefault(o => o.BuySource == MarketSources.BinanceSpot);

        if (winner.SpreadAtoBPercent >= opts.MinSpreadPercent)
        {
            var maxVol = winner.Volume24hBRL;
            if (existing is null)
            {
                var opp = new Opportunity
                {
                    BuySource = MarketSources.BinanceSpot,
                    SellSource = winner.Source,
                    BuyPrice = calc.BuyPrice,
                    SellPrice = calc.SellPrice,
                    SpreadPercent = calc.SpreadPercent,
                    EstimatedProfitBRL = calc.EstimatedProfitBRL,
                    MaxVolumeBRL = maxVol,
                    MerchantName = MarketSources.Pretty(winner.Source),
                    MerchantVerified = true,
                    DetectedAt = DateTime.UtcNow
                };
                await PersistAsync(opp, ct);
                _state.UpsertOpportunity(opp);
                _log.LogInformation("Opportunity opened: spread={Spread}% profit={Profit} dest={Dest}",
                    calc.SpreadPercent, calc.EstimatedProfitBRL, winner.Source);
                _activity.Hit("ENGINE",
                    $"OPORTUNIDADE ABERTA · {calc.SpreadPercent.ToString("+0.00", CultureInfo.InvariantCulture)}% ≥ threshold {opts.MinSpreadPercent}%",
                    $"Binance → {MarketSources.Pretty(winner.Source)} · execução 100% bot disponível");
            }
            else
            {
                var prev = existing.SpreadPercent;
                existing.SellSource = winner.Source;
                existing.BuyPrice = calc.BuyPrice;
                existing.SellPrice = calc.SellPrice;
                existing.SpreadPercent = calc.SpreadPercent;
                existing.EstimatedProfitBRL = calc.EstimatedProfitBRL;
                existing.MaxVolumeBRL = maxVol;
                existing.MerchantName = MarketSources.Pretty(winner.Source);
                await PersistAsync(existing, ct);
                _state.UpsertOpportunity(existing);

                if (Math.Abs(calc.SpreadPercent - prev) >= 0.05m)
                {
                    _activity.Info("ENGINE",
                        $"oportunidade #{existing.Id} atualizada · spread {prev.ToString("+0.00", CultureInfo.InvariantCulture)}% → {calc.SpreadPercent.ToString("+0.00", CultureInfo.InvariantCulture)}%");
                }
            }
        }
        else if (existing is not null)
        {
            existing.ExpiredAt = DateTime.UtcNow;
            await PersistAsync(existing, ct);
            _state.ExpireOpportunity(existing.Id);
            _log.LogInformation("Opportunity expired: spread fell to {Spread}%", calc.SpreadPercent);
            _activity.Miss("ENGINE",
                $"OPORTUNIDADE EXPIRADA · spread caiu pra {calc.SpreadPercent.ToString("+0.00", CultureInfo.InvariantCulture)}% < {opts.MinSpreadPercent}%",
                $"oportunidade #{existing.Id} marcada como expirada");
        }
        else
        {
            // só loga "sem oportunidade" se variou o suficiente — evita poluir o feed
            if (_lastSpreadLogged is null || Math.Abs(calc.SpreadPercent - _lastSpreadLogged.Value) >= 0.10m)
            {
                _activity.Info("ENGINE",
                    $"spread {calc.SpreadPercent.ToString("+0.00", CultureInfo.InvariantCulture)}% < threshold {opts.MinSpreadPercent}% — sem oportunidade");
                _lastSpreadLogged = calc.SpreadPercent;
            }
        }
    }

    private static string Fmt3(decimal v) =>
        v.ToString("F3", CultureInfo.InvariantCulture).Replace('.', ',');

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

    private static decimal? ParseBid(string? metadata)
    {
        if (string.IsNullOrEmpty(metadata)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(metadata);
            if (doc.RootElement.TryGetProperty("bid", out var b))
                return b.GetDecimal();
        }
        catch { }
        return null;
    }

    // alias pra clareza nos coletores BR onde o metadata também tem "ask"
    private static decimal? ParseAskMetadata(string? metadata) => ParseAsk(metadata);

    private static decimal? ParseVolume(string? metadata)
    {
        if (string.IsNullOrEmpty(metadata)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(metadata);
            if (doc.RootElement.TryGetProperty("volume", out var v))
            {
                var vol = v.GetDecimal();
                if (doc.RootElement.TryGetProperty("bid", out var b))
                    return vol * b.GetDecimal();
            }
        }
        catch { }
        return null;
    }

    private async Task PersistAsync(Opportunity opp, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (opp.Id == 0)
            db.Opportunities.Add(opp);
        else
            db.Opportunities.Update(opp);
        await db.SaveChangesAsync(ct);
    }
}
