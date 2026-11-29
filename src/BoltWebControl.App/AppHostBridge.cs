using System.Threading;
using BoltCat.Core;
using BoltWebControl.Hubs;
using BoltWebControl.Services;
using Microsoft.Extensions.Hosting;
using Timer = System.Threading.Timer;

namespace BoltWebControl.App;

/// <summary>
/// Hosted service (leeft in de DI-container van ASP.NET Core) die rig-events
/// en rigctld-statuswijzigingen doorstuurt naar de WinForms UI via AppHost.
/// </summary>
public sealed class AppHostBridge : IHostedService
{
    private readonly AppHost          _host;
    private readonly RigctldLauncher  _launcher;
    private readonly RigPollerService _poller;

    private bool   _lastRigctldRunning;
    private Timer? _statusTimer;

    public AppHostBridge(AppHost host, RigctldLauncher launcher, RigPollerService poller)
    {
        _host     = host;
        _launcher = launcher;
        _poller   = poller;
    }

    // ── IHostedService ────────────────────────────────────────────────────────

    public Task StartAsync(CancellationToken ct)
    {
        // Rig-state events abonneren
        _poller.RigStateUpdated += OnRigStateUpdated;
        _poller.RigPollError    += msg => _host.RaiseLog(msg);

        // Client-teller van RigHub abonneren
        RigHub.ClientCountChanged += OnClientCountChanged;

        // rigctld output doorsturen naar StatusForm log
        _launcher.OutputLine += msg => _host.RaiseLog(msg);

        // Poll rigctld-status elke seconde (eenvoudiger dan events in Launcher)
        _statusTimer = new Timer(_ =>
        {
            bool running = _launcher.IsRunning;
            if (running != _lastRigctldRunning)
            {
                _lastRigctldRunning = running;
                _host.RaiseRigctldState(running);
                _host.RaiseLog($"rigctld {(running ? "actief" : "gestopt")}");
            }
        }, null, TimeSpan.Zero, TimeSpan.FromSeconds(1));

        _host.RaiseLog("INFO: AppHostBridge gestart — rig-events actief");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        _statusTimer?.Dispose();
        _poller.RigStateUpdated -= OnRigStateUpdated;
        _poller.RigPollError    -= msg => _host.RaiseLog(msg);
        RigHub.ClientCountChanged -= OnClientCountChanged;
        _launcher.OutputLine -= msg => _host.RaiseLog(msg);
        return Task.CompletedTask;
    }

    // ── privé ─────────────────────────────────────────────────────────────────

    private int _pollCount;

    private void OnRigStateUpdated(RigState state)
    {
        _host.RaiseRigState(state);
        // Log elke 20 polls (~10 sec) zodat je kunt zien dat de bridge werkt
        int n = Interlocked.Increment(ref _pollCount);
        if (n == 1 || n % 20 == 0)
            _host.RaiseLog($"INFO: rig-poll #{n} — {state.FrequencyHz} Hz, {state.Mode}");
    }

    private void OnClientCountChanged(int count)
        => _host.RaiseClientCount(count);
}
