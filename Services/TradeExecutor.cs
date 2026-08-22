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

    public async Task<ExecutionResult> ExecuteAsync(
        ArbitrageOpportunity opportunity,
        IReadOnlyDictionary<string, BookPrice> prices,
        Action<string>? log = null)
    {
        if (opportunity.NetProfitUsdt <= 0)
        {
            log?.Invoke("Rechazada: profit neto no es positivo.");
            return ExecutionResult.Rejected("Profit neto no positivo");
        }

        if (opportunity.NetProfitPercent < _config.GetEffectiveMinProfitPercent())
        {
            log?.Invoke($"Profit neto {opportunity.NetProfitPercent:F4}% bajo el mínimo efectivo {_config.GetEffectiveMinProfitPercent():F4}%.");
            return ExecutionResult.Rejected("Profit neto insuficiente");
        }

        if (_config.RevalidateBeforeExecute)
        {
            var fresh = await _binanceService.GetFreshPricesForPairsAsync(
                opportunity.Step1Pair, opportunity.Step2Pair, opportunity.Step3Pair);

            if (fresh.Count < 3)
            {
                log?.Invoke("Revalidación fallida: no se pudieron refrescar los 3 precios.");
                return ExecutionResult.Rejected("Precios no disponibles en revalidación");
            }

            var triangle = new Triangle(
                opportunity.Step1Pair, opportunity.Step2Pair, opportunity.Step3Pair,
                opportunity.AssetA, opportunity.AssetB, opportunity.Path);

            var revalidated = TriangleEvaluator.Evaluate(triangle, opportunity.StartAmountUsdt, fresh, _config);

            if (revalidated.Status != TriangleScanStatus.ThresholdMet || revalidated.ProfitUsdt <= 0)
            {
                log?.Invoke($"Revalidación rechazó la oportunidad: {revalidated.Status} (neto {revalidated.ProfitPercent:F4}%).");
                return ExecutionResult.Rejected($"Revalidación: {revalidated.Status}");
            }

            opportunity = revalidated.ToOpportunity();
            prices = fresh;
        }

        if (_config.TestMode)
        {
            if (opportunity.EndAmountUsdt <= opportunity.StartAmountUsdt)
            {
                log?.Invoke("[MODO PRUEBA] Rechazada: el final simulado no supera el capital inicial.");
                return ExecutionResult.Rejected("Simulación no rentable");
            }

            log?.Invoke(
                $"[MODO PRUEBA] {opportunity.Path} | bruto {opportunity.GrossProfitPercent:F4}% | " +
                $"costos {opportunity.TotalCostUsdt:F6} USDT | neto {opportunity.NetProfitPercent:F4}% | " +
                $"inicio {opportunity.StartAmountUsdt:F6} -> final simulado {opportunity.EndAmountUsdt:F6} USDT");

            return ExecutionResult.SimulatedSuccess(opportunity);
        }

        try
        {
            var side1 = TriangleOrderHelper.GetStep1Side();
            var side2 = TriangleOrderHelper.GetStep2Side(opportunity.Step2Pair, opportunity.AssetA);
            var side3 = TriangleOrderHelper.GetStep3Side(opportunity.Step3Pair, opportunity.AssetB);

            var livePrices = await _binanceService.GetFreshPricesForPairsAsync(
                opportunity.Step1Pair, opportunity.Step2Pair, opportunity.Step3Pair);

            var qty1 = await CalculateOrderQuantityAsync(opportunity.Step1Pair, side1, livePrices, opportunity.StartAmountUsdt);
            if (qty1 == null) return ExecutionResult.Rejected("Cantidad inválida paso 1");

            var order1 = await _binanceService.PlaceMarketOrderAsync(opportunity.Step1Pair, side1, qty1.Value);
            var filled1 = await WaitForOrderFillAsync(order1.Symbol, order1.Id);
            if (!IsFillAcceptable(filled1)) return ExecutionResult.Rejected("Orden 1 no completada");

            livePrices = await _binanceService.GetFreshPricesForPairsAsync(opportunity.Step2Pair, opportunity.Step3Pair);
            var qty2Base = GetFilledBaseAmount(filled1!, side1);
            var qty2 = await CalculateOrderQuantityAsync(opportunity.Step2Pair, side2, livePrices, qty2Base, isBaseAmount: side2 == OrderSide.Sell);
            if (qty2 == null) return ExecutionResult.Rejected("Cantidad inválida paso 2");

            var order2 = await _binanceService.PlaceMarketOrderAsync(opportunity.Step2Pair, side2, qty2.Value);
            var filled2 = await WaitForOrderFillAsync(order2.Symbol, order2.Id);
            if (!IsFillAcceptable(filled2)) return ExecutionResult.Rejected("Orden 2 no completada");

            livePrices = await _binanceService.GetFreshPricesForPairsAsync(opportunity.Step3Pair);
            var qty3Base = GetFilledBaseAmount(filled2!, side2);
            var qty3 = await CalculateOrderQuantityAsync(opportunity.Step3Pair, side3, livePrices, qty3Base, isBaseAmount: side3 == OrderSide.Sell);
            if (qty3 == null) return ExecutionResult.Rejected("Cantidad inválida paso 3");

            var order3 = await _binanceService.PlaceMarketOrderAsync(opportunity.Step3Pair, side3, qty3.Value);
            var filled3 = await WaitForOrderFillAsync(order3.Symbol, order3.Id);
            if (!IsFillAcceptable(filled3)) return ExecutionResult.Rejected("Orden 3 no completada");

            var actualEnd = filled3!.QuoteQuantityFilled > 0 && side3 == OrderSide.Sell
                ? filled3.QuoteQuantityFilled
                : opportunity.EndAmountUsdt;

            if (actualEnd <= opportunity.StartAmountUsdt)
            {
                log?.Invoke("Arbitraje real completado pero balance final no supera el inicial — marcado como no rentable.");
                return ExecutionResult.Rejected("Resultado real no rentable");
            }

            log?.Invoke($"Arbitraje real completado. Balance estimado: {actualEnd:F6} USDT");
            return ExecutionResult.RealSuccess(opportunity, actualEnd);
        }
        catch (Exception ex)
        {
            log?.Invoke($"Error ejecutando arbitraje real: {ex.Message}");
            return ExecutionResult.Rejected(ex.Message);
        }
    }

    private static bool IsFillAcceptable(BinanceOrder? order)
        => order != null && order.QuantityFilled > 0 &&
           order.Status is OrderStatus.Filled or OrderStatus.PartiallyFilled;

    private static decimal GetFilledBaseAmount(BinanceOrder order, OrderSide side)
        => order.QuantityFilled;

    private async Task<BinanceOrder?> WaitForOrderFillAsync(
        string symbol, long orderId, int timeoutMs = 5000, int pollIntervalMs = 150)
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
        string symbol,
        OrderSide side,
        IReadOnlyDictionary<string, BookPrice> prices,
        decimal availableAmount,
        bool isBaseAmount = false)
    {
        if (!prices.TryGetValue(symbol, out var book))
            return null;

        var symbolInfo = await _binanceService.GetSymbolInfoAsync(symbol);
        var (stepSize, minQty, minNotional) = await _binanceService.GetSymbolTradeRulesAsync(symbol);

        var price = side == OrderSide.Buy ? book.AskPrice : book.BidPrice;
        if (price <= 0) return null;

        decimal quantity;

        if (side == OrderSide.Buy)
        {
            var quoteAvailable = isBaseAmount ? availableAmount * price : availableAmount;
            quoteAvailable *= _config.MaxBalanceUsagePercent is > 0 and <= 1 ? _config.MaxBalanceUsagePercent : 1m;
            if (quoteAvailable <= 0) return null;

            quantity = quoteAvailable / price;
        }
        else
        {
            quantity = availableAmount;
            if (!isBaseAmount)
                quantity = availableAmount / price;
        }

        quantity *= (1m - _config.CommissionRate);

        if (stepSize > 0)
            quantity = Math.Floor(quantity / stepSize) * stepSize;

        if (quantity < minQty) return null;
        if ((quantity * price) < minNotional) return null;

        return quantity;
    }
}

public class ExecutionResult
{
    public bool Success { get; init; }
    public bool WasSimulated { get; init; }
    public string? RejectionReason { get; init; }
    public ArbitrageOpportunity? Opportunity { get; init; }
    public decimal EndAmountUsdt { get; init; }

    public static ExecutionResult SimulatedSuccess(ArbitrageOpportunity op) => new()
    {
        Success = true,
        WasSimulated = true,
        Opportunity = op,
        EndAmountUsdt = op.EndAmountUsdt
    };

    public static ExecutionResult RealSuccess(ArbitrageOpportunity op, decimal actualEnd) => new()
    {
        Success = true,
        WasSimulated = false,
        Opportunity = op,
        EndAmountUsdt = actualEnd
    };

    public static ExecutionResult Rejected(string reason) => new()
    {
        Success = false,
        RejectionReason = reason
    };
}
