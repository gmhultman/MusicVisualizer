using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MusicVisualizer.TvStream;

/// <summary>
/// Captures what the PC plays (WASAPI loopback on the default playback device, like the visualizer does) as
/// 16-bit stereo and feeds it to an <see cref="AudioRing"/>, which the video's soundtrack is taken from. Follows
/// the default device: when it goes away (headphones unplugged, output switched) it starts again on the new one.
/// Windows sends no loopback data while nothing is playing; the ring pads with silence then.
/// </summary>
public sealed class SoundCapture : IDisposable
{
    private readonly AudioRing _ring;
    private readonly object _lock = new();
    private WasapiLoopbackCapture? _capture;
    private short[] _buffer = [];
    private bool _stopping;

    /// <param name="ring">Receives the samples; create it with <see cref="DefaultSampleRate"/> or the device's rate.</param>
    public SoundCapture(AudioRing ring) => _ring = ring;

    /// <summary>The default device's mix rate, read without starting a capture (usually 48000).</summary>
    public static int DefaultSampleRate()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return device.AudioClient.MixFormat.SampleRate;
        }
        catch { return 48000; }
    }

    public void Start()
    {
        lock (_lock)
        {
            _stopping = false;
            using var enumerator = new MMDeviceEnumerator();
            var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            _capture = new WasapiLoopbackCapture(device);
            _capture.DataAvailable += OnData;
            _capture.RecordingStopped += OnStopped;
            _capture.StartRecording();
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _stopping = true;
            _capture?.StopRecording();
        }
    }

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        (sender as WasapiLoopbackCapture)?.Dispose();
        if (_stopping) return;
        // The device went away: start again on the new default.
        Task.Delay(1000).ContinueWith(_ =>
        {
            try { if (!_stopping) Start(); } catch { /* no device right now: stay silent */ }
        });
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        var f = ((WasapiLoopbackCapture)sender!).WaveFormat;
        int bytesPerSample = f.BitsPerSample / 8;
        int frameBytes = bytesPerSample * f.Channels;
        int frames = e.BytesRecorded / frameBytes;
        bool isFloat = f.Encoding == WaveFormatEncoding.IeeeFloat || (f.Encoding == WaveFormatEncoding.Extensible && f.BitsPerSample == 32);
        var span = e.Buffer.AsSpan(0, e.BytesRecorded);
        if (_buffer.Length < frames * 2) _buffer = new short[frames * 2];

        for (int i = 0; i < frames; i++)
        {
            int o = i * frameBytes;
            float l = Sample(span, o, bytesPerSample, isFloat);
            float r = f.Channels > 1 ? Sample(span, o + bytesPerSample, bytesPerSample, isFloat) : l;
            _buffer[i * 2] = ToShort(l);
            _buffer[i * 2 + 1] = ToShort(r);
        }
        _ring.Write(_buffer.AsSpan(0, frames * 2));
    }

    private static float Sample(ReadOnlySpan<byte> s, int o, int bytes, bool isFloat) => bytes switch
    {
        4 when isFloat => BitConverter.ToSingle(s.Slice(o, 4)),
        4 => BitConverter.ToInt32(s.Slice(o, 4)) / 2147483648f,
        3 => ((s[o] << 8) | (s[o + 1] << 16) | (s[o + 2] << 24)) / 2147483648f,
        2 => BitConverter.ToInt16(s.Slice(o, 2)) / 32768f,
        _ => 0f,
    };

    private static short ToShort(float v) => (short)Math.Clamp((int)MathF.Round(v * 32767f), short.MinValue, short.MaxValue);

    public void Dispose()
    {
        Stop();
        _capture?.Dispose();
    }
}
