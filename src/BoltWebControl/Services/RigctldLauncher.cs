using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BoltWebControl.Services;

/// <summary>
/// Start en stopt een lokale rigctld-instantie als child process.
/// Singleton — één rigctld tegelijk.
/// </summary>
public sealed class RigctldLauncher : IDisposable
{
    private readonly ILogger<RigctldLauncher> _log;
    private Process? _proc;
    private readonly object _lock = new();

    public bool IsRunning
    {
        get { lock (_lock) { return _proc is { HasExited: false }; } }
    }

    public string LastOutput { get; private set; } = "";

    public RigctldLauncher(ILogger<RigctldLauncher> log) => _log = log;

    /// <summary>
    /// Start rigctld. Geeft (success, bericht) terug.
    /// </summary>
    public (bool Ok, string Message) Start(RigSettings s)
    {
        lock (_lock)
        {
            if (_proc is { HasExited: false })
                return (false, "rigctld draait al");

            // Zoek rigctld executable
            string exe = FindRigctld();
            if (exe is null)
                return (false, "rigctld.exe niet gevonden — installeer Hamlib en zorg dat het in PATH staat");

            // Bouw argumenten
            // -m <model> -r <serport> -s <baud> -t <tcpport>
            var args = BuildArgs(s);

            _log.LogInformation("Start rigctld: {exe} {args}", exe, args);

            var psi = new ProcessStartInfo(exe, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                UseShellExecute        = false,
                CreateNoWindow         = true,
            };

            _proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _proc.OutputDataReceived += (_, e) => { if (e.Data != null) { LastOutput = e.Data; _log.LogDebug("[rigctld] {d}", e.Data); } };
            _proc.ErrorDataReceived  += (_, e) => { if (e.Data != null) { LastOutput = e.Data; _log.LogDebug("[rigctld] {d}", e.Data); } };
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
            catch (Exception ex)
            {
                return (false, $"Kon rigctld niet stoppen: {ex.Message}");
            }
        }
    }

    // ── Hulpfuncties ──────────────────────────────────────────────────────

    private static string? FindRigctld()
    {
        // 1. Naast de applicatie zelf
        string appDir = AppContext.BaseDirectory;
        string local = Path.Combine(appDir, RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "rigctld.exe" : "rigctld");
        if (File.Exists(local)) return local;

        // 2. In PATH
        string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "rigctld.exe" : "rigctld";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string full = Path.Combine(dir.Trim(), exeName);
            if (File.Exists(full)) return full;
        }
        return null;
    }

    private static string BuildArgs(RigSettings s)
    {
        // Rig model: numeriek of "Auto" → gebruik 1 (dummy) als fallback
        int model = int.TryParse(s.Rig, out int m) ? m : 0;
        if (model <= 0)
        {
            // Zoek op naam als het geen getal is
            var match = RigSettings.KnownRigs.FirstOrDefault(r =>
                string.Equals(r.Name, s.Rig, StringComparison.OrdinalIgnoreCase));
            model = match.Model > 0 ? match.Model : 1;
        }

        var sb = new System.Text.StringBuilder();
        sb.Append($"-m {model}");
        sb.Append($" -t {s.Port}");

        if (!string.IsNullOrWhiteSpace(s.SerialPort))
            sb.Append($" -r \"{s.SerialPort}\"");

        if (s.BaudRate > 0)
            sb.Append($" -s {s.BaudRate}");

        sb.Append(" -v");   // verbose (1 niveau) voor logging
        return sb.ToString();
    }

    public void Dispose()
    {
        lock (_lock) { try { _proc?.Kill(true); } catch { } _proc?.Dispose(); }
    }
}
