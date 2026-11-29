using BoltCat.Core;
using BoltWebControl;
using BoltWebControl.Hubs;
using BoltWebControl.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BoltWebControl.App;

/// <summary>
/// Start/stop wrapper om de ASP.NET Core WebApplication in een aparte achtergrond-thread.
/// UI-events worden via de publieke event-properties doorgestuurd naar StatusForm.
/// </summary>
public sealed class AppHost : IDisposable
{
    private WebApplication? _app;
    private Thread?         _thread;
    private bool            _disposed;

    public string Url { get; } = "http://localhost:5090";

    // ── Events voor de WinForms UI ────────────────────────────────────────────
    public event Action<string>?   LogLine;
    public event Action<bool>?     RigctldStateChanged;
    public event Action<RigState>? RigStateChanged;
    public event Action<int>?      ClientCountChanged;

    public void Start()
    {
        if (_app != null) return;

        var ready = new ManualResetEventSlim(false);

        _thread = new Thread(() =>
        {
            _app = BuildApp();
            ready.Set();
            _app.Run();
        })
        { IsBackground = true, Name = "AspNetCore" };

        _thread.Start();

        // Wacht tot de host klaar is (max 10s)
        ready.Wait(TimeSpan.FromSeconds(10));
    }

    public void Stop()
    {
        try { _app?.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); }
        catch { /* application al gestopt */ }
    }

    // ── Intern: events opvuren (aangeroepen vanuit AppHostBridge) ─────────────

    internal void RaiseLog(string msg)             => LogLine?.Invoke(msg);
    internal void RaiseRigctldState(bool running)  => RigctldStateChanged?.Invoke(running);
    internal void RaiseRigState(RigState s)        => RigStateChanged?.Invoke(s);
    internal void RaiseClientCount(int n)          => ClientCountChanged?.Invoke(n);

    // ── Bouwen ────────────────────────────────────────────────────────────────

    private WebApplication BuildApp()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(AppHost).Assembly.FullName,
            ContentRootPath = AppContext.BaseDirectory,
            WebRootPath     = Path.Combine(AppContext.BaseDirectory, "wwwroot"),
        });

        builder.WebHost.UseUrls(Url);

        // ── Dezelfde service-setup als BoltWebControl/Program.cs ──────────────
        ProgramBootstrap.ConfigureServices(builder);

        // Bridge: koppelt poller/launcher events aan onze UI-events
        builder.Services.AddSingleton<AppHostBridge>(sp =>
            new AppHostBridge(this,
                sp.GetRequiredService<RigctldLauncher>(),
                sp.GetRequiredService<RigPollerService>()));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<AppHostBridge>());

        var app = builder.Build();

        // ── Dezelfde pipeline als BoltWebControl/Program.cs ───────────────────
        ProgramBootstrap.ConfigurePipeline(app);

        return app;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
