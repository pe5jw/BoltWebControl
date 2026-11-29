using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace BoltWebControl.Services;

/// <summary>
/// Start en stopt een lokale rigctld-instantie als child process.
/// Zoekpad voor rigctld.exe (in volgorde):
///   1. &lt;exe-map&gt;\hamlib\  (C:\...\BoltWebControl\bin\hamlib\)
///   2. Naast BoltWebControl.exe
///   3. In PATH
/// </summary>
public sealed class RigctldLauncher : IDisposable
{
    private readonly ILogger<RigctldLauncher> _log;
    private Process? _proc;
    private readonly object _lock = new();

    // Cache voor rig-lijst (wordt één keer opgevraagd)
    private List<RigEntry>? _rigListCache;

    public bool   IsRunning  { get { lock (_lock) { return _proc is { HasExited: false }; } } }
    public string LastOutput { get; private set; } = "";

    /// <summary>Rigctld stdout/stderr output — voor de WinForms statusbalk.</summary>
    public event Action<string>? OutputLine;

    public RigctldLauncher(ILogger<RigctldLauncher> log) => _log = log;

    // ── Rig-lijst via rigctld --list ──────────────────────────────────────

    public record RigEntry(int Model, string Manufacturer, string Name);

    /// <summary>
    /// Voert rigctld --list uit en geeft de geparsde lijst terug.
    /// Resultaat wordt gecacht. Geeft lege lijst bij fout.
    /// </summary>
    public List<RigEntry> GetRigList()
    {
        if (_rigListCache is not null) return _rigListCache;

        string? exe = FindRigctld();
        if (exe is null)
        {
            _log.LogWarning("GetRigList: rigctld.exe niet gevonden");
            return _rigListCache = [];
        }

        try
        {
            var psi = new ProcessStartInfo(exe, "--list")
            {
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute        = false,
                CreateNoWindow         = true,
                WorkingDirectory       = Path.GetDirectoryName(exe)!,
            };

            using var p = Process.Start(psi)!;
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);

            var list = ParseRigList(output);
            _log.LogInformation("GetRigList: {count} rigs gevonden", list.Count);
            return _rigListCache = list;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "GetRigList mislukt");
            return _rigListCache = [];
        }
    }

    // Parse "Rig list\n\n  1\tDummy\tDummy\t...\n 10\tNetcat\t..."
    // Kolommen: NR  MANUFACTURER  MODEL  VERSION  STATUS  ID
    private static List<RigEntry> ParseRigList(string output)
    {
        var result = new List<RigEntry>();
        // Elke regel die begint met een getal (het modelnummer)
        // Formaat: "   1   Hamlib      Dummy          20200112.0  Stable  RIG_MODEL_DUMMY"
        // Kolommen gescheiden door tabs of meerdere spaties
        var regex = new Regex(@"^\s*(\d+)\s+(\S+)\s+(\S+)", RegexOptions.Multiline);
        foreach (Match m in regex.Matches(output))
        {
            if (!int.TryParse(m.Groups[1].Value, out int model)) continue;
            string mfr  = m.Groups[2].Value;
            string name = m.Groups[3].Value;
            // Sla interne/dummy modellen over (model 1 = Dummy, 2 = Netcat, etc.)
            // maar voeg ze toch toe zodat de gebruiker kan kiezen
            result.Add(new RigEntry(model, mfr, name));
        }
        // Sorteer: eerst op fabrikant, dan op modelnaam
        result.Sort((a, b) =>
        {
            int c = string.Compare(a.Manufacturer, b.Manufacturer, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return result;
    }

    // ── Start / Stop ──────────────────────────────────────────────────────

    public (bool Ok, string Message) Start(RigSettings s)
    {
        lock (_lock)
        {
            if (_proc is { HasExited: false })
                return (false, "rigctld draait al");

            // Kill eventuele overgebleven rigctld.exe processen van een vorige sessie
            KillOrphanRigctld();

            string? exe = FindRigctld();
            if (exe is null)
                return (false,
                    "rigctld.exe niet gevonden. " +
                    $"Zet de Hamlib-bestanden in: {Path.Combine(AppContext.BaseDirectory, "hamlib")}");

            string args = BuildArgs(s);
            _log.LogInformation("Start rigctld: {exe} {args}", exe, args);

            var psi = new ProcessStartInfo(exe, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute        = false,
                CreateNoWindow         = true,
                WorkingDirectory       = Path.GetDirectoryName(exe)!,
            };

            _proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _proc.OutputDataReceived += (_, e) => { if (e.Data != null) { LastOutput = e.Data; _log.LogInformation("[rigctld] {d}", e.Data); OutputLine?.Invoke("[rigctld] " + e.Data); } };
            _proc.ErrorDataReceived  += (_, e) => { if (e.Data != null) { LastOutput = e.Data; _log.LogInformation("[rigctld] {d}", e.Data); OutputLine?.Invoke("[rigctld] " + e.Data); } };
            _proc.Exited             += (_, _) => _log.LogWarning("rigctld afgesloten (exit {c})", _proc.ExitCode);

            try
            {
                _proc.Start();
                _proc.BeginOutputReadLine();
                _proc.BeginErrorReadLine();
                return (true, $"rigctld gestart (PID {_proc.Id})");
            }
            catch (Exception ex)
            {
                _proc = null;
                return (false, $"Kon rigctld niet starten: {ex.Message}");
            }
        }
    }

    public (bool Ok, string Message) Stop()
    {
        lock (_lock)
        {
            if (_proc is null || _proc.HasExited)
                return (false, "rigctld draait niet");
            try
            {
                _proc.Kill(entireProcessTree: true);
                _proc.WaitForExit(2000);
                _proc = null;
                return (true, "rigctld gestopt");
            }
            catch (Exception ex) { return (false, $"Kon rigctld niet stoppen: {ex.Message}"); }
        }
    }

    // ── Orphan cleanup ───────────────────────────────────────────────────────

    /// <summary>
    /// Doodt alle lopende rigctld.exe processen die niet door ons gestart zijn.
    /// Voorkomt "COM7 already open" bij herstart.
    /// </summary>
    private void KillOrphanRigctld()
    {
        try
        {
            var orphans = Process.GetProcessesByName("rigctld");
            foreach (var p in orphans)
            {
                // Sla onze eigen proc over (al gevangen in _proc check hierboven)
                if (_proc != null && p.Id == _proc.Id) continue;
                try
                {
                    _log.LogWarning("Orphan rigctld gevonden (PID {pid}) — wordt gekilled", p.Id);
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(1000);
                }
                catch (Exception ex)
                {
                    _log.LogWarning("Kon orphan rigctld (PID {pid}) niet killen: {msg}", p.Id, ex.Message);
                }
                finally { p.Dispose(); }
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning("KillOrphanRigctld mislukt: {msg}", ex.Message);
        }
    }

    // ── Zoekpad ───────────────────────────────────────────────────────────

    private string? FindRigctld()
    {
        string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "rigctld.exe" : "rigctld";
        string baseDir = AppContext.BaseDirectory;

        string inHamlib = Path.Combine(baseDir, "hamlib", exeName);
        if (File.Exists(inHamlib)) return inHamlib;

        string local = Path.Combine(baseDir, exeName);
        if (File.Exists(local)) return local;

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string full = Path.Combine(dir.Trim(), exeName);
            if (File.Exists(full)) return full;
        }

        return null;
    }

    // ── Argumenten ────────────────────────────────────────────────────────

    private static string BuildArgs(RigSettings s)
    {
        // Rig kan een modelnummer zijn ("1043") of "Auto" (dan 1 = Dummy)
        int model = int.TryParse(s.Rig, out int m) && m > 0 ? m : 1;

        var sb = new System.Text.StringBuilder();
        sb.Append($"-m {model}");
        sb.Append($" -t {s.Port}");
        // Forceer IPv4 — Windows lost "localhost" soms op als ::1 (IPv6)
        sb.Append($" -T {(s.Host == "localhost" ? "127.0.0.1" : s.Host)}");
        if (!string.IsNullOrWhiteSpace(s.SerialPort)) sb.Append($" -r \"{s.SerialPort}\"");
        if (s.BaudRate > 0) sb.Append($" -s {s.BaudRate}");
        sb.Append(" -v");
        return sb.ToString();
    }

    public void Dispose()
    {
        lock (_lock) { try { _proc?.Kill(true); } catch { } _proc?.Dispose(); }
    }
}
