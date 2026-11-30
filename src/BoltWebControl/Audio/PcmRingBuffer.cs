namespace BoltWebControl.Audio;

/// <summary>
/// Single-producer / single-consumer ring buffer voor PCM (16-bit mono).
///  • Write: websocket thread (microfoon van de browser)
///  • Read:  realtime audio thread (miniaudio callback)
/// Het afspelen start pas als er <see cref="PrimeSamples"/> klaarstaan (kleine jitterbuffer) en
/// begint opnieuw na een underrun. De buffer is begrensd, zodat de vertraging nooit oploopt.
/// </summary>
public sealed class PcmRingBuffer
{
    private readonly short[] _buf;
    private int _write;          // alleen door de producer geschreven
    private int _read;           // alleen door de consumer geschreven
    private volatile bool _clearRequested;
    private bool _primed;        // alleen consumer

    public PcmRingBuffer(int capacity, int primeSamples)
    {
        _buf = new short[capacity + 1];
        PrimeSamples = primeSamples;
    }

    public int PrimeSamples { get; }

    /// <summary>Schrijft samples; wat niet past binnen <paramref name="maxBuffered"/> valt weg. Geeft het aantal geschreven samples.</summary>
    public int Write(ReadOnlySpan<short> samples, int maxBuffered)
    {
        int w = _write;
        int r = Volatile.Read(ref _read);
        int used = (w - r + _buf.Length) % _buf.Length;
        int room = Math.Min(_buf.Length - 1 - used, Math.Max(0, maxBuffered - used));
        int n = Math.Min(room, samples.Length);
        for (int i = 0; i < n; i++)
        {
            _buf[w] = samples[i];
            w = (w + 1) % _buf.Length;
        }
        Volatile.Write(ref _write, w);
        return n;
    }

    /// <summary>Vult <paramref name="output"/>; stilte bij te weinig data.</summary>
    public void Read(Span<short> output)
    {
        if (_clearRequested)
        {
            _clearRequested = false;
            Volatile.Write(ref _read, Volatile.Read(ref _write));
            _primed = false;
        }

        int w = Volatile.Read(ref _write);
        int r = _read;
        int available = (w - r + _buf.Length) % _buf.Length;

        if (!_primed)
        {
            if (available >= PrimeSamples) _primed = true;
            else { output.Clear(); return; }
        }

        int n = Math.Min(available, output.Length);
        for (int i = 0; i < n; i++)
        {
            output[i] = _buf[r];
            r = (r + 1) % _buf.Length;
        }
        for (int i = n; i < output.Length; i++) output[i] = 0;

        if (n < output.Length) _primed = false; // underrun: eerst weer opbouwen
        Volatile.Write(ref _read, r);
    }

    /// <summary>Gooit alles weg (aan het einde van een zendbeurt). Wordt door de audio thread uitgevoerd.</summary>
    public void Clear() => _clearRequested = true;
}
