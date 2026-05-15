namespace ScannerP2P.Models;

public class Opportunity
{
    public int Id { get; set; }
    public string BuySource { get; set; } = string.Empty;
    public string SellSource { get; set; } = string.Empty;
    public decimal BuyPrice { get; set; }
    public decimal SellPrice { get; set; }
    public decimal SpreadPercent { get; set; }
    public decimal EstimatedProfitBRL { get; set; }
    public decimal MaxVolumeBRL { get; set; }
    public string? MerchantName { get; set; }
    public decimal? MerchantCompletionRate { get; set; }
    public int? MerchantTotalOrders { get; set; }
    public bool MerchantVerified { get; set; }
    public DateTime DetectedAt { get; set; }
    public DateTime? ExpiredAt { get; set; }
}

public enum SpreadTier
{
    Neutral,
    Warm,
    Hot
}
