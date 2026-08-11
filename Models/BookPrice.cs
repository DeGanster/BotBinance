namespace CryptoArbitrageBotApp.Models;

public class BookPrice
{
    public string Symbol { get; set; } = string.Empty;

    public decimal BidPrice { get; set; }
    public decimal AskPrice { get; set; }
    public decimal BidQuantity { get; set; }
    public decimal AskQuantity { get; set; }
    public DateTime LastUpdate { get; set; }
}
