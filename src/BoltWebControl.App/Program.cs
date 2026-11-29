using BoltWebControl.App;

// ── Argumenten parsen ─────────────────────────────────────────────────────────
bool trayOnly = args.Contains("--tray", StringComparer.OrdinalIgnoreCase);

// WinForms instellen (DPI-aware, visuele stijlen)
Application.EnableVisualStyles();
Application.SetCompatibleTextRenderingDefault(false);
Application.SetHighDpiMode(HighDpiMode.SystemAware);

// Donker theme hint (Windows 11)
Application.SetColorMode(SystemColorMode.Dark);

// ── ASP.NET Core starten in achtergrond-thread ────────────────────────────────
var appHost = new AppHost();
appHost.Start();

// Wacht kort zodat de host klaar is om requests te verwerken
await Task.Delay(600);

// ── UI starten ────────────────────────────────────────────────────────────────
var form = new StatusForm(appHost);
form.AppendLog("BoltWebControl gestart — web interface: http://localhost:5090");

if (trayOnly)
{
    // Headless: alleen tray icon, geen venster
    form.WindowState = FormWindowState.Minimized;
    form.ShowInTaskbar = false;
    // Form zelf niet tonen maar wel de application-pump starten
    Application.Run();
}
else
{
    Application.Run(form);
}

// ── Opruimen ──────────────────────────────────────────────────────────────────
appHost.Dispose();

// dotnet run wacht anders oneindig op de ASP.NET achtergrond-thread
Environment.Exit(0);
