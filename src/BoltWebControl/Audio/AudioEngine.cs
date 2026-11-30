using System.Threading.Channels;
using Hexa.NET.MiniAudio;

namespace BoltWebControl.Audio;

/// <summary>Eén verbonden browser. <see cref="Outgoing"/> bevat klare frames voor de websocket.</summary>
public sealed class AudioClient
{
    public AudioClient(int id) => Id = id;
    public int Id { get; }

    // Begrensd; bij een trage verbinding vallen de oudste frames weg i.p.v. dat de vertraging oploopt
    public Channel<byte[]> Outgoing { get; } = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(50)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
}

/// <summary>
/// Eén geluidskaart voor alle browsers. Het apparaat wordt geopend zodra de eerste browser
/// luistert en gesloten als de laatste weggaat.
///
///  RX: soundcard → µ-law → iedereen die luistert
///  TX: microfoon van één browser tegelijk → soundcard-uitgang (naar de radio)
///
/// Frame-formaat (beide kanten, binair): [0x01][µ-law bytes, 16 kHz mono].
/// </summary>
public sealed class AudioEngine : IDisposable
{
    public const byte FrameUlaw = 0x01;
    private const long TxOwnerTimeoutMs = 1000;

    private readonly AudioDeviceService _devices;
    private readonly AudioSettings _settings;
    private readonly ILogger<AudioEngine> _log;
    private readonly object _lock = new();
    private readonly List<AudioClient> _clients = new();

    private AudioClient[] _snapshot = Array.Empty<AudioClient>();   // voor de audio thread (geen lock)
    private MiniAudioDevice? _dev;
    private AudioClient? _txOwner;
    private long _txLastTick;
    private int _nextId;

    public AudioEngine(AudioDeviceService devices, AudioSettings settings, ILogger<AudioEngine> log)
    {
        _devices = devices;
        _settings = settings;
        _log = log;
    }

    public int ClientCount => _snapshot.Length;

    /// <summary>Browser meldt zich aan. Gooit een exception met een leesbare tekst als het apparaat niet opent.</summary>
    public AudioClient Join()
    {
        lock (_lock)
        {
            if (_dev is null) StartDevice();
            var client = new AudioClient(++_nextId);
            _clients.Add(client);
            _snapshot = _clients.ToArray();
            return client;
        }
    }

    public void Leave(AudioClient client)
    {
        lock (_lock)
        {
            if (!_clients.Remove(client)) return;
            _snapshot = _clients.ToArray();
            client.Outgoing.Writer.TryComplete();

            if (_txOwner == client)
            {
                _txOwner = null;
                _dev?.ClearTx();
            }
            if (_clients.Count == 0) StopDevice();
        }
    }

    /// <summary>Microfoon-audio van een browser (µ-law). Alleen de browser die al zendt wordt gehoord.</summary>
    public void OnTx(AudioClient client, ReadOnlySpan<byte> ulaw)
    {
        var dev = _dev;
        if (dev is null || ulaw.Length == 0) return;

        long now = Environment.TickCount64;
        lock (_lock)
        {
            if (_txOwner is not null && _txOwner != client && now - _txLastTick < TxOwnerTimeoutMs)
                return;
            _txOwner = client;
            _txLastTick = now;
        }

        var pcm = new short[ulaw.Length];
        for (int i = 0; i < pcm.Length; i++) pcm[i] = MuLaw.Decode(ulaw[i]);
        dev.WriteTx(pcm);
    }

    /// <summary>Browser is klaar met zenden: buffer leegmaken zodat er niets meer nagalmt.</summary>
    public void TxStop(AudioClient client)
    {
        lock (_lock)
        {
            if (_txOwner != client) return;
            _txOwner = null;
            _dev?.ClearTx();
        }
    }

    /// <summary>Opnieuw openen met de actuele instellingen. Geeft een foutmelding of null.</summary>
    public string? Restart()
    {
        lock (_lock)
        {
            if (_clients.Count == 0) return null;
            StopDevice();
            try
            {
                StartDevice();
                return null;
            }
            catch (Exception ex)
            {
                _log.LogWarning("Audio herstarten mislukt: {m}", ex.Message);
                return ex.Message;
            }
        }
    }

    // ── intern (onder _lock) ──────────────────────────────────────────

    private void StartDevice()
    {
        var capture  = Resolve(capture: true,  _settings.InputId,  "Audio-ingang");
        var playback = Resolve(capture: false, _settings.OutputId, "Audio-uitgang");

        var dev = new MiniAudioDevice();
        dev.OnCaptureFrame += OnCapture;
        try
        {
            dev.Start(capture, playback);
        }
        catch
        {
            dev.Dispose();
            throw;
        }
        _dev = dev;
        _log.LogInformation("Audio gestart (ingang: {i}, uitgang: {o})",
            string.IsNullOrEmpty(_settings.InputId) ? "standaard" : _settings.InputId,
            string.IsNullOrEmpty(_settings.OutputId) ? "standaard" : _settings.OutputId);
    }

    private void StopDevice()
    {
        var dev = _dev;
        _dev = null;
        _txOwner = null;
        if (dev is null) return;
        dev.OnCaptureFrame -= OnCapture;
        dev.Dispose();
        _log.LogInformation("Audio gestopt");
    }

    private MaDeviceId? Resolve(bool capture, string id, string label)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        if (_devices.TryResolve(capture, id, out var device)) return device;
        throw new InvalidOperationException($"{label} niet gevonden (kaart losgekoppeld?). Kies opnieuw bij Instellingen.");
    }

    /// <summary>Audio thread: encode en naar ieders wachtrij, nooit blokkeren.</summary>
    private void OnCapture(short[] pcm)
    {
        var clients = _snapshot;
        if (clients.Length == 0) return;

        var frame = new byte[pcm.Length + 1];
        frame[0] = FrameUlaw;
        for (int i = 0; i < pcm.Length; i++) frame[i + 1] = MuLaw.Encode(pcm[i]);

        foreach (var c in clients)
            c.Outgoing.Writer.TryWrite(frame);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var c in _clients) c.Outgoing.Writer.TryComplete();
            _clients.Clear();
            _snapshot = Array.Empty<AudioClient>();
            StopDevice();
        }
    }
}
