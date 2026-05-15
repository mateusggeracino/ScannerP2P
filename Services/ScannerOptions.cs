namespace ScannerP2P.Services;

public class ScannerOptions
{
    public decimal SimulatedCapital { get; set; } = 5000;
    public decimal MinSpreadPercent { get; set; } = 0.8m;
    public int RefreshIntervalSeconds { get; set; } = 5;
    public decimal MinMerchantCompletionRate { get; set; } = 95.0m;
    public string BinanceSpotSymbol { get; set; } = "USDTBRL";
    public string P2PFiat { get; set; } = "BRL";
    public string P2PAsset { get; set; } = "USDT";
    public string P2PPaymentMethod { get; set; } = "PIX";

    public int UsdIntervalSeconds { get; set; } = 30;
    public int SpotIntervalSeconds { get; set; } = 5;
    public int P2PIntervalSeconds { get; set; } = 10;
}
