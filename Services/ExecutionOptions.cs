namespace ScannerP2P.Services;

public class ExecutionOptions
{
    /// <summary>
    /// Quando true, todas as chamadas a APIs externas são simuladas com delays e respostas plausíveis.
    /// Inicia em true por segurança. Trocar pra false só depois de configurar API keys.
    /// </summary>
    public bool DryRun { get; set; } = true;

    /// <summary>
    /// Spread mínimo (%) pra disparar uma execução automática. Default 1,5% — acima do
    /// limiar de display (0,8%) pra reduzir falsos positivos.
    /// </summary>
    public decimal ExecutionThresholdPercent { get; set; } = 1.5m;

    /// <summary>
    /// Capital máximo gasto por execução em BRL. Cap-de-segurança.
    /// </summary>
    public decimal MaxCapitalPerTradeBRL { get; set; } = 100m;

    /// <summary>
    /// Máximo de execuções por dia. Hard limit pra evitar runaway.
    /// </summary>
    public int DailyMaxExecutions { get; set; } = 3;

    /// <summary>
    /// Rede on-chain pro saque USDT (Binance → OKX). Opções comuns: "TRX" (TRC20), "BSC" (BEP20), "ETH".
    /// </summary>
    public string WithdrawNetwork { get; set; } = "TRX";

    /// <summary>
    /// Endereço de USDT da OKX (precisa estar whitelisted na Binance).
    /// </summary>
    public string OkxUsdtAddress { get; set; } = "";

    /// <summary>
    /// Latências simuladas em dry-run (segundos)
    /// </summary>
    public int SimSpotOrderLatencySec { get; set; } = 2;
    public int SimWithdrawLatencySec { get; set; } = 8;
    public int SimDepositLatencySec { get; set; } = 15;
}
