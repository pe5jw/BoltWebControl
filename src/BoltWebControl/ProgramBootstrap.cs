using BoltCat.Core;
using BoltWebControl.Audio;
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

        // RigSettings — singleton, bevat live host/port/rigmodel/serialport/baud
        builder.Services.AddSingleton<RigSettings>(sp =>
        {
            var cfg = sp.GetRequiredService<IConfiguration>();
            var s = new RigSettings
            {
                Host        = cfg["Rigctld:Host"]       ?? "localhost",
                Port        = int.TryParse(cfg["Rigctld:Port"],     out int p) ? p : RigctldProtocol.DefaultPort,
                SerialPort  = cfg["Rigctld:SerialPort"] ?? "",
                BaudRate    = int.TryParse(cfg["Rigctld:BaudRate"], out int b) ? b : 9600,
                VfoMode     = cfg["Rigctld:VfoMode"]    == "true",
                CacheMs     = int.TryParse(cfg["Rigctld:CacheMs"],  out int c) ? c : null,
                AdaptiveCache = cfg["Rigctld:AdaptiveCache"] != "false",
                RigctldPath = cfg["Rigctld:RigctldPath"],
            };
            // Model kan als getal of als string "Auto" in de config staan
            s.Rig = cfg["Rigctld:Rig"] ?? "1";
            return s;
        });

        // RigPollerService — singleton én hosted service zodat RigHub hem kan injecteren
        builder.Services.AddSingleton<RigPollerService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<RigPollerService>());

        // Audio: geluidskaart op de server ↔ browser (websocket op dezelfde poort)
        builder.Services.AddSingleton<AudioSettings>();
        builder.Services.AddSingleton<AudioDeviceService>();
        builder.Services.AddSingleton<AudioEngine>();
    }

    public static void ConfigurePipeline(WebApplication app)
    {
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

        // ── REST: rig status ──────────────────────────────────────────────────────
        app.MapGet("/api/status", (RigPollerService poller) =>
            Results.Ok(poller.Controller.State));

        // ── REST: CAT commando's ──────────────────────────────────────────────────
        app.MapPost("/api/freq", (FreqRequest req, RigPollerService poller) =>
        {
            poller.Controller.TuneTo(req.Hz);
            poller.PollNow();
            return Results.Ok();
        });

        app.MapPost("/api/mode", async (ModeRequest req, RigPollerService poller) =>
        {
            await poller.Controller.SetModeAsync(req.Mode);
            poller.PollNow();
            return Results.Ok();
        });

        app.MapPost("/api/ptt", async (PttRequest req, RigPollerService poller) =>
        {
            await poller.Controller.SetPttAsync(req.On);
            poller.PollNow();
            return Results.Ok();
        });

        // ── REST: instellingen lezen & schrijven ──────────────────────────────────
        app.MapGet("/api/settings", (RigSettings s) => Results.Ok(new
        {
            s.Host, s.Port, s.RigModel, Rig = s.Rig,
            s.SerialPort, s.BaudRate,
            s.VfoMode, s.CacheMs, s.AdaptiveCache,
            knownRigs      = RigSettings.KnownRigs.Select(r => new { r.Model, r.Name }),
            knownBaudRates = RigSettings.KnownBaudRates,
            knownPorts     = System.IO.Ports.SerialPort.GetPortNames().OrderBy(pt => pt),
        }));

        app.MapPost("/api/settings", async (SettingsRequest req, RigSettings s, RigPollerService poller) =>
        {
            if (!string.IsNullOrWhiteSpace(req.Host)) s.Host        = req.Host;
            if (req.Port is > 0 and < 65536)          s.Port        = req.Port;
            if (req.RigModel > 0)                      s.RigModel   = req.RigModel;
            if (req.SerialPort is not null)            s.SerialPort  = req.SerialPort;
            if (req.BaudRate > 0)                      s.BaudRate   = req.BaudRate;
            if (req.VfoMode is not null)               s.VfoMode    = req.VfoMode.Value;
            if (req.CacheMs is not null)               s.CacheMs    = req.CacheMs;
            if (req.AdaptiveCache is not null)         s.AdaptiveCache = req.AdaptiveCache.Value;

            // Herverbinden met nieuwe instellingen
            await poller.ReconnectAsync();

            return Results.Ok(new { s.Host, s.Port, s.RigModel, s.SerialPort, s.BaudRate });
        });

        // ── REST: rigctld start/stop (via RigController) ──────────────────────────
        app.MapPost("/api/rigctld/start", async (RigPollerService poller) =>
        {
            var (ok, error) = await poller.ReconnectAsync();
            return ok
                ? Results.Ok(new { ok = true, msg = "rigctld gestart" })
                : Results.Json(new { ok = false, msg = error ?? "rigctld starten mislukt" }, statusCode: 500);
        });

        app.MapPost("/api/rigctld/stop", async (RigPollerService poller) =>
        {
            await poller.Controller.DisconnectAsync();
            return Results.Ok(new { ok = true, msg = "verbinding gestopt" });
        });

        app.MapGet("/api/rigctld/status", (RigPollerService poller) =>
            Results.Ok(new
            {
                running   = poller.Controller.RigctldRunning,
                connected = poller.Controller.IsActive,
            }));

        // ── REST: beschikbare modellen ophalen (async via rigctld --list-models) ───
        app.MapGet("/api/riglist", async (RigSettings s, CancellationToken ct) =>
        {
            try
            {
                var exe = RigctldProcess.FindExecutable(s.RigctldPath)
                           ?? throw new InvalidOperationException("rigctld niet gevonden");
                var models = await RigctldProcess.ListModelsAsync(exe, ct);
                return Results.Ok(models.Select(m => new { Model = m.Number, Name = m.Model, m.Manufacturer }));
            }
            catch (Exception ex)
            {
                return Results.Problem($"rigctld niet gevonden: {ex.Message}");
            }
        });

        // ── Audio ─────────────────────────────────────────────────────────────────
        AudioEndpoints.Map(app);

        // ── SignalR hub ───────────────────────────────────────────────────────────
        app.MapHub<RigHub>("/hubs/rig");
    }
}

// ── Request records (intern zichtbaar) ───────────────────────────────────────
record FreqRequest(long Hz);
record ModeRequest(string Mode);
record PttRequest(bool On);
record SettingsRequest(
    string? Host, int Port, int RigModel, string? SerialPort, int BaudRate,
    bool? VfoMode, int? CacheMs, bool? AdaptiveCache);
