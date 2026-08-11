using System.Collections.Concurrent;
using CryptoArbitrageBotApp.Models;

namespace CryptoArbitrageBotApp.Services;

public enum EngineState
{
    Detenido,
    Iniciando,
    Corriendo,
    Deteniendo,
    Error
}

/// <summary>
/// Orquesta el loop de arbitraje (antes vivía suelto en Program.cs).
/// Es un singleton controlado desde el panel web: Start()/Stop().
/// Nunca arranca solo — el usuario decide cuándo, y siempre puede ver
/// si está en modo PRUEBA o REAL antes de darle a "Iniciar".
/// </summary>
public class BotEngine : IAsyncDisposable
{
    private readonly Config _config;
    private readonly LogBuffer _logBuffer;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private BinanceService? _binanceService;

    public EngineState State { get; private set; } = EngineState.Detenido;
    public decimal CurrentBalanceUsdt { get; private set; }
    public int TrianglesCount { get; private set; }
    public int SymbolsCount { get; private set; }
    public string? LastError { get; private set; }

    private readonly ConcurrentQueue<ArbitrageOpportunity> _recentOpportunities = new();
    private readonly ConcurrentQueue<TradeRecord> _history = new();
    private const int MaxRecent = 40;
    private const int MaxHistory = 200;

    public event Action? OnUpdate;

    public BotEngine(Config config, LogBuffer logBuffer)
    {
        _config = config;
        _logBuffer = logBuffer;
        CurrentBalanceUsdt = config.InitialCapital;
    }

    public bool IsRunning => State is EngineState.Corriendo or EngineState.Iniciando;

    public IReadOnlyList<ArbitrageOpportunity> GetRecentOpportunities() => _recentOpportunities.Reverse().ToList();
    public IReadOnlyList<TradeRecord> GetHistory() => _history.Reverse().ToList();

    public async Task StartAsync()
    {
        if (IsRunning)
            return;

        if (!_config.HasBinanceCredentials)
        {
            _logBuffer.Add("No se puede iniciar: faltan las variables de entorno BINANCE_API_KEY / BINANCE_API_SECRET.", Models.LogSeverity.Error);
            State = EngineState.Error;
            LastError = "Credenciales de Binance no configuradas.";
            OnUpdate?.Invoke();
            return;
        }

        LastError = null;
        State = EngineState.Iniciando;
        OnUpdate?.Invoke();

        _cts = new CancellationTokenSource();
        _loopTask = RunLoopAsync(_cts.Token);
    }

    public async Task StopAsync()
    {
        if (_cts == null)
            return;

        State = EngineState.Deteniendo;
        OnUpdate?.Invoke();

        _cts.Cancel();

        if (_loopTask != null)
        {
            try { await _loopTask; } catch { /* ya logueado dentro del loop */ }
        }

        if (_binanceService != null)
        {
            await _binanceService.DisposeAsync();
            _binanceService = null;
        }

        State = EngineState.Detenido;
        OnUpdate?.Invoke();
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var notifier = new TelegramNotifier(_config);

        try
        {
            _logBuffer.Add($"Modo: {(_config.TestMode ? "PRUEBA (sin dinero real)" : "REAL — se ejecutarán órdenes de verdad")}", _config.TestMode ? Models.LogSeverity.Info : Models.LogSeverity.Warning);

            _binanceService = new BinanceService(_config);
            var executor = new TradeExecutor(_binanceService, _config);

            CurrentBalanceUsdt = _config.InitialCapital;

            var manualTriangles = BuildManualTriangles();

            _logBuffer.Add("Descargando lista de símbolos desde Binance...");
            var allSymbols = await _binanceService.GetExchangeSymbolsAsync();
            _logBuffer.Add($"Total símbolos en Binance: {allSymbols.Count}");

            var autoTriangles = TriangleBuilder.GenerateFromSymbols(allSymbols);

            var triangles = manualTriangles
                .Concat(autoTriangles)
                .GroupBy(t => $"{t.Pair1}-{t.Pair2}-{t.Pair3}")
                .Select(g => g.First())
                .ToList();

            TrianglesCount = triangles.Count;
            _logBuffer.Add($"Triángulos activos: {triangles.Count}");

            var symbols = triangles
                .SelectMany(t => new[] { t.Pair1, t.Pair2, t.Pair3 })
                .Distinct()
                .ToList();

            var validSymbols = allSymbols.ToHashSet();
            symbols = symbols.Where(s => validSymbols.Contains(s)).ToList();
            SymbolsCount = symbols.Count;

            var arbitrageService = new ArbitrageService(_config, triangles);

            try
            {
                await _binanceService.StartBookTickerStreamAsync(symbols);
                _logBuffer.Add("Esperando datos del WebSocket...");

                await _binanceService.WaitForPriceCacheAsync(
                    symbols.Count * 80 / 100,
                    ct,
                    (have, expected) => { /* se podría loguear progreso si se quiere */ });

                _logBuffer.Add("WebSocket iniciado.", Models.LogSeverity.Success);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logBuffer.Add($"Error de WebSocket: {ex.Message}. Se continúa con datos que se puedan obtener por REST.", Models.LogSeverity.Warning);
            }

            State = EngineState.Corriendo;
            OnUpdate?.Invoke();
            await notifier.SendMessageAsync($"🤖 Bot iniciado en modo {(_config.TestMode ? "PRUEBA" : "REAL")}. Capital: {CurrentBalanceUsdt:F2} USDT.");

            string? lastPath = null;
            decimal lastProfit = 0;
            decimal highestProfitNotified = 0;

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var prices = await _binanceService.GetLatestPricesAsync(symbols);
                    var opportunity = arbitrageService.FindBestOpportunity(CurrentBalanceUsdt, prices);

                    if (opportunity != null &&
                        opportunity.ProfitUsdt > 0 &&
                        opportunity.ProfitPercent >= _config.MinProfitPercent)
                    {
                        EnqueueCapped(_recentOpportunities, opportunity, MaxRecent);

                        var isRepeated = opportunity.Path == lastPath &&
                            Math.Abs(opportunity.ProfitPercent - lastProfit) < 0.0001m;

                        if (!isRepeated)
                        {
                            var executed = await executor.ExecuteAsync(opportunity, prices, msg => _logBuffer.Add(msg));

                            var record = new TradeRecord
                            {
                                Path = opportunity.Path,
                                StartAmountUsdt = opportunity.StartAmountUsdt,
                                EndAmountUsdt = opportunity.EndAmountUsdt,
                                WasSimulated = _config.TestMode,
                                Success = executed
                            };
                            EnqueueCapped(_history, record, MaxHistory);

                            if (executed)
                            {
                                CurrentBalanceUsdt = opportunity.EndAmountUsdt;
                                lastPath = opportunity.Path;
                                lastProfit = opportunity.ProfitPercent;

                                _logBuffer.Add(
                                    $"{opportunity.Path} | {opportunity.ProfitPercent:F4}% | nuevo balance {CurrentBalanceUsdt:F6} USDT",
                                    Models.LogSeverity.Success);

                                foreach (var level in _config.ProfitNotificationLevels.OrderBy(l => l))
                                {
                                    if (opportunity.ProfitPercent >= level && level > highestProfitNotified)
                                    {
                                        highestProfitNotified = level;
                                        await notifier.SendMessageAsync(
                                            $"💰 Oportunidad ejecutada: {opportunity.Path}\nProfit: {opportunity.ProfitPercent:F4}% ({opportunity.ProfitUsdt:F6} USDT)\nBalance: {CurrentBalanceUsdt:F6} USDT");
                                    }
                                }
                            }
                        }
                    }

                    OnUpdate?.Invoke();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logBuffer.Add($"Error en el ciclo: {ex.Message}", Models.LogSeverity.Error);
                }

                await Task.Delay(100, ct);
            }
        }
        catch (OperationCanceledException)
        {
            _logBuffer.Add("Bot detenido por el usuario.");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            State = EngineState.Error;
            _logBuffer.Add($"Error fatal: {ex.Message}", Models.LogSeverity.Error);
            OnUpdate?.Invoke();
        }
        finally
        {
            await notifier.SendMessageAsync("🛑 Bot detenido.");
        }
    }

    private static void EnqueueCapped<T>(ConcurrentQueue<T> queue, T item, int max)
    {
        queue.Enqueue(item);
        while (queue.Count > max)
            queue.TryDequeue(out _);
    }

    private static List<Triangle> BuildManualTriangles()
    {
        return new List<Triangle>
        {
            new("BTCUSDT", "ETHBTC", "ETHUSDT", "BTC", "ETH", "USDT→BTC→ETH→USDT"),
            new("BTCUSDT", "BNBBTC", "BNBUSDT", "BTC", "BNB", "USDT→BTC→BNB→USDT"),
            new("BTCUSDT", "XRPBTC", "XRPUSDT", "BTC", "XRP", "USDT→BTC→XRP→USDT"),
            new("BTCUSDT", "SOLBTC", "SOLUSDT", "BTC", "SOL", "USDT→BTC→SOL→USDT"),
            new("BTCUSDT", "ADABTC", "ADAUSDT", "BTC", "ADA", "USDT→BTC→ADA→USDT"),
            new("BTCUSDT", "DOGEBTC", "DOGEUSDT", "BTC", "DOGE", "USDT→BTC→DOGE→USDT"),
            new("BTCUSDT", "MATICBTC", "MATICUSDT", "BTC", "MATIC", "USDT→BTC→MATIC→USDT"),
            new("BTCUSDT", "LTCBTC", "LTCUSDT", "BTC", "LTC", "USDT→BTC→LTC→USDT"),
            new("BTCUSDT", "TRXBTC", "TRXUSDT", "BTC", "TRX", "USDT→BTC→TRX→USDT"),
            new("BTCUSDT", "AVAXBTC", "AVAXUSDT", "BTC", "AVAX", "USDT→BTC→AVAX→USDT"),
            new("BTCUSDT", "LINKBTC", "LINKUSDT", "BTC", "LINK", "USDT→BTC→LINK→USDT"),
            new("BTCUSDT", "DOTBTC", "DOTUSDT", "BTC", "DOT", "USDT→BTC→DOT→USDT"),
            new("BTCUSDT", "ATOMBTC", "ATOMUSDT", "BTC", "ATOM", "USDT→BTC→ATOM→USDT"),
            new("BTCUSDT", "ETCBTC", "ETCUSDT", "BTC", "ETC", "USDT→BTC→ETC→USDT"),
            new("BTCUSDT", "XLMBTC", "XLMUSDT", "BTC", "XLM", "USDT→BTC→XLM→USDT"),
            new("BTCUSDT", "NEARBTC", "NEARUSDT", "BTC", "NEAR", "USDT→BTC→NEAR→USDT"),
            new("BTCUSDT", "ALGOBTC", "ALGOUSDT", "BTC", "ALGO", "USDT→BTC→ALGO→USDT"),
            new("BTCUSDT", "FILBTC", "FILUSDT", "BTC", "FIL", "USDT→BTC→FIL→USDT"),
            new("BTCUSDT", "VETBTC", "VETUSDT", "BTC", "VET", "USDT→BTC→VET→USDT"),
            new("BTCUSDT", "HBARBTC", "HBARUSDT", "BTC", "HBAR", "USDT→BTC→HBAR→USDT"),
        };
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }
}
