using BoltCat.Core;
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

        // Poll rigctld-status elke seconde (eenvoudiger dan events in Launcher)
        _statusTimer = new Timer(_ =>
        {
            bool running = _launcher.IsRunning;
            if (running != _lastRigctldRunning)
            {
                _lastRigctldRunning = running;
                _host.RaiseRigctldState(running);
            }
        }, null, TimeSpan.Zero, TimeSpan.FromSeconds(1));

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        _statusTimer?.Dispose();
        _poller.RigStateUpdated -= OnRigStateUpdated;
        return Task.CompletedTask;
    }

    // ── privé ─────────────────────────────────────────────────────────────────

    private void OnRigStateUpdated(RigState state)
        => _host.RaiseRigState(state);
}
