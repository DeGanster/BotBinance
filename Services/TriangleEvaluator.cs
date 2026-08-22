using CryptoArbitrageBotApp.Models;

namespace CryptoArbitrageBotApp.Services;

/// <summary>
/// Evalúa triángulos con matemática explícita: bruto, spread, comisiones, slippage+latencia y neto.
/// </summary>
public static class TriangleEvaluator
{
    private static readonly HashSet<string> MajorAssets = new(StringComparer.OrdinalIgnoreCase)
    {
        "BTC", "ETH", "BNB", "USDT", "SOL", "XRP", "ADA", "DOGE", "LTC", "TRX", "DOT", "LINK"
    };

    public static TriangleScanResult Evaluate(
        Triangle triangle,
        decimal startingUsdt,
        IReadOnlyDictionary<string, BookPrice> prices,
        Config config)
    {
        var result = new TriangleScanResult
        {
            Path = triangle.Path,
            Step1Pair = triangle.Pair1,
            Step2Pair = triangle.Pair2,
            Step3Pair = triangle.Pair3,
            AssetA = triangle.AssetA,
            AssetB = triangle.AssetB,
            StartAmountUsdt = startingUsdt,
            ScannedAtUtc = DateTime.UtcNow,
            EffectiveMinProfitPercent = config.GetEffectiveMinProfitPercent()
        };

        if (startingUsdt <= 0)
        {
            result.Status = TriangleScanStatus.NoData;
            return result;
        }

        if (!prices.TryGetValue(triangle.Pair1, out var p1) ||
            !prices.TryGetValue(triangle.Pair2, out var p2) ||
            !prices.TryGetValue(triangle.Pair3, out var p3))
        {
            result.Status = TriangleScanStatus.NoData;
            return result;
        }

        if (!IsValidBook(p1) || !IsValidBook(p2) || !IsValidBook(p3))
        {
            result.Status = TriangleScanStatus.NoData;
            return result;
        }

        if (!ArePricesSynchronized(p1, p2, p3, config.MaxPriceSkewSeconds))
        {
            result.Status = TriangleScanStatus.StalePrices;
            return result;
        }

        var maxSpread = config.MaxSpreadPercent / 100m;
        if (GetSpread(p1) > maxSpread || GetSpread(p2) > maxSpread || GetSpread(p3) > maxSpread)
        {
            result.Status = TriangleScanStatus.SpreadTooHigh;
            return result;
        }

        if (config.RequireLiquidity && !HasLiquidityForTriangle(triangle, p1, p2, p3, startingUsdt))
        {
            result.Status = TriangleScanStatus.InsufficientLiquidity;
            return result;
        }

        try
        {
            var breakdown = CalculateBreakdown(triangle, startingUsdt, p1, p2, p3, config);
            result.Breakdown = breakdown;
            result.EndAmountUsdt = breakdown.NetEndUsdt;
            result.GrossProfitUsdt = breakdown.GrossProfitUsdt;
            result.GrossProfitPercent = breakdown.GrossProfitPercent;
            result.TotalCostUsdt = breakdown.TotalCostUsdt;
            result.ProfitUsdt = breakdown.NetProfitUsdt;
            result.ProfitPercent = breakdown.NetProfitPercent;

            if (breakdown.NetProfitUsdt <= 0)
            {
                result.Status = TriangleScanStatus.Unprofitable;
                return result;
            }

            // Nunca marcar como ejecutable si el neto no supera el umbral configurado.
            if (breakdown.NetProfitPercent < config.GetEffectiveMinProfitPercent())
            {
                result.Status = TriangleScanStatus.Profitable;
                return result;
            }

            var maxAllowed = GetMaxProfitLimit(triangle, config);
            if (breakdown.NetProfitPercent > maxAllowed)
            {
                result.Status = TriangleScanStatus.SuspiciousProfit;
                return result;
            }

            result.Status = TriangleScanStatus.ThresholdMet;

            return result;
        }
        catch
        {
            result.Status = TriangleScanStatus.NoData;
            return result;
        }
    }

    /// <summary>
    /// Única puerta de ejecución: neto estrictamente positivo y por encima del mínimo efectivo.
    /// </summary>
    public static bool IsExecutable(TriangleScanResult result, Config config)
        => result.Status == TriangleScanStatus.ThresholdMet
           && result.ProfitUsdt > 0
           && result.ProfitPercent >= config.GetEffectiveMinProfitPercent();

    public static ProfitBreakdown CalculateBreakdown(
        Triangle triangle,
        decimal startUsdt,
        BookPrice p1,
        BookPrice p2,
        BookPrice p3,
        Config config)
    {
        var fee = config.CommissionRate;
        var slip = config.SlippagePercent / 100m;
        var latency = config.LatencySlippagePercent / 100m;
        var execPenalty = slip + latency;

        var grossEnd = SimulatePath(triangle, startUsdt, p1, p2, p3, fee: 0m, penalty: 0m, useMid: true);
        var spreadEnd = SimulatePath(triangle, startUsdt, p1, p2, p3, fee: 0m, penalty: 0m, useMid: false);
        var feeEnd = SimulatePath(triangle, startUsdt, p1, p2, p3, fee: fee, penalty: 0m, useMid: false);
        var netEnd = SimulatePath(triangle, startUsdt, p1, p2, p3, fee: fee, penalty: execPenalty, useMid: false);

        return new ProfitBreakdown
        {
            StartUsdt = startUsdt,
            GrossEndUsdt = grossEnd,
            SpreadCostUsdt = Math.Max(0m, grossEnd - spreadEnd),
            CommissionCostUsdt = Math.Max(0m, spreadEnd - feeEnd),
            SlippageCostUsdt = Math.Max(0m, feeEnd - netEnd),
            NetEndUsdt = netEnd
        };
    }

    private static decimal SimulatePath(
        Triangle triangle,
        decimal startUsdt,
        BookPrice p1,
        BookPrice p2,
        BookPrice p3,
        decimal fee,
        decimal penalty,
        bool useMid)
    {
        decimal BuyPrice(BookPrice p) => useMid ? (p.BidPrice + p.AskPrice) / 2m : p.AskPrice * (1m + penalty);
        decimal SellPrice(BookPrice p) => useMid ? (p.BidPrice + p.AskPrice) / 2m : p.BidPrice * (1m - penalty);

        var assetA = (startUsdt / BuyPrice(p1)) * (1m - fee);
        if (assetA <= 0) return 0m;

        decimal assetB;
        if (triangle.Pair2.StartsWith(triangle.AssetA, StringComparison.OrdinalIgnoreCase))
            assetB = (assetA * SellPrice(p2)) * (1m - fee);
        else
            assetB = (assetA / BuyPrice(p2)) * (1m - fee);

        if (assetB <= 0) return 0m;

        if (triangle.Pair3.StartsWith(triangle.AssetB, StringComparison.OrdinalIgnoreCase))
            return (assetB * SellPrice(p3)) * (1m - fee);

        return (assetB / BuyPrice(p3)) * (1m - fee);
    }

    private static decimal GetMaxProfitLimit(Triangle triangle, Config config)
    {
        var isMajor = MajorAssets.Contains(triangle.AssetA) && MajorAssets.Contains(triangle.AssetB);
        return isMajor ? config.MaxProfitLimitPercent : config.MaxAltProfitLimitPercent;
    }

    private static bool ArePricesSynchronized(BookPrice p1, BookPrice p2, BookPrice p3, int maxSkewSeconds)
    {
        var times = new[] { p1.LastUpdate, p2.LastUpdate, p3.LastUpdate };
        var skew = (times.Max() - times.Min()).TotalSeconds;
        return skew <= maxSkewSeconds;
    }

    private static bool IsValidBook(BookPrice price)
        => price.BidPrice > 0 && price.AskPrice > 0 && price.AskPrice >= price.BidPrice;

    private static decimal GetSpread(BookPrice price)
        => price.AskPrice <= 0 ? 1m : (price.AskPrice - price.BidPrice) / price.AskPrice;

    private static bool HasLiquidityForTriangle(Triangle triangle, BookPrice p1, BookPrice p2, BookPrice p3, decimal tradeUsdt)
    {
        var step2Buy = !triangle.Pair2.StartsWith(triangle.AssetA, StringComparison.OrdinalIgnoreCase);
        var step3Buy = !triangle.Pair3.StartsWith(triangle.AssetB, StringComparison.OrdinalIgnoreCase);

        return HasLiquidity(p1, tradeUsdt, isBuy: true)
            && HasLiquidity(p2, tradeUsdt, isBuy: step2Buy)
            && HasLiquidity(p3, tradeUsdt, isBuy: step3Buy);
    }

    private static bool HasLiquidity(BookPrice price, decimal tradeAmountUsdt, bool isBuy)
    {
        var qty = isBuy ? price.AskQuantity : price.BidQuantity;
        var px = isBuy ? price.AskPrice : price.BidPrice;

        if (qty <= 0)
            return false;

        return qty * px >= tradeAmountUsdt * 0.5m;
    }
}
