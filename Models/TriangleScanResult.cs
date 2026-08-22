namespace CryptoArbitrageBotApp.Models;

public enum TriangleScanStatus
{
    NoData,
    StalePrices,
    SpreadTooHigh,
    InsufficientLiquidity,
    Unprofitable,
    Profitable,
    ThresholdMet,
    SuspiciousProfit
}

public class TriangleScanResult
{
    public string Path { get; set; } = string.Empty;
    public TriangleScanStatus Status { get; set; }
    public DateTime ScannedAtUtc { get; set; } = DateTime.UtcNow;

    public string Step1Pair { get; set; } = string.Empty;
    public string Step2Pair { get; set; } = string.Empty;
    public string Step3Pair { get; set; } = string.Empty;
    public string AssetA { get; set; } = string.Empty;
    public string AssetB { get; set; } = string.Empty;
    public decimal StartAmountUsdt { get; set; }
    public decimal EndAmountUsdt { get; set; }

    public decimal GrossProfitUsdt { get; set; }
    public decimal GrossProfitPercent { get; set; }
    public decimal TotalCostUsdt { get; set; }
    public decimal ProfitUsdt { get; set; }
    public decimal ProfitPercent { get; set; }
    public decimal EffectiveMinProfitPercent { get; set; }

    public ProfitBreakdown? Breakdown { get; set; }

    public bool IsGreen => Status == TriangleScanStatus.ThresholdMet;

    public ArbitrageOpportunity ToOpportunity() => new()
    {
        Path = Path,
        StartAmountUsdt = StartAmountUsdt,
        EndAmountUsdt = EndAmountUsdt,
        GrossProfitUsdt = GrossProfitUsdt,
        GrossProfitPercent = GrossProfitPercent,
        TotalCostUsdt = TotalCostUsdt,
        NetProfitUsdt = ProfitUsdt,
        NetProfitPercent = ProfitPercent,
        Step1Pair = Step1Pair,
        Step2Pair = Step2Pair,
        Step3Pair = Step3Pair,
        AssetA = AssetA,
        AssetB = AssetB,
        DetectedAtUtc = ScannedAtUtc,
        Breakdown = Breakdown
    };
}
