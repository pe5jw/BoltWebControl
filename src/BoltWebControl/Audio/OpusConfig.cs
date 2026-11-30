using Concentus;
using Concentus.Enums;

namespace BoltWebControl.Audio;

/// <summary>Opus-instellingen: 16 kHz mono spraak, 24 kbps. Framegrootte (5/10/20 ms) komt uit AudioSettings.</summary>
public static class OpusConfig
{
    public static int FrameSamples(int frameMs) => MiniAudioDevice.SampleRate * frameMs / 1000;   // 5/10/20 ms → 80/160/320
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
