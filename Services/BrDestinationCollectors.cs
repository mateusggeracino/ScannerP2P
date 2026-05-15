using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ScannerP2P.Data;
using ScannerP2P.Models;

namespace ScannerP2P.Services;

/// <summary>
/// Base comum pros coletores spot BR. Cada subclasse define onde fazer GET e como parsear o ticker.
/// </summary>
public abstract class BrDestinationCollectorBase : BackgroundService
{
    protected readonly IHttpClientFactory HttpFactory;
    protected readonly IServiceScopeFactory ScopeFactory;
    protected readonly MarketStateService State;
    protected readonly ActivityLogService Activity;
    protected readonly ILogger Log;
    protected readonly IOptionsMonitor<ScannerOptions> Options;

    protected BrDestinationCollectorBase(
        IHttpClientFactory httpFactory,
        IServiceScopeFactory scopeFactory,
        MarketStateService state,
        ActivityLogService activity,
        ILogger log,
        IOptionsMonitor<ScannerOptions> options)
    {
        HttpFactory = httpFactory;
        ScopeFactory = scopeFactory;
        State = state;
        Activity = activity;
        Log = log;
        Options = options;
    }

    protected abstract string SourceKey { get; }
    protected abstract string DisplayName { get; }
    protected abstract string TickerUrl { get; }
    protected abstract string HttpClientName { get; }
    protected abstract (decimal bid, decimal ask, decimal last, decimal volume) ParseTicker(string json);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await CollectAsync(stoppingToken); }
            catch (Exception ex)
            {
                Log.LogWarning(ex, "{Name} collection failed", DisplayName);
                Activity.Error(DisplayName, "falha na coleta", ex.Message);
            }
            var delay = TimeSpan.FromSeconds(Math.Max(8, Options.CurrentValue.P2PIntervalSeconds));
            try { await Task.Delay(delay, stoppingToken); } catch (TaskCanceledException) { }
        }
    }

    private async Task CollectAsync(CancellationToken ct)
    {
        Activity.Probe(DisplayName, $"GET {Truncate(TickerUrl, 70)}");
        var sw = System.Diagnostics.Stopwatch.StartNew();

        var client = HttpFactory.CreateClient(HttpClientName);
        using var req = new HttpRequestMessage(HttpMethod.Get, TickerUrl);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 ScannerP2P");

        using var response = await client.SendAsync(req, ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct);
        sw.Stop();

        var (bid, ask, last, volume) = ParseTicker(json);
        if (bid <= 0)
        {
            Activity.Warn(DisplayName, "bid inválido na resposta");
            return;
        }

        var snapshot = new MarketSnapshot
        {
            Source = SourceKey,
            Price = bid,
            Metadata = JsonSerializer.Serialize(new { bid, ask, last, volume }),
            CollectedAt = DateTime.UtcNow
        };

        await SaveAsync(snapshot, ct);
        State.UpdateSnapshot(snapshot);

        Activity.Collected(DisplayName,
            $"bid R$ {Fmt(bid)} · ask R$ {Fmt(ask)} · vol24h {volume:N0}",
            $"{sw.ElapsedMilliseconds}ms");
        Log.LogInformation("{Name} bid={Bid} ask={Ask}", DisplayName, bid, ask);
    }

    private async Task SaveAsync(MarketSnapshot snapshot, CancellationToken ct)
    {
        using var scope = ScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.MarketSnapshots.Add(snapshot);
        await db.SaveChangesAsync(ct);
    }

    protected static decimal ParseDec(string s) =>
        decimal.Parse(s, NumberStyles.Any, CultureInfo.InvariantCulture);

    private static string Fmt(decimal v) =>
        v.ToString("F4", CultureInfo.InvariantCulture).Replace('.', ',');

    private static string Truncate(string s, int n) =>
        s.Length <= n ? s : s[..n] + "…";
}

public class FoxbitSpotCollector : BrDestinationCollectorBase
{
    public FoxbitSpotCollector(IHttpClientFactory h, IServiceScopeFactory s, MarketStateService st,
        ActivityLogService a, ILogger<FoxbitSpotCollector> l, IOptionsMonitor<ScannerOptions> o)
        : base(h, s, st, a, l, o) { }

    protected override string SourceKey => MarketSources.FoxbitSpot;
    protected override string DisplayName => "FOXBIT";
    protected override string HttpClientName => "foxbit";
    protected override string TickerUrl =>
        "https://api.foxbit.com.br/rest/v3/markets/ticker/24hr?symbols=usdtbrl";

    protected override (decimal bid, decimal ask, decimal last, decimal volume) ParseTicker(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var data = doc.RootElement.GetProperty("data");
        JsonElement? usdt = null;
        foreach (var item in data.EnumerateArray())
        {
            if (item.GetProperty("market_symbol").GetString()?.Equals("usdtbrl", StringComparison.OrdinalIgnoreCase) == true)
            { usdt = item; break; }
        }
        if (usdt is null) return (0, 0, 0, 0);
        var best = usdt.Value.GetProperty("best");
        var bid = ParseDec(best.GetProperty("bid").GetProperty("price").GetString()!);
        var ask = ParseDec(best.GetProperty("ask").GetProperty("price").GetString()!);
        var last = ParseDec(usdt.Value.GetProperty("last_trade").GetProperty("price").GetString()!);
        var vol = ParseDec(usdt.Value.GetProperty("rolling_24h").GetProperty("volume").GetString()!);
        return (bid, ask, last, vol);
    }
}

public class NovaDAXSpotCollector : BrDestinationCollectorBase
{
    public NovaDAXSpotCollector(IHttpClientFactory h, IServiceScopeFactory s, MarketStateService st,
        ActivityLogService a, ILogger<NovaDAXSpotCollector> l, IOptionsMonitor<ScannerOptions> o)
        : base(h, s, st, a, l, o) { }

    protected override string SourceKey => MarketSources.NovaDAXSpot;
    protected override string DisplayName => "NOVADAX";
    protected override string HttpClientName => "novadax";
    protected override string TickerUrl =>
        "https://api.novadax.com/v1/market/ticker?symbol=USDT_BRL";

    protected override (decimal bid, decimal ask, decimal last, decimal volume) ParseTicker(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var d = doc.RootElement.GetProperty("data");
        decimal Read(string p) => d.TryGetProperty(p, out var v)
            ? (v.ValueKind == JsonValueKind.String ? ParseDec(v.GetString()!) : v.GetDecimal())
            : 0m;
        return (Read("bid"), Read("ask"), Read("lastPrice"), Read("baseVolume24h"));
    }
}

public class BitsoSpotCollector : BrDestinationCollectorBase
{
    public BitsoSpotCollector(IHttpClientFactory h, IServiceScopeFactory s, MarketStateService st,
        ActivityLogService a, ILogger<BitsoSpotCollector> l, IOptionsMonitor<ScannerOptions> o)
        : base(h, s, st, a, l, o) { }

    protected override string SourceKey => MarketSources.BitsoSpot;
    protected override string DisplayName => "BITSO";
    protected override string HttpClientName => "bitso";
    protected override string TickerUrl =>
        "https://api.bitso.com/v3/ticker/?book=usdt_brl";

    protected override (decimal bid, decimal ask, decimal last, decimal volume) ParseTicker(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var p = doc.RootElement.GetProperty("payload");
        decimal Read(string prop) => p.TryGetProperty(prop, out var v)
            ? ParseDec(v.GetString() ?? "0")
            : 0m;
        return (Read("bid"), Read("ask"), Read("last"), Read("volume"));
    }
}
