namespace CryptoArbitrageBotApp.Services;

public class TelegramNotifier
{
    private static readonly HttpClient HttpClient = new();
    private readonly Config _config;

    public TelegramNotifier(Config config)
    {
        _config = config;
    }

    public async Task SendMessageAsync(string message)
    {
        if (!_config.EnableNotifications)
            return;

        if (!_config.HasTelegramCredentials)
            return;

        try
        {
            var url = $"https://api.telegram.org/bot{_config.TelegramBotToken}/sendMessage";

            var payload = new Dictionary<string, string>
            {
                ["chat_id"] = _config.TelegramChatId,
                ["text"] = message
            };

            using var content = new FormUrlEncodedContent(payload);
            using var response = await HttpClient.PostAsync(url, content);
        }
        catch
        {
            // Un fallo notificando por Telegram nunca debe tumbar el bot.
        }
    }
}
