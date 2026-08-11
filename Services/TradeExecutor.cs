using Binance.Net.Enums;
using Binance.Net.Objects.Models.Spot;
using CryptoArbitrageBotApp.Models;

namespace CryptoArbitrageBotApp.Services;

public class TradeExecutor
{
    private readonly BinanceService _binanceService;
    private readonly Config _config;

    public TradeExecutor(BinanceService binanceService, Config config)
    {
        _binanceService = binanceService;
        _config = config;
    }

    public async Task<bool> ExecuteAsync(
        ArbitrageOpportunity opportunity,
        IReadOnlyDictionary<string, BookPrice> prices,
        Action<string>? log = null)
    {
        if (opportunity.ProfitPercent < _config.MinProfitPercent)
        {
            log?.Invoke("Profit insuficiente, se descarta.");
            return false;
        }

        if (_config.TestMode)
        {
            log?.Invoke($"[MODO PRUEBA] {opportunity.Path} | inicio {opportunity.StartAmountUsdt:F6} USDT -> final simulado {opportunity.EndAmountUsdt:F6} USDT");
            return true;
        }

        try
        {
            var qty1 = await CalculateOrderQuantityAsync(opportunity.Step1Pair, OrderSide.Buy, prices);
            if (qty1 == null) { log?.Invoke("No se pudo calcular cantidad para el paso 1."); return false; }

            var order1 = await _binanceService.PlaceMarketOrderAsync(opportunity.Step1Pair, OrderSide.Buy, qty1.Value);
            var filled1 = await WaitForOrderFillAsync(order1.Symbol, order1.Id);
            if (filled1 == null || filled1.QuantityFilled <= 0) { log?.Invoke("Orden 1 no se llenó."); return false; }

            var qty2 = await CalculateOrderQuantityAsync(opportunity.Step2Pair, OrderSide.Buy, prices, filled1.QuantityFilled);
            if (qty2 == null) { log?.Invoke("No se pudo calcular cantidad para el paso 2."); return false; }

            var order2 = await _binanceService.PlaceMarketOrderAsync(opportunity.Step2Pair, OrderSide.Buy, qty2.Value);
            var filled2 = await WaitForOrderFillAsync(order2.Symbol, order2.Id);
            if (filled2 == null || filled2.QuantityFilled <= 0) { log?.Invoke("Orden 2 no se llenó."); return false; }

            var qty3 = await CalculateOrderQuantityAsync(opportunity.Step3Pair, OrderSide.Sell, prices, filled2.QuantityFilled);
            if (qty3 == null) { log?.Invoke("No se pudo calcular cantidad para el paso 3."); return false; }

            var order3 = await _binanceService.PlaceMarketOrderAsync(opportunity.Step3Pair, OrderSide.Sell, qty3.Value);
            await WaitForOrderFillAsync(order3.Symbol, order3.Id);

            log?.Invoke("Arbitraje real completado.");
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Error ejecutando arbitraje real: {ex.Message}");
            return false;
        }
    }

    private async Task<BinanceOrder?> WaitForOrderFillAsync(
        string symbol, long orderId, int timeoutMs = 1500, int pollIntervalMs = 100)
    {
        var start = DateTime.UtcNow;

        while ((DateTime.UtcNow - start).TotalMilliseconds < timeoutMs)
        {
            var order = await _binanceService.GetOrderAsync(symbol, orderId);

            if (order.Status is OrderStatus.Filled or OrderStatus.PartiallyFilled)
                return order;

            if (order.Status is OrderStatus.Canceled or OrderStatus.Expired or OrderStatus.Rejected)
                return order;

            await Task.Delay(pollIntervalMs);
        }

        return null;
    }

    private async Task<decimal?> CalculateOrderQuantityAsync(
        string symbol, OrderSide side, IReadOnlyDictionary<string, BookPrice> prices, decimal? availableOverride = null)
    {
        if (!prices.TryGetValue(symbol, out var book))
            return null;

        var symbolInfo = await _binanceService.GetSymbolInfoAsync(symbol);
        var (stepSize, minQty, minNotional) = await _binanceService.GetSymbolTradeRulesAsync(symbol);

        var price = side == OrderSide.Buy ? book.AskPrice : book.BidPrice;
        if (price <= 0) return null;

        var baseAsset = symbolInfo.BaseAsset;
        var quoteAsset = symbolInfo.QuoteAsset;

        decimal available;

        if (side == OrderSide.Buy)
        {
            available = availableOverride ?? await _binanceService.GetAssetBalanceAsync(quoteAsset);

            if (!availableOverride.HasValue)
            {
                var usage = _config.MaxBalanceUsagePercent;
                if (usage <= 0 || usage > 1) usage = 1;
                available *= usage;
            }

            if (available <= 0) return null;

            var quantity = available / price;
            quantity *= (1m - _config.CommissionRate);

            if (stepSize > 0)
                quantity = Math.Floor(quantity / stepSize) * stepSize;

            if (quantity < minQty) return null;
            if ((quantity * price) < minNotional) return null;

            return quantity;
        }
        else
        {
            available = availableOverride ?? await _binanceService.GetAssetBalanceAsync(baseAsset);

            if (!availableOverride.HasValue)
            {
                var usage = _config.MaxBalanceUsagePercent;
                if (usage <= 0 || usage > 1) usage = 1;
                available *= usage;
            }

            if (available <= 0) return null;

            var quantity = available;
            quantity *= (1m - _config.CommissionRate);

            if (stepSize > 0)
                quantity = Math.Floor(quantity / stepSize) * stepSize;

            if (quantity < minQty) return null;
            if ((quantity * price) < minNotional) return null;

            return quantity;
        }
    }
}
