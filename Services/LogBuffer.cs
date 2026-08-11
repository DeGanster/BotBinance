using System.Collections.Concurrent;
using CryptoArbitrageBotApp.Models;

namespace CryptoArbitrageBotApp.Services;

/// <summary>
/// Búfer de log en memoria (thread-safe, tamaño acotado) para mostrar
/// actividad reciente en el panel sin depender de archivos.
/// </summary>
public class LogBuffer
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();
    private const int MaxEntries = 300;

    public event Action? OnChanged;

    public void Add(string message, LogSeverity level = LogSeverity.Info)
    {
        _entries.Enqueue(new LogEntry { Message = message, Level = level });

        while (_entries.Count > MaxEntries)
            _entries.TryDequeue(out _);

        OnChanged?.Invoke();
    }

    public IReadOnlyList<LogEntry> GetAll() => _entries.Reverse().ToList();
}