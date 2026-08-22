namespace CryptoArbitrageBotApp.Models;

public class ArbitrageOpportunity
{
    public string Path { get; set; } = string.Empty;
    public decimal StartAmountUsdt { get; set; }
    public decimal EndAmountUsdt { get; set; }

    public decimal GrossProfitUsdt { get; set; }
    public decimal GrossProfitPercent { get; set; }
    public decimal TotalCostUsdt { get; set; }
    public decimal NetProfitUsdt { get; set; }
    public decimal NetProfitPercent { get; set; }

    // Compatibilidad con código existente — siempre refleja el beneficio NETO.
    public decimal ProfitUsdt => NetProfitUsdt;
    public decimal ProfitPercent => NetProfitPercent;

    public string Step1Pair { get; set; } = string.Empty;
    public string Step2Pair { get; set; } = string.Empty;
    public string Step3Pair { get; set; } = string.Empty;
    public string AssetA { get; set; } = string.Empty;
    public string AssetB { get; set; } = string.Empty;

    public DateTime DetectedAtUtc { get; set; } = DateTime.UtcNow;
    public ProfitBreakdown? Breakdown { get; set; }

    public override string ToString()
    {
        return $"{Path} | Neto: {NetProfitPercent:F4}% ({NetProfitUsdt:F6} USDT) | Bruto: {GrossProfitPercent:F4}% | Costos: {TotalCostUsdt:F6}";
    }
}
