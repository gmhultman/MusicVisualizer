using System.Diagnostics;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MusicVisualizer.TvBridge;

/// <summary>
/// Captures what the default playback device plays (WASAPI loopback, like the visualizer does) and broadcasts
/// it to the TV as 16-bit stereo PCM in ~40 ms chunks.
/// <para>Each chunk is one binary WebSocket message: a 16-byte header — type (1 = audio), channel count, two
/// reserved bytes, sample rate (uint32), capture time in ms (float64) — then interleaved int16 samples,
/// all little-endian.</para>
/// <para>Windows sends no loopback data while nothing is playing, so the stream simply pauses; the page copes.</para>
/// </summary>
public sealed class LoopbackStreamer : IDisposable
{
    public const int HeaderBytes = 16;
    private const int Channels = 2;

    private readonly ClientHub _hub;
    private readonly object _lock = new();
    private WasapiLoopbackCapture? _capture;
    private short[] _pending = [];
    private int _pendingFrames, _chunkFrames;
    private int _sampleRate = 48000;
    private float _peak;
    private long _bytesSent;
    private bool _stopping;

    public LoopbackStreamer(ClientHub hub) => _hub = hub;

    public string DeviceName { get; private set; } = "";

    /// <summary>The capture's sample rate (usually 48000).</summary>
    public int SampleRate => _sampleRate;

    /// <summary>Also receives every captured sample (16-bit stereo), for the video's soundtrack.</summary>
    public AudioRing? Tap { get; set; }
    private short[] _tapBuffer = [];
    public string FormatText { get; private set; } = "";

    /// <summary>Sent to each TV when it connects.</summary>
    public string HelloJson => JsonSerializer.Serialize(new { type = "hello", version = 1, sampleRate = _sampleRate, channels = Channels });

    public void Start()
    {
        lock (_lock)
        {
            _stopping = false;
            using var enumerator = new MMDeviceEnumerator();
            var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            DeviceName = device.FriendlyName;
            _capture = new WasapiLoopbackCapture(device);
            var f = _capture.WaveFormat;
            _sampleRate = f.SampleRate;
            FormatText = $"{f.SampleRate} Hz, {f.Channels} ch, {f.BitsPerSample}-bit {f.Encoding}";
            _chunkFrames = f.SampleRate / 25; // 40 ms
            _pending = new short[_chunkFrames * Channels];
            _pendingFrames = 0;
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

    /// <summary>The device went away (headphones unplugged, output switched): start again on the new default.</summary>
    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        var old = sender as WasapiLoopbackCapture;
        old?.Dispose();
        if (_stopping) return;
        Task.Delay(1000).ContinueWith(_ =>
        {
            try { Start(); Console.WriteLine($"\n  Now capturing: {DeviceName}"); }
            catch (Exception ex) { Console.WriteLine($"\n  Couldn't restart capture: {ex.Message}"); }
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
        var tap = Tap;
        if (tap != null && _tapBuffer.Length < frames * 2) _tapBuffer = new short[frames * 2];

        for (int i = 0; i < frames; i++)
        {
            int o = i * frameBytes;
            float l = Sample(span, o, bytesPerSample, isFloat);
            float r = f.Channels > 1 ? Sample(span, o + bytesPerSample, bytesPerSample, isFloat) : l;
            _peak = MathF.Max(_peak, MathF.Max(MathF.Abs(l), MathF.Abs(r)));
            short sl = ToShort(l), sr = ToShort(r);
            if (tap != null) { _tapBuffer[i * 2] = sl; _tapBuffer[i * 2 + 1] = sr; }
            _pending[_pendingFrames * 2] = sl;
            _pending[_pendingFrames * 2 + 1] = sr;
            if (++_pendingFrames == _chunkFrames) Flush();
        }
        tap?.Write(_tapBuffer.AsSpan(0, frames * 2));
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

    private void Flush()
    {
        int sampleBytes = _pendingFrames * Channels * 2;
        var msg = new byte[HeaderBytes + sampleBytes];
        msg[0] = 1; // audio
        msg[1] = Channels;
        BitConverter.TryWriteBytes(msg.AsSpan(4), (uint)_sampleRate);
        BitConverter.TryWriteBytes(msg.AsSpan(8), BridgeClock.Ms);
        Buffer.BlockCopy(_pending, 0, msg, HeaderBytes, sampleBytes);
        _pendingFrames = 0;
        if (_hub.Broadcast(msg) > 0) Interlocked.Add(ref _bytesSent, msg.Length);
    }

    /// <summary>Loudest sample since the last call, in dB (-100 when silent): shows whether sound reaches the bridge.</summary>
    public double TakePeakDb()
    {
        float p = _peak;
        _peak = 0;
        return p <= 0.00001f ? -100 : 20 * Math.Log10(p);
    }

    /// <summary>Kilobits per second sent to TVs since the last call (call once a second).</summary>
    public double KbpsLastSecond() => Interlocked.Exchange(ref _bytesSent, 0) * 8 / 1000.0;

    public void Dispose()
    {
        Stop();
        _capture?.Dispose();
    }
}
