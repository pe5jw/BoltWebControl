using BoltCat.Core;
using BoltWebControl.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace BoltWebControl.Services;

/// <summary>
/// Achtergrondservice: pollt rigctld en pusht naar SignalR clients.
/// Stuurt RigUpdate bij succes, RigOffline bij verbindingsfout.
/// PollNow() triggert een directe poll buiten de timer om (na SetFreq/SetMode/SetPtt).
/// </summary>
public class RigPollerService : BackgroundService
{
    private readonly RigctldClient             _rig;
    private readonly IHubContext<RigHub>       _hub;
    private readonly ILogger<RigPollerService> _log;
    private readonly TimeSpan _interval = TimeSpan.FromMilliseconds(2000);
    private bool _lastOk = true;
    private int  _errCount;

    // Triggered door PollNow() — reset de wachttimer zodat de volgende poll direct volgt
    private readonly SemaphoreSlim _pollTrigger = new(0, 1);

    /// <summary>
    /// Event voor de WinForms statusbalk — wordt aangeroepen na elke succesvolle poll.
    /// </summary>
    public event Action<RigState>? RigStateUpdated;

    /// <summary>
    /// Event voor de WinForms statusbalk — wordt aangeroepen bij eerste fout en elke 10e herhaling.
    /// </summary>
    public event Action<string>? RigPollError;

    public RigPollerService(RigctldClient rig, IHubContext<RigHub> hub, ILogger<RigPollerService> log)
    {
        _rig = rig; _hub = hub; _log = log;
    }

    /// <summary>
    /// Vraag een directe poll aan (vanuit RigHub na een CAT-commando).
    /// Geen effect als er al een poll gepland staat.
    /// </summary>
    public void PollNow()
    {
        // TryRelease: als de semaphore al op 1 staat (nog niet geconsumeerd) doen we niets
        if (_pollTrigger.CurrentCount == 0)
            _pollTrigger.Release();
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        _log.LogInformation("RigPoller gestart — pollt elke {ms} ms", _interval.TotalMilliseconds);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var state = await _rig.GetStateAsync(ct);
                if (!_lastOk)
                {
                    _log.LogInformation("rigctld weer bereikbaar");
                    _lastOk = true;
                }
                await _hub.Clients.All.SendAsync("RigUpdate", state, cancellationToken: ct);

                // Stuur ook naar de lokale WinForms UI (als die bestaat)
                RigStateUpdated?.Invoke(state);
                _log.LogDebug("Poll OK — {hz} Hz {mode}", state.FrequencyHz, state.Mode);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                if (_lastOk)
                {
                    _log.LogWarning("rigctld niet bereikbaar: {msg}", ex.Message);
                    _lastOk = false;
                    _errCount = 0;
                    RigPollError?.Invoke($"FOUT: {ex.Message}");
                }
                else
                {
                    _errCount++;
                    // Log elke 10e fout zodat je in StatusForm kunt zien wat er misgaat
                    if (_errCount % 10 == 0)
                    {
                        _log.LogWarning("rigctld fout #{n}: {msg}", _errCount, ex.Message);
                        RigPollError?.Invoke($"FOUT #{_errCount}: {ex.Message}");
                    }
                }
                try
                {
                    await _hub.Clients.All.SendAsync("RigOffline", "niet bereikbaar", cancellationToken: ct);
                }
                catch { }
            }

            // Wacht op timer OF op PollNow() trigger — wat het eerste komt
            try
            {
                await _pollTrigger.WaitAsync(_interval, ct);
                // Trigger ontvangen: kleine pauze zodat rigctld het commando kan verwerken
                await Task.Delay(80, ct);
            }
            catch (OperationCanceledException) { break; }
        }
    }
}
