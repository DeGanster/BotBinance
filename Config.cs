using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CryptoArbitrageBotApp;

/// <summary>
/// Configuración del bot. Los valores NO sensibles viven en appsettings.json
/// (y se pueden editar desde el panel). Las credenciales (API Key/Secret de
/// Binance y el token de Telegram) SOLO se leen de variables de entorno para
/// que nunca queden guardadas en el proyecto ni en un zip que compartas.
///
///   BINANCE_API_KEY
///   BINANCE_API_SECRET
///   TELEGRAM_BOT_TOKEN   (opcional)
/// </summary>
public class Config
{
    // --- Seguridad / modo de operación ---
    public bool TestMode { get; set; } = true;

    // --- Credenciales (solo desde variables de entorno, nunca se serializan a disco) ---
    [JsonIgnore]
    public string ApiKey { get; set; } = string.Empty;

    [JsonIgnore]
    public string ApiSecret { get; set; } = string.Empty;

    [JsonIgnore]
    public string TelegramBotToken { get; set; } = string.Empty;

    // --- Parámetros de trading (editables desde el panel) ---
    public decimal InitialCapital { get; set; } = 10m;
    public decimal MinProfitPercent { get; set; } = 0.5m;
    public decimal CommissionRate { get; set; } = 0.001m;
    public decimal MaxBalanceUsagePercent { get; set; } = 0.8m;
    public bool EnableNotifications { get; set; } = false;
    public decimal ProfitTargetPercent { get; set; } = 0.5m;
    public decimal LossLimitPercent { get; set; } = -0.3m;
    public decimal MaxProfitLimitPercent { get; set; } = 5m;
    public string TelegramChatId { get; set; } = string.Empty;
    public List<decimal> ProfitNotificationLevels { get; set; } =
        new() { 0.2m, 0.3m, 0.5m, 1m, 2m, 3m, 4m, 5m };

    public bool HasBinanceCredentials => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(ApiSecret);
    public bool HasTelegramCredentials => !string.IsNullOrWhiteSpace(TelegramBotToken) && !string.IsNullOrWhiteSpace(TelegramChatId);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static Config Load(IConfiguration configuration)
    {
        var config = new Config();
        configuration.GetSection("Bot").Bind(config);

        // Las credenciales SIEMPRE vienen de variables de entorno.
        config.ApiKey = Environment.GetEnvironmentVariable("BINANCE_API_KEY") ?? string.Empty;
        config.ApiSecret = Environment.GetEnvironmentVariable("BINANCE_API_SECRET") ?? string.Empty;
        config.TelegramBotToken = Environment.GetEnvironmentVariable("TELEGRAM_BOT_TOKEN") ?? string.Empty;

        return config;
    }

    /// <summary>
    /// Guarda los parámetros NO sensibles editados desde el panel de vuelta a appsettings.json,
    /// bajo la sección "Bot". Nunca escribe credenciales a disco.
    /// </summary>
    public void SaveNonSecretSettings(string appSettingsPath = "appsettings.json")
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
            ["InitialCapital"] = InitialCapital,
            ["MinProfitPercent"] = MinProfitPercent,
            ["CommissionRate"] = CommissionRate,
            ["MaxBalanceUsagePercent"] = MaxBalanceUsagePercent,
            ["EnableNotifications"] = EnableNotifications,
            ["ProfitTargetPercent"] = ProfitTargetPercent,
            ["LossLimitPercent"] = LossLimitPercent,
            ["MaxProfitLimitPercent"] = MaxProfitLimitPercent,
            ["ProfitNotificationLevels"] = new JsonArray(ProfitNotificationLevels.Select(v => JsonValue.Create(v)).ToArray()),
            ["TelegramChatId"] = TelegramChatId
        };

        root["Bot"] = botSection;

        File.WriteAllText(appSettingsPath, root.ToJsonString(JsonOptions));
    }
}
