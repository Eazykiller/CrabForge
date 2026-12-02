/* RAGEFORGE - Offline Radio Simulator Tests */

using System.Buffers.Binary;
using System.Text;
using RageForge.Core.Audio;
using RageForge.Core.Hashing;

namespace RageForge.Core.Tests;

public class RadioSimulatorTests
{
    [Fact]
    public void Marker_aware_host_is_placed_inside_intro_window()
    {
        var song = Song("song-a", 30, Markers(
            ("INTRO_START", 5),
            ("INTRO_END", 15),
            ("OUTRO_START", 20),
            ("OUTRO_END", 28)));
        var host = Clip("host-a", RadioSimClipKind.Host, 4);
        var options = new RadioSimOptions
        {
            TargetDurationSeconds = 30,
            HostEveryNSongs = 1,
            IdentEveryNSongs = 0,
            AdEveryNSongs = 0,
            NewsEveryNSongs = 0,
            Seed = 7,
        };

        var plan = RadioMixPlanner.BuildPlan([song], [host], options: options);
        var hostEvent = Assert.Single(plan.Events, e => e.Clip.Kind == RadioSimClipKind.Host);

        Assert.True(hostEvent.DucksMusic);
        Assert.InRange(hostEvent.StartSeconds, 5.0, 15.0);
        Assert.InRange(hostEvent.EndSeconds, 5.0, 15.0);
    }

    [Fact]
    public void Marker_aware_host_falls_back_to_outro_window()
    {
        var song = Song("song-a", 30, Markers(
            ("OUTRO_START", 20),
            ("OUTRO_END", 28)));
        var host = Clip("host-a", RadioSimClipKind.Host, 4);
        var options = new RadioSimOptions
        {
            TargetDurationSeconds = 30,
            HostEveryNSongs = 1,
            IdentEveryNSongs = 0,
            AdEveryNSongs = 0,
            NewsEveryNSongs = 0,
            Seed = 3,
        };

        var plan = RadioMixPlanner.BuildPlan([song], [host], options: options);
        var hostEvent = Assert.Single(plan.Events, e => e.Clip.Kind == RadioSimClipKind.Host);

        Assert.InRange(hostEvent.StartSeconds, 20.0, 28.0);
        Assert.InRange(hostEvent.EndSeconds, 20.0, 28.0);
    }

    [Fact]
    public void History_prevents_immediate_song_and_host_repeats()
    {
        var songs = new[] { Song("s1", 5), Song("s2", 5), Song("s3", 5) };
        var hosts = new[] { Clip("h1", RadioSimClipKind.Host, 1), Clip("h2", RadioSimClipKind.Host, 1) };
        var options = new RadioSimOptions
        {
            TargetDurationSeconds = 120,
            CrossfadeSeconds = 0,
            HostEveryNSongs = 1,
            IdentEveryNSongs = 0,
            AdEveryNSongs = 0,
            NewsEveryNSongs = 0,
            HistorySize = 3,
            Seed = 123,
        };

        var plan = RadioMixPlanner.BuildPlan(songs, hosts, options: options);

        var songIds = plan.Events.Where(e => e.Clip.Kind == RadioSimClipKind.Song).Select(e => e.Clip.Id).ToList();
        var hostIds = plan.Events.Where(e => e.Clip.Kind == RadioSimClipKind.Host).Select(e => e.Clip.Id).ToList();
        Assert.True(songIds.Count > 3);
        Assert.True(hostIds.Count > 2);
        for (int i = 1; i < songIds.Count; i++)
            Assert.NotEqual(songIds[i - 1], songIds[i]);
        for (int i = 1; i < hostIds.Count; i++)
            Assert.NotEqual(hostIds[i - 1], hostIds[i]);
    }

    [Fact]
    public void Songs_only_plan_uses_crossfade_overlap()
    {
        var songs = new[] { Song("s1", 10), Song("s2", 10), Song("s3", 10) };
        var options = new RadioSimOptions
        {
            TargetDurationSeconds = 30,
            CrossfadeSeconds = 2,
            HostEveryNSongs = 0,
            IdentEveryNSongs = 0,
            AdEveryNSongs = 0,
            NewsEveryNSongs = 0,
            Seed = 5,
        };

        var plan = RadioMixPlanner.BuildPlan(songs, options: options);
        var music = plan.Events.Where(e => e.Clip.Kind == RadioSimClipKind.Song).ToList();

        Assert.True(music.Count >= 2);
        Assert.True(music[1].StartSeconds < music[0].EndSeconds);
        Assert.Equal(2, music[1].FadeInSeconds, 3);
    }

    [Fact]
    public void Renderer_upmixes_mono_and_resamples_to_stereo_48k()
    {
        var source = Tone(24_000, 1, 0.25, channels: 1);
        var clip = Clip("s1", RadioSimClipKind.Song, 1);
        var plan = Plan([new RadioBroadcastEvent(0, 1, clip, 0, 0, false)]);
        var audio = RadioMixRenderer.Render(plan, new Dictionary<string, DecodedAudio> { [clip.Id] = source });

        Assert.Equal(2, audio.Channels);
        Assert.Equal(48_000, audio.SampleRate);
        Assert.Equal(96_000, audio.Samples.Length);
        Assert.Contains(audio.Samples, s => s != 0);
        Assert.Equal(audio.Samples[0], audio.Samples[1]);
    }

    [Fact]
    public void Renderer_applies_music_ducking_during_host_overlap()
    {
        var song = Clip("song", RadioSimClipKind.Song, 2);
        var host = Clip("host", RadioSimClipKind.Host, 0.5);
        var songAudio = Tone(48_000, 2, 0.25, channels: 2);
        var hostAudio = new DecodedAudio(2, 48_000, new short[48_000]);
        var options = new RadioSimOptions { MusicDuckGain = 0.38f, DuckFadeSeconds = 0.05 };
        var withoutHost = Plan([new RadioBroadcastEvent(0, 2, song, 0, 0, false)], options);
        var withHost = Plan([
            new RadioBroadcastEvent(0, 2, song, 0, 0, false),
            new RadioBroadcastEvent(0.5, 1.0, host, 0, 0, true),
        ], options);

        var plain = RadioMixRenderer.Render(withoutHost, new Dictionary<string, DecodedAudio> { [song.Id] = songAudio });
        var ducked = RadioMixRenderer.Render(withHost, new Dictionary<string, DecodedAudio>
        {
            [song.Id] = songAudio,
            [host.Id] = hostAudio,
        });

        int at = 36_000; // 0.75 s, inside the host overlap
        Assert.True(Math.Abs(ducked.Samples[at * 2]) < Math.Abs(plain.Samples[at * 2]) * 0.6);
    }

    [Fact]
    public async Task WriteMixWavAsync_writes_valid_nonzero_stereo_wav()
    {
        var clip = Clip("song", RadioSimClipKind.Song, 1);
        var plan = Plan([new RadioBroadcastEvent(0, 1, clip, 0.1, 0.1, false)]);
        var source = Tone(48_000, 1, 0.5, channels: 2);
        using var stream = new MemoryStream();

        await RadioMixRenderer.WriteMixWavAsync(
            stream,
            plan,
            new Dictionary<string, DecodedAudio> { [clip.Id] = source });

        var bytes = stream.ToArray();
        Assert.True(bytes.Length > 44);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(bytes, 8, 4));
        int dataBytes = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(40));
        Assert.Equal(bytes.Length - 44, dataBytes);
        Assert.Contains(bytes.Skip(44), b => b != 0);
    }

    private static RadioSimClip Song(string id, double seconds, AwcMarkerTrack? markers = null) =>
        new(id, id, RadioSimClipKind.Song, seconds, markers);

    private static RadioSimClip Clip(string id, RadioSimClipKind kind, double seconds) =>
        new(id, id, kind, seconds);

    private static AwcMarkerTrack Markers(params (string Name, double Seconds)[] values)
    {
        const int rate = 48_000;
        var markers = values.Select(v => new AwcMarker(
            Joaat.Hash("DJ"),
            "DJ",
            0,
            Joaat.Hash(v.Name),
            (uint)Math.Round(v.Seconds * rate),
            0)).ToList();
        return new AwcMarkerTrack(0, rate, values.Max(v => v.Seconds) + 1, markers);
    }

    private static DecodedAudio Tone(int rate, double seconds, double amplitude, int channels)
    {
        int frames = (int)Math.Round(rate * seconds);
        var samples = new short[frames * channels];
        short value = (short)Math.Round(Math.Clamp(amplitude, -1, 1) * short.MaxValue);
        Array.Fill(samples, value);
        return new DecodedAudio(channels, rate, samples);
    }

    private static RadioBroadcastPlan Plan(
        IReadOnlyList<RadioBroadcastEvent> events,
        RadioSimOptions? options = null)
    {
        options ??= new RadioSimOptions();
        double end = events.Count == 0 ? 0 : events.Max(e => e.EndSeconds);
        return new RadioBroadcastPlan(events, end, options.TargetDurationSeconds, options);
    }

    [Fact]
    public void RenderWindow_extracts_requested_slice_and_applies_tuning_static()
    {
        var song = new RadioSimClip("song-1", "Synthetic Song", RadioSimClipKind.Song, 10.0);
        var plan = Plan([new RadioBroadcastEvent(0, 10.0, song, 0, 0, DucksMusic: false)]);
        var samples = new short[10 * 48_000 * 2];
        Array.Fill(samples, (short)16_000);
        var clips = new Dictionary<string, DecodedAudio>
        {
            ["song-1"] = new DecodedAudio(2, 48_000, samples),
        };

        var plain = RadioMixRenderer.RenderWindow(plan, clips, windowStartSeconds: 3.0, windowDurationSeconds: 2.0, prependTuningStatic: false);
        var zapped = RadioMixRenderer.RenderWindow(plan, clips, windowStartSeconds: 3.0, windowDurationSeconds: 2.0, prependTuningStatic: true);

        Assert.Equal(2, plain.Channels);
        Assert.Equal(48_000, plain.SampleRate);
        Assert.Equal(2.0, plain.Seconds, 2);
        Assert.Equal(plain.Samples.Length, zapped.Samples.Length);
        Assert.Contains(plain.Samples, s => s != 0);
        Assert.False(plain.Samples.Take(2000).SequenceEqual(zapped.Samples.Take(2000)));
    }

    [Fact]
    public void Planner_prefers_song_specific_host_clip_when_ForSong_matches()
    {
        var songs = new[] { new RadioSimClip("s1", "Midnight Drive", RadioSimClipKind.Song, 60.0) };
        var hosts = new[]
        {
            new RadioSimClip("h-generic", "Generic Host", RadioSimClipKind.Host, 4.0),
            new RadioSimClip("h-specific", "Specific Intro", RadioSimClipKind.Host, 4.0, ForSong: "Midnight Drive"),
        };

        var plan = RadioMixPlanner.BuildPlan(
            songs,
            hosts,
            options: new RadioSimOptions { TargetDurationSeconds = 50.0, HostEveryNSongs = 1, Seed = 42 });

        var hostEvent = Assert.Single(plan.Events, e => e.Clip.Kind == RadioSimClipKind.Host);
        Assert.Equal("h-specific", hostEvent.Clip.Id);
    }

    [Fact]
    public void ForSong_host_is_never_used_for_an_unrelated_song()
    {
        var matchingSong = new RadioSimClip(
            "song-match",
            "Synthetic Alpha",
            RadioSimClipKind.Song,
            12.0,
            Artist: "Synthetic Artist");
        var unrelatedSong = new RadioSimClip(
            "song-other",
            "Synthetic Beta",
            RadioSimClipKind.Song,
            12.0,
            Artist: "Other Artist");
        var taggedHost = new RadioSimClip(
            "host-tagged",
            "Tagged Intro",
            RadioSimClipKind.Host,
            3.0,
            ForSong: "Synthetic Artist");

        var plan = RadioMixPlanner.BuildPlan(
            [matchingSong, unrelatedSong],
            [taggedHost],
            options: new RadioSimOptions
            {
                TargetDurationSeconds = 90,
                CrossfadeSeconds = 0,
                HostEveryNSongs = 1,
                IdentEveryNSongs = 0,
                AdEveryNSongs = 0,
                NewsEveryNSongs = 0,
                Seed = 17,
            });

        var hostEvents = plan.Events.Where(e => e.Clip.Kind == RadioSimClipKind.Host).ToList();
        Assert.NotEmpty(hostEvents);

        var matchingEvents = plan.Events.Where(e => e.Clip.Id == matchingSong.Id).ToList();
        Assert.NotEmpty(matchingEvents);

        foreach (var host in hostEvents)
        {
            var containingSong = plan.Events.FirstOrDefault(e =>
                e.Clip.Kind == RadioSimClipKind.Song
                && host.StartSeconds >= e.StartSeconds
                && host.StartSeconds < e.EndSeconds);
            Assert.NotNull(containingSong);
            Assert.Equal(matchingSong.Id, containingSong!.Clip.Id);
        }

        foreach (var unrelated in plan.Events.Where(e => e.Clip.Id == unrelatedSong.Id))
            Assert.DoesNotContain(hostEvents, h =>
                h.StartSeconds >= unrelated.StartSeconds
                && h.StartSeconds < unrelated.EndSeconds);
    }
}
