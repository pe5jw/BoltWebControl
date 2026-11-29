using System.Diagnostics;
using System.Runtime.InteropServices;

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

    public bool   IsRunning  { get { lock (_lock) { return _proc is { HasExited: false }; } } }
    public string LastOutput { get; private set; } = "";

    public RigctldLauncher(ILogger<RigctldLauncher> log) => _log = log;

    public (bool Ok, string Message) Start(RigSettings s)
    {
        lock (_lock)
        {
            if (_proc is { HasExited: false })
                return (false, "rigctld draait al");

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
                // Werkmap = hamlib-map zodat DLL's gevonden worden
                WorkingDirectory       = Path.GetDirectoryName(exe)!,
            };

            _proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _proc.OutputDataReceived += (_, e) => { if (e.Data != null) { LastOutput = e.Data; _log.LogInformation("[rigctld] {d}", e.Data); } };
            _proc.ErrorDataReceived  += (_, e) => { if (e.Data != null) { LastOutput = e.Data; _log.LogInformation("[rigctld] {d}", e.Data); } };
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

    // ── Zoekpad ───────────────────────────────────────────────────────────

    private string? FindRigctld()
    {
        string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "rigctld.exe" : "rigctld";
        string baseDir = AppContext.BaseDirectory;

        // 1. <exe-map>\hamlib\rigctld.exe  ← standaard locatie voor BoltWebControl
        string inHamlib = Path.Combine(baseDir, "hamlib", exeName);
        if (File.Exists(inHamlib)) return inHamlib;

        // 2. Naast de exe
        string local = Path.Combine(baseDir, exeName);
        if (File.Exists(local)) return local;

        // 3. In PATH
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
        int model = int.TryParse(s.Rig, out int m) ? m : 0;
        if (model <= 0)
        {
            var match = RigSettings.KnownRigs.FirstOrDefault(r =>
                string.Equals(r.Name, s.Rig, StringComparison.OrdinalIgnoreCase));
            model = match.Model > 0 ? match.Model : 1;
        }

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
