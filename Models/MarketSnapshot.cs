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
    public const string MercadoBitcoinSpot = "mb_spot";
    public const string FoxbitSpot = "foxbit_spot";
    public const string NovaDAXSpot = "novadax_spot";
    public const string BitsoSpot = "bitso_spot";

    /// <summary>Todos os destinos BR onde podemos vender USDT.</summary>
    public static readonly string[] BrazilianDestinations =
    {
        MercadoBitcoinSpot, FoxbitSpot, NovaDAXSpot, BitsoSpot
    };

    public static string Pretty(string source) => source switch
    {
        UsdOfficial => "USD Oficial",
        BinanceSpot => "Binance",
        MercadoBitcoinSpot => "Mercado Bitcoin",
        FoxbitSpot => "Foxbit",
        NovaDAXSpot => "NovaDAX",
        BitsoSpot => "Bitso",
        _ => source
    };
}
