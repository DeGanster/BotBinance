using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CryptoArbitrageBotApp;

/// <summary>
/// Configuración del bot. Los valores NO sensibles viven en appsettings.json
/// (y se pueden editar desde el panel). Las credenciales (API Key/Secret de
/// Binance y el token de Telegram) se leen de IConfiguration (User Secrets,
/// variables de entorno) y nunca se serializan a disco.
///
///   BINANCE_API_KEY
///   BINANCE_API_SECRET
///   TELEGRAM_BOT_TOKEN   (opcional)
/// </summary>
public class Config
{
    // --- Seguridad / modo de operación ---
    public bool TestMode { get; set; } = true;

    /// <summary>
    /// Exchange activo. Hoy solo Binance está implementado; la estructura permite ampliar.
    /// </summary>
    public string Exchange { get; set; } = "Binance";

    /// <summary>
    /// Si true, apunta a Binance Spot Testnet (solo tiene efecto fuera de modo prueba simulada).
    /// </summary>
    public bool UseTestnet { get; set; } = false;

    // --- Credenciales (nunca se serializan a disco) ---
    [JsonIgnore]
    public string ApiKey { get; set; } = string.Empty;

    [JsonIgnore]
    public string ApiSecret { get; set; } = string.Empty;

    [JsonIgnore]
    public string TelegramBotToken { get; set; } = string.Empty;

    // --- Parámetros de trading (editables desde el panel) ---
    public decimal InitialCapital { get; set; } = 10m;
    public decimal MaxCapitalUsdt { get; set; } = 100m;
    public decimal MinProfitPercent { get; set; } = 0.15m;
    public decimal CommissionRate { get; set; } = 0.001m;
    public decimal SlippagePercent { get; set; } = 0.05m;
    public decimal MaxBalanceUsagePercent { get; set; } = 0.8m;
    public bool EnableNotifications { get; set; } = false;
    public decimal ProfitTargetPercent { get; set; } = 0.5m;
    public decimal LossLimitPercent { get; set; } = -0.3m;
    public decimal MaxProfitLimitPercent { get; set; } = 5m;

    /// <summary>
    /// Spread bid/ask máximo permitido por par (en %). Pares con spread mayor se descartan.
    /// </summary>
    public decimal MaxSpreadPercent { get; set; } = 2.0m;

    /// <summary>
    /// Si true, exige liquidez suficiente en el libro para el monto de la operación.
    /// </summary>
    public bool RequireLiquidity { get; set; } = false;

    /// <summary>
    /// Profit neto máximo aceptable en altcoins (suelen ser datos inconsistentes).
    /// </summary>
    public decimal MaxAltProfitLimitPercent { get; set; } = 0.35m;

    /// <summary>
    /// Slippage adicional por leg para cubrir latencia entre las 3 órdenes (%).
    /// </summary>
    public decimal LatencySlippagePercent { get; set; } = 0.03m;

    /// <summary>
    /// Margen de seguridad extra sobre el mínimo teórico (%).
    /// </summary>
    public decimal SafetyMarginPercent { get; set; } = 0.05m;

    /// <summary>
    /// Máxima diferencia de antigüedad entre precios de los 3 pares (segundos).
    /// </summary>
    public int MaxPriceSkewSeconds { get; set; } = 3;

    /// <summary>
    /// Revalidar con precios frescos antes de ejecutar (recomendado).
    /// </summary>
    public bool RevalidateBeforeExecute { get; set; } = true;
    public string TelegramChatId { get; set; } = string.Empty;

    /// <summary>
    /// Pares base para triángulos manuales (ej. BTCUSDT). Si está vacío se usan los predefinidos.
    /// </summary>
    public List<string> ManualPairs { get; set; } = new();

    /// <summary>
    /// Si true, genera triángulos automáticamente desde los símbolos del exchange.
    /// </summary>
    public bool EnableAutoTriangles { get; set; } = true;

    public List<decimal> ProfitNotificationLevels { get; set; } =
        new() { 0.2m, 0.3m, 0.5m, 1m, 2m, 3m, 4m, 5m };

    public bool HasBinanceCredentials => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(ApiSecret);
    public bool HasTelegramCredentials => !string.IsNullOrWhiteSpace(TelegramBotToken) && !string.IsNullOrWhiteSpace(TelegramChatId);

    /// <summary>
    /// En modo prueba se pueden leer precios públicos sin credenciales.
    /// En modo real siempre se requieren credenciales válidas.
    /// </summary>
    public bool CanStartEngine => TestMode || HasBinanceCredentials;

    public decimal EffectiveCapital(decimal currentBalance)
    {
        var cap = Math.Min(currentBalance, MaxCapitalUsdt);
        return cap > 0 ? cap : InitialCapital;
    }

    /// <summary>
    /// Mínimo neto exigido. Los costos (comisión, spread, slippage, latencia) ya están
    /// descontados en el cálculo neto — aquí solo sumamos el margen de seguridad configurado.
    /// </summary>
    public decimal GetEffectiveMinProfitPercent()
        => MinProfitPercent + SafetyMarginPercent;

    /// <summary>
    /// Coste aproximado de dar la vuelta por un triángulo sin oportunidad (solo referencia UI).
    /// </summary>
    public decimal GetTheoreticalRoundTripCostPercent()
    {
        var perLeg = CommissionRate * 100m + SlippagePercent + LatencySlippagePercent;
        return 3m * perLeg;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static Config Load(IConfiguration configuration)
    {
        var config = new Config();
        configuration.GetSection("Bot").Bind(config);

        config.ApiKey = ReadSecret(configuration, "BINANCE_API_KEY");
        config.ApiSecret = ReadSecret(configuration, "BINANCE_API_SECRET");
        config.TelegramBotToken = ReadSecret(configuration, "TELEGRAM_BOT_TOKEN");

        return config;
    }

    private static string ReadSecret(IConfiguration configuration, string key)
    {
        return configuration[key]
            ?? Environment.GetEnvironmentVariable(key)
            ?? string.Empty;
    }

    /// <summary>
    /// Guarda los parámetros NO sensibles editados desde el panel de vuelta a appsettings.json,
    /// bajo la sección "Bot". Nunca escribe credenciales a disco.
    /// </summary>
    public void SaveNonSecretSettings(string appSettingsPath)
    {
        JsonNode root;

        if (File.Exists(appSettingsPath))
        {
            var existingText = File.ReadAllText(appSettingsPath);
            root = JsonNode.Parse(existingText) ?? new JsonObject();
        }
        else
        {
            root = new JsonObject();
        }

        var botSection = new JsonObject
        {
            ["TestMode"] = TestMode,
            ["Exchange"] = Exchange,
            ["UseTestnet"] = UseTestnet,
            ["InitialCapital"] = InitialCapital,
            ["MaxCapitalUsdt"] = MaxCapitalUsdt,
            ["MinProfitPercent"] = MinProfitPercent,
            ["CommissionRate"] = CommissionRate,
            ["SlippagePercent"] = SlippagePercent,
            ["MaxBalanceUsagePercent"] = MaxBalanceUsagePercent,
            ["EnableNotifications"] = EnableNotifications,
            ["ProfitTargetPercent"] = ProfitTargetPercent,
            ["LossLimitPercent"] = LossLimitPercent,
            ["MaxProfitLimitPercent"] = MaxProfitLimitPercent,
            ["MaxSpreadPercent"] = MaxSpreadPercent,
            ["RequireLiquidity"] = RequireLiquidity,
            ["MaxAltProfitLimitPercent"] = MaxAltProfitLimitPercent,
            ["LatencySlippagePercent"] = LatencySlippagePercent,
            ["SafetyMarginPercent"] = SafetyMarginPercent,
            ["MaxPriceSkewSeconds"] = MaxPriceSkewSeconds,
            ["RevalidateBeforeExecute"] = RevalidateBeforeExecute,
            ["EnableAutoTriangles"] = EnableAutoTriangles,
            ["ManualPairs"] = new JsonArray(ManualPairs.Select(p => JsonValue.Create(p)).ToArray()),
            ["ProfitNotificationLevels"] = new JsonArray(ProfitNotificationLevels.Select(v => JsonValue.Create(v)).ToArray()),
            ["TelegramChatId"] = TelegramChatId
        };

        root["Bot"] = botSection;

        File.WriteAllText(appSettingsPath, root.ToJsonString(JsonOptions));
    }
}
