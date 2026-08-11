# Arbitrage Console — bot de arbitraje triangular en Binance con panel web

Esta es la evolución de tu bot de consola original: la misma lógica de arbitraje
(triángulos, WebSocket de precios, ejecución de órdenes), ahora envuelta en una
aplicación web (Blazor Server / .NET 8) con panel de control en tiempo real.

## Qué cambió respecto al bot original

- **Interfaz web** en vez de solo consola: balance en vivo, oportunidades detectadas,
  historial de operaciones y registro de actividad, todo en el navegador.
- **Botón Iniciar / Detener**: el bot ya no arranca solo — tú decides cuándo.
- **Interruptor MODO PRUEBA / MODO REAL bien visible**, con confirmación explícita
  antes de pasar a modo real.
- **Las credenciales (API Key/Secret de Binance, token de Telegram) ya NO viven
  en un archivo del proyecto.** Se leen de variables de entorno, así nunca quedan
  guardadas por accidente en un zip, un repositorio o una captura de pantalla.
- **Notificador de Telegram conectado de verdad** al ciclo del bot (antes existía
  en el código pero nunca se llamaba).
- El límite de ganancia máxima por oportunidad (para descartar datos erróneos)
  ahora es configurable (`MaxProfitLimitPercent`) en vez de estar fijo en el código.

## ⚠️ Sobre las claves que traía tu config.json original

El `config.json` que subiste tenía una API Key y Secret de Binance **reales, escritas
en texto plano**. Si compartiste ese archivo con alguien o lo subiste a algún lado,
**revócalas ya desde Binance (API Management) y genera unas nuevas.** Nunca vuelvas
a pegarlas dentro de un archivo del proyecto: usa variables de entorno como se explica
abajo.

## Requisitos

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) instalado en tu máquina.
- Una cuenta de Binance con API Key/Secret (permisos de **spot trading**, y por
  favor **sin permiso de retiro/withdraw**, nunca lo actives para un bot).

## Cómo correrlo

1. Configura tus credenciales como variables de entorno (nunca en archivos del proyecto).

   **Windows (PowerShell):**
   ```powershell
   $env:BINANCE_API_KEY="tu_api_key"
   $env:BINANCE_API_SECRET="tu_api_secret"
   # opcional, para notificaciones:
   $env:TELEGRAM_BOT_TOKEN="tu_token_de_telegram"
   ```

   **macOS / Linux (bash/zsh):**
   ```bash
   export BINANCE_API_KEY="tu_api_key"
   export BINANCE_API_SECRET="tu_api_secret"
   export TELEGRAM_BOT_TOKEN="tu_token_de_telegram"
   ```

   Alternativa más cómoda para desarrollo en tu máquina (evita tener que exportarlas
   cada vez): usar [User Secrets de .NET](https://learn.microsoft.com/aspnet/core/security/app-secrets):
   ```bash
   dotnet user-secrets set "BINANCE_API_KEY" "tu_api_key"
   dotnet user-secrets set "BINANCE_API_SECRET" "tu_api_secret"
   ```

2. Restaura paquetes y corre:
   ```bash
   dotnet restore
   dotnet run
   ```

3. Abre en el navegador la URL que muestre la consola (normalmente
   `https://localhost:5001` o similar).

4. En el panel verás el modo actual (viene en **PRUEBA** por defecto). Revisa
   los parámetros en "Configuración" y dale a **Iniciar bot** cuando estés listo.

## Sobre modo PRUEBA vs modo REAL

- **PRUEBA** (`TestMode = true`, el valor por defecto): el bot sigue leyendo
  precios reales del mercado de Binance y detectando oportunidades reales, pero
  **nunca envía órdenes** — solo simula el resultado sobre tu capital configurado.
  Es el modo recomendado mientras ajustas parámetros.
- **REAL**: el bot coloca órdenes de mercado de verdad con el dinero disponible
  en tu cuenta de Binance. El panel exige una confirmación explícita para pasar
  a este modo, y solo se puede cambiar con el motor detenido.

**Recomendación:** antes de arriesgar dinero real, considera probar primero contra
el [Binance Spot Testnet](https://testnet.binance.vision/) generando credenciales
ahí y apuntando el bot a esas claves — así "modo real" en el código corre contra
dinero ficticio del testnet mientras terminas de validar la estrategia. El código
actual apunta al Binance real de producción; si quieres que te deje también un modo
que apunte al testnet como tercera opción, dímelo y lo agrego.

## Estructura del proyecto

```
CryptoArbitrageBotApp/
  Program.cs                  Arranque de la app web
  Config.cs                   Config: appsettings.json + variables de entorno
  appsettings.json            Parámetros NO sensibles (editables desde el panel)
  Models/                     Clases de datos (igual que el bot original + LogEntry/TradeRecord)
  Services/
    BinanceService.cs         Conexión REST/WebSocket a Binance (igual que el original)
    ArbitrageService.cs       Cálculo de oportunidades de arbitraje triangular
    TradeExecutor.cs          Ejecuta o simula las órdenes
    TriangleBuilder.cs        Genera triángulos automáticamente desde los símbolos
    TelegramNotifier.cs       Notificaciones por Telegram (ahora sí conectado)
    LogBuffer.cs               Búfer de log en memoria para el panel
    BotEngine.cs               Orquesta todo el ciclo, controlable desde la UI
  Components/                 Panel web (Blazor)
    Pages/Dashboard.razor      Panel principal
    Pages/Historial.razor      Historial de operaciones
    Pages/Configuracion.razor  Parámetros editables + estado de credenciales
```

## Pendientes / ideas para seguir mejorando

- Persistencia real del historial (hoy vive en memoria; se pierde al reiniciar).
  Se podría agregar SQLite en un par de horas de trabajo.
- Autenticación del panel si algún día lo vas a exponer fuera de tu propia máquina
  (hoy asume que solo tú accedes a `localhost`).
- Modo Binance Testnet como tercera opción junto a Prueba/Real.
- Gráfico de balance a lo largo del tiempo.
