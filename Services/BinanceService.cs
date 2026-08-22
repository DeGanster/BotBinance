using System.Collections.Concurrent;
using Binance.Net;
using Binance.Net.Clients;
using Binance.Net.Enums;
using Binance.Net.Objects.Models.Spot;
using CryptoArbitrageBotApp.Models;
using CryptoExchange.Net.Authentication;
using CryptoExchange.Net.Sockets;

namespace CryptoArbitrageBotApp.Services;

public class BinanceService : IAsyncDisposable, IDisposable
{
    private const int WebSocketBatchSize = 40;

    private readonly BinanceRestClient _client;
    private readonly BinanceSocketClient _socketClient;
    private readonly Config _config;

    private BinanceExchangeInfo? _exchangeInfo;
    private readonly SemaphoreSlim _exchangeInfoLock = new(1, 1);
    private readonly SemaphoreSlim _restRefreshLock = new(1, 1);

    private readonly ConcurrentDictionary<string, BookPrice> _priceCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly List<UpdateSubscription> _bookTickerSubscriptions = new();
    private HashSet<string> _trackedSymbols = new(StringComparer.OrdinalIgnoreCase);
    private bool _restOnlyMode;
    private DateTime _lastBulkRestRefresh = DateTime.MinValue;

    public BinanceService(Config config)
    {
        _config = config;

        _client = new BinanceRestClient(options =>
        {
            if (config.UseTestnet)
                options.Environment = BinanceEnvironment.Testnet;

            if (config.HasBinanceCredentials)
                options.ApiCredentials = new ApiCredentials(config.ApiKey, config.ApiSecret);
        });

        _socketClient = new BinanceSocketClient(options =>
        {
            if (config.UseTestnet)
                options.Environment = BinanceEnvironment.Testnet;

            options.AutoReconnect = true;
            options.ReconnectInterval = TimeSpan.FromSeconds(5);
        });
    }

    public int CachedPriceCount => _priceCache.Count;
    public bool RestOnlyMode => _restOnlyMode;

    public async Task SeedPricesFromRestAsync(IEnumerable<string> symbols)
    {
        _trackedSymbols = symbols
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.ToUpperInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        await BulkRefreshFromRestAsync(force: true);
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
            .Where(s => s.Length >= 6 && s.Length <= 20)
            .ToList();

        if (symbolList.Count == 0)
            throw new Exception("No valid symbols provided to WebSocket");

        _trackedSymbols = symbolList.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var failedBatches = 0;

        for (var i = 0; i < symbolList.Count; i += WebSocketBatchSize)
        {
            var batch = symbolList.Skip(i).Take(WebSocketBatchSize).ToList();

            var subResult = await _socketClient.SpotApi.ExchangeData.SubscribeToBookTickerUpdatesAsync(
                batch,
                data =>
                {
                    var d = data.Data;
                    UpdateCache(d.Symbol, d.BestBidPrice, d.BestAskPrice, d.BestBidQuantity, d.BestAskQuantity);
                });

            if (!subResult.Success)
            {
                failedBatches++;
                continue;
            }

            _bookTickerSubscriptions.Add(subResult.Data);
            await Task.Delay(150);
        }

        if (_bookTickerSubscriptions.Count == 0)
            throw new Exception($"Error subscribing to book ticker stream: all batches failed ({symbolList.Count} symbols)");

        if (failedBatches > 0)
            _restOnlyMode = true;
    }

    public async Task WaitForPriceCacheAsync(int expected, CancellationToken ct, Action<int, int>? onProgress = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (_priceCache.Count < expected && !ct.IsCancellationRequested && DateTime.UtcNow < deadline)
        {
            onProgress?.Invoke(_priceCache.Count, expected);

            if (_priceCache.Count < expected / 2)
                await BulkRefreshFromRestAsync(force: true);

            await Task.Delay(500, ct);
        }
    }

    public async Task<Dictionary<string, BookPrice>> GetFreshPricesForPairsAsync(params string[] symbols)
    {
        var list = symbols
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.ToUpperInvariant())
            .Distinct()
            .ToList();

        await BulkRefreshFromRestAsync(force: true, minInterval: TimeSpan.Zero);

        var result = new Dictionary<string, BookPrice>(StringComparer.OrdinalIgnoreCase);
        foreach (var symbol in list)
        {
            if (_priceCache.TryGetValue(symbol, out var price))
                result[symbol] = price;
        }

        return result;
    }

    public async Task<Dictionary<string, BookPrice>> GetLatestPricesAsync(IEnumerable<string> symbols)
    {
        var symbolList = symbols
            .Select(s => s.ToUpperInvariant())
            .Distinct()
            .ToList();

        var result = new Dictionary<string, BookPrice>(StringComparer.OrdinalIgnoreCase);
        var stale = new List<string>();

        foreach (var symbol in symbolList)
        {
            if (_priceCache.TryGetValue(symbol, out var cached) && IsPriceFresh(cached))
                result[symbol] = cached;
            else
                stale.Add(symbol);
        }

        if (stale.Count > 0)
        {
            var minRefreshInterval = _restOnlyMode ? TimeSpan.FromSeconds(1.5) : TimeSpan.FromSeconds(3);
            await BulkRefreshFromRestAsync(force: false, minInterval: minRefreshInterval);

            foreach (var symbol in stale)
            {
                if (_priceCache.TryGetValue(symbol, out var cached))
                    result[symbol] = cached;
            }
        }

        return result;
    }

    private async Task BulkRefreshFromRestAsync(bool force, TimeSpan? minInterval = null)
    {
        var interval = minInterval ?? TimeSpan.FromSeconds(2);

        if (!force && DateTime.UtcNow - _lastBulkRestRefresh < interval)
            return;

        if (!await _restRefreshLock.WaitAsync(0))
            return;

        try
        {
            if (!force && DateTime.UtcNow - _lastBulkRestRefresh < interval)
                return;

            var all = await _client.SpotApi.ExchangeData.GetBookPricesAsync();

            if (!all.Success || all.Data == null)
                return;

            foreach (var ticker in all.Data)
            {
                if (_trackedSymbols.Count > 0 && !_trackedSymbols.Contains(ticker.Symbol))
                    continue;

                UpdateCache(ticker.Symbol, ticker.BestBidPrice, ticker.BestAskPrice, ticker.BestBidQuantity, ticker.BestAskQuantity);
            }

            _lastBulkRestRefresh = DateTime.UtcNow;
        }
        finally
        {
            _restRefreshLock.Release();
        }
    }

    private void UpdateCache(string symbol, decimal bid, decimal ask, decimal bidQty, decimal askQty)
    {
        if (string.IsNullOrWhiteSpace(symbol))
            return;

        var key = symbol.ToUpperInvariant();

        _priceCache[key] = new BookPrice
        {
            Symbol = key,
            BidPrice = bid,
            AskPrice = ask,
            BidQuantity = bidQty,
            AskQuantity = askQty,
            LastUpdate = DateTime.UtcNow
        };
    }

    public bool IsPriceFresh(BookPrice price, int? maxAgeSeconds = null)
    {
        var ageLimit = maxAgeSeconds ?? (_restOnlyMode || _bookTickerSubscriptions.Count == 0 ? 30 : 8);
        return (DateTime.UtcNow - price.LastUpdate).TotalSeconds <= ageLimit;
    }

    public bool HasEnoughLiquidity(BookPrice price, decimal tradeAmountUsdt, bool isBuyLeg)
    {
        if (price.AskPrice <= 0 || price.BidPrice <= 0)
            return false;

        if (isBuyLeg)
        {
            var availableQuote = price.AskQuantity * price.AskPrice;
            return availableQuote >= tradeAmountUsdt * 0.5m;
        }

        var availableBaseUsdt = price.BidQuantity * price.BidPrice;
        return availableBaseUsdt >= tradeAmountUsdt * 0.5m;
    }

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
            minNotional = notionalFilter.MinNotional;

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

        var allowedQuotes = new HashSet<string> { "USDT", "BTC", "ETH", "BNB" };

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
        foreach (var sub in _bookTickerSubscriptions)
            await sub.CloseAsync();

        _bookTickerSubscriptions.Clear();
        _socketClient.Dispose();
        _client.Dispose();
    }

    public void Dispose()
    {
        foreach (var sub in _bookTickerSubscriptions)
            sub.CloseAsync().GetAwaiter().GetResult();

        _bookTickerSubscriptions.Clear();
        _socketClient.Dispose();
        _client.Dispose();
    }
}
