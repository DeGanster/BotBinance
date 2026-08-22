using System.Text.Json;

namespace CryptoArbitrageBotApp.Services;

/// <summary>
/// Persiste credenciales en data/credentials.json (gitignored).
/// Las variables de entorno / User Secrets tienen prioridad al arrancar;
/// si no existen, se usan las guardadas desde el panel.
/// </summary>
public class CredentialsStore
{
    private readonly string _filePath;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public CredentialsStore(IWebHostEnvironment environment)
    {
        var dataDir = Path.Combine(environment.ContentRootPath, "data");
        Directory.CreateDirectory(dataDir);
        _filePath = Path.Combine(dataDir, "credentials.json");
    }

    public void ApplyTo(Config config)
    {
        var stored = Load();

        if (string.IsNullOrWhiteSpace(config.ApiKey) && !string.IsNullOrWhiteSpace(stored.ApiKey))
            config.ApiKey = stored.ApiKey;

        if (string.IsNullOrWhiteSpace(config.ApiSecret) && !string.IsNullOrWhiteSpace(stored.ApiSecret))
            config.ApiSecret = stored.ApiSecret;

        if (string.IsNullOrWhiteSpace(config.TelegramBotToken) && !string.IsNullOrWhiteSpace(stored.TelegramBotToken))
            config.TelegramBotToken = stored.TelegramBotToken;
    }

    public void Save(Config config, string? apiKey, string? apiSecret, string? telegramBotToken)
    {
        var stored = Load();

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            stored.ApiKey = apiKey.Trim();
            config.ApiKey = stored.ApiKey;
        }

        if (!string.IsNullOrWhiteSpace(apiSecret))
        {
            stored.ApiSecret = apiSecret.Trim();
            config.ApiSecret = stored.ApiSecret;
        }

        if (!string.IsNullOrWhiteSpace(telegramBotToken))
        {
            stored.TelegramBotToken = telegramBotToken.Trim();
            config.TelegramBotToken = stored.TelegramBotToken;
        }

        var json = JsonSerializer.Serialize(stored, JsonOptions);
        File.WriteAllText(_filePath, json);
    }

    private StoredCredentials Load()
    {
        if (!File.Exists(_filePath))
            return new StoredCredentials();

        try
        {
            return JsonSerializer.Deserialize<StoredCredentials>(File.ReadAllText(_filePath), JsonOptions)
                ?? new StoredCredentials();
        }
        catch
        {
            return new StoredCredentials();
        }
    }

    private sealed class StoredCredentials
    {
        public string ApiKey { get; set; } = string.Empty;
        public string ApiSecret { get; set; } = string.Empty;
        public string TelegramBotToken { get; set; } = string.Empty;
    }
}
