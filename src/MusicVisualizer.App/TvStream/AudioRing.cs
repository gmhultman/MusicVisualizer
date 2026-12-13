namespace MusicVisualizer.TvStream;

/// <summary>
/// A small buffer between the audio capture (which delivers ~10 ms at a time, at the sound card's pace) and the
/// video encoder (which takes exactly one frame's worth per video frame, at the bridge clock's pace). It pads
/// with silence when it runs short (nothing is playing: Windows sends no data then) and drops the excess when
/// it fills up (the two clocks drift apart slowly), so the soundtrack stays continuous and in step.
/// </summary>
public sealed class AudioRing
{
    private readonly short[] _buf;
    private readonly int _keepMax, _keepAfterTrim, _prime;
    private bool _primed;

    /// <summary>Times it ran dry while sound was flowing (silence padded in), and times it overflowed (sound skipped).</summary>
    public int Underruns => _underruns;
    public int Trims => _trims;
    private int _underruns, _trims;
    private int _start, _count; // in samples (2 per stereo frame)
    private readonly object _lock = new();

    /// <param name="sampleRate">Frames per second of the 16-bit stereo audio written to it.</param>
    public AudioRing(int sampleRate)
    {
        _buf = new short[sampleRate * 2 * 2];      // 2 s of stereo
        _keepMax = sampleRate * 2 / 4;             // more than 250 ms waiting: too much delay...
        _keepAfterTrim = sampleRate * 2 * 8 / 100; // ...cut back to 80 ms
        _prime = sampleRate * 2 * 6 / 100;         // start (or restart after running dry) with 60 ms in hand
    }

    public void Write(ReadOnlySpan<short> samples)
    {
        lock (_lock)
        {
            foreach (var v in samples)
            {
                if (_count == _buf.Length) { _start = (_start + 1) % _buf.Length; _count--; }
                _buf[(_start + _count) % _buf.Length] = v;
                _count++;
            }
            if (_count > _keepMax)
            {
                int drop = (_count - _keepAfterTrim) & ~1; // whole stereo frames
                _trims++;
                _start = (_start + drop) % _buf.Length;
                _count -= drop;
            }
        }
    }

    /// <summary>
    /// Fills <paramref name="dest"/> completely: buffered audio first, silence for any shortfall. After running
    /// dry it waits for a 60 ms cushion before playing again, so the capture's 10 ms bursts never leave gaps.
    /// </summary>
    public void Read(Span<short> dest)
    {
        lock (_lock)
        {
            if (!_primed)
            {
                if (_count < _prime + dest.Length) { dest.Clear(); return; }
                _primed = true;
            }
            int n = Math.Min(dest.Length, _count);
            if (n < dest.Length)
            {
                _primed = false; // ran dry
                if (n > 0) _underruns++; // mid-stream (n == 0 is just the music having stopped)
            }
            for (int i = 0; i < n; i++) dest[i] = _buf[(_start + i) % _buf.Length];
            _start = (_start + n) % _buf.Length;
            _count -= n;
            dest[n..].Clear();
        }
    }
}
