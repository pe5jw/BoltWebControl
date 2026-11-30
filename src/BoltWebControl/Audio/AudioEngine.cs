using System.Threading.Channels;
using Concentus;
using Hexa.NET.MiniAudio;

namespace BoltWebControl.Audio;

public enum AudioCodec { Ulaw, Opus }

/// <summary>Eén verbonden browser. <see cref="Outgoing"/> bevat klare frames voor de websocket.</summary>
public sealed class AudioClient
{
    public AudioClient(int id, AudioCodec codec)
    {
        Id = id;
        Codec = codec;
    }

    public int Id { get; }

    /// <summary>Codec waarin deze browser de RX-audio ontvangt.</summary>
    public AudioCodec Codec { get; }

    /// <summary>Opus-decoder voor de microfoon van deze browser (aangemaakt bij het eerste Opus-frame).</summary>
    public IOpusDecoder? Decoder { get; set; }

    // Begrensd; bij een trage verbinding vallen de oudste frames weg i.p.v. dat de vertraging oploopt
    public Channel<byte[]> Outgoing { get; } = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(25)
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
///  RX: soundcard → 20 ms frames → (µ-law | Opus, per browser) → websocket
///  TX: microfoon van één browser tegelijk → soundcard-uitgang (naar de radio)
///
/// Frame-formaat (beide kanten, binair): [type][payload]
///   0x01 = µ-law, 320 bytes (20 ms, 16 kHz mono)      0x02 = één Opus-pakket (20 ms)
/// </summary>
public sealed class AudioEngine : IDisposable
{
    public const byte FrameUlaw = 0x01;
    public const byte FrameOpus = 0x02;
    private const long TxOwnerTimeoutMs = 1000;

    private readonly AudioDeviceService _devices;
    private readonly AudioSettings _settings;
    private readonly ILogger<AudioEngine> _log;
    private readonly object _lock = new();
    private readonly List<AudioClient> _clients = new();

    private volatile AudioClient[] _snapshot = Array.Empty<AudioClient>();   // voor de encode-thread (geen lock)
    private MiniAudioDevice? _dev;
    private AudioClient? _txOwner;
    private long _txLastTick;
    private int _nextId;

    // capture → 20 ms frames → encode-thread (de realtime audio thread blijft vrij van Opus-werk)
    private Channel<short[]>? _captureQueue;
    private CancellationTokenSource? _encodeCts;
    private Task? _encodeTask;
    private short[] _acc = new short[OpusConfig.FrameSamples(20)];   // alleen audio thread; grootte volgt FrameMs
    private int _accCount;

    public AudioEngine(AudioDeviceService devices, AudioSettings settings, ILogger<AudioEngine> log)
    {
        _devices = devices;
        _settings = settings;
        _log = log;
    }

    public int ClientCount => _snapshot.Length;

    /// <summary>Framegrootte van de actieve sessie (ms), zoals gemeld aan de browsers.</summary>
    public int FrameMs => _frameMs;
    private volatile int _frameMs = 10;

    /// <summary>Browser meldt zich aan. Gooit een exception met een leesbare tekst als het apparaat niet opent.</summary>
    public AudioClient Join(AudioCodec codec)
    {
        lock (_lock)
        {
            if (_dev is null) StartDevice();
            var client = new AudioClient(++_nextId, codec);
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

    /// <summary>Microfoon-audio van een browser. Alleen de browser die al zendt wordt gehoord.</summary>
    public void OnTx(AudioClient client, byte type, ReadOnlySpan<byte> payload)
    {
        var dev = _dev;
        if (dev is null || payload.Length == 0) return;

        long now = Environment.TickCount64;
        lock (_lock)
        {
            if (_txOwner is not null && _txOwner != client && now - _txLastTick < TxOwnerTimeoutMs)
                return;
            _txOwner = client;
            _txLastTick = now;
        }

        if (type == FrameUlaw)
        {
            var pcm = new short[payload.Length];
            for (int i = 0; i < pcm.Length; i++) pcm[i] = MuLaw.Decode(payload[i]);
            dev.WriteTx(pcm);
        }
        else if (type == FrameOpus)
        {
            var decoder = client.Decoder ??= OpusConfig.CreateDecoder();
            var pcm = new short[960];   // ruimte voor tot 60 ms
            int n;
            try
            {
                n = decoder.Decode(payload, pcm, pcm.Length, false);
            }
            catch (Exception ex)
            {
                _log.LogDebug("Opus-pakket van browser {id} onleesbaar: {m}", client.Id, ex.Message);
                return;
            }
            if (n > 0) dev.WriteTx(pcm.AsSpan(0, n));
        }
    }

    /// <summary>Browser is klaar met zenden: buffer leegmaken zodat er niets meer nagalmt.</summary>
    public void TxStop(AudioClient client)
    {
        client.Decoder?.ResetState();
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

        int frameMs = AudioSettings.NormalizeFrameMs(_settings.FrameMs);
        int frameSamples = OpusConfig.FrameSamples(frameMs);
        var encoder = OpusConfig.CreateEncoder();
        var queue = Channel.CreateBounded<short[]>(new BoundedChannelOptions(10)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true,
        });

        var dev = new MiniAudioDevice(frameSamples);
        dev.OnCaptureFrame += OnCapture;
        _acc = new short[frameSamples];
        _accCount = 0;
        _captureQueue = queue;
        try
        {
            dev.Start(capture, playback);
        }
        catch
        {
            _captureQueue = null;
            dev.OnCaptureFrame -= OnCapture;
            dev.Dispose();
            throw;
        }

        var cts = new CancellationTokenSource();
        _encodeCts = cts;
        _encodeTask = Task.Run(() => EncodeLoopAsync(queue.Reader, encoder, cts.Token));
        _frameMs = frameMs;
        _dev = dev;

        _log.LogInformation("Audio gestart (ingang: {i}, uitgang: {o}, frame {f} ms)",
            string.IsNullOrEmpty(_settings.InputId) ? "standaard" : _settings.InputId,
            string.IsNullOrEmpty(_settings.OutputId) ? "standaard" : _settings.OutputId, frameMs);
    }

    private void StopDevice()
    {
        var dev = _dev;
        _dev = null;
        _txOwner = null;
        if (dev is null) return;

        dev.OnCaptureFrame -= OnCapture;
        dev.Dispose();                       // wacht tot de audio thread klaar is

        _captureQueue?.Writer.TryComplete();
        _captureQueue = null;
        _encodeCts?.Cancel();
        try { _encodeTask?.Wait(1000); } catch (Exception) { }
        _encodeCts?.Dispose();
        _encodeCts = null;
        _encodeTask = null;
        _log.LogInformation("Audio gestopt");
    }

    private MaDeviceId? Resolve(bool capture, string id, string label)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        if (_devices.TryResolve(capture, id, out var device)) return device;
        throw new InvalidOperationException($"{label} niet gevonden (kaart losgekoppeld?). Kies opnieuw bij Instellingen.");
    }

    /// <summary>Audio thread: alleen samples bij elkaar rapen tot 20 ms en doorgeven. Geen encoding, nooit blokkeren.</summary>
    private void OnCapture(short[] pcm)
    {
        var queue = _captureQueue;
        if (queue is null || _snapshot.Length == 0)
        {
            _accCount = 0;
            return;
        }

        int i = 0;
        while (i < pcm.Length)
        {
            int n = Math.Min(pcm.Length - i, _acc.Length - _accCount);
            Array.Copy(pcm, i, _acc, _accCount, n);
            _accCount += n;
            i += n;
            if (_accCount == _acc.Length)
            {
                queue.Writer.TryWrite((short[])_acc.Clone());
                _accCount = 0;
            }
        }
    }

    /// <summary>Encode-thread: per frame hoogstens één keer µ-law en één keer Opus, ongeacht het aantal browsers.</summary>
    private async Task EncodeLoopAsync(ChannelReader<short[]> reader, IOpusEncoder encoder, CancellationToken ct)
    {
        var opusBuf = new byte[OpusConfig.MaxPacketBytes];
        try
        {
            await foreach (var pcm in reader.ReadAllAsync(ct))
            {
                var clients = _snapshot;
                if (clients.Length == 0) continue;

                byte[]? ulaw = null;
                byte[]? opus = null;
                foreach (var c in clients)
                {
                    byte[] frame;
                    if (c.Codec == AudioCodec.Opus)
                    {
                        if (opus is null)
                        {
                            int n = encoder.Encode(pcm, pcm.Length, opusBuf, opusBuf.Length);
                            opus = new byte[n + 1];
                            opus[0] = FrameOpus;
                            Buffer.BlockCopy(opusBuf, 0, opus, 1, n);
                        }
                        frame = opus;
                    }
                    else
                    {
                        if (ulaw is null)
                        {
                            ulaw = new byte[pcm.Length + 1];
                            ulaw[0] = FrameUlaw;
                            for (int i = 0; i < pcm.Length; i++) ulaw[i + 1] = MuLaw.Encode(pcm[i]);
                        }
                        frame = ulaw;
                    }
                    c.Outgoing.Writer.TryWrite(frame);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _log.LogWarning("Audio-encoder gestopt: {m}", ex.Message);
        }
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
