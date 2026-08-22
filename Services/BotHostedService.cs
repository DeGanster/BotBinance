namespace CryptoArbitrageBotApp.Services;

/// <summary>
/// Integra el motor del bot con el ciclo de vida de la aplicación web.
/// Detiene el bot de forma segura al cerrar el servidor.
/// </summary>
public class BotHostedService : BackgroundService
{
    private readonly BotEngine _engine;
    private readonly ILogger<BotHostedService> _logger;

    public BotHostedService(BotEngine engine, ILogger<BotHostedService> logger)
    {
        _engine = engine;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Motor de arbitraje registrado. Usa el panel web para iniciar/detener.");

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // cierre normal de la aplicación
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Deteniendo motor de arbitraje…");
        await _engine.StopAsync();
        await base.StopAsync(cancellationToken);
    }
}
