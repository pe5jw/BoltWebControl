using System.Net.Sockets;
using System.Text;

namespace BoltCat.Core;

/// <summary>
/// TCP client naar rigctld (Hamlib daemon).
/// Per aanroep een korte verbinding — stateless, thread-safe.
/// Host en poort kunnen op elk moment worden bijgewerkt (live reconnect).
/// </summary>
public class RigctldClient : IDisposable
{
    private volatile string _host;
    private volatile int    _port;
    private readonly TimeSpan _timeout;

    public string Host { get => _host; set => _host = value?.Trim() ?? "localhost"; }
    public int    Port { get => _port; set => _port = (value is > 0 and < 65536) ? value : 4532; }

    public RigctldClient(string host = "localhost", int port = 4532, int timeoutMs = 3000)
    {
        _host    = host;
        _port    = port;
        _timeout = TimeSpan.FromMilliseconds(timeoutMs);
    }

    // ── Samengestelde poll ────────────────────────────────────────────────

    public async Task<RigState> GetStateAsync(CancellationToken ct = default)
    {
        // Freq is verplicht — gooit een exception als rigctld niet bereikbaar is of RPRT -1 geeft
        long freq = await GetFrequencyAsync(ct);

        // Mode/PTT/S-meter zijn optioneel — fout → default waarde
        string mode   = "?";
        bool   ptt    = false;
        int    smeter = 0;
        try { mode   = await GetModeAsync(ct);   } catch { }
        try { ptt    = await GetPttAsync(ct);    } catch { }
        try { smeter = await GetSMeterAsync(ct); } catch { }

        return new RigState(freq, mode, ptt, smeter);
    }

    // ── Getters ───────────────────────────────────────────────────────────

    public async Task<long> GetFrequencyAsync(CancellationToken ct = default)
    {
        string r = await SendCommandAsync("f\n", ct);
        // RPRT -1 of andere foutcode → gooi exception zodat poller RigOffline stuurt
        if (r.Contains("RPRT"))
            throw new InvalidOperationException($"rigctld fout: {r.Trim()}");
        if (!long.TryParse(r.Trim(), out long hz) || hz <= 0)
            throw new InvalidOperationException($"ongeldige frequentie: '{r.Trim()}'");
        return hz;
    }

    public async Task<string> GetModeAsync(CancellationToken ct = default)
    {
        string r = await SendCommandAsync("m\n", ct);
        // FT-897D (en andere rigs) geeft: "USB\n2400\n" of "USB\n0\n"
        // Neem alleen de eerste niet-lege regel
        var lines = r.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // Sla RPRT-regels over
        var mode = lines.FirstOrDefault(l => !l.StartsWith("RPRT"))?.Trim();
        return string.IsNullOrEmpty(mode) ? "?" : mode;
    }

    public async Task<bool> GetPttAsync(CancellationToken ct = default)
    {
        string r = await SendCommandAsync("t\n", ct);
        return r.Trim() == "1";
    }

    /// <summary>S-meter 0–9 (rigctld: l STRENGTH geeft dBm)</summary>
    public async Task<int> GetSMeterAsync(CancellationToken ct = default)
    {
        string r = await SendCommandAsync("l STRENGTH\n", ct);
        // Negeer RPRT-antwoord
        if (r.Contains("RPRT")) return 0;
        // Hamlib geeft signaalsterkte als integer (0-255) of als dBm float
        var line = r.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault(l => !l.StartsWith("RPRT"));
        if (line == null) return 0;
        if (double.TryParse(line, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double val))
        {
            // Hamlib STRENGTH waarde: 0–255 (waarbij 0=S0, 255=S9+60)
            // Óf dBm: S9 = -73 dBm, 6 dB per S-punt
            if (val > 10)
            {
                // Waarschijnlijk 0–255 Hamlib-schaal
                return Math.Clamp((int)Math.Round(val / 255.0 * 9), 0, 9);
            }
            else
            {
                // Waarschijnlijk negatieve dBm
                return Math.Clamp((int)Math.Round((val + 127) / 6.0), 0, 9);
            }
        }
        return 0;
    }

    // ── Setters ───────────────────────────────────────────────────────────

    public Task SetFrequencyAsync(long hz, CancellationToken ct = default)
        => SendCommandAsync($"F {hz}\n", ct);

    public Task SetModeAsync(string mode, CancellationToken ct = default)
        => SendCommandAsync($"M {mode} 0\n", ct);

    public Task SetPttAsync(bool on, CancellationToken ct = default)
        => SendCommandAsync($"T {(on ? 1 : 0)}\n", ct);

    // ── TCP ───────────────────────────────────────────────────────────────

    private async Task<string> SendCommandAsync(string command, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_timeout);

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(_host, _port, cts.Token);

        await using var stream = tcp.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(command), cts.Token);

        var sb  = new StringBuilder();
        var buf = new byte[256];
        stream.ReadTimeout = (int)_timeout.TotalMilliseconds;

        try
        {
            while (true)
            {
                int n = await stream.ReadAsync(buf, cts.Token);
                if (n == 0) break;
                sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                string s = sb.ToString();
                if (s.Contains("RPRT") || (s.TrimEnd().Length > 0 && s.EndsWith('\n')))
                    break;
            }
        }
        catch (OperationCanceledException) { }

        return sb.ToString();
    }

    public void Dispose() { }
}
