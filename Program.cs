using CryptoArbitrageBotApp;
using CryptoArbitrageBotApp.Components;
using CryptoArbitrageBotApp.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Config: valores no sensibles desde appsettings.json ("Bot"),
// credenciales SOLO desde variables de entorno (ver Config.cs).
builder.Services.AddSingleton(sp => Config.Load(sp.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton<LogBuffer>();
builder.Services.AddSingleton<BotEngine>();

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

app.Run();
