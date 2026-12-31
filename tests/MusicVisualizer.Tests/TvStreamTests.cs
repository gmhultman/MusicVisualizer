using System.IO;
using Microsoft.AspNetCore.Http;
using MusicVisualizer.Settings;
using MusicVisualizer.TvStream;
using MusicVisualizer.Visuals;
using SkiaSharp;

namespace MusicVisualizer.Tests;

public class TvStreamTests
{
    // ---------------------------------------------------------------- the TV's show

    private sealed class ShowHarness : IDisposable
    {
        public readonly IReadOnlyList<IVisualizer> All = VisualizerCatalog.CreateAll();
        public readonly TvSettings Settings = new();
        public List<Palette> Palettes = [.. Palette.All];
        public (IVisualizer Visualizer, Palette Palette)? LastShown;
        public readonly List<string> Broadcasts = [];
        public int Saves;
        public readonly TvShow Show;

        public ShowHarness(Action<TvSettings>? setup = null)
        {
            setup?.Invoke(Settings);
            Show = new TvShow(All, Settings, () => Palettes, (v, p) => LastShown = (v, p), Broadcasts.Add, () => Saves++);
        }

        public void Dispose() => Show.Dispose();
    }

    [Fact]
    public void Down_steps_through_only_the_ticked_visualizers_and_wraps()
    {
        using var h = new ShowHarness(s => { s.Visualizers = ["Rain", "Space", "Fireworks"]; s.Visualizer = "Fireworks"; });
        h.Show.Handle("next-vis");
        Assert.Equal("Rain", h.Show.Current.Name); // catalog order: Space, Fireworks, Rain -> wraps to the first ticked
        Assert.Equal("Rain", h.LastShown?.Visualizer.Name);
        h.Show.Handle("next-vis");
        Assert.Equal("Space", h.Show.Current.Name);
        h.Show.Handle("prev-vis");
        Assert.Equal("Rain", h.Show.Current.Name);
        Assert.True(h.Saves >= 3);
        Assert.Contains(h.Broadcasts, b => b.Contains("\"type\":\"state\""));
    }

    [Fact]
    public void Ticking_shows_it_unticking_the_one_showing_moves_on_and_one_always_stays()
    {
        using var h = new ShowHarness(s => { s.Visualizers = ["Rain"]; s.Visualizer = "Rain"; });
        h.Show.Handle("toggle:Space");
        Assert.Equal("Space", h.Show.Current.Name);
        Assert.Equal(["Space", "Rain"], h.Settings.Visualizers);

        h.Show.Handle("toggle:Space"); // the one showing: moves to the next ticked one
        Assert.Equal(["Rain"], h.Settings.Visualizers);
        Assert.Equal("Rain", h.Show.Current.Name);

        h.Show.Handle("toggle:Rain"); // the last one stays ticked
        Assert.Equal(["Rain"], h.Settings.Visualizers);
    }

    [Fact]
    public void Colors_include_custom_palettes_and_fall_back_when_one_is_deleted()
    {
        var custom = Palette.Create("Mine", [new SKColor(255, 0, 0), new SKColor(0, 0, 255)]);
        using var h = new ShowHarness(s => s.Palette = "Candy Cane"); // the last built-in
        h.Palettes = [.. Palette.All, custom];
        h.Show.Handle("palette-step:1");
        Assert.Equal("Mine", h.Settings.Palette);
        Assert.Contains("\"Mine\"", h.Show.StateJson());

        h.Palettes = [.. Palette.All]; // deleted in the app
        Assert.Equal(Palette.All[0].Name, h.Show.Palette.Name);
        h.Show.OnPalettesChanged();
        Assert.Equal(Palette.All[0], h.LastShown?.Palette);
    }

    [Fact]
    public void Auto_cycle_choices_step_and_wrap_and_song_mode_moves_on_each_song()
    {
        using var h = new ShowHarness(s => { s.Visualizers = ["Rain", "Seasons"]; s.Visualizer = "Seasons"; });
        h.Show.Handle("cycle-step:-1");
        Assert.Equal("song", h.Settings.Cycle); // off -> wraps back to "each new song"
        h.Show.OnSongChanged();
        Assert.Equal("Rain", h.Show.Current.Name);
        h.Show.Handle("cycle:off");
        h.Show.OnSongChanged();
        Assert.Equal("Rain", h.Show.Current.Name);
    }

    [Fact]
    public void A_saved_list_of_unknown_names_means_all_visualizers()
    {
        using var h = new ShowHarness(s => { s.Visualizers = ["Gone", "Also gone"]; s.Visualizer = "Gone"; });
        Assert.Equal(h.All[0].Name, h.Show.Current.Name);
        Assert.DoesNotContain("\"enabled\":false", h.Show.StateJson());
        Assert.False(h.Show.Handle("not-a-command"));
    }

    // ---------------------------------------------------------------- settings

    [Fact]
    public void Tv_settings_default_off_round_trip_and_are_fixed_when_broken()
    {
        var old = AppSettings.FromJson("""{"Visualizer":"Bars"}""");
        Assert.False(old.Tv.Streaming);
        Assert.Equal(TvSettings.DefaultPort, old.Tv.Port);
        Assert.Equal(TvQuality.Tv, old.Tv.Quality);

        var s = new AppSettings { Tv = new TvSettings { Streaming = true, Quality = TvQuality.High, Visualizers = ["Rain"], Palette = "Ice", Cycle = "5", Shuffle = true } };
        var back = AppSettings.FromJson(s.ToJson()).Tv;
        Assert.True(back.Streaming);
        Assert.Equal(TvQuality.High, back.Quality);
        Assert.Equal(["Rain"], back.Visualizers);
        Assert.Equal(("Ice", "5", true), (back.Palette, back.Cycle, back.Shuffle));

        var broken = AppSettings.FromJson("""{"Tv":{"Port":80,"Cycle":"weekly","Visualizers":null,"Palette":""}}""").Tv;
        Assert.Equal(TvSettings.DefaultPort, broken.Port);
        Assert.Equal("off", broken.Cycle);
        Assert.Empty(broken.Visualizers);
        Assert.Equal("Sunset", broken.Palette);
    }

    [Fact]
    public void The_test_bridges_saved_choices_are_taken_over_once()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mv-tvtest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "tvbridge.json"),
                """{"Enabled":["Rain","Space"],"Current":"Space","Palette":"Aurora","Cycle":"song","Shuffle":true}""");
            var tv = new TvSettings();
            Assert.True(tv.ImportOldBridgeFile(dir));
            Assert.Equal(["Rain", "Space"], tv.Visualizers);
            Assert.Equal(("Space", "Aurora", "song", true), (tv.Visualizer, tv.Palette, tv.Cycle, tv.Shuffle));
            Assert.False(File.Exists(Path.Combine(dir, "tvbridge.json")));
            Assert.False(new TvSettings().ImportOldBridgeFile(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    // ---------------------------------------------------------------- the soundtrack buffer

    [Fact]
    public void Sound_buffer_waits_for_a_cushion_then_plays_and_pads_when_the_music_stops()
    {
        var ring = new AudioRing(1000); // 1000 frames/s: 60 ms cushion = 120 samples
        var out1 = new short[40];
        ring.Write(Enumerable.Repeat((short)7, 100).ToArray());
        ring.Read(out1); // not enough cushion yet: silence
        Assert.All(out1, v => Assert.Equal(0, v));

        ring.Write(Enumerable.Repeat((short)7, 100).ToArray()); // 200 buffered
        ring.Read(out1);
        Assert.All(out1, v => Assert.Equal(7, v));

        var big = new short[400]; // more than is left: what's there, then silence
        ring.Read(big);
        Assert.Equal(7, big[0]);
        Assert.Equal(0, big[^1]);
        Assert.Equal(1, ring.Underruns);
    }

    [Fact]
    public void Sound_buffer_trims_when_too_much_piles_up()
    {
        var ring = new AudioRing(1000); // keeps at most 250 ms = 500 samples, trimming back to 80 ms
        ring.Write(Enumerable.Repeat((short)5, 2000).ToArray());
        Assert.True(ring.Trims > 0);
        // What's left after trimming is under the 60 ms cushion plus one read, so nothing plays yet:
        // the backlog (the delay) stays small instead of growing.
        var read = new short[100];
        ring.Read(read);
        Assert.All(read, v => Assert.Equal(0, v));
    }

    // ---------------------------------------------------------------- the video stream

    private static byte[] Box(string type, int payload, int fill = 0)
    {
        var b = new byte[8 + payload];
        b[0] = (byte)(b.Length >> 24); b[1] = (byte)(b.Length >> 16); b[2] = (byte)(b.Length >> 8); b[3] = (byte)b.Length;
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(b, 4);
        for (int i = 8; i < b.Length; i++) b[i] = (byte)fill;
        return b;
    }

    [Fact]
    public void Splitter_sends_the_init_segment_once_then_whole_fragments()
    {
        byte[] ftyp = Box("ftyp", 4), moov = Box("moov", 20), moof = Box("moof", 6, 1), mdat = Box("mdat", 50, 2), free = Box("free", 3);
        var stream = new MemoryStream([.. ftyp, .. moov, .. moof, .. mdat, .. free, .. moof, .. mdat]);
        byte[]? init = null;
        var fragments = new List<byte[]>();
        Fmp4Splitter.Split(stream, i => init = i, fragments.Add);
        Assert.Equal((byte[])[.. ftyp, .. moov], init);
        Assert.Equal(2, fragments.Count);
        Assert.Equal((byte[])[.. moof, .. mdat], fragments[0]);
    }

    [Fact]
    public void Splitter_stops_on_garbage_and_reads_the_codec()
    {
        var fragments = new List<byte[]>();
        Fmp4Splitter.Split(new MemoryStream([0, 0, 0, 3, (byte)'b', (byte)'a', (byte)'d', (byte)'!']), _ => { }, fragments.Add);
        Assert.Empty(fragments);

        byte[] avcc = [.. "avcC"u8, 1, 0x64, 0x00, 0x1f];
        Assert.Equal("avc1.64001f", Fmp4Splitter.ReadCodec([.. Box("moov", 2), .. avcc]));
        Assert.Null(Fmp4Splitter.ReadCodec(Box("moov", 2)));
    }

    [Theory]
    [InlineData("192.168.1.20:8765", null, true)] // opening the page
    [InlineData("192.168.1.20:8765", "http://192.168.1.20:8765", true)] // the page's own sockets
    [InlineData("localhost:8765", "http://localhost:8765", true)]
    [InlineData("[fe80::1]:8765", "http://[fe80::1]:8765", true)]
    [InlineData("192.168.1.20:8765", "http://evil.example", false)] // another website
    [InlineData("192.168.1.20:8765", "http://192.168.1.20:3000", false)] // another server on this PC
    [InlineData("192.168.1.20:8765", "null", false)] // a sandboxed frame
    [InlineData("evil.example:8765", "http://evil.example:8765", false)] // a website's domain pointed at this PC
    [InlineData("", null, false)]
    public void Only_the_tv_page_may_connect(string host, string? origin, bool allowed) =>
        Assert.Equal(allowed, TvStreamService.IsFromTvPage(new HostString(host), origin));

    [Fact]
    public void The_tv_page_may_connect_by_this_pcs_name()
    {
        foreach (var host in new[] { $"{Environment.MachineName}:8765", $"{Environment.MachineName.ToLowerInvariant()}.local:8765" })
            Assert.True(TvStreamService.IsFromTvPage(new HostString(host), $"http://{host}"));
    }

    [Fact]
    public void Checksum_list_is_read_by_file_name()
    {
        const string list = "aaa111  other.zip\nbbb222  ffmpeg-master-latest-win64-lgpl-shared.zip\r\nccc333 *star.zip\n";
        Assert.Equal("bbb222", Ffmpeg.ExpectedHash(list, "ffmpeg-master-latest-win64-lgpl-shared.zip"));
        Assert.Equal("ccc333", Ffmpeg.ExpectedHash(list, "star.zip"));
        Assert.Null(Ffmpeg.ExpectedHash(list, "missing.zip"));
    }

    [Fact]
    public void Quality_maps_to_stream_settings()
    {
        Assert.Equal((1280, 720, 1.5), (VideoQuality.For(TvQuality.Tv).Width, VideoQuality.For(TvQuality.Tv).Height, VideoQuality.For(TvQuality.Tv).BufferSec));
        Assert.Equal(1920, VideoQuality.For(TvQuality.High).Width);
    }
}
