/* RAGEFORGE - Audio Player */

using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using RageForge.Core.Audio;

namespace RageForge.Gui.Audio;

public sealed class AudioPlayer : IDisposable
{
    private readonly BlockingCollection<Action> _ops = new();
    private readonly Thread _worker;
    private volatile IWavePlayer? _out;
    private volatile WaveStream? _stream;
    private volatile VolumeSampleProvider? _volumeProvider;
    private long _startOffsetTicks;
    private long _playStartTimestamp;
    private int _isPlayingFlag;
    private float _volume = 0.8f;
    private bool _muted;
    private int _opVersion;
    private bool _disposed;

    public AudioPlayer()
    {
        _worker = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "CrabForge.AudioPlayer",
        };
        _worker.Start();
    }

    private void WorkerLoop()
    {
        foreach (var op in _ops.GetConsumingEnumerable())
        {
            try { op(); }
            catch { }
        }
    }

    public event Action? Stopped;

    public bool IsPlaying => Volatile.Read(ref _isPlayingFlag) != 0;

    public double? PlaybackPositionSeconds
    {
        get
        {
            if (Volatile.Read(ref _isPlayingFlag) == 0) return null;
            long ts = Volatile.Read(ref _playStartTimestamp);
            if (ts == 0) return null;
            double elapsed = Stopwatch.GetElapsedTime(ts).TotalSeconds;
            return TimeSpan.FromTicks(Volatile.Read(ref _startOffsetTicks)).TotalSeconds + elapsed;
        }
    }

    public TimeSpan Position
    {
        get
        {
            var s = _stream;
            if (s is null) return TimeSpan.Zero;
            try { return s.CurrentTime; }
            catch { return TimeSpan.Zero; }
        }
    }

    public TimeSpan Duration
    {
        get
        {
            var s = _stream;
            if (s is null) return TimeSpan.Zero;
            try { return s.TotalTime; }
            catch { return TimeSpan.Zero; }
        }
    }

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0f, 1f);
            if (_volumeProvider is not null)
                _volumeProvider.Volume = _muted ? 0f : _volume;
        }
    }

    public bool IsMuted
    {
        get => _muted;
        set
        {
            _muted = value;
            if (_volumeProvider is not null)
                _volumeProvider.Volume = _muted ? 0f : _volume;
        }
    }

    public void Play(DecodedAudio audio, TimeSpan? startAt = null)
    {
        if (_disposed) return;
        int ver = Interlocked.Increment(ref _opVersion);
        Enqueue(() =>
        {
            if (ver != Volatile.Read(ref _opVersion) || _disposed) return;
            StopCore();
            var bytes = MemoryMarshal.AsBytes(audio.Samples.AsSpan()).ToArray();
            if (ver != Volatile.Read(ref _opVersion) || _disposed) return;
            var fmt = new WaveFormat(audio.SampleRate, 16, audio.Channels);
            var stream = new RawSourceWaveStream(new MemoryStream(bytes), fmt);
            var startOffset = TimeSpan.Zero;
            if (startAt is { } pos && pos > TimeSpan.Zero && stream.Length > fmt.BlockAlign)
            {
                long bytePos = (long)(pos.TotalSeconds * fmt.AverageBytesPerSecond);
                bytePos -= bytePos % fmt.BlockAlign;
                stream.Position = Math.Clamp(bytePos, 0, stream.Length - fmt.BlockAlign);
                startOffset = stream.CurrentTime;
            }
            Volatile.Write(ref _startOffsetTicks, startOffset.Ticks);
            _stream = stream;
            StartOutputCore(ver);
        });
    }

    public void PlayWavBytes(byte[] wavBytes, TimeSpan? startAt = null)
    {
        if (_disposed) return;
        int ver = Interlocked.Increment(ref _opVersion);
        Enqueue(() =>
        {
            if (ver != Volatile.Read(ref _opVersion) || _disposed) return;
            StopCore();
            var reader = new WaveFileReader(new MemoryStream(wavBytes));
            var startOffset = TimeSpan.Zero;
            if (startAt is { } pos && pos > TimeSpan.Zero && pos < reader.TotalTime)
            {
                reader.CurrentTime = pos;
                startOffset = reader.CurrentTime;
            }
            Volatile.Write(ref _startOffsetTicks, startOffset.Ticks);
            _stream = reader;
            StartOutputCore(ver);
        });
    }

    private void StartOutputCore(int ver)
    {
        var stream = _stream;
        if (stream is null || ver != Volatile.Read(ref _opVersion) || _disposed) return;
        var vol = new VolumeSampleProvider(stream.ToSampleProvider())
        {
            Volume = _muted ? 0f : _volume,
        };
        var output = CreateOutput();
        output.PlaybackStopped += (sender, _) =>
        {
            if (ReferenceEquals(sender, _out))
            {
                Volatile.Write(ref _isPlayingFlag, 0);
                Stopped?.Invoke();
            }
        };
        output.Init(vol);
        if (ver != Volatile.Read(ref _opVersion) || _disposed)
        {
            try { output.Dispose(); } catch { }
            return;
        }
        _volumeProvider = vol;
        _out = output;
        Volatile.Write(ref _playStartTimestamp, Stopwatch.GetTimestamp());
        Volatile.Write(ref _isPlayingFlag, 1);
        output.Play();
    }

    // WinMM on Windows, PulseAudio/PipeWire everywhere else.
    private static IWavePlayer CreateOutput() =>
        OperatingSystem.IsWindows() ? CreateWinMmOutput() : new PulseAudioOut(100);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static IWavePlayer CreateWinMmOutput() => new WaveOutEvent { DesiredLatency = 100 };

    public void Stop()
    {
        Interlocked.Increment(ref _opVersion);
        Volatile.Write(ref _isPlayingFlag, 0);
        Volatile.Write(ref _playStartTimestamp, 0);
        Enqueue(StopCore);
    }

    private void StopCore()
    {
        Volatile.Write(ref _isPlayingFlag, 0);
        Volatile.Write(ref _playStartTimestamp, 0);
        var o = _out;
        var s = _stream;
        _out = null;
        _volumeProvider = null;
        _stream = null;
        try { o?.Stop(); } catch { }
        try { o?.Dispose(); } catch { }
        try { s?.Dispose(); } catch { }
    }

    private void Enqueue(Action op)
    {
        try
        {
            if (!_ops.IsAddingCompleted)
                _ops.Add(op);
        }
        catch (InvalidOperationException)
        {
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Increment(ref _opVersion);
        Enqueue(StopCore);
        _ops.CompleteAdding();
    }
}
