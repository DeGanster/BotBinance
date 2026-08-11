namespace CryptoArbitrageBotApp.Models;

public class ArbitrageOpportunity
{
    public string Path { get; set; } = string.Empty;
    public decimal StartAmountUsdt { get; set; }
    public decimal EndAmountUsdt { get; set; }
    public decimal ProfitUsdt => EndAmountUsdt - StartAmountUsdt;
    public decimal ProfitPercent => StartAmountUsdt == 0 ? 0 : (ProfitUsdt / StartAmountUsdt) * 100m;

    public string Step1Pair { get; set; } = string.Empty;
    public string Step2Pair { get; set; } = string.Empty;
    public string Step3Pair { get; set; } = string.Empty;

    public DateTime DetectedAtUtc { get; set; } = DateTime.UtcNow;

    public override string ToString()
    {
        return $"{Path} | Profit: {ProfitPercent:F4}% ({ProfitUsdt:F6} USDT)";
    }
}
