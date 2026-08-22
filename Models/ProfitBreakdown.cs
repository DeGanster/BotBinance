namespace CryptoArbitrageBotApp.Models;

/// <summary>
/// Desglose completo del cálculo de arbitraje triangular.
/// </summary>
public class ProfitBreakdown
{
    public decimal StartUsdt { get; set; }
    public decimal GrossEndUsdt { get; set; }
    public decimal SpreadCostUsdt { get; set; }
    public decimal CommissionCostUsdt { get; set; }
    public decimal SlippageCostUsdt { get; set; }
    public decimal NetEndUsdt { get; set; }

    public decimal GrossProfitUsdt => GrossEndUsdt - StartUsdt;
    public decimal GrossProfitPercent => StartUsdt == 0 ? 0 : (GrossProfitUsdt / StartUsdt) * 100m;

    public decimal TotalCostUsdt => SpreadCostUsdt + CommissionCostUsdt + SlippageCostUsdt;
    public decimal NetProfitUsdt => NetEndUsdt - StartUsdt;
    public decimal NetProfitPercent => StartUsdt == 0 ? 0 : (NetProfitUsdt / StartUsdt) * 100m;
}
