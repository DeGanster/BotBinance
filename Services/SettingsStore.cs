namespace CryptoArbitrageBotApp.Services;

/// <summary>
/// Persiste parámetros no sensibles en appsettings.json usando la raíz del proyecto,
/// no el directorio bin/ donde se ejecuta el .exe compilado.
/// </summary>
public class SettingsStore
{
    private readonly string _appSettingsPath;

    public SettingsStore(IWebHostEnvironment environment)
    {
        _appSettingsPath = Path.Combine(environment.ContentRootPath, "appsettings.json");
    }

    public void SaveNonSecretSettings(Config config) => config.SaveNonSecretSettings(_appSettingsPath);
}
