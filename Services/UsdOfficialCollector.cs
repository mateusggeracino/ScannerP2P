using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ScannerP2P.Data;
using ScannerP2P.Models;

namespace ScannerP2P.Services;

public class UsdOfficialCollector : BackgroundService
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MarketStateService _state;
    private readonly ActivityLogService _activity;
    private readonly ILogger<UsdOfficialCollector> _log;
    private readonly IOptionsMonitor<ScannerOptions> _options;
    private decimal? _previousPrice;

    public UsdOfficialCollector(
        IHttpClientFactory httpFactory,
        IServiceScopeFactory scopeFactory,
        MarketStateService state,
        ActivityLogService activity,
        ILogger<UsdOfficialCollector> log,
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
                _log.LogWarning(ex, "USD official collection failed");
                _activity.Error("USD", "falha na coleta", ex.Message);
            }

            var delay = TimeSpan.FromSeconds(_options.CurrentValue.UsdIntervalSeconds);
            try { await Task.Delay(delay, stoppingToken); } catch (TaskCanceledException) { }
        }
    }

    private async Task CollectAsync(CancellationToken ct)
    {
        _activity.Probe("USD", "GET economia.awesomeapi.com.br/json/last/USD-BRL");
        var client = _httpFactory.CreateClient("awesome");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var response = await client.GetAsync(
            "https://economia.awesomeapi.com.br/json/last/USD-BRL", ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct);
        sw.Stop();

        using var doc = JsonDocument.Parse(json);
        var usdBrl = doc.RootElement.GetProperty("USDBRL");
        var bid = decimal.Parse(usdBrl.GetProperty("bid").GetString()!, CultureInfo.InvariantCulture);
        var pctChange = usdBrl.TryGetProperty("pctChange", out var p)
            ? decimal.Parse(p.GetString() ?? "0", CultureInfo.InvariantCulture)
            : 0m;

        var snapshot = new MarketSnapshot
        {
            Source = MarketSources.UsdOfficial,
            Price = bid,
            Metadata = JsonSerializer.Serialize(new { pctChange }),
            CollectedAt = DateTime.UtcNow
        };

        await SaveAsync(snapshot, ct);
        _state.UpdateSnapshot(snapshot);

        var deltaSuffix = _previousPrice is { } prev && prev != bid
            ? $" (Δ {(bid - prev):+0.0000;-0.0000;±0.0000})"
            : "";
        _activity.Collected("USD",
            $"bid R$ {bid.ToString("F4", CultureInfo.InvariantCulture).Replace('.', ',')}" +
            $" · pctChange hoje {pctChange.ToString("F2", CultureInfo.InvariantCulture).Replace('.', ',')}%{deltaSuffix}",
            $"{sw.ElapsedMilliseconds}ms");

        _previousPrice = bid;
        _log.LogInformation("USD official = {Price}", bid);
    }

    private async Task SaveAsync(MarketSnapshot snapshot, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.MarketSnapshots.Add(snapshot);
        await db.SaveChangesAsync(ct);
    }
}
