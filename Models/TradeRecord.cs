namespace CryptoArbitrageBotApp.Models;

public class TradeRecord
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string Path { get; set; } = string.Empty;
    public decimal StartAmountUsdt { get; set; }
    public decimal EndAmountUsdt { get; set; }

    public decimal GrossProfitUsdt { get; set; }
    public decimal TotalCostUsdt { get; set; }
    public decimal ProfitUsdt => EndAmountUsdt - StartAmountUsdt;
    public decimal ProfitPercent => StartAmountUsdt == 0 ? 0 : (ProfitUsdt / StartAmountUsdt) * 100m;

    public bool WasSimulated { get; set; }
    public bool Success { get; set; }
    public string? RejectionReason { get; set; }
}
