/* RAGEFORGE - Offline Radio Simulator */

using System.Buffers.Binary;
using System.Text;

namespace RageForge.Core.Audio;

public enum RadioSimClipKind
{
    Song,
    Host,
    Ident,
    Ad,
    News,
}

public sealed record RadioSimClip(
    string Id,
    string Label,
    RadioSimClipKind Kind,
    double DurationSeconds,
    AwcMarkerTrack? Markers = null,
    string? ForSong = null,
    string? Artist = null);

public sealed class RadioSimOptions
{
    public double TargetDurationSeconds { get; set; } = 900;
    public double CrossfadeSeconds { get; set; } = 2.5;
    public int HostEveryNSongs { get; set; } = 2;
    public int IdentEveryNSongs { get; set; } = 3;
    public int AdEveryNSongs { get; set; } = 5;
    public int NewsEveryNSongs { get; set; } = 8;
    public float MusicDuckGain { get; set; } = 0.38f;
    public double DuckFadeSeconds { get; set; } = 0.35;
    public int HistorySize { get; set; } = 8;
    public int? Seed { get; set; }
}

public sealed record RadioBroadcastEvent(
    double StartSeconds,
    double EndSeconds,
    RadioSimClip Clip,
    double FadeInSeconds,
    double FadeOutSeconds,
    bool DucksMusic)
{
    public double DurationSeconds => Math.Max(0, EndSeconds - StartSeconds);
}

public sealed record RadioBroadcastPlan(
    IReadOnlyList<RadioBroadcastEvent> Events,
    double TimelineDurationSeconds,
    double TargetDurationSeconds,
    RadioSimOptions Options);

public sealed class RadioSimHistory
{
    private readonly int _size;
    private readonly Dictionary<RadioSimClipKind, Queue<string>> _queues = [];

    public RadioSimHistory(int size = 8) => _size = Math.Max(0, size);

    public bool Contains(RadioSimClipKind kind, string id) =>
        _queues.TryGetValue(kind, out var q) && q.Contains(id);

    public void Add(RadioSimClipKind kind, string id)
    {
        if (_size <= 0) return;
        if (!_queues.TryGetValue(kind, out var q))
            _queues[kind] = q = new Queue<string>();
        q.Enqueue(id);
        while (q.Count > _size)
            q.Dequeue();
    }

    public void Clear(RadioSimClipKind kind)
    {
        if (_queues.TryGetValue(kind, out var q))
            q.Clear();
    }

    public string? Last(RadioSimClipKind kind) =>
        _queues.TryGetValue(kind, out var q) && q.Count > 0 ? q.Last() : null;
}

public static class RadioMixPlanner
{
    public static RadioBroadcastPlan BuildPlan(
        IReadOnlyList<RadioSimClip> songs,
        IReadOnlyList<RadioSimClip>? hosts = null,
        IReadOnlyList<RadioSimClip>? idents = null,
        IReadOnlyList<RadioSimClip>? ads = null,
        IReadOnlyList<RadioSimClip>? news = null,
        RadioSimOptions? options = null,
        Func<RadioSimClip, AwcMarkerTrack?>? markerProvider = null,
        RadioSimHistory? history = null)
    {
        options ??= new RadioSimOptions();
        Validate(options);

        var random = options.Seed is { } seed ? new Random(seed) : new Random();
        history ??= new RadioSimHistory(options.HistorySize);
        var events = new List<RadioBroadcastEvent>();
        var songPool = songs.Where(Usable).ToList();
        var hostPool = (hosts ?? []).Where(Usable).ToList();
        var identPool = (idents ?? []).Where(Usable).ToList();
        var adPool = (ads ?? []).Where(Usable).ToList();
        var newsPool = (news ?? []).Where(Usable).ToList();

        if (songPool.Count == 0)
        {
            AddStandaloneFallback(events, hostPool, identPool, adPool, newsPool, random, history, options);
            return Finish(events, options);
        }

        double cursor = 0;
        bool firstSong = true;
        bool separatorSinceSong = false;
        int songsSinceHost = options.HostEveryNSongs > 0 ? options.HostEveryNSongs - 1 : 0;
        int songsSinceIdent = 0, songsSinceAd = 0, songsSinceNews = 0;
        int guard = 0;

        while (cursor < options.TargetDurationSeconds && guard++ < 10_000)
        {
            var song = Pick(songPool, random, history);
            if (song is null) break;
            if (song.Markers is null && markerProvider is not null)
                song = song with { Markers = markerProvider(song) };

            double songStart = cursor;
            double crossfade = Math.Min(options.CrossfadeSeconds, song.DurationSeconds / 4.0);
            if (!firstSong && !separatorSinceSong)
                songStart = Math.Max(0, cursor - crossfade);

            double songEnd = songStart + song.DurationSeconds;
            events.Add(new RadioBroadcastEvent(
                songStart,
                songEnd,
                song,
                crossfade,
                crossfade,
                DucksMusic: false));
            cursor = Math.Max(cursor, songEnd);
            firstSong = false;
            separatorSinceSong = false;

            songsSinceHost++;
            songsSinceIdent++;
            songsSinceAd++;
            songsSinceNews++;

            if (hostPool.Count > 0 && options.HostEveryNSongs > 0
                && songsSinceHost >= options.HostEveryNSongs)
            {
                var host = PickHostForSong(hostPool, song, random, history);
                if (host is not null)
                {
                    double hostStart = FindHostStart(song, songStart, host, options);
                    double hostEnd = hostStart + host.DurationSeconds;
                    double fade = Math.Min(options.DuckFadeSeconds, host.DurationSeconds / 4.0);
                    events.Add(new RadioBroadcastEvent(
                        hostStart,
                        hostEnd,
                        host,
                        fade,
                        fade,
                        DucksMusic: true));
                    cursor = Math.Max(cursor, hostEnd);
                }
                songsSinceHost = 0;
            }

            if (identPool.Count > 0 && options.IdentEveryNSongs > 0
                && songsSinceIdent >= options.IdentEveryNSongs)
            {
                var ident = Pick(identPool, random, history);
                if (ident is not null)
                {
                    AddSeparator(events, ident, ref cursor, options);
                    separatorSinceSong = true;
                }
                songsSinceIdent = 0;
            }

            if (adPool.Count > 0 && options.AdEveryNSongs > 0
                && songsSinceAd >= options.AdEveryNSongs)
            {
                var ad = Pick(adPool, random, history);
                if (ad is not null)
                {
                    AddSeparator(events, ad, ref cursor, options);
                    separatorSinceSong = true;
                }
                songsSinceAd = 0;
            }

            if (newsPool.Count > 0 && options.NewsEveryNSongs > 0
                && songsSinceNews >= options.NewsEveryNSongs)
            {
                var item = Pick(newsPool, random, history);
                if (item is not null)
                {
                    AddSeparator(events, item, ref cursor, options);
                    separatorSinceSong = true;
                }
                songsSinceNews = 0;
            }
        }

        return Finish(events, options);
    }

    private static void AddStandaloneFallback(
        List<RadioBroadcastEvent> events,
        IReadOnlyList<RadioSimClip> hosts,
        IReadOnlyList<RadioSimClip> idents,
        IReadOnlyList<RadioSimClip> ads,
        IReadOnlyList<RadioSimClip> news,
        Random random,
        RadioSimHistory history,
        RadioSimOptions options)
    {
        var pool = hosts.Concat(idents).Concat(ads).Concat(news).Where(Usable).ToList();
        if (pool.Count == 0) return;

        double cursor = 0;
        int guard = 0;
        while (cursor < options.TargetDurationSeconds && guard++ < 10_000)
        {
            var clip = Pick(pool, random, history);
            if (clip is null) break;
            AddSeparator(events, clip, ref cursor, options);
        }
    }

    private static void AddSeparator(
        List<RadioBroadcastEvent> events,
        RadioSimClip clip,
        ref double cursor,
        RadioSimOptions options)
    {
        double start = cursor;
        double end = start + clip.DurationSeconds;
        double fade = Math.Min(options.CrossfadeSeconds, clip.DurationSeconds / 4.0);
        events.Add(new RadioBroadcastEvent(start, end, clip, fade, fade, DucksMusic: false));
        cursor = Math.Max(cursor, end);
    }

    private static double FindHostStart(
        RadioSimClip song,
        double songStart,
        RadioSimClip host,
        RadioSimOptions options)
    {
        if (song.Markers is { SampleRate: > 0 } markers)
        {
            var intro = MarkerWindow(markers, songStart, "INTRO_START", "INTRO_END");
            var window = intro ?? MarkerWindow(markers, songStart, "OUTRO_START", "OUTRO_END");
            if (window is { } w)
            {
                double start = Math.Max(w.Start, songStart) + 0.05;
                if (host.DurationSeconds <= w.End - w.Start)
                    start = Math.Min(start, Math.Max(w.Start, w.End - host.DurationSeconds));
                return Math.Clamp(start, songStart, songStart + song.DurationSeconds);
            }
        }

        double fallback = songStart + Math.Min(3.0, Math.Max(0.25, song.DurationSeconds * 0.08));
        return Math.Clamp(fallback, songStart, songStart + song.DurationSeconds);
    }

    private static (double Start, double End)? MarkerWindow(
        AwcMarkerTrack markers,
        double songStart,
        string startName,
        string endName)
    {
        double? start = null, end = null;
        double rate = markers.SampleRate > 0 ? markers.SampleRate : 48_000;
        foreach (var marker in markers.Markers)
        {
            string? name = marker.ParamName ?? marker.KnownName;
            if (name == startName)
                start = marker.Value / rate;
            else if (name == endName)
                end = marker.Value / rate;
        }
        if (start is not { } s || end is not { } e || e <= s) return null;
        return (songStart + s, songStart + e);
    }

    private static RadioSimClip? PickHostForSong(
        IReadOnlyList<RadioSimClip> hostPool,
        RadioSimClip song,
        Random random,
        RadioSimHistory history)
    {
        if (hostPool.Count == 0) return null;
        var targeted = hostPool.Where(h => MatchesForSong(h, song)).ToList();
        if (targeted.Count > 0)
            return Pick(targeted, random, history);

        // A song-tagged host line must never leak into an unrelated song.
        // If no generic host line is available, skip host talkover entirely.
        var generic = hostPool.Where(h => string.IsNullOrWhiteSpace(h.ForSong)).ToList();
        if (generic.Count == 0)
            return null;
        return Pick(generic, random, history);
    }

    private static bool MatchesForSong(RadioSimClip host, RadioSimClip song)
    {
        if (string.IsNullOrWhiteSpace(host.ForSong))
            return false;

        return MatchesSongText(song.Label, host.ForSong)
            || MatchesSongText(song.Artist, host.ForSong);
    }

    private static bool MatchesSongText(string? songText, string forSong)
    {
        if (string.IsNullOrWhiteSpace(songText))
            return false;

        string text = songText.Trim();
        string target = forSong.Trim();
        if (text.Length == 0 || target.Length == 0)
            return false;

        return text.Equals(target, StringComparison.OrdinalIgnoreCase)
            || text.Contains(target, StringComparison.OrdinalIgnoreCase)
            || target.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    private static RadioSimClip? Pick(
        IReadOnlyList<RadioSimClip> pool,
        Random random,
        RadioSimHistory history)
    {
        if (pool.Count == 0) return null;
        var available = pool.Where(c => !history.Contains(c.Kind, c.Id)).ToList();
        if (available.Count == 0)
        {
            string? last = history.Last(pool[0].Kind);
            available = pool.Where(c => c.Id != last).ToList();
            if (available.Count == 0) available = [.. pool];
        }
        var pick = available[random.Next(available.Count)];
        history.Add(pick.Kind, pick.Id);
        return pick;
    }

    private static bool Usable(RadioSimClip clip) =>
        !string.IsNullOrWhiteSpace(clip.Id) && clip.DurationSeconds > 0;

    private static void Validate(RadioSimOptions options)
    {
        if (options.TargetDurationSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(options.TargetDurationSeconds));
        if (options.CrossfadeSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(options.CrossfadeSeconds));
        if (options.HistorySize < 0)
            throw new ArgumentOutOfRangeException(nameof(options.HistorySize));
        options.MusicDuckGain = Math.Clamp(options.MusicDuckGain, 0f, 1f);
        options.DuckFadeSeconds = Math.Max(0, options.DuckFadeSeconds);
    }

    private static RadioBroadcastPlan Finish(List<RadioBroadcastEvent> events, RadioSimOptions options)
    {
        events.Sort((a, b) => a.StartSeconds.CompareTo(b.StartSeconds));
        double timeline = events.Count == 0 ? 0 : events.Max(e => e.EndSeconds);
        return new RadioBroadcastPlan(events, timeline, options.TargetDurationSeconds, options);
    }
}

public static class RadioMixRenderer
{
    public const int OutputSampleRate = 48_000;
    private const int BlockFrames = 4096;

    public static DecodedAudio Render(
        RadioBroadcastPlan plan,
        IReadOnlyDictionary<string, DecodedAudio> clips,
        CancellationToken cancellationToken = default)
    {
        int totalFrames = FramesFor(plan.TimelineDurationSeconds);
        var samples = new short[totalFrames * 2];
        var left = new float[BlockFrames];
        var right = new float[BlockFrames];

        for (int start = 0; start < totalFrames; start += BlockFrames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(BlockFrames, totalFrames - start);
            Array.Clear(left, 0, count);
            Array.Clear(right, 0, count);
            MixBlock(plan, clips, start, count, left, right);
            for (int i = 0; i < count; i++)
            {
                samples[(start + i) * 2] = ToPcm(left[i]);
                samples[(start + i) * 2 + 1] = ToPcm(right[i]);
            }
        }

        return new DecodedAudio(2, OutputSampleRate, samples);
    }

    public static IReadOnlyList<RadioBroadcastEvent> GetEventsInWindow(
        RadioBroadcastPlan plan,
        double windowStartSeconds,
        double windowDurationSeconds)
    {
        double start = Math.Max(0, windowStartSeconds);
        double end = start + Math.Max(0, windowDurationSeconds);
        return plan.Events
            .Where(e => e.EndSeconds > start && e.StartSeconds < end)
            .ToList();
    }

    public static DecodedAudio RenderWindow(
        RadioBroadcastPlan plan,
        IReadOnlyDictionary<string, DecodedAudio> clips,
        double windowStartSeconds,
        double windowDurationSeconds,
        bool prependTuningStatic = false,
        CancellationToken cancellationToken = default)
    {
        int startFrameOffset = FramesFor(Math.Max(0, windowStartSeconds));
        int totalFrames = FramesFor(Math.Max(0, windowDurationSeconds));
        int planFrames = FramesFor(plan.TimelineDurationSeconds);
        if (startFrameOffset >= planFrames || totalFrames == 0)
            return new DecodedAudio(2, OutputSampleRate, []);
        totalFrames = Math.Min(totalFrames, planFrames - startFrameOffset);

        var samples = new short[totalFrames * 2];
        var left = new float[BlockFrames];
        var right = new float[BlockFrames];

        for (int offset = 0; offset < totalFrames; offset += BlockFrames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(BlockFrames, totalFrames - offset);
            Array.Clear(left, 0, count);
            Array.Clear(right, 0, count);
            MixBlock(plan, clips, startFrameOffset + offset, count, left, right);
            for (int i = 0; i < count; i++)
            {
                samples[(offset + i) * 2] = ToPcm(left[i]);
                samples[(offset + i) * 2 + 1] = ToPcm(right[i]);
            }
        }

        if (prependTuningStatic && totalFrames > 0)
            ApplyTuningStatic(samples, totalFrames);

        return new DecodedAudio(2, OutputSampleRate, samples);
    }

    private static void ApplyTuningStatic(short[] stereoSamples, int totalFrames)
    {
        int staticFrames = Math.Min(totalFrames, (int)(OutputSampleRate * 0.085));
        if (staticFrames <= 0) return;
        var rng = new Random(0x52414449);
        float lp = 0f;
        for (int i = 0; i < staticFrames; i++)
        {
            double t = i / (double)staticFrames;
            double env = Math.Sin(Math.PI * t);
            float white = (float)(rng.NextDouble() * 2.0 - 1.0);
            lp = lp * 0.65f + white * 0.35f;
            float burst = (white - lp) * (float)(0.26 * env);
            double musicFade = Smooth(t);
            int idx = i * 2;
            float l = (float)(stereoSamples[idx] / (double)short.MaxValue * musicFade) + burst;
            float r = (float)(stereoSamples[idx + 1] / (double)short.MaxValue * musicFade) + burst * 0.92f;
            stereoSamples[idx] = ToPcm(l);
            stereoSamples[idx + 1] = ToPcm(r);
        }
    }

    public static async Task WriteMixWavAsync(
        Stream output,
        RadioBroadcastPlan plan,
        IReadOnlyDictionary<string, DecodedAudio> clips,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!output.CanWrite) throw new ArgumentException("Output stream is not writable.", nameof(output));
        int totalFrames = FramesFor(plan.TimelineDurationSeconds);
        int dataBytes = totalFrames * 2 * sizeof(short);
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        WriteWavHeader(writer, dataBytes);

        var left = new float[BlockFrames];
        var right = new float[BlockFrames];
        var bytes = new byte[BlockFrames * 2 * sizeof(short)];
        progress?.Report(0);

        for (int start = 0; start < totalFrames; start += BlockFrames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(BlockFrames, totalFrames - start);
            Array.Clear(left, 0, count);
            Array.Clear(right, 0, count);
            MixBlock(plan, clips, start, count, left, right);

            for (int i = 0; i < count; i++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 4), ToPcm(left[i]));
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 4 + 2), ToPcm(right[i]));
            }
            writer.Write(bytes, 0, count * 4);
            progress?.Report(totalFrames == 0 ? 1 : Math.Min(1, (start + count) / (double)totalFrames));
            await Task.Yield();
        }

        writer.Flush();
        progress?.Report(1);
    }

    private static void MixBlock(
        RadioBroadcastPlan plan,
        IReadOnlyDictionary<string, DecodedAudio> clips,
        int startFrame,
        int count,
        float[] left,
        float[] right)
    {
        double startTime = startFrame / (double)OutputSampleRate;
        double endTime = (startFrame + count) / (double)OutputSampleRate;
        var duck = BuildDuckBlock(plan, startFrame, count);

        foreach (var ev in plan.Events)
        {
            if (ev.EndSeconds <= startTime || ev.StartSeconds >= endTime) continue;
            if (!clips.TryGetValue(ev.Clip.Id, out var source)) continue;
            int eventStart = (int)Math.Round(ev.StartSeconds * OutputSampleRate);
            int eventEnd = (int)Math.Round(ev.EndSeconds * OutputSampleRate);
            int from = Math.Max(startFrame, eventStart);
            int to = Math.Min(startFrame + count, eventEnd);
            if (to <= from) continue;

            double duration = Math.Max(1.0 / OutputSampleRate, ev.DurationSeconds);
            double fadeIn = Math.Min(ev.FadeInSeconds, duration);
            double fadeOut = Math.Min(ev.FadeOutSeconds, duration);
            double sourceRate = source.SampleRate > 0 ? source.SampleRate : OutputSampleRate;
            int channels = Math.Clamp(source.Channels, 1, 2);
            bool song = ev.Clip.Kind == RadioSimClipKind.Song;

            for (int frame = from; frame < to; frame++)
            {
                int local = frame - startFrame;
                double t = (frame - eventStart) / (double)OutputSampleRate;
                if (t < 0 || t >= duration) continue;

                double fade = 1;
                if (fadeIn > 0 && t < fadeIn) fade *= Smooth(t / fadeIn);
                double remain = duration - t;
                if (fadeOut > 0 && remain < fadeOut) fade *= Smooth(remain / fadeOut);

                double srcPos = t * sourceRate;
                int maxIndex = source.Samples.Length / channels - 1;
                if (maxIndex < 0) continue;
                int i0 = Math.Min((int)srcPos, maxIndex);
                int i1 = Math.Min(i0 + 1, maxIndex);
                if (i0 < 0) continue;
                double frac = srcPos - i0;
                int p0 = i0 * channels;
                int p1 = i1 * channels;
                double l, r;
                if (channels == 1)
                {
                    l = r = source.Samples[p0] * (1 - frac) + source.Samples[p1] * frac;
                }
                else
                {
                    l = source.Samples[p0] * (1 - frac) + source.Samples[p1] * frac;
                    r = source.Samples[p0 + 1] * (1 - frac) + source.Samples[p1 + 1] * frac;
                }

                double gain = fade / short.MaxValue;
                if (song) gain *= duck[local];
                left[local] += (float)(l * gain);
                right[local] += (float)(r * gain);
            }
        }
    }

    private static float[] BuildDuckBlock(RadioBroadcastPlan plan, int startFrame, int count)
    {
        var duck = new float[count];
        Array.Fill(duck, 1f);
        double startTime = startFrame / (double)OutputSampleRate;
        double endTime = (startFrame + count) / (double)OutputSampleRate;
        double fade = Math.Max(1.0 / OutputSampleRate, plan.Options.DuckFadeSeconds);
        float target = Math.Clamp(plan.Options.MusicDuckGain, 0f, 1f);

        foreach (var host in plan.Events)
        {
            if (!host.DucksMusic || host.Clip.Kind != RadioSimClipKind.Host) continue;
            double downStart = Math.Max(0, host.StartSeconds - fade);
            double downEnd = host.StartSeconds;
            double upStart = host.EndSeconds;
            double upEnd = host.EndSeconds + fade;
            if (upEnd <= startTime || downStart >= endTime) continue;

            for (int i = 0; i < count; i++)
            {
                double t = (startFrame + i) / (double)OutputSampleRate;
                double g = 1;
                if (t >= downStart && t < downEnd)
                    g = 1 + (target - 1) * Smooth((t - downStart) / fade);
                else if (t >= downEnd && t < upStart)
                    g = target;
                else if (t >= upStart && t < upEnd)
                    g = target + (1 - target) * Smooth((t - upStart) / fade);
                if (g < duck[i]) duck[i] = (float)g;
            }
        }
        return duck;
    }

    private static void WriteWavHeader(BinaryWriter writer, int dataBytes)
    {
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)2);
        writer.Write(OutputSampleRate);
        writer.Write(OutputSampleRate * 2 * sizeof(short));
        writer.Write((short)(2 * sizeof(short)));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);
    }

    private static int FramesFor(double seconds) =>
        Math.Max(0, (int)Math.Ceiling(Math.Max(0, seconds) * OutputSampleRate));

    private static short ToPcm(float sample)
    {
        float clamped = Math.Clamp(sample, -1f, 1f);
        return (short)Math.Round(clamped * short.MaxValue);
    }

    private static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return 0.5 - 0.5 * Math.Cos(Math.PI * t);
    }
}
