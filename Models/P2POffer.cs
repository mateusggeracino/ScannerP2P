namespace ScannerP2P.Models;

public class P2POffer
{
    public int Id { get; set; }
    public string AdvertiserName { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public decimal MinAmount { get; set; }
    public decimal MaxAmount { get; set; }
    public decimal CompletionRate { get; set; }
    public int TotalOrders { get; set; }
    public bool IsVerified { get; set; }
    public DateTime CapturedAt { get; set; }
}
