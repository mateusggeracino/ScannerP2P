namespace ScannerP2P.Services;

public record SpreadResult(
    decimal SpreadPercent,
    decimal BuyPrice,
    decimal SellPrice,
    decimal EstimatedProfitBRL);

public class SpreadCalculator
{
    private const decimal BinanceSpotFee = 0.001m;

    public SpreadResult Calculate(decimal buyPrice, decimal sellPrice, decimal capital)
    {
        var spreadPct = (sellPrice - buyPrice) / buyPrice * 100m;
        var spotFee = capital * BinanceSpotFee;
        var qty = (capital - spotFee) / buyPrice;
        var revenue = qty * sellPrice;
        var profit = revenue - capital;

        return new SpreadResult(
            SpreadPercent: Math.Round(spreadPct, 2),
            BuyPrice: buyPrice,
            SellPrice: sellPrice,
            EstimatedProfitBRL: Math.Round(profit, 2));
    }
}
