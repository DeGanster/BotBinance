using System.Collections.Concurrent;
using CryptoArbitrageBotApp.Models;

namespace CryptoArbitrageBotApp.Services;

public enum EngineState
{
    Detenido,
    Iniciando,
    Corriendo,
    Pausado,
    Deteniendo,
    Error
}

/// <summary>
/// Orquesta el loop de arbitraje. Controlado desde el panel web: Start()/Pause()/Stop().
/// Nunca arranca solo — el usuario decide cuándo, y siempre puede ver
/// si está en modo PRUEBA o REAL antes de darle a "Iniciar".
/// </summary>
public class BotEngine : IAsyncDisposable
{
    private readonly Config _config;
    private readonly LogBuffer _logBuffer;
    private readonly TradeHistoryStore _historyStore;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private BinanceService? _binanceService;
    private volatile bool _paused;

    public EngineState State { get; private set; } = EngineState.Detenido;
    public decimal CurrentBalanceUsdt { get; private set; }
    public decimal InitialSessionBalance { get; private set; }
    public decimal TotalProfitUsdt => CurrentBalanceUsdt - InitialSessionBalance;
    public decimal TotalProfitPercent => InitialSessionBalance == 0 ? 0 : (TotalProfitUsdt / InitialSessionBalance) * 100m;
    public int TrianglesCount { get; private set; }
    public int SymbolsCount { get; private set; }
    public int TradesExecuted { get; private set; }
    public int TradesFailed { get; private set; }
    public string? LastError { get; private set; }

    private readonly ConcurrentQueue<ArbitrageOpportunity> _recentOpportunities = new();
    private readonly ConcurrentQueue<TradeRecord> _history = new();
    private const int MaxRecent = 40;
    private const int MaxHistory = 200;
    private const int MaxScanFeed = 45;

    private volatile IReadOnlyList<TriangleScanResult> _triangleScanFeed = Array.Empty<TriangleScanResult>();
    private long _profitableDetectionSignal;
    private DateTime _lastScanUtc;
    private decimal _bestNetProfitPercent;
    private string _bestNetProfitPath = string.Empty;

    public event Action? OnUpdate;

    public BotEngine(Config config, LogBuffer logBuffer, TradeHistoryStore historyStore)
    {
        _config = config;
        _logBuffer = logBuffer;
        _historyStore = historyStore;
        CurrentBalanceUsdt = config.InitialCapital;
    }

    public bool IsRunning => State is EngineState.Corriendo or EngineState.Iniciando or EngineState.Pausado;
    public bool IsPaused => _paused;

    public IReadOnlyList<ArbitrageOpportunity> GetRecentOpportunities() => _recentOpportunities.Reverse().ToList();
    public IReadOnlyList<TradeRecord> GetHistory() =>
        _historyStore.GetRecent(MaxHistory);
    public IReadOnlyList<TriangleScanResult> GetTriangleScanFeed() => _triangleScanFeed;
    public long ProfitableDetectionSignal => _profitableDetectionSignal;
    public DateTime LastScanUtc => _lastScanUtc;
    public decimal EffectiveMinProfitPercent => _config.GetEffectiveMinProfitPercent();
    public decimal BestNetProfitPercent => _bestNetProfitPercent;
    public string BestNetProfitPath => _bestNetProfitPath;

    public Task StartAsync()
    {
        if (IsRunning)
            return Task.CompletedTask;

        if (!_config.CanStartEngine)
        {
            _logBuffer.Add("No se puede iniciar: en modo REAL necesitas BINANCE_API_KEY / BINANCE_API_SECRET.", LogSeverity.Error);
            State = EngineState.Error;
            LastError = "Credenciales de Binance no configuradas.";
            OnUpdate?.Invoke();
            return Task.CompletedTask;
        }

        if (!_config.TestMode && !_config.HasBinanceCredentials)
        {
            _logBuffer.Add("Modo REAL bloqueado: configura credenciales antes de operar con dinero real.", LogSeverity.Error);
            State = EngineState.Error;
            LastError = "Modo real requiere credenciales.";
            OnUpdate?.Invoke();
            return Task.CompletedTask;
        }

        LastError = null;
        _paused = false;
        State = EngineState.Iniciando;
        OnUpdate?.Invoke();

        _cts = new CancellationTokenSource();
        _loopTask = RunLoopAsync(_cts.Token);
        return Task.CompletedTask;
    }

    public void Pause()
    {
        if (State != EngineState.Corriendo)
            return;

        _paused = true;
        State = EngineState.Pausado;
        _logBuffer.Add("Motor en pausa. Sigue conectado al mercado pero no ejecuta operaciones.", LogSeverity.Warning);
        OnUpdate?.Invoke();
    }

    public void Resume()
    {
        if (State != EngineState.Pausado)
            return;

        _paused = false;
        State = EngineState.Corriendo;
        _logBuffer.Add("Motor reanudado.", LogSeverity.Success);
        OnUpdate?.Invoke();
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

        _cts.Dispose();
        _cts = null;
        _loopTask = null;

        if (_binanceService != null)
        {
            await _binanceService.DisposeAsync();
            _binanceService = null;
        }

        _paused = false;
        State = EngineState.Detenido;
        _triangleScanFeed = Array.Empty<TriangleScanResult>();
        OnUpdate?.Invoke();
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var notifier = new TelegramNotifier(_config);

        try
        {
            _logBuffer.Add($"Modo: {(_config.TestMode ? "PRUEBA (sin dinero real)" : "REAL — se ejecutarán órdenes de verdad")}", _config.TestMode ? LogSeverity.Info : LogSeverity.Warning);

            if (_config.UseTestnet)
                _logBuffer.Add("Exchange: Binance Spot Testnet", LogSeverity.Info);
            else
                _logBuffer.Add($"Exchange: {_config.Exchange}", LogSeverity.Info);

            if (_config.TestMode && !_config.HasBinanceCredentials)
                _logBuffer.Add("Sin credenciales: se usan endpoints públicos de Binance (solo lectura).", LogSeverity.Info);

            _binanceService = new BinanceService(_config);
            var executor = new TradeExecutor(_binanceService, _config);

            CurrentBalanceUsdt = _config.InitialCapital;
            InitialSessionBalance = _config.InitialCapital;
            TradesExecuted = 0;
            TradesFailed = 0;

            var manualTriangles = BuildManualTriangles(_config);

            _logBuffer.Add("Descargando lista de símbolos desde Binance...");
            var allSymbols = await _binanceService.GetExchangeSymbolsAsync();
            _logBuffer.Add($"Total símbolos en Binance: {allSymbols.Count}");

            var autoTriangles = _config.EnableAutoTriangles
                ? TriangleBuilder.GenerateFromSymbols(allSymbols)
                : new List<Triangle>();

            var triangles = manualTriangles
                .Concat(autoTriangles)
                .GroupBy(t => $"{t.Pair1}-{t.Pair2}-{t.Pair3}")
                .Select(g => g.First())
                .ToList();

            TrianglesCount = triangles.Count;
            _logBuffer.Add($"Triángulos activos: {triangles.Count} ({manualTriangles.Count} manuales, {autoTriangles.Count} automáticos)");
            _logBuffer.Add(
                $"Umbral neto: { _config.GetEffectiveMinProfitPercent():F4}% (config { _config.MinProfitPercent:F4}% + margen { _config.SafetyMarginPercent:F4}%). " +
                $"Coste round-trip sin oportunidad ≈ {_config.GetTheoreticalRoundTripCostPercent():F4}%.",
                LogSeverity.Info);

            var symbols = triangles
                .SelectMany(t => new[] { t.Pair1, t.Pair2, t.Pair3 })
                .Distinct()
                .ToList();

            var validSymbols = allSymbols.ToHashSet(StringComparer.OrdinalIgnoreCase);
            symbols = symbols.Where(s => validSymbols.Contains(s)).ToList();
            SymbolsCount = symbols.Count;

            var arbitrageService = new ArbitrageService(_config, triangles);

            _logBuffer.Add("Cargando precios iniciales (REST)...");
            await _binanceService.SeedPricesFromRestAsync(symbols);
            _logBuffer.Add($"Precios en caché: {_binanceService.CachedPriceCount} / {symbols.Count} símbolos", LogSeverity.Success);

            try
            {
                await _binanceService.StartBookTickerStreamAsync(symbols);

                if (_binanceService.RestOnlyMode)
                {
                    _logBuffer.Add("WebSocket parcial: algunos lotes fallaron. Se complementa con REST.", LogSeverity.Warning);
                }
                else
                {
                    _logBuffer.Add("Esperando datos del WebSocket...");

                    await _binanceService.WaitForPriceCacheAsync(
                        Math.Max(1, symbols.Count * 60 / 100),
                        ct);

                    _logBuffer.Add($"WebSocket activo ({_binanceService.CachedPriceCount} precios en caché).", LogSeverity.Success);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logBuffer.Add($"WebSocket no disponible: {ex.Message}. Continuando en modo REST.", LogSeverity.Warning);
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
                    if (_paused)
                    {
                        await Task.Delay(250, ct);
                        continue;
                    }

                    var tradeCapital = _config.EffectiveCapital(CurrentBalanceUsdt);
                    var prices = await _binanceService!.GetLatestPricesAsync(symbols);

                    if (prices.Count < symbols.Count * 0.5m)
                    {
                        _logBuffer.Add($"Precios incompletos: {prices.Count}/{symbols.Count} símbolos.", LogSeverity.Warning);
                    }

                    var scanResults = arbitrageService.ScanTriangles(tradeCapital, prices);
                    _lastScanUtc = DateTime.UtcNow;

                    var bestPositive = scanResults
                        .Where(r => r.ProfitUsdt > 0)
                        .OrderByDescending(r => r.ProfitPercent)
                        .FirstOrDefault();
                    _bestNetProfitPercent = bestPositive?.ProfitPercent ?? 0m;
                    _bestNetProfitPath = bestPositive?.Path ?? string.Empty;

                    // Solo mostrar rutas con profit NETO positivo (nunca listas negativas).
                    _triangleScanFeed = scanResults
                        .Where(r => r.ProfitUsdt > 0 && r.Status != TriangleScanStatus.SuspiciousProfit)
                        .Take(MaxScanFeed)
                        .ToList();

                    var opportunity = scanResults
                        .Where(r => TriangleEvaluator.IsExecutable(r, _config))
                        .OrderByDescending(r => r.ProfitUsdt)
                        .FirstOrDefault()
                        ?.ToOpportunity();

                    if (opportunity != null)
                    {
                        EnqueueCapped(_recentOpportunities, opportunity, MaxRecent);

                        var isRepeated = opportunity.Path == lastPath &&
                            Math.Abs(opportunity.NetProfitPercent - lastProfit) < 0.0001m;

                        if (!isRepeated)
                        {
                            Interlocked.Increment(ref _profitableDetectionSignal);

                            var execution = await executor.ExecuteAsync(opportunity, prices, msg => _logBuffer.Add(msg));

                            var record = new TradeRecord
                            {
                                Path = opportunity.Path,
                                StartAmountUsdt = opportunity.StartAmountUsdt,
                                EndAmountUsdt = execution.EndAmountUsdt,
                                GrossProfitUsdt = opportunity.GrossProfitUsdt,
                                TotalCostUsdt = opportunity.TotalCostUsdt,
                                WasSimulated = _config.TestMode,
                                Success = execution.Success,
                                RejectionReason = execution.RejectionReason
                            };
                            EnqueueCapped(_history, record, MaxHistory);
                            try { _historyStore.Save(record); } catch { /* historial en memoria sigue disponible */ }

                            if (execution.Success && execution.EndAmountUsdt > opportunity.StartAmountUsdt)
                            {
                                TradesExecuted++;
                                CurrentBalanceUsdt = execution.EndAmountUsdt;
                                lastPath = opportunity.Path;
                                lastProfit = opportunity.NetProfitPercent;

                                _logBuffer.Add(
                                    $"{opportunity.Path} | bruto {opportunity.GrossProfitPercent:F4}% | " +
                                    $"costos {opportunity.TotalCostUsdt:F6} | neto {opportunity.NetProfitPercent:F4}% | " +
                                    $"balance {CurrentBalanceUsdt:F6} USDT",
                                    LogSeverity.Success);

                                foreach (var level in _config.ProfitNotificationLevels.OrderBy(l => l))
                                {
                                    if (opportunity.NetProfitPercent >= level && level > highestProfitNotified)
                                    {
                                        highestProfitNotified = level;
                                        await notifier.SendMessageAsync(
                                            $"💰 Oportunidad ejecutada: {opportunity.Path}\nNeto: {opportunity.NetProfitPercent:F4}% ({opportunity.NetProfitUsdt:F6} USDT)\nBalance: {CurrentBalanceUsdt:F6} USDT");
                                    }
                                }
                            }
                            else if (!string.IsNullOrEmpty(execution.RejectionReason))
                            {
                                TradesFailed++;
                                _logBuffer.Add($"Operación rechazada: {execution.RejectionReason}", LogSeverity.Warning);
                            }
                            else
                            {
                                TradesFailed++;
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
                    _logBuffer.Add($"Error en el ciclo: {ex.Message}", LogSeverity.Error);
                }

                await Task.Delay(_binanceService?.RestOnlyMode == true ? 500 : 150, ct);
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
            _logBuffer.Add($"Error fatal: {ex.Message}", LogSeverity.Error);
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

    private static List<Triangle> BuildManualTriangles(Config config)
    {
        var templates = DefaultManualTriangleTemplates();

        if (config.ManualPairs is not { Count: > 0 })
            return templates;

        var allowed = config.ManualPairs
            .Select(p => p.ToUpperInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return templates
            .Where(t => allowed.Contains(t.Pair1))
            .ToList();
    }

    private static List<Triangle> DefaultManualTriangleTemplates() => new()
    {
        new("BTCUSDT", "ETHBTC", "ETHUSDT", "BTC", "ETH", "USDT→BTC→ETH→USDT"),
        new("BTCUSDT", "BNBBTC", "BNBUSDT", "BTC", "BNB", "USDT→BTC→BNB→USDT"),
        new("BTCUSDT", "XRPBTC", "XRPUSDT", "BTC", "XRP", "USDT→BTC→XRP→USDT"),
        new("BTCUSDT", "SOLBTC", "SOLUSDT", "BTC", "SOL", "USDT→BTC→SOL→USDT"),
        new("BTCUSDT", "ADABTC", "ADAUSDT", "BTC", "ADA", "USDT→BTC→ADA→USDT"),
        new("BTCUSDT", "DOGEBTC", "DOGEUSDT", "BTC", "DOGE", "USDT→BTC→DOGE→USDT"),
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

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }
}
