using Binance.Net.Enums;

namespace CryptoArbitrageBotApp.Services;

/// <summary>
/// Determina el lado correcto de cada orden en un triángulo USDT→A→B→USDT.
/// </summary>
public static class TriangleOrderHelper
{
    public static OrderSide GetStep1Side() => OrderSide.Buy;

    public static OrderSide GetStep2Side(string pair2, string assetA)
        => pair2.StartsWith(assetA, StringComparison.OrdinalIgnoreCase)
            ? OrderSide.Sell
            : OrderSide.Buy;

    public static OrderSide GetStep3Side(string pair3, string assetB)
        => pair3.StartsWith(assetB, StringComparison.OrdinalIgnoreCase)
            ? OrderSide.Sell
            : OrderSide.Buy;
}
