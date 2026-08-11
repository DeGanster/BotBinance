using CryptoArbitrageBotApp.Models;

namespace CryptoArbitrageBotApp.Services;

public static class TriangleBuilder
{
    public static List<Triangle> GenerateFromSymbols(List<string> symbols)
    {
        var triangles = new List<Triangle>();
        var symbolSet = new HashSet<string>(symbols);

        foreach (var pair1 in symbols)
        {
            if (!pair1.EndsWith("USDT"))
                continue;

            var assetA = pair1.Replace("USDT", "");

            foreach (var pair2 in symbols)
            {
                if (pair2.StartsWith(assetA))
                {
                    var assetB = pair2.Substring(assetA.Length);

                    if (assetB == "USDT")
                        continue;

                    var pair3 = assetB + "USDT";

                    if (!symbolSet.Contains(pair3))
                        continue;

                    triangles.Add(new Triangle(
                        pair1, pair2, pair3, assetA, assetB,
                        $"USDT → {assetA} → {assetB} → USDT"
                    ));
                }
                else if (pair2.EndsWith(assetA))
                {
                    var assetB = pair2.Substring(0, pair2.Length - assetA.Length);

                    if (assetB == "USDT")
                        continue;

                    var pair3 = assetB + "USDT";

                    if (!symbolSet.Contains(pair3))
                        continue;

                    triangles.Add(new Triangle(
                        pair1, pair2, pair3, assetA, assetB,
                        $"USDT → {assetA} → {assetB} → USDT"
                    ));
                }
            }
        }

        return triangles
            .GroupBy(t => $"{t.Pair1}-{t.Pair2}-{t.Pair3}")
            .Select(g => g.First())
            .ToList();
    }
}
