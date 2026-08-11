namespace CryptoArbitrageBotApp.Models;

public enum LogSeverity
{
    Info,
    Success,
    Warning,
    Error
}

public class LogEntry
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public LogSeverity Level { get; set; } = LogSeverity.Info;
    public string Message { get; set; } = string.Empty;
}