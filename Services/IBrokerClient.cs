namespace ScannerP2P.Services;

public record SpotOrderResult(
    string OrderId,
    decimal ExecutedPrice,
    decimal QtyUsdt,
    decimal FeeBRL);

public record WithdrawResult(
    string TxId,
    decimal FeeUsdt,
    DateTime RequestedAt);

public enum WithdrawStatus { Pending, Sent, Confirmed, Failed }

public interface IBrokerClient
{
    bool IsDryRun { get; }

    Task<decimal> GetBrlBalanceAsync(CancellationToken ct = default);

    Task<SpotOrderResult> BuyUsdtMarketAsync(decimal capitalBrl, CancellationToken ct = default);

    Task<WithdrawResult> WithdrawUsdtAsync(decimal qty, string network, string address, CancellationToken ct = default);

    Task<WithdrawStatus> GetWithdrawStatusAsync(string txId, CancellationToken ct = default);
}

/// <summary>
/// Cliente do destino (qualquer exchange BR). Recebe USDT on-chain e executa venda spot pra BRL.
/// O destino é decidido por execução pelo SpreadEngine — passado em cada chamada.
/// </summary>
public interface IDestinationClient
{
    bool IsDryRun { get; }

    Task<decimal> GetUsdtBalanceAsync(string destinationSource, CancellationToken ct = default);

    Task<SpotOrderResult> SellUsdtMarketAsync(string destinationSource, decimal qty, CancellationToken ct = default);
}
