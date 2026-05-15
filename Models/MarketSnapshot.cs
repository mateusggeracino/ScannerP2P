namespace ScannerP2P.Models;

public class MarketSnapshot
{
    public int Id { get; set; }
    public string Source { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public string? Metadata { get; set; }
    public DateTime CollectedAt { get; set; }
}

public static class MarketSources
{
    public const string UsdOfficial = "usd_official";
    public const string BinanceSpot = "binance_spot";
    public const string OkxP2P = "okx_p2p";
}
