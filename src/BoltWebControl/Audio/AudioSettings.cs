using System.Text.Json;

namespace BoltWebControl.Audio;

/// <summary>
/// Gekozen audio-apparaten van de server (USB-geluidskaart). Leeg = systeemstandaard.
/// Wordt bewaard in ~/.config/BoltWebControl/audio.json (Windows: %APPDATA%), zodat de keuze
/// een herstart overleeft.
/// </summary>
public sealed class AudioSettings
{
    private readonly object _lock = new();
    private readonly ILogger<AudioSettings> _log;
    private readonly string _path;

    public string InputId  { get; private set; } = "";
    public string OutputId { get; private set; } = "";

    /// <summary>Framegrootte in ms: 5, 10 of 20 (Opus kent geen 15 ms). Kleiner = minder vertraging, meer pakketten.</summary>
    public int FrameMs { get; private set; } = 10;

    public static int NormalizeFrameMs(int? ms) => (ms == 5 || ms == 10 || ms == 20) ? ms!.Value : 10;

    public sealed record Stored(string? InputId, string? OutputId, int? FrameMs = null);

    public AudioSettings(ILogger<AudioSettings> log)
    {
        _log = log;
        var dir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrEmpty(dir)) dir = AppContext.BaseDirectory;
        _path = Path.Combine(dir, "BoltWebControl", "audio.json");
        Load();
    }

    public void Update(string? inputId, string? outputId, int? frameMs)
    {
        lock (_lock)
        {
            InputId  = inputId?.Trim() ?? "";
            OutputId = outputId?.Trim() ?? "";
            FrameMs  = NormalizeFrameMs(frameMs);
            Save();
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var s = JsonSerializer.Deserialize<Stored>(File.ReadAllText(_path));
            InputId  = s?.InputId ?? "";
            OutputId = s?.OutputId ?? "";
            FrameMs  = NormalizeFrameMs(s?.FrameMs);
        }
        catch (Exception ex)
        {
            _log.LogWarning("audio.json lezen mislukt: {m}", ex.Message);
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(new Stored(InputId, OutputId, FrameMs)));
        }
        catch (Exception ex)
        {
            _log.LogWarning("audio.json schrijven mislukt: {m}", ex.Message);
        }
    }
}
