using BoltCat.Core;
using BoltWebControl.Services;
using Microsoft.AspNetCore.SignalR;

namespace BoltWebControl.Hubs;

/// <summary>
/// SignalR hub — clients verbinden en ontvangen rig-updates via RigPollerService.
/// Na elk CAT-commando wordt PollNow() aangeroepen voor directe terugkoppeling.
/// </summary>
public class RigHub : Hub
{
    private readonly RigctldClient    _rig;
    private readonly RigPollerService _poller;

    public RigHub(RigctldClient rig, RigPollerService poller)
    {
        _rig    = rig;
        _poller = poller;
    }

    public async Task SetFreq(long hz)
    {
        await _rig.SetFrequencyAsync(hz);
        _poller.PollNow();
    }

    public async Task SetMode(string mode)
    {
        await _rig.SetModeAsync(mode);
        _poller.PollNow();
    }

    public async Task SetPtt(bool on)
    {
        await _rig.SetPttAsync(on);
        _poller.PollNow();
    }
}
