using BoltCat.Core;
using BoltWebControl.Hubs;
using BoltWebControl.Services;
using Microsoft.Extensions.Hosting;

namespace BoltWebControl.App;

/// <summary>
/// Hosted service die rig-events en rigctld-statuswijzigingen doorstuurt naar de WinForms UI.
/// RigctldLauncher is vervangen door RigController (binnen RigPollerService).
/// </summary>
public sealed class AppHostBridge : IHostedService
{
    private readonly AppHost           _host;
    private readonly RigPollerService  _poller;

    public AppHostBridge(AppHost host, RigPollerService poller)
    {
        _host   = host;
        _poller = poller;
    }

    public Task StartAsync(CancellationToken ct)
    {
        _poller.RigStateUpdated += OnRigStateUpdated;
        _poller.RigPollError    += msg => _host.RaiseLog(msg);

        // rigctld output via RigController.RigctldOutput
        _poller.Controller.RigctldOutput += line => _host.RaiseLog($"rigctld> {line}");

        // Client-teller van RigHub
        RigHub.ClientCountChanged += OnClientCountChanged;

        // Verbindingsstatus doorsturen naar StatusForm
        _poller.Controller.StateChanged += OnControllerStateChanged;

        _host.RaiseLog("INFO: AppHostBridge gestart — rig-events actief");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        _poller.RigStateUpdated           -= OnRigStateUpdated;
        _poller.RigPollError              -= msg => _host.RaiseLog(msg);
        _poller.Controller.RigctldOutput  -= line => _host.RaiseLog($"rigctld> {line}");
        _poller.Controller.StateChanged   -= OnControllerStateChanged;
        RigHub.ClientCountChanged         -= OnClientCountChanged;
        return Task.CompletedTask;
    }

    private int _pollCount;

    private void OnRigStateUpdated(RigState state)
    {
        _host.RaiseRigState(state);
        int n = Interlocked.Increment(ref _pollCount);
        if (n == 1 || n % 20 == 0)
            _host.RaiseLog($"INFO: rig-poll #{n} — {state.FrequencyA} Hz, {state.Mode}");
    }

    private void OnControllerStateChanged(RigState state)
        => _host.RaiseRigctldState(state.Connected);

    private void OnClientCountChanged(int count)
        => _host.RaiseClientCount(count);
}
