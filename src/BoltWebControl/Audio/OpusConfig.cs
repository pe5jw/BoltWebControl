using Concentus;
using Concentus.Enums;

namespace BoltWebControl.Audio;

/// <summary>Opus-instellingen: 16 kHz mono spraak, 20 ms frames (320 samples), 24 kbps.</summary>
public static class OpusConfig
{
    public const int FrameSamples = 320;   // 20 ms @ 16 kHz
    public const int Bitrate = 24000;
    public const int MaxPacketBytes = 1275;

    public static IOpusEncoder CreateEncoder()
    {
        var enc = OpusCodecFactory.CreateEncoder(MiniAudioDevice.SampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP, null);
        enc.Bitrate = Bitrate;
        enc.UseVBR = true;
        enc.UseDTX = false;            // geen onderbrekingen in stilte: de browser leest dat als underrun
        enc.UseInbandFEC = false;      // TCP verliest geen pakketten
        enc.Complexity = 5;
        enc.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;
        return enc;
    }

    public static IOpusDecoder CreateDecoder() =>
        OpusCodecFactory.CreateDecoder(MiniAudioDevice.SampleRate, 1, null);
}
