using BoltCat.Core;
using BoltWebControl.Services;
using Microsoft.AspNetCore.SignalR;

namespace BoltWebControl.Hubs;

/// <summary>
/// SignalR hub — clients verbinden en sturen CAT-commando's.
/// Na elk commando triggert PollNow() een directe poll voor snelle terugkoppeling.
/// </summary>
public class RigHub : Hub
{
    private readonly RigPollerService _poller;
    private static int _clientCount;

    /// <summary>Aantal verbonden SignalR-clients.</summary>
    public static int ClientCount => _clientCount;

    /// <summary>Event voor de WinForms UI — wordt aangeroepen als het client-aantal wijzigt.</summary>
    public static event Action<int>? ClientCountChanged;

    public RigHub(RigPollerService poller)
    {
        _poller = poller;
    }

    public override Task OnConnectedAsync()
    {
        int n = Interlocked.Increment(ref _clientCount);
        ClientCountChanged?.Invoke(n);
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        int n = Interlocked.Decrement(ref _clientCount);
        ClientCountChanged?.Invoke(n);
        return base.OnDisconnectedAsync(exception);
    }

    public async Task SetFreq(long hz)
    {
        _poller.Controller.TuneTo(hz);
        _poller.PollNow();
        await Task.CompletedTask;
    }

    public async Task SetMode(string mode)
    {
        await _poller.Controller.SetModeAsync(mode);
        _poller.PollNow();
    }

    public async Task SetPtt(bool on)
    {
        await _poller.Controller.SetPttAsync(on);
        _poller.PollNow();
    }

    public async Task SetSplit(bool on)
    {
        await _poller.Controller.SetSplitAsync(on);
        _poller.PollNow();
    }

    public async Task SwapVfo()
    {
        await _poller.Controller.SwapVfoAsync();
        _poller.PollNow();
    }
}
