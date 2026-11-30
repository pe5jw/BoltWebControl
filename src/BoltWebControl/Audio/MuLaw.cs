namespace BoltWebControl.Audio;

/// <summary>G.711 µ-law: 16-bit PCM ↔ 8 bit. Halveert de bandbreedte t.o.v. ruwe PCM, zonder extra pakketten.</summary>
public static class MuLaw
{
    private const int Bias = 0x84;
    private const int Clip = 32635;

    public static byte Encode(short sample)
    {
        int s = sample;
        int sign = (s >> 8) & 0x80;
        if (sign != 0) s = -s;
        if (s > Clip) s = Clip;
        s += Bias;

        int exponent = 7;
        for (int mask = 0x4000; (s & mask) == 0 && exponent > 0; mask >>= 1) exponent--;

        int mantissa = (s >> (exponent + 3)) & 0x0F;
        return (byte)~(sign | (exponent << 4) | mantissa);
    }

    public static short Decode(byte encoded)
    {
        int u = ~encoded & 0xFF;
        int sign = u & 0x80;
        int exponent = (u >> 4) & 0x07;
        int mantissa = u & 0x0F;
        int s = (((mantissa << 3) + Bias) << exponent) - Bias;
        return (short)(sign != 0 ? -s : s);
    }
}
