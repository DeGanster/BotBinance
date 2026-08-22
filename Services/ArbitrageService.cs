using CryptoArbitrageBotApp.Models;

namespace CryptoArbitrageBotApp.Services;

public class ArbitrageService
{
    private readonly Config _config;
    private readonly List<Triangle> _triangles;

    public int TrianglesCount => _triangles.Count;

    public ArbitrageService(Config config, List<Triangle> triangles)
    {
        _config = config;
        _triangles = triangles;
    }

    public IReadOnlyList<TriangleScanResult> ScanTriangles(
        decimal startingUsdt,
        IReadOnlyDictionary<string, BookPrice> prices)
    {
        if (startingUsdt <= 0)
            return Array.Empty<TriangleScanResult>();

        var results = new List<TriangleScanResult>(_triangles.Count);

        foreach (var triangle in _triangles)
        {
            results.Add(TriangleEvaluator.Evaluate(triangle, startingUsdt, prices, _config));
        }

        return results
            .OrderByDescending(r => r.Status == TriangleScanStatus.ThresholdMet)
            .ThenByDescending(r => r.Status == TriangleScanStatus.Profitable)
            .ThenByDescending(r => r.ProfitPercent)
            .ToList();
    }

    public ArbitrageOpportunity? FindBestOpportunity(
        decimal startingUsdt,
        IReadOnlyDictionary<string, BookPrice> prices)
    {
        return ScanTriangles(startingUsdt, prices)
            .Where(r => TriangleEvaluator.IsExecutable(r, _config))
            .OrderByDescending(r => r.ProfitUsdt)
            .FirstOrDefault()
            ?.ToOpportunity();
    }
}
