using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ScannerP2P.Data;
using ScannerP2P.Models;

namespace ScannerP2P.Services;

public class OkxP2PCollector : BackgroundService
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MarketStateService _state;
    private readonly ActivityLogService _activity;
    private readonly ILogger<OkxP2PCollector> _log;
    private readonly IOptionsMonitor<ScannerOptions> _options;

    public OkxP2PCollector(
        IHttpClientFactory httpFactory,
        IServiceScopeFactory scopeFactory,
        MarketStateService state,
        ActivityLogService activity,
        ILogger<OkxP2PCollector> log,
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
                _log.LogWarning(ex, "OKX P2P collection failed");
                _activity.Error("P2P", "falha na coleta OKX", ex.Message);
            }

            var delay = TimeSpan.FromSeconds(_options.CurrentValue.P2PIntervalSeconds);
            try { await Task.Delay(delay, stoppingToken); } catch (TaskCanceledException) { }
        }
    }

    private async Task CollectAsync(CancellationToken ct)
    {
        var opts = _options.CurrentValue;
        var client = _httpFactory.CreateClient("okx");

        // side=sell: anúncios de venda de USDT no P2P (anunciantes vendendo, top of book do P2P).
        // Tipicamente ficam acima do spot. Os top5 (price_asc) são os mais competitivos =
        // estimativa realista do preço onde um arbitrageiro consegue revender USDT no P2P.
        var quote = opts.P2PFiat.ToLowerInvariant();
        var asset = opts.P2PAsset.ToLowerInvariant();
        var url = "https://www.okx.com/v3/c2c/tradingOrders/books"
            + $"?t={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}"
            + $"&quoteCurrency={quote}"
            + $"&baseCurrency={asset}"
            + "&side=sell"
            + "&paymentMethod="
            + "&userType="
            + "&showTrade=false&showFollow=false&showAlreadyTraded=false&isAbleFilter=false"
            + "&urlGroupId=&limit=20&offset=0"
            + "&hideOverseasVerificationAds=false&sortType=price_asc";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/121.0.0.0 Safari/537.36");
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        req.Headers.TryAddWithoutValidation("Accept-Language", "pt-BR,pt;q=0.9");

        _activity.Probe("P2P", $"GET okx.com c2c/tradingOrders/books · {asset.ToUpper()}/{quote.ToUpper()} · side=sell");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var response = await client.SendAsync(req, ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct);
        sw.Stop();

        var offers = ParseOffers(json).ToList();
        if (offers.Count == 0)
        {
            _log.LogWarning("OKX P2P returned 0 offers");
            _activity.Warn("P2P", "OKX retornou 0 ofertas", $"{sw.ElapsedMilliseconds}ms");
            return;
        }

        var top5 = offers.Take(5).ToList();
        var average = top5.Average(o => o.Price);

        var bestNames = string.Join(", ", top5.Select(o =>
            $"{o.AdvertiserName} R$ {o.Price.ToString("F3", CultureInfo.InvariantCulture).Replace('.', ',')}"));
        _activity.Collected("P2P",
            $"{offers.Count} ofertas parseadas · top5 média R$ {average.ToString("F3", CultureInfo.InvariantCulture).Replace('.', ',')}",
            $"{sw.ElapsedMilliseconds}ms · {bestNames}");

        var snapshot = new MarketSnapshot
        {
            Source = MarketSources.OkxP2P,
            Price = average,
            Metadata = JsonSerializer.Serialize(new
            {
                offers = top5.Count,
                bestPrice = top5[0].Price,
                worstPrice = top5[^1].Price
            }),
            CollectedAt = DateTime.UtcNow
        };

        await SaveAsync(snapshot, offers, ct);
        _state.UpdateSnapshot(snapshot);
        _state.UpdateTopOffers(top5);

        _log.LogInformation("OKX P2P top5 avg = {Avg} ({Count} offers parsed)", average, offers.Count);
    }

    private static IEnumerable<P2POffer> ParseOffers(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data)) yield break;
        if (!data.TryGetProperty("sell", out var arr) || arr.ValueKind != JsonValueKind.Array)
            yield break;

        foreach (var e in arr.EnumerateArray())
        {
            decimal price = ReadDecimal(e, "price");
            decimal minAmt = ReadDecimal(e, "quoteMinAmountPerOrder");
            decimal maxAmt = ReadDecimal(e, "quoteMaxAmountPerOrder");
            decimal completedRate = ReadDecimal(e, "completedRate");
            string nick = e.TryGetProperty("nickName", out var n) ? (n.GetString() ?? "anon") : "anon";
            int orders = e.TryGetProperty("completedOrderQuantity", out var oc) ? oc.GetInt32() : 0;
            bool verified = e.TryGetProperty("creatorType", out var ct)
                && (ct.GetString()?.Equals("certified", StringComparison.OrdinalIgnoreCase) == true
                    || ct.GetString()?.Equals("merchant", StringComparison.OrdinalIgnoreCase) == true);

            yield return new P2POffer
            {
                AdvertiserName = nick,
                Price = price,
                MinAmount = minAmt,
                MaxAmount = maxAmt,
                CompletionRate = Math.Round(completedRate * 100m, 2),
                TotalOrders = orders,
                IsVerified = verified,
                CapturedAt = DateTime.UtcNow
            };
        }
    }

    private static decimal ReadDecimal(JsonElement e, string prop)
    {
        if (!e.TryGetProperty(prop, out var v)) return 0m;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDecimal(),
            JsonValueKind.String when decimal.TryParse(v.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) => d,
            _ => 0m
        };
    }

    private async Task SaveAsync(MarketSnapshot snapshot, List<P2POffer> offers, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.MarketSnapshots.Add(snapshot);
        db.P2POffers.AddRange(offers);
        await db.SaveChangesAsync(ct);
    }
}
