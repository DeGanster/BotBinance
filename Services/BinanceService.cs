using System.Collections.Concurrent;
using Binance.Net.Clients;
using Binance.Net.Enums;
using Binance.Net.Objects.Models.Spot;
using CryptoArbitrageBotApp.Models;
using CryptoExchange.Net.Authentication;
using CryptoExchange.Net.Sockets;

namespace CryptoArbitrageBotApp.Services;

public class BinanceService : IAsyncDisposable, IDisposable
{
    private readonly BinanceRestClient _client;
    private readonly BinanceSocketClient _socketClient;
    private readonly Config _config;

    private BinanceExchangeInfo? _exchangeInfo;
    private readonly SemaphoreSlim _exchangeInfoLock = new(1, 1);

    private readonly ConcurrentDictionary<string, BookPrice> _priceCache =
        new(StringComparer.OrdinalIgnoreCase);

    private UpdateSubscription? _bookTickerSubscription;

    public BinanceService(Config config)
    {
        _config = config;

        _client = new BinanceRestClient(options =>
        {
            if (config.HasBinanceCredentials)
                options.ApiCredentials = new ApiCredentials(config.ApiKey, config.ApiSecret);
        });

        _socketClient = new BinanceSocketClient(options =>
        {
            options.AutoReconnect = true;
        });
    }

    public int CachedPriceCount => _priceCache.Count;

    public async Task<decimal> GetUsdtBalanceAsync()
    {
        var account = await _client.SpotApi.Account.GetAccountInfoAsync();

        if (!account.Success)
            throw new Exception($"Error getting account info: {account.Error}");

        var balance = account.Data.Balances
            .FirstOrDefault(b => b.Asset.Equals("USDT", StringComparison.OrdinalIgnoreCase));

        return balance?.Available ?? 0m;
    }

    public async Task<decimal> GetAssetBalanceAsync(string asset)
    {
        var account = await _client.SpotApi.Account.GetAccountInfoAsync();

        if (!account.Success)
            throw new Exception($"Error getting account info: {account.Error}");

        var balance = account.Data.Balances
            .FirstOrDefault(b => b.Asset.Equals(asset, StringComparison.OrdinalIgnoreCase));

        return balance?.Available ?? 0m;
    }

    public async Task StartBookTickerStreamAsync(IEnumerable<string> symbols)
    {
        await EnsureExchangeInfoAsync();

        var validSymbols = _exchangeInfo!.Symbols
            .Where(s => s.Status == SymbolStatus.Trading)
            .Select(s => s.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var symbolList = symbols
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.ToUpperInvariant())
            .Distinct()
            .Where(s => validSymbols.Contains(s))
            .Where(s => s.Length >= 6 && s.Length <= 12)
            .ToList();

        if (symbolList.Count == 0)
            throw new Exception("No valid symbols provided to WebSocket");

        var subResult = await _socketClient.SpotApi.ExchangeData.SubscribeToBookTickerUpdatesAsync(
            symbolList,
            data =>
            {
                var d = data.Data;

                var price = new BookPrice
                {
                    Symbol = d.Symbol,
                    BidPrice = d.BestBidPrice,
                    AskPrice = d.BestAskPrice,
                    BidQuantity = d.BestBidQuantity,
                    AskQuantity = d.BestAskQuantity,
                    LastUpdate = DateTime.UtcNow
                };

                _priceCache[price.Symbol] = price;
            });

        if (!subResult.Success)
            throw new Exception($"Error subscribing to book ticker stream: {subResult.Error}");

        _bookTickerSubscription = subResult.Data;
    }

    public async Task WaitForPriceCacheAsync(int expected, CancellationToken ct, Action<int, int>? onProgress = null)
    {
        while (_priceCache.Count < expected && !ct.IsCancellationRequested)
        {
            onProgress?.Invoke(_priceCache.Count, expected);
            await Task.Delay(500, ct);
        }
    }

    public Task<Dictionary<string, BookPrice>> GetLatestPricesAsync(IEnumerable<string> symbols)
    {
        var result = new Dictionary<string, BookPrice>(StringComparer.OrdinalIgnoreCase);

        foreach (var symbol in symbols)
        {
            var key = symbol.ToUpperInvariant();

            if (_priceCache.TryGetValue(key, out var cached))
            {
                if (IsPriceFresh(cached))
                    result[key] = cached;
            }
        }

        return Task.FromResult(result);
    }

    public bool IsPriceFresh(BookPrice price, int maxAgeSeconds = 2)
    {
        var age = DateTime.UtcNow - price.LastUpdate;
        return age.TotalSeconds <= maxAgeSeconds;
    }

    public bool HasEnoughLiquidity(BookPrice price, decimal tradeAmountUsdt)
    {
        if (price.AskPrice <= 0)
            return false;

        var availableUsdt = price.AskQuantity * price.AskPrice;

        return availableUsdt >= tradeAmountUsdt;
    }

    public async Task<BinancePlacedOrder> PlaceMarketOrderAsync(
        string symbol,
        OrderSide side,
        decimal quantity)
    {
        var order = await _client.SpotApi.Trading.PlaceOrderAsync(
            symbol,
            side,
            SpotOrderType.Market,
            quantity: quantity);

        if (!order.Success)
            throw new Exception(order.Error?.Message);

        return order.Data;
    }

    public async Task<BinanceExchangeInfo> GetExchangeInfoAsync()
    {
        await EnsureExchangeInfoAsync();
        return _exchangeInfo!;
    }

    private async Task EnsureExchangeInfoAsync()
    {
        if (_exchangeInfo != null)
            return;

        await _exchangeInfoLock.WaitAsync();

        try
        {
            if (_exchangeInfo == null)
            {
                var exInfo = await _client.SpotApi.ExchangeData.GetExchangeInfoAsync();

                if (!exInfo.Success)
                    throw new Exception($"Error getting exchange info: {exInfo.Error}");

                _exchangeInfo = exInfo.Data;
            }
        }
        finally
        {
            _exchangeInfoLock.Release();
        }
    }

    public async Task<BinanceSymbol> GetSymbolInfoAsync(string symbol)
    {
        var exchangeInfo = await GetExchangeInfoAsync();

        var info = exchangeInfo.Symbols
            .FirstOrDefault(s => s.Name.Equals(symbol, StringComparison.OrdinalIgnoreCase));

        if (info == null)
            throw new Exception($"Symbol not found: {symbol}");

        return info;
    }

    public async Task<(decimal stepSize, decimal minQty, decimal minNotional)> GetSymbolTradeRulesAsync(string symbol)
    {
        var symbolInfo = await GetSymbolInfoAsync(symbol);

        decimal stepSize = 0;
        decimal minQty = 0;
        decimal minNotional = 0;

        var lotFilter = symbolInfo.LotSizeFilter;

        if (lotFilter != null)
        {
            stepSize = lotFilter.StepSize;
            minQty = lotFilter.MinQuantity;
        }

        var notionalFilter = symbolInfo.MinNotionalFilter;

        if (notionalFilter != null)
        {
            minNotional = notionalFilter.MinNotional;
        }

        return (stepSize, minQty, minNotional);
    }

    public async Task<BinanceOrder> GetOrderAsync(string symbol, long orderId)
    {
        var order = await _client.SpotApi.Trading.GetOrderAsync(symbol, orderId);

        if (!order.Success)
            throw new Exception($"Error getting order: {order.Error}");

        return order.Data;
    }

    public async Task<List<string>> GetExchangeSymbolsAsync()
    {
        var exchangeInfo = await GetExchangeInfoAsync();

        var allowedQuotes = new HashSet<string>
        {
            "USDT",
            "BTC",
            "ETH",
            "BNB"
        };

        return exchangeInfo.Symbols
            .Where(s =>
                s.Status == SymbolStatus.Trading &&
                s.IsSpotTradingAllowed &&
                allowedQuotes.Contains(s.QuoteAsset) &&
                !s.Name.Contains("UP") &&
                !s.Name.Contains("DOWN") &&
                !s.Name.Contains("BULL") &&
                !s.Name.Contains("BEAR"))
            .Select(s => s.Name)
            .ToList();
    }

    public async ValueTask DisposeAsync()
    {
        if (_bookTickerSubscription != null)
            await _bookTickerSubscription.CloseAsync();

        _socketClient.Dispose();
        _client.Dispose();
    }

    public void Dispose()
    {
        if (_bookTickerSubscription != null)
            _bookTickerSubscription.CloseAsync().GetAwaiter().GetResult();

        _socketClient.Dispose();
        _client.Dispose();
    }
}
