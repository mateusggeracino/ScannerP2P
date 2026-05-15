using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ScannerP2P.Data;
using ScannerP2P.Models;

namespace ScannerP2P.Services;

public class BinanceSpotCollector : BackgroundService
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MarketStateService _state;
    private readonly ActivityLogService _activity;
    private readonly ILogger<BinanceSpotCollector> _log;
    private readonly IOptionsMonitor<ScannerOptions> _options;
    private decimal? _previousMid;

    public BinanceSpotCollector(
        IHttpClientFactory httpFactory,
        IServiceScopeFactory scopeFactory,
        MarketStateService state,
        ActivityLogService activity,
        ILogger<BinanceSpotCollector> log,
        IOptionsMonitor<ScannerOptions> options)
    {
        _httpFactory = httpFactory;
        _scopeFactory = scopeFactory;
        _state = state;
        _activity = activity;
        _log = log;
        _options = options;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CollectAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Binance spot collection failed");
                _activity.Error("SPOT", "falha na coleta Binance", ex.Message);
            }

            var delay = TimeSpan.FromSeconds(_options.CurrentValue.SpotIntervalSeconds);
            try { await Task.Delay(delay, stoppingToken); } catch (TaskCanceledException) { }
        }
    }

    private async Task CollectAsync(CancellationToken ct)
    {
        var client = _httpFactory.CreateClient("binance");
        var symbol = _options.CurrentValue.BinanceSpotSymbol;
        _activity.Probe("SPOT", $"GET api.binance.com bookTicker?symbol={symbol}");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var response = await client.GetAsync(
            $"https://api.binance.com/api/v3/ticker/bookTicker?symbol={symbol}", ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct);
        sw.Stop();

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var bid = decimal.Parse(root.GetProperty("bidPrice").GetString()!, CultureInfo.InvariantCulture);
        var ask = decimal.Parse(root.GetProperty("askPrice").GetString()!, CultureInfo.InvariantCulture);
        var mid = (bid + ask) / 2m;

        var snapshot = new MarketSnapshot
        {
            Source = MarketSources.BinanceSpot,
            Price = mid,
            Metadata = JsonSerializer.Serialize(new { bid, ask, symbol }),
            CollectedAt = DateTime.UtcNow
        };

        await SaveAsync(snapshot, ct);
        _state.UpdateSnapshot(snapshot);

        var moved = _previousMid is { } prev && prev != mid;
        if (moved)
        {
            var delta = mid - _previousMid!.Value;
            _activity.Collected("SPOT",
                $"mid R$ {Fmt4(mid)} · bid {Fmt4(bid)} / ask {Fmt4(ask)} (Δ {delta.ToString("+0.0000;-0.0000;±0.0000")})",
                $"{sw.ElapsedMilliseconds}ms");
        }
        else
        {
            _activity.Collected("SPOT",
                $"mid R$ {Fmt4(mid)} · bid {Fmt4(bid)} / ask {Fmt4(ask)} (sem variação)",
                $"{sw.ElapsedMilliseconds}ms");
        }
        _previousMid = mid;
        _log.LogInformation("Binance spot mid = {Price} (bid {Bid} / ask {Ask})", mid, bid, ask);
    }

    private static string Fmt4(decimal v) =>
        v.ToString("F4", CultureInfo.InvariantCulture).Replace('.', ',');

    private async Task SaveAsync(MarketSnapshot snapshot, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.MarketSnapshots.Add(snapshot);
        await db.SaveChangesAsync(ct);
    }
}
