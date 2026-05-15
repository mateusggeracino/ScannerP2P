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
        var offers = _state.GetTopOffers();

        if (spot is null || offers.Count == 0)
        {
            _activity.Info("ENGINE",
                $"aguardando dados · spot={(spot is null ? "—" : "ok")} · offers={offers.Count}");
            return;
        }

        var qualified = offers.Where(o => o.CompletionRate >= opts.MinMerchantCompletionRate).ToList();
        var best = qualified.OrderByDescending(o => o.Price).FirstOrDefault()
                  ?? offers.OrderByDescending(o => o.Price).First();
        var fallbackUsed = !qualified.Any();

        var calc = _calc.Calculate(spot.Price, best.Price, opts.SimulatedCapital);
        _state.AddSpreadPoint(calc.SpreadPercent);

        var stepDetail =
            $"capital R$ {opts.SimulatedCapital.ToString("N2", CultureInfo.InvariantCulture)} → " +
            $"qty {(opts.SimulatedCapital * (1m - 0.001m) / calc.BuyPrice).ToString("F4", CultureInfo.InvariantCulture).Replace('.', ',')} USDT · " +
            $"fee spot 0,1% · revenue R$ {(opts.SimulatedCapital * (1m - 0.001m) / calc.BuyPrice * calc.SellPrice).ToString("F2", CultureInfo.InvariantCulture).Replace('.', ',')}";

        _activity.Compute("ENGINE",
            $"spread = ({Fmt3(calc.SellPrice)} − {Fmt3(calc.BuyPrice)}) ÷ {Fmt3(calc.BuyPrice)} = " +
            $"{calc.SpreadPercent.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)}% · " +
            $"lucro líq. R$ {calc.EstimatedProfitBRL.ToString("F2", CultureInfo.InvariantCulture).Replace('.', ',')} · " +
            $"merchant {best.AdvertiserName} ({best.CompletionRate.ToString("F1", CultureInfo.InvariantCulture).Replace('.', ',')}%)" +
            (fallbackUsed ? " ⚠ fallback (nenhum merchant ≥ threshold)" : ""),
            stepDetail);

        var active = _state.SnapshotActive();
        var existing = active.Values.FirstOrDefault(o =>
            o.BuySource == MarketSources.BinanceSpot &&
            o.SellSource == MarketSources.OkxP2P);

        if (calc.SpreadPercent >= opts.MinSpreadPercent)
        {
            var maxVol = best.MaxAmount;
            if (existing is null)
            {
                var opp = new Opportunity
                {
                    BuySource = MarketSources.BinanceSpot,
                    SellSource = MarketSources.OkxP2P,
                    BuyPrice = calc.BuyPrice,
                    SellPrice = calc.SellPrice,
                    SpreadPercent = calc.SpreadPercent,
                    EstimatedProfitBRL = calc.EstimatedProfitBRL,
                    MaxVolumeBRL = maxVol,
                    MerchantName = best.AdvertiserName,
                    MerchantCompletionRate = best.CompletionRate,
                    MerchantTotalOrders = best.TotalOrders,
                    MerchantVerified = best.IsVerified,
                    DetectedAt = DateTime.UtcNow
                };
                await PersistAsync(opp, ct);
                _state.UpsertOpportunity(opp);
                _log.LogInformation("Opportunity opened: spread={Spread}% profit={Profit}", calc.SpreadPercent, calc.EstimatedProfitBRL);
                _activity.Hit("ENGINE",
                    $"OPORTUNIDADE ABERTA · {calc.SpreadPercent.ToString("+0.00", CultureInfo.InvariantCulture)}% ≥ threshold {opts.MinSpreadPercent}% · " +
                    $"vol. máx R$ {maxVol.ToString("N0", new CultureInfo("pt-BR"))}",
                    $"persistida no SQLite (id pending) · merchant {best.AdvertiserName}");
            }
            else
            {
                var prev = existing.SpreadPercent;
                existing.BuyPrice = calc.BuyPrice;
                existing.SellPrice = calc.SellPrice;
                existing.SpreadPercent = calc.SpreadPercent;
                existing.EstimatedProfitBRL = calc.EstimatedProfitBRL;
                existing.MaxVolumeBRL = maxVol;
                existing.MerchantName = best.AdvertiserName;
                existing.MerchantCompletionRate = best.CompletionRate;
                existing.MerchantTotalOrders = best.TotalOrders;
                existing.MerchantVerified = best.IsVerified;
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
