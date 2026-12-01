using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Hexa.NET.MiniAudio;

namespace BoltWebControl.Audio;

public record AudioDeviceInfo(string Id, string Name, bool IsDefault);

public record AudioDevices(
    IReadOnlyList<AudioDeviceInfo> Inputs,
    IReadOnlyList<AudioDeviceInfo> Outputs,
    string? Error = null);

/// <summary>
/// Lijst van audio-apparaten via miniaudio (WASAPI op Windows, ALSA/PulseAudio op Linux).
/// Het id dat de UI ziet is een hash van het volledige miniaudio device-id; de echte ids
/// worden hier bewaard zodat ze bij het openen van het apparaat weer opgezocht kunnen worden.
/// </summary>
public sealed unsafe class AudioDeviceService : IDisposable
{
    private readonly ILogger<AudioDeviceService> _log;
    private readonly object _lock = new();
    private readonly Dictionary<string, MaDeviceId> _captureIds  = new();
    private readonly Dictionary<string, MaDeviceId> _playbackIds = new();
    // miniaudio bewaart pointers naar zichzelf in de context: die mag NOOIT door de GC verplaatst worden.
    // Daarom in native geheugen, niet als veld van dit object.
    private MaContext* _ctx;
    private bool _ctxOk;
    private string? _initError;
    private bool _disposed;

    public AudioDeviceService(ILogger<AudioDeviceService> log)
    {
        _log = log;
        InitContext();
    }

    private unsafe void InitContext()
    {
        try
        {
            _ctx = (MaContext*)NativeMemory.AllocZeroed((nuint)Math.Max(sizeof(MaContext), 1 << 16));
            var result = MiniAudio.ContextInit((MaBackend*)null, 0, MaContextConfigPtr.Null, ref *_ctx);
            if (result == MaResult.Success)
            {
                _ctxOk = true;
            }
            else
            {
                NativeMemory.Free(_ctx);
                _ctx = null;
                _initError = $"Audio initialiseren mislukt ({result}). Op Linux: is libasound2 geïnstalleerd?";
                _log.LogWarning("ma_context_init mislukt: {R}", result);
            }
        }
        catch (Exception ex)
        {
            _initError = $"Audio-bibliotheek niet beschikbaar: {ex.Message}";
            _log.LogWarning("miniaudio laden mislukt: {m}", ex.Message);
        }
    }

    public unsafe AudioDevices GetDevices()
    {
        lock (_lock)
        {
            if (!_ctxOk)
                return new AudioDevices([], [], _initError ?? "Audio niet beschikbaar");

            MaDeviceInfo* pPlayback = null;
            uint playCount = 0;
            MaDeviceInfo* pCapture = null;
            uint captureCount = 0;

            MaDeviceInfo** ppPlayback = &pPlayback;
            MaDeviceInfo** ppCapture  = &pCapture;

            var result = MiniAudio.ContextGetDevices(
                ref *_ctx,
                new MaDeviceInfoPtrPtr(ppPlayback), &playCount,
                new MaDeviceInfoPtrPtr(ppCapture),  &captureCount);

            if (result != MaResult.Success)
            {
                _log.LogWarning("ma_context_get_devices mislukt ({R})", result);
                return new AudioDevices([], [], $"Apparaten ophalen mislukt ({result})");
            }

            _captureIds.Clear();
            _playbackIds.Clear();
            var inputs  = new List<AudioDeviceInfo>();
            var outputs = new List<AudioDeviceInfo>();

            for (uint i = 0; i < captureCount; i++)
            {
                MaDeviceInfo* info = pCapture + i;
                var id = MakeId(info);
                _captureIds[id] = info->Id;
                inputs.Add(new AudioDeviceInfo(id, NameFromInfo(info), info->IsDefault != 0));
            }

            for (uint i = 0; i < playCount; i++)
            {
                MaDeviceInfo* info = pPlayback + i;
                var id = MakeId(info);
                _playbackIds[id] = info->Id;
                outputs.Add(new AudioDeviceInfo(id, NameFromInfo(info), info->IsDefault != 0));
            }

            return new AudioDevices(inputs, outputs);
        }
    }

    /// <summary>Zoekt het echte miniaudio id bij een id uit <see cref="GetDevices"/>. Ververst de lijst zo nodig één keer.</summary>
    public bool TryResolve(bool capture, string? id, out MaDeviceId device)
    {
        device = default;
        if (string.IsNullOrWhiteSpace(id)) return false;

        for (int attempt = 0; attempt < 2; attempt++)
        {
            lock (_lock)
            {
                var map = capture ? _captureIds : _playbackIds;
                if (map.TryGetValue(id, out device)) return true;
            }
            if (attempt == 0) GetDevices();
        }
        return false;
    }

    // ── helpers ───────────────────────────────────────────────────────

    private static unsafe string NameFromInfo(MaDeviceInfo* info)
    {
        byte* namePtr = &info->Name_0;
        return Marshal.PtrToStringUTF8((IntPtr)namePtr) ?? "Onbekend";
    }

    /// <summary>Hash over het héle id (256 bytes). Alleen de eerste bytes gebruiken laat hw:1,0 en hw:1,1 samenvallen.</summary>
    private static unsafe string MakeId(MaDeviceInfo* info)
    {
        var bytes = new ReadOnlySpan<byte>(&info->Id, sizeof(MaDeviceId));
        return Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_lock)
        {
            if (_ctxOk)
            {
                MiniAudio.ContextUninit(ref *_ctx);
                NativeMemory.Free(_ctx);
                _ctx = null;
                _ctxOk = false;
            }
        }
    }
}
