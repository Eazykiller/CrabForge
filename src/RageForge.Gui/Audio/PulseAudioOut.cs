/* RAGEFORGE - PulseAudio / PipeWire output (Linux) */

using System.Runtime.InteropServices;
using System.Threading;
using NAudio.Wave;

namespace RageForge.Gui.Audio;

/// <summary>
/// Minimal <see cref="IWavePlayer"/> on top of libpulse-simple. Works with
/// PulseAudio and with PipeWire through pipewire-pulse, which covers every
/// mainstream Linux desktop. Used instead of NAudio's WinMM output off Windows.
/// </summary>
public sealed class PulseAudioOut : IWavePlayer
{
    private const string Lib = "libpulse-simple.so.0";

    private const int PA_STREAM_PLAYBACK = 1;
    private const int PA_SAMPLE_S16LE = 3;
    private const int PA_SAMPLE_FLOAT32LE = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct PaSampleSpec
    {
        public int Format;
        public uint Rate;
        public byte Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaBufferAttr
    {
        public uint MaxLength;
        public uint TLength;
        public uint PreBuf;
        public uint MinReq;
        public uint FragSize;
    }

    [DllImport(Lib)]
    private static extern nint pa_simple_new(string? server, string name, int dir, string? dev,
        string streamName, ref PaSampleSpec ss, nint map, ref PaBufferAttr attr, out int error);

    [DllImport(Lib)]
    private static extern unsafe int pa_simple_write(nint s, byte* data, nuint bytes, out int error);

    [DllImport(Lib)]
    private static extern int pa_simple_drain(nint s, out int error);

    [DllImport(Lib)]
    private static extern int pa_simple_flush(nint s, out int error);

    [DllImport(Lib)]
    private static extern void pa_simple_free(nint s);

    private readonly int _latencyMs;
    private IWaveProvider? _source;
    private Thread? _thread;
    private volatile bool _stopRequested;
    private volatile bool _paused;
    private volatile PlaybackState _state = PlaybackState.Stopped;

    public PulseAudioOut(int desiredLatencyMs = 100) => _latencyMs = Math.Max(20, desiredLatencyMs);

    public event EventHandler<StoppedEventArgs>? PlaybackStopped;

    public PlaybackState PlaybackState => _state;

    public float Volume { get; set; } = 1f;

    public WaveFormat OutputWaveFormat => _source?.WaveFormat ?? new WaveFormat();

    public void Init(IWaveProvider waveProvider)
    {
        var fmt = waveProvider.WaveFormat;
        bool ok = (fmt.Encoding == WaveFormatEncoding.IeeeFloat && fmt.BitsPerSample == 32)
               || (fmt.Encoding == WaveFormatEncoding.Pcm && fmt.BitsPerSample == 16);
        _source = ok ? waveProvider : new NAudio.Wave.SampleProviders.SampleToWaveProvider(waveProvider.ToSampleProvider());
    }

    public void Play()
    {
        if (_source is null) throw new InvalidOperationException("Init must be called first.");
        if (_state == PlaybackState.Paused)
        {
            _paused = false;
            _state = PlaybackState.Playing;
            return;
        }
        if (_thread is not null) return;
        _stopRequested = false;
        _state = PlaybackState.Playing;
        _thread = new Thread(Pump) { IsBackground = true, Name = "CrabForge.PulseAudioOut" };
        _thread.Start();
    }

    public void Pause()
    {
        if (_state != PlaybackState.Playing) return;
        _paused = true;
        _state = PlaybackState.Paused;
    }

    public void Stop()
    {
        _stopRequested = true;
        _paused = false;
        var t = _thread;
        if (t is not null && t != Thread.CurrentThread)
            t.Join(2000);
    }

    private unsafe void Pump()
    {
        Exception? failure = null;
        nint pa = 0;
        try
        {
            var src = _source!;
            var fmt = src.WaveFormat;
            var spec = new PaSampleSpec
            {
                Format = fmt.Encoding == WaveFormatEncoding.IeeeFloat ? PA_SAMPLE_FLOAT32LE : PA_SAMPLE_S16LE,
                Rate = (uint)fmt.SampleRate,
                Channels = (byte)fmt.Channels,
            };
            uint target = (uint)(fmt.AverageBytesPerSecond * _latencyMs / 1000);
            target -= target % (uint)fmt.BlockAlign;
            var attr = new PaBufferAttr
            {
                MaxLength = uint.MaxValue,
                TLength = target,
                PreBuf = uint.MaxValue,
                MinReq = uint.MaxValue,
                FragSize = uint.MaxValue,
            };
            pa = pa_simple_new(null, "CrabForge", PA_STREAM_PLAYBACK, null, "Preview", ref spec, 0, ref attr, out int err);
            if (pa == 0)
                throw new InvalidOperationException($"PulseAudio connection failed (error {err}).");

            // Small chunks so Stop and volume changes take effect quickly.
            int chunk = Math.Max(fmt.BlockAlign, (fmt.AverageBytesPerSecond / 50) / fmt.BlockAlign * fmt.BlockAlign);
            var buf = new byte[chunk];
            var silence = new byte[chunk];
            bool finished = false;
            while (!_stopRequested)
            {
                if (_paused)
                {
                    fixed (byte* p = silence)
                        pa_simple_write(pa, p, (nuint)chunk, out _);
                    continue;
                }
                int n = src.Read(buf, 0, chunk);
                if (n <= 0) { finished = true; break; }
                ApplyVolume(buf, n, fmt);
                fixed (byte* p = buf)
                {
                    if (pa_simple_write(pa, p, (nuint)n, out int werr) < 0)
                        throw new InvalidOperationException($"PulseAudio write failed (error {werr}).");
                }
            }
            if (finished && !_stopRequested)
                pa_simple_drain(pa, out _);
            else
                pa_simple_flush(pa, out _);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            failure = new InvalidOperationException("libpulse-simple.so.0 not found. Install PulseAudio or pipewire-pulse for audio playback.", ex);
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            if (pa != 0)
            {
                try { pa_simple_free(pa); } catch { }
            }
            _state = PlaybackState.Stopped;
            _thread = null;
            if (failure is not null) Console.Error.WriteLine("[audio] " + failure.Message);
            PlaybackStopped?.Invoke(this, new StoppedEventArgs(failure));
        }
    }

    private void ApplyVolume(byte[] buf, int count, WaveFormat fmt)
    {
        float v = Volume;
        if (v >= 0.9999f) return;
        if (fmt.Encoding == WaveFormatEncoding.IeeeFloat)
        {
            var span = MemoryMarshal.Cast<byte, float>(buf.AsSpan(0, count));
            for (int i = 0; i < span.Length; i++) span[i] *= v;
        }
        else
        {
            var span = MemoryMarshal.Cast<byte, short>(buf.AsSpan(0, count));
            for (int i = 0; i < span.Length; i++) span[i] = (short)(span[i] * v);
        }
    }

    public void Dispose()
    {
        Stop();
    }
}
