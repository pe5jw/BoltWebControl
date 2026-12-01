using System.Runtime.InteropServices;
using Hexa.NET.MiniAudio;

namespace BoltWebControl.Audio;

/// <summary>
/// Eén miniaudio duplex-apparaat: 16 kHz mono 16-bit.
///  • capture (radio-uitgang → server): <see cref="OnCaptureFrame"/> per periode (5/10/20 ms)
///  • playback (server → radio-ingang): <see cref="WriteTx"/> vult een begrensde buffer
/// miniaudio resamplet zelf naar 16 kHz (met filter), dus geen eigen decimatie nodig.
/// De callback loopt op een realtime thread: geen locks, geen exceptions naar buiten.
/// </summary>
public sealed unsafe class MiniAudioDevice : IDisposable
{
    public const int SampleRate      = 16000;
    public const int Channels        = 1;
    private const int ExtraTxBuffered = SampleRate / 10;     // 100 ms boven de opbouw: daarna oudste audio laten vallen

    /// <summary>PCM van de radio (RX), aangeroepen op de audio thread.</summary>
    public event Action<short[]>? OnCaptureFrame;

    private readonly int _framesPerPeriod;
    private readonly int _maxTxBuffered;
    private readonly PcmRingBuffer _txRing;
    private MaDevice* _device;   // native geheugen: miniaudio bewaart pointers naar de struct, de GC mag hem niet verplaatsen
    private GCHandle _selfHandle;
    private bool _started;
    private bool _disposed;

    /// <param name="framesPerPeriod">Samples per periode: 80 / 160 / 320 (5 / 10 / 20 ms)</param>
    public MiniAudioDevice(int framesPerPeriod)
    {
        _framesPerPeriod = framesPerPeriod;
        int prime = Math.Max(framesPerPeriod * 2, SampleRate / 100);   // 2 frames, minimaal 10 ms opbouw
        _maxTxBuffered = prime + ExtraTxBuffered;
        _txRing = new PcmRingBuffer(SampleRate, prime);
    }

    public void WriteTx(ReadOnlySpan<short> pcm) => _txRing.Write(pcm, _maxTxBuffered);
    public void ClearTx() => _txRing.Clear();

    /// <param name="capture">Ingang (null = systeemstandaard)</param>
    /// <param name="playback">Uitgang (null = systeemstandaard)</param>
    public void Start(MaDeviceId? capture, MaDeviceId? playback)
    {
        _selfHandle = GCHandle.Alloc(this);
        _device = (MaDevice*)NativeMemory.AllocZeroed((nuint)Math.Max(sizeof(MaDevice), 1 << 16));

        var cfg = MiniAudio.DeviceConfigInit(MaDeviceType.Duplex);
        cfg.Capture.Format     = MaFormat.S16;
        cfg.Capture.Channels   = Channels;
        cfg.Playback.Format    = MaFormat.S16;
        cfg.Playback.Channels  = Channels;
        cfg.SampleRate         = SampleRate;
        cfg.PeriodSizeInFrames = (uint)_framesPerPeriod;
        cfg.Periods            = _framesPerPeriod < 160 ? 3u : 2u;   // kleine apparaatbuffer; bij haperen groter kiezen
        cfg.DataCallback = (void*)(delegate* unmanaged<MaDevice*, void*, void*, uint, void>)&DataCallback;
        cfg.PUserData = (void*)GCHandle.ToIntPtr(_selfHandle);

        // miniaudio kopieert de ids tijdens DeviceInit; de locals hoeven dus alleen tot daar te leven
        MaDeviceId captureId = default;
        MaDeviceId playbackId = default;
        if (capture is { } c)  { captureId = c;  cfg.Capture.PDeviceID  = &captureId; }
        if (playback is { } p) { playbackId = p; cfg.Playback.PDeviceID = &playbackId; }

        var result = MiniAudio.DeviceInit((MaContextPtr)null, in cfg, ref *_device);
        if (result != MaResult.Success)
        {
            NativeMemory.Free(_device);
            _device = null;
            if (_selfHandle.IsAllocated) _selfHandle.Free();
            throw new InvalidOperationException($"Audio-apparaat openen mislukt ({result}). Bestaat het apparaat nog, en heeft de gebruiker toegang (groep 'audio')?");
        }

        result = MiniAudio.DeviceStart(ref *_device);
        if (result != MaResult.Success)
        {
            MiniAudio.DeviceUninit(ref *_device);
            NativeMemory.Free(_device);
            _device = null;
            if (_selfHandle.IsAllocated) _selfHandle.Free();
            throw new InvalidOperationException($"Audio-apparaat starten mislukt ({result})");
        }

        _started = true;
    }

    public void Stop()
    {
        if (!_started) return;
        _started = false;
        MiniAudio.DeviceUninit(ref *_device);   // wacht tot de callback klaar is
        NativeMemory.Free(_device);
        _device = null;
        if (_selfHandle.IsAllocated) _selfHandle.Free();
    }

    [UnmanagedCallersOnly]
    private static void DataCallback(MaDevice* pDevice, void* pOutput, void* pInput, uint frameCount)
    {
        try
        {
            var handle = GCHandle.FromIntPtr((IntPtr)pDevice->PUserData);
            if (handle.Target is not MiniAudioDevice self) return;

            int samples = (int)frameCount * Channels;

            if (pInput != null)
            {
                var captured = new short[samples];
                new ReadOnlySpan<short>(pInput, samples).CopyTo(captured);
                self.OnCaptureFrame?.Invoke(captured);
            }

            if (pOutput != null)
                self._txRing.Read(new Span<short>(pOutput, samples));
        }
        catch
        {
            // een exception in een native callback zou het hele proces neerhalen
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
