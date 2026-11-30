using BoltCat.Core;
using BoltWebControl.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace BoltWebControl.Services;

/// <summary>
/// Achtergrondservice die RigController omwikkelt en rig-updates naar SignalR clients pusht.
/// RigController beheert de persistente TCP-verbinding, de poller en het rigctld-proces.
/// </summary>
public class RigPollerService : IHostedService, IAsyncDisposable
{
    private readonly RigController              _controller;
    private readonly RigSettings                _settings;
    private readonly IHubContext<RigHub>        _hub;
    private readonly ILogger<RigPollerService>  _log;

    /// <summary>Event voor de WinForms statusbalk — na elke poll met gewijzigde state.</summary>
    public event Action<RigState>? RigStateUpdated;

    /// <summary>Event voor de WinForms statusbalk — foutmelding of diagnose-bericht.</summary>
    public event Action<string>? RigPollError;

    /// <summary>Toegang tot de onderliggende RigController (voor RigHub CAT-commando's).</summary>
    public RigController Controller => _controller;

    public RigPollerService(
        RigSettings settings,
        IHubContext<RigHub> hub,
        ILogger<RigPollerService> log)
    {
        _settings   = settings;
        _hub        = hub;
        _log        = log;
        _controller = new RigController();

        _controller.StateChanged  += OnStateChanged;
        _controller.Notice        += OnNotice;
        _controller.RigctldOutput += OnRigctldOutput;
    }

    public async Task StartAsync(CancellationToken ct)
    {
        _log.LogInformation("RigPollerService gestart — verbinding maken met radio...");
        var conn = _settings.ToConnection();
        try
        {
            await _controller.ConnectAsync(conn, ct);
        }
        catch (Exception ex)
        {
            // Verbindingsfout laat de service niet crashen; de poller herprobeert vanzelf.
            _log.LogWarning("Verbinding mislukt bij opstarten: {msg}", ex.Message);
            RigPollError?.Invoke($"Opstarten mislukt: {ex.Message}");
        }
    }

    public async Task StopAsync(CancellationToken ct)
    {
        _log.LogInformation("RigPollerService stopt...");
        await _controller.DisconnectAsync();
    }

    /// <summary>
    /// Vraag een directe poll aan — aanroepen vanuit RigHub na een CAT-commando.
    /// </summary>
    public void PollNow() => _controller.RefreshNow();

    /// <summary>
    /// Herverbinden met nieuwe instellingen (bijv. na /api/settings POST).
    /// </summary>
    public async Task<(bool Ok, string? Error)> ReconnectAsync(CancellationToken ct = default)
    {
        await _controller.DisconnectAsync();
        var conn = _settings.ToConnection();
        _log.LogInformation("Verbinden: model {m}, poort {p}, {b} baud, tcp {t}",
            conn.Model, conn.SerialPort ?? "-", conn.Baud, conn.TcpPort);
        var ok = await _controller.ConnectAsync(conn, ct);
        return (ok, ok ? null : _controller.State.Error);
    }

    // ── Event-doorstuurders ───────────────────────────────────────────────────

    private void OnStateChanged(RigState state)
    {
        // Push naar alle SignalR clients — fire-and-forget, fouten loggen we
        _ = _hub.Clients.All.SendAsync("RigUpdate", state)
            .ContinueWith(t =>
            {
                if (t.IsFaulted)
                    _log.LogDebug("SignalR push fout: {ex}", t.Exception?.GetBaseException().Message);
            }, TaskScheduler.Default);

        // Stuur ook naar de lokale WinForms UI
        RigStateUpdated?.Invoke(state);

        if (state.Connected)
            _log.LogDebug("Poll OK — {hz} Hz {mode}", state.FrequencyA, state.Mode);
        else
        {
            _log.LogDebug("Rig offline: {err}", state.Error);
            _ = _hub.Clients.All.SendAsync("RigOffline", state.Error ?? "niet bereikbaar")
                .ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }

    private void OnNotice(string msg)
    {
        _log.LogInformation("RigController: {msg}", msg);
        // Cache/interne meldingen tonen we niet als fout in de UI-header
        var lower = msg.ToLowerInvariant();
        if (lower.Contains("cache") || lower.Contains("s-meter") || lower.Contains("split"))
            return;
        RigPollError?.Invoke(msg);
    }

    private void OnRigctldOutput(string line)
    {
        _log.LogInformation("rigctld> {line}", line);
    }

    public async ValueTask DisposeAsync()
    {
        _controller.StateChanged  -= OnStateChanged;
        _controller.Notice        -= OnNotice;
        _controller.RigctldOutput -= OnRigctldOutput;
        await _controller.DisposeAsync();
    }
}
