using CryptoArbitrageBotApp;
using CryptoArbitrageBotApp.Components;
using CryptoArbitrageBotApp.Services;
using System.Diagnostics;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Config: valores no sensibles desde appsettings.json ("Bot"),
// credenciales desde variables de entorno, User Secrets o el panel (data/credentials.json).
builder.Services.AddSingleton<CredentialsStore>();
builder.Services.AddSingleton(sp =>
{
    var config = Config.Load(sp.GetRequiredService<IConfiguration>());
    sp.GetRequiredService<CredentialsStore>().ApplyTo(config);
    return config;
});
builder.Services.AddSingleton<LogBuffer>();
builder.Services.AddSingleton<SettingsStore>();
builder.Services.AddSingleton<TradeHistoryStore>();
builder.Services.AddSingleton<BotEngine>();
builder.Services.AddHostedService<BotHostedService>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseAntiforgery();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

if (app.Environment.IsDevelopment())
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        var url = app.Urls.FirstOrDefault(u => u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                  ?? app.Urls.FirstOrDefault()
                  ?? "http://localhost:5000";

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Navegador no disponible en este entorno.
        }
    });
}

app.Run();
