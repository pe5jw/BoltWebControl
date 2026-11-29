using BoltCat.Core;
using BoltWebControl.Hubs;
using BoltWebControl.Services;

namespace BoltWebControl;

/// <summary>
/// Gedeelde opstart-logica — gebruikt door zowel Program.cs (console) als BoltWebControl.App (WinForms).
/// </summary>
public static class ProgramBootstrap
{
    public static void ConfigureServices(WebApplicationBuilder builder)
    {
        builder.Services.AddSignalR();

        // RigSettings — singleton, bevat live host/port/rig/serialport/baud
        builder.Services.AddSingleton<RigSettings>(sp =>
        {
            var cfg = sp.GetRequiredService<IConfiguration>();
            return new RigSettings
            {
                Host       = cfg["Rigctld:Host"]       ?? "localhost",
                Port       = int.TryParse(cfg["Rigctld:Port"],     out int p) ? p : 4532,
                Rig        = cfg["Rigctld:Rig"]        ?? "Auto",
                SerialPort = cfg["Rigctld:SerialPort"] ?? "",
                BaudRate   = int.TryParse(cfg["Rigctld:BaudRate"], out int b) ? b : 9600,
            };
        });

        // RigctldClient — singleton
        builder.Services.AddSingleton<RigctldClient>(sp =>
        {
            var s = sp.GetRequiredService<RigSettings>();
            return new RigctldClient(s.Host, s.Port);
        });

        // RigctldLauncher — start/stop lokale rigctld daemon
        builder.Services.AddSingleton<RigctldLauncher>();

        // RigPollerService — singleton én hosted service zodat RigHub hem kan injecteren
        builder.Services.AddSingleton<RigPollerService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<RigPollerService>());
    }

    public static void ConfigurePipeline(WebApplication app)
    {
        app.UseDefaultFiles();
        app.UseStaticFiles();

        // ── REST: rig status ──────────────────────────────────────────────────────
        app.MapGet("/api/status", async (RigctldClient rig, CancellationToken ct) =>
        {
            try   { return Results.Ok(await rig.GetStateAsync(ct)); }
            catch { return Results.Problem("rigctld niet bereikbaar"); }
        });

        // ── REST: CAT commando's ──────────────────────────────────────────────────
        app.MapPost("/api/freq", async (FreqRequest req, RigctldClient rig, CancellationToken ct) =>
            { await rig.SetFrequencyAsync(req.Hz, ct); return Results.Ok(); });

        app.MapPost("/api/mode", async (ModeRequest req, RigctldClient rig, CancellationToken ct) =>
            { await rig.SetModeAsync(req.Mode, ct); return Results.Ok(); });

        app.MapPost("/api/ptt", async (PttRequest req, RigctldClient rig, CancellationToken ct) =>
            { await rig.SetPttAsync(req.On, ct); return Results.Ok(); });

        // ── REST: instellingen lezen & schrijven ──────────────────────────────────
        app.MapGet("/api/settings", (RigSettings s, RigctldLauncher launcher) => Results.Ok(new
        {
            s.Host, s.Port, s.Rig, s.SerialPort, s.BaudRate,
            knownRigs      = launcher.GetRigList().Select(r => new { r.Model, r.Name }),
            knownBaudRates = RigSettings.KnownBaudRates,
            knownPorts     = System.IO.Ports.SerialPort.GetPortNames().OrderBy(p => p),
            rigctldRunning = launcher.IsRunning,
        }));

        app.MapPost("/api/settings", (SettingsRequest req, RigSettings s, RigctldClient rig) =>
        {
            if (!string.IsNullOrWhiteSpace(req.Host)) s.Host       = req.Host;
            if (req.Port is > 0 and < 65536)          s.Port       = req.Port;
            if (!string.IsNullOrWhiteSpace(req.Rig))  s.Rig        = req.Rig;
            if (req.SerialPort is not null)            s.SerialPort = req.SerialPort;
            if (req.BaudRate > 0)                      s.BaudRate   = req.BaudRate;
            rig.Host = s.Host;
            rig.Port = s.Port;
            return Results.Ok(new { s.Host, s.Port, s.Rig, s.SerialPort, s.BaudRate });
        });

        // ── REST: rigctld starten / stoppen ──────────────────────────────────────
        app.MapPost("/api/rigctld/start", (RigSettings s, RigctldLauncher launcher) =>
        {
            var (ok, msg) = launcher.Start(s);
            return Results.Ok(new { ok, msg });
        });

        app.MapPost("/api/rigctld/stop", (RigctldLauncher launcher) =>
        {
            var (ok, msg) = launcher.Stop();
            return Results.Ok(new { ok, msg });
        });

        app.MapGet("/api/rigctld/status", (RigctldLauncher launcher) =>
            Results.Ok(new { running = launcher.IsRunning, lastOutput = launcher.LastOutput }));

        // ── SignalR hub ───────────────────────────────────────────────────────────
        app.MapHub<RigHub>("/hubs/rig");
    }
}

// ── Request records (intern zichtbaar) ───────────────────────────────────────
record FreqRequest(long Hz);
record ModeRequest(string Mode);
record PttRequest(bool On);
record SettingsRequest(string? Host, int Port, string? Rig, string? SerialPort, int BaudRate);
