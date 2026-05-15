namespace ScannerP2P.Models;

public enum ExecutionState
{
    Idle,
    Buying,
    AwaitingFill,
    Withdrawing,
    AwaitingDeposit,
    Selling,
    Completed,
    Failed,
    Cancelled
}

public class Execution
{
    public int Id { get; set; }

    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }

    public bool DryRun { get; set; }
    public ExecutionState State { get; set; }
    public string? FailureReason { get; set; }

    // Snapshot do momento da decisão
    public decimal SpotPriceAtStart { get; set; }
    public decimal P2PPriceAtStart { get; set; }
    public decimal ExpectedSpreadPercent { get; set; }
    public decimal ExpectedProfitBRL { get; set; }

    // Compra
    public decimal CapitalBRL { get; set; }
    public decimal? BuyPriceExecuted { get; set; }
    public decimal? QtyUsdtBought { get; set; }
    public decimal? BuyFeeBRL { get; set; }
    public string? BinanceOrderId { get; set; }

    // Saque on-chain
    public string? WithdrawNetwork { get; set; }
    public decimal? WithdrawFeeUsdt { get; set; }
    public string? WithdrawTxId { get; set; }
    public DateTime? WithdrawRequestedAt { get; set; }
    public DateTime? DepositConfirmedAt { get; set; }

    // P2P (legacy — preenchido pelo usuário ao finalizar P2P)
    public decimal? ActualP2PPrice { get; set; }
    public decimal? ActualProfitBRL { get; set; }
    public DateTime? P2PCompletedAt { get; set; }

    // Venda spot no destino (Mercado Bitcoin) — feita pelo bot
    public decimal? SellPriceExecuted { get; set; }
    public decimal? SellFeeBRL { get; set; }
    public decimal? SellRevenueBRL { get; set; }
    public string? DestOrderId { get; set; }
}
