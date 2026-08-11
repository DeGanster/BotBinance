using CryptoArbitrageBotApp.Models;

namespace CryptoArbitrageBotApp.Services;

public class ArbitrageService
{
    private readonly Config _config;
    private readonly List<Triangle> _triangles;
    private readonly Dictionary<string, decimal> _lastProfit = new();

    public int TrianglesCount => _triangles.Count;

    public ArbitrageService(Config config, List<Triangle> triangles)
    {
        _config = config;
        _triangles = triangles;
    }

    public ArbitrageOpportunity? FindBestOpportunity(
        decimal startingUsdt,
        IReadOnlyDictionary<string, BookPrice> prices)
    {
        if (startingUsdt <= 0)
            return null;

        ArbitrageOpportunity? best = null;
        var feeMultiplier = (1m - _config.CommissionRate);

        foreach (var triangle in _triangles)
        {
            if (!prices.TryGetValue(triangle.Pair1, out var p1) ||
                !prices.TryGetValue(triangle.Pair2, out var p2) ||
                !prices.TryGetValue(triangle.Pair3, out var p3))
                continue;

            if (p1.AskPrice <= 0 || p2.AskPrice <= 0 || p3.BidPrice <= 0)
                continue;

            var spread1 = (p1.AskPrice - p1.BidPrice) / p1.AskPrice;
            var spread2 = (p2.AskPrice - p2.BidPrice) / p2.AskPrice;
            var spread3 = (p3.AskPrice - p3.BidPrice) / p3.AskPrice;

            if (spread1 > 0.002m || spread2 > 0.002m || spread3 > 0.002m)
                continue;

            try
            {
                var assetA = (startingUsdt / p1.AskPrice) * feeMultiplier;
                if (assetA <= 0) continue;

                decimal assetB;
                if (triangle.Pair2.StartsWith(triangle.AssetA))
                    assetB = (assetA * p2.BidPrice) * feeMultiplier;
                else
                    assetB = (assetA / p2.AskPrice) * feeMultiplier;

                if (assetB <= 0) continue;

                decimal finalUsdt;
                if (triangle.Pair3.StartsWith(triangle.AssetB))
                    finalUsdt = (assetB * p3.BidPrice) * feeMultiplier;
                else
                    finalUsdt = (assetB / p3.AskPrice) * feeMultiplier;

                if (finalUsdt <= 0) continue;

                var profitUsdt = finalUsdt - startingUsdt;
                if (profitUsdt <= 0) continue;

                var profitPercent = (profitUsdt / startingUsdt) * 100m;

                if (_lastProfit.TryGetValue(triangle.Path, out var prev) && prev >= profitPercent)
                    continue;

                _lastProfit[triangle.Path] = profitPercent;

                if (profitPercent > _config.MaxProfitLimitPercent)
                    continue;

                var opportunity = new ArbitrageOpportunity
                {
                    Path = triangle.Path,
                    StartAmountUsdt = startingUsdt,
                    EndAmountUsdt = finalUsdt,
                    Step1Pair = triangle.Pair1,
                    Step2Pair = triangle.Pair2,
                    Step3Pair = triangle.Pair3
                };

                if (best == null || opportunity.ProfitPercent > best.ProfitPercent)
                    best = opportunity;
            }
            catch
            {
                continue;
            }
        }

        return best;
    }
}
