using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ScannerP2P.Data;
using ScannerP2P.Models;

namespace ScannerP2P.Services;

public class MercadoBitcoinSpotCollector : BackgroundService
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MarketStateService _state;
    private readonly ActivityLogService _activity;
    private readonly ILogger<MercadoBitcoinSpotCollector> _log;
    private readonly IOptionsMonitor<ScannerOptions> _options;
    private decimal? _previousBid;

    public MercadoBitcoinSpotCollector(
        IHttpClientFactory httpFactory,
        IServiceScopeFactory scopeFactory,
        MarketStateService state,
        ActivityLogService activity,
        ILogger<MercadoBitcoinSpotCollector> log,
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
            try { await CollectAsync(stoppingToken); }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "MercadoBitcoin spot collection failed");
                _activity.Error("MB", "falha na coleta MercadoBitcoin", ex.Message);
            }

            var delay = TimeSpan.FromSeconds(Math.Max(5, _options.CurrentValue.P2PIntervalSeconds));
            try { await Task.Delay(delay, stoppingToken); } catch (TaskCanceledException) { }
        }
    }

    private async Task CollectAsync(CancellationToken ct)
    {
        _activity.Probe("MB", "GET api.mercadobitcoin.net/api/v4/tickers?symbols=USDT-BRL");
        var sw = System.Diagnostics.Stopwatch.StartNew();

        var client = _httpFactory.CreateClient("mb");
        using var req = new HttpRequestMessage(HttpMethod.Get,
            "https://api.mercadobitcoin.net/api/v4/tickers?symbols=USDT-BRL");
        req.Headers.TryAddWithoutValidation("Accept", "application/json");

        using var response = await client.SendAsync(req, ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct);
        sw.Stop();

        using var doc = JsonDocument.Parse(json);
        var arr = doc.RootElement;
        if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0)
        {
            _activity.Warn("MB", "resposta vazia do MercadoBitcoin");
            return;
        }
        var t = arr[0];
        var bid = decimal.Parse(t.GetProperty("buy").GetString()!, CultureInfo.InvariantCulture);
        var ask = decimal.Parse(t.GetProperty("sell").GetString()!, CultureInfo.InvariantCulture);
        var last = decimal.Parse(t.GetProperty("last").GetString()!, CultureInfo.InvariantCulture);
        var volume = t.TryGetProperty("vol", out var v)
            ? decimal.Parse(v.GetString() ?? "0", CultureInfo.InvariantCulture)
            : 0m;

        // bid = preço que a exchange COMPRA → é o preço que VOCÊ vende
        // pra arbitragem, esse é o número que interessa
        var snapshot = new MarketSnapshot
        {
            Source = MarketSources.MercadoBitcoinSpot,
            Price = bid,
            Metadata = JsonSerializer.Serialize(new { bid, ask, last, volume }),
            CollectedAt = DateTime.UtcNow
        };

        await SaveAsync(snapshot, ct);
        _state.UpdateSnapshot(snapshot);

        var moved = _previousBid is { } prev && prev != bid;
        var deltaSuffix = moved ? $" (Δ {(bid - _previousBid!.Value):+0.0000;-0.0000})" : " (sem variação)";
        _activity.Collected("MB",
            $"bid R$ {Fmt4(bid)} (ask {Fmt4(ask)}) · last R$ {Fmt4(last)} · vol24h {volume:N0} USDT{deltaSuffix}",
            $"{sw.ElapsedMilliseconds}ms");
        _previousBid = bid;
        _log.LogInformation("MercadoBitcoin spot bid={Bid} ask={Ask}", bid, ask);
    }

    private async Task SaveAsync(MarketSnapshot snapshot, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.MarketSnapshots.Add(snapshot);
        await db.SaveChangesAsync(ct);
    }

    private static string Fmt4(decimal v) =>
        v.ToString("F4", CultureInfo.InvariantCulture).Replace('.', ',');
}
