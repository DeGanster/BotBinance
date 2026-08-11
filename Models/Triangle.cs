namespace CryptoArbitrageBotApp.Models;

public class Triangle
{
    public string Pair1 { get; }
    public string Pair2 { get; }
    public string Pair3 { get; }

    public string AssetA { get; }
    public string AssetB { get; }

    public string Path { get; }

    public Triangle(string pair1, string pair2, string pair3, string assetA, string assetB, string path)
    {
        Pair1 = pair1;
        Pair2 = pair2;
        Pair3 = pair3;
        AssetA = assetA;
        AssetB = assetB;
        Path = path;
    }
}
