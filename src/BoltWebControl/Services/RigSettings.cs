using BoltCat.Core;

namespace BoltWebControl.Services;

/// <summary>
/// Live-configuratie voor de rigctld verbinding.
/// Singleton — gedeeld door RigPollerService, settings-endpoint en RigController.
/// </summary>
public class RigSettings
{
    private string _host     = "localhost";
    private int    _port     = RigctldProtocol.DefaultPort;
    private int    _rigModel = 1;
    private string _serPort  = "";
    private int    _baudRate = 9600;

    public string Host      { get => _host;     set => _host     = value?.Trim() ?? "localhost"; }
    public int    Port      { get => _port;     set => _port     = (value is > 0 and < 65536) ? value : RigctldProtocol.DefaultPort; }

    /// <summary>Hamlib modelnummer (rigctld -l). 1 = Dummy.</summary>
    public int    RigModel  { get => _rigModel; set => _rigModel = value > 0 ? value : 1; }

    /// <summary>Verouderd: string-alias voor RigModel ("Auto" → model 1). Blijft voor appsettings.json compat.</summary>
    public string Rig
    {
        get => _rigModel.ToString();
        set
        {
            if (int.TryParse(value?.Trim(), out int m) && m > 0)
                _rigModel = m;
            else if (value is null or "Auto")
                _rigModel = 1;
        }
    }

    // Alleen Windows "com3" -> "COM3"; Linux paden (/dev/ttyUSB0) zijn hoofdlettergevoelig
    public string SerialPort
    {
        get => _serPort;
        set
        {
            var v = value?.Trim() ?? "";
            _serPort = v.StartsWith("com", StringComparison.OrdinalIgnoreCase) && !v.Contains('/')
                ? v.ToUpperInvariant() : v;
        }
    }
    public int    BaudRate   { get => _baudRate; set => _baudRate = value > 0 ? value : 9600; }

    /// <summary>rigctld --vfo: VFO B uitlezen zonder dat de radio wisselt. Niet voor FT-817/857/897.</summary>
    public bool   VfoMode   { get; set; }

    /// <summary>Hamlib cache in ms (null = niet wijzigen, default 100 ms voor vloeiend draaien).</summary>
    public int?   CacheMs   { get; set; } = null;

    /// <summary>Cache vanzelf verhogen als de radio het tempo niet bijhoudt.</summary>
    public bool   AdaptiveCache { get; set; } = true;

    /// <summary>Pad naar rigctld.exe (null = auto-detect: hamlib/ submap → env → PATH).</summary>
    public string? RigctldPath { get; set; }

    /// <summary>Zet de huidige instellingen om naar een RigConnectionSettings voor RigController.ConnectAsync.</summary>
    public RigConnectionSettings ToConnection() => new()
    {
        Model       = _rigModel,
        SerialPort  = string.IsNullOrWhiteSpace(_serPort) ? null : _serPort,
        Baud        = _baudRate > 0 ? _baudRate : null,
        TcpPort     = _port,
        VfoMode     = VfoMode,
        CacheMs     = CacheMs,
        AdaptiveCache = AdaptiveCache,
        RigctldPath = RigctldPath,
    };

    // ── Bekende Hamlib rig-modellen voor de settings-dropdown ──────────────────
    public static readonly IReadOnlyList<(int Model, string Name)> KnownRigs =
    [
        (1,    "Dummy / Test (geen radio)"),
        // ── Yaesu ──────────────────────────────────────────────────────────
        (120,  "Yaesu FT-817"),
        (122,  "Yaesu FT-847"),
        (127,  "Yaesu FT-857"),
        (1023, "Yaesu FT-897"),
        (1043, "Yaesu FT-897D"),
        (129,  "Yaesu FT-100"),
        (1033, "Yaesu FT-950"),
        (1035, "Yaesu FT-2000"),
        (1038, "Yaesu FT-5000"),
        (1039, "Yaesu FT-9000"),
        (1041, "Yaesu FTDX-1200"),
        (1053, "Yaesu FTDX-3000"),   // correcte Hamlib model (was foutief 1043 = FT-897D)
        (1044, "Yaesu FTDX-5000"),
        (1051, "Yaesu FT-991"),
        (1057, "Yaesu FT-DX10"),
        (1061, "Yaesu FT-DX101D"),
        (1062, "Yaesu FT-DX101MP"),
        // ── Icom ───────────────────────────────────────────────────────────
        (370,  "Icom IC-7100"),
        (371,  "Icom IC-7200"),
        (373,  "Icom IC-7300"),
        (374,  "Icom IC-7600"),
        (375,  "Icom IC-7700"),
        (376,  "Icom IC-7610"),
        (377,  "Icom IC-9700"),
        (378,  "Icom IC-705"),
        // ── Kenwood ────────────────────────────────────────────────────────
        (3084, "Kenwood TS-2000"),
        (3085, "Kenwood TS-480"),
        (3086, "Kenwood TS-590S"),
        (3087, "Kenwood TS-590SG"),
        (3089, "Kenwood TS-990S"),
        (3090, "Kenwood TS-890S"),
        // ── Elecraft ───────────────────────────────────────────────────────
        (3001, "Elecraft K3"),
        (3002, "Elecraft KX3"),
        (3004, "Elecraft K4"),
        // ── FlexRadio ──────────────────────────────────────────────────────
        (2014, "FlexRadio 6300"),
        (2015, "FlexRadio 6400"),
        (2016, "FlexRadio 6500"),
        (2017, "FlexRadio 6600"),
        (2018, "FlexRadio 6700"),
    ];

    public static readonly int[] KnownBaudRates = [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200];
}
