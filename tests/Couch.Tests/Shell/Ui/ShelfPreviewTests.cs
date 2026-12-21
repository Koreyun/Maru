using Avalonia.Controls;
using Avalonia.VisualTree;
using Couch.Core.Previews;
using Couch.Media.Previews;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;

namespace Couch.Tests.Shell.Ui;

/// <summary>A preview source that plays nothing: frames come only when the test pushes one.</summary>
internal sealed class ManualPreviewSource : IPreviewSource
{
    public int Width => Couch.Core.Design.DesignTokens.Preview.FrameWidth;
    public int Height => Couch.Core.Design.DesignTokens.Preview.FrameHeight;
    public event Action? FrameReady;
    public string? Started { get; private set; }
    public bool? Sound { get; private set; }
    public bool Disposed { get; private set; }
    private bool _waiting;
    private int _made, _taken;

    public bool StartThrows { get; init; }

    public void Start(string path, bool sound)
    {
        if (StartThrows) throw new InvalidOperationException("mpv could not start");
        Started = path; Sound = sound;
    }

    public void Push()
    {
        _waiting = true;
        _made++;
        FrameReady?.Invoke();
    }

    public bool CopyFrame(IntPtr destination, int destinationStride)
    {
        if (!_waiting) return false;
        _waiting = false;
        _taken++;
        return true;
    }

    public (int Made, int Taken) Counts => (_made, _taken);

    public void Dispose() => Disposed = true;
}

/// <summary>
/// The shelf's ambient preview in the shell: it starts only
/// after focus rests, is gone in the same frame as any press or move, never plays when the rules
/// hold it (Reduce motion, the screensaver, a menu, a compact shelf), is muted unless Preview
/// sound is on, and lies over the still art but under the shelf's scrims, darkened.
/// </summary>
public class ShelfPreviewTests
{
    private static readonly PreviewWhere Free = new(true, false, false, true, true);

    private sealed class Rig : IDisposable
    {
        public TimeSpan Now = TimeSpan.FromSeconds(100);
        public PreviewWhere Where = Free;
        public bool Sound;
        public bool StartThrows;
        public readonly List<ManualPreviewSource> Sources = [];
        public readonly List<string> Asked = [];
        public readonly TopShelf Shelf = new() { Title = "Hades", Instant = true };
        public readonly ShelfPreview Preview;
        private readonly Window _window;

        public Rig()
        {
            _window = Headless.Show(new Panel { Children = { Shelf } });
            Preview = new ShelfPreview(Shelf, _ => Where, () => { var s = new ManualPreviewSource { StartThrows = StartThrows }; Sources.Add(s); return s; }, () => Sound,
                Serilog.Core.Logger.None, () => Now, timer: false, startInline: true) { Instant = true };
        }

        public PreviewSubject Subject(string key, string? file = "C:\\trailers\\x.webm") =>
            new(key, _ => { Asked.Add(key); return Task.FromResult(file); });

        public void Wait(double seconds)
        {
            Now += TimeSpan.FromSeconds(seconds);
            Preview.Tick();
            Headless.Settle();
        }

        public void Dispose() => _window.Close();
    }

    [Fact]
    public void It_starts_only_after_focus_rests_then_shows_frames_under_the_scrims() => Headless.Run(() =>
    {
        using var rig = new Rig();
        rig.Preview.Focus(rig.Subject("steam:1"));
        rig.Wait(2.9);
        Assert.Empty(rig.Asked);
        Assert.False(rig.Preview.Playing);
        rig.Wait(0.1);
        Assert.Equal(["steam:1"], rig.Asked);
        Assert.True(rig.Preview.Playing);
        var source = Assert.Single(rig.Sources);
        Assert.Equal("C:\\trailers\\x.webm", source.Started);
        Assert.False(source.Sound, "muted unless Preview sound is on");
        // No picture until the first frame: never a black square over the art.
        Assert.False(rig.Shelf.PreviewShowing);
        source.Push();
        Headless.Settle();
        Assert.True(rig.Shelf.PreviewShowing);
        Assert.Equal(1, rig.Preview.FramesShown);

        // Over the art, darkened by Preview.Dim, under the side and bottom scrims.
        var layer = rig.Shelf.PreviewLayer!;
        var clip = (Panel)layer.Parent!;
        var shelfRoot = (Panel)clip.Parent!;
        Assert.True(clip.Children.IndexOf(layer) > clip.Children.IndexOf(shelfRoot.GetVisualDescendants().OfType<Panel>().First(p => p.Name == "PART_Art")));
        Assert.True(shelfRoot.Children.IndexOf(clip) < shelfRoot.Children.IndexOf(shelfRoot.Children.OfType<Border>().First(b => b.Name == "PART_SideScrim")));
        var dim = ((Panel)layer.Children[0]).Children.OfType<Border>().Single();
        Assert.Equal(Couch.Core.Design.DesignTokens.Preview.Dim.Argb, ((Avalonia.Media.ISolidColorBrush)dim.Background!).Color.ToUInt32());
    });

    [Fact]
    public void A_trailer_that_cannot_start_closes_its_source() => Headless.Run(() =>
    {
        // The mpv core and the pinned frame buffer were left behind when Start threw.
        using var rig = new Rig { StartThrows = true };
        rig.Preview.Focus(rig.Subject("steam:1"));
        rig.Wait(3);
        Assert.False(rig.Preview.Playing);
        Assert.True(Assert.Single(rig.Sources).Disposed);
    });

    [Fact]
    public void Any_press_or_move_takes_it_away_in_the_same_frame() => Headless.Run(() =>
    {
        using var rig = new Rig();
        rig.Preview.Focus(rig.Subject("steam:1"));
        rig.Wait(3);
        rig.Sources[0].Push();
        Headless.Settle();
        Assert.True(rig.Shelf.PreviewShowing);

        rig.Preview.Pressed();
        Assert.False(rig.Shelf.PreviewShowing);  // before any layout or render pass
        Assert.False(rig.Preview.Playing);
        Headless.Settle();
        Assert.True(rig.Sources[0].Disposed);

        // It comes back after a whole new settle, as a new source.
        rig.Wait(2.5);
        Assert.Single(rig.Sources);
        rig.Wait(0.5);
        Assert.Equal(2, rig.Sources.Count);

        rig.Preview.Focus(rig.Subject("steam:2"));
        Assert.False(rig.Preview.Playing);
        Headless.Settle();
        Assert.True(rig.Sources[1].Disposed);
    });

    [Fact]
    public void A_glide_past_items_never_asks_for_a_trailer() => Headless.Run(() =>
    {
        using var rig = new Rig();
        for (int i = 0; i < 30; i++)
        {
            rig.Preview.Focus(rig.Subject("steam:" + i));
            rig.Wait(0.11); // the stick's repeat
        }
        Assert.Empty(rig.Asked);
        Assert.Empty(rig.Sources);
        rig.Wait(3);
        Assert.Equal(["steam:29"], rig.Asked);
    });

    [Theory]
    [InlineData("reduce")]
    [InlineData("screensaver")]
    [InlineData("covered")]
    [InlineData("compact")]
    [InlineData("off")]
    public void It_never_plays_when_held_and_stops_if_held_while_playing(string held) => Headless.Run(() =>
    {
        using var rig = new Rig();
        var hold = held switch
        {
            "reduce" => Free with { ReducedMotion = true },
            "screensaver" => Free with { Screensaver = true },
            "covered" => Free with { InFront = false },
            "compact" => Free with { ShelfFull = false },
            _ => Free with { Enabled = false },
        };
        rig.Where = hold;
        rig.Preview.Focus(rig.Subject("steam:1"));
        for (int i = 0; i < 10; i++) rig.Wait(3);
        Assert.Empty(rig.Asked);
        Assert.Empty(rig.Sources);

        rig.Where = Free;
        rig.Wait(3);
        rig.Sources.Single().Push();
        Headless.Settle();
        Assert.True(rig.Shelf.PreviewShowing);
        rig.Where = hold;
        rig.Wait(ShelfPreview.PlayingCheck.TotalSeconds);
        Assert.False(rig.Shelf.PreviewShowing);
        Assert.False(rig.Preview.Playing);
        Assert.True(rig.Sources.Single().Disposed);
    });

    [Fact]
    public void Without_a_trailer_it_is_not_asked_again_and_sound_follows_the_setting() => Headless.Run(() =>
    {
        using var rig = new Rig();
        rig.Preview.Focus(rig.Subject("steam:7", file: null));
        rig.Wait(3);
        Assert.Equal(["steam:7"], rig.Asked);
        Assert.Empty(rig.Sources);
        rig.Wait(30);
        rig.Preview.Focus(rig.Subject("steam:8"));
        rig.Preview.Focus(rig.Subject("steam:7", file: null));
        rig.Wait(30);
        Assert.Equal(["steam:7"], rig.Asked);

        rig.Sound = true;
        rig.Preview.Focus(rig.Subject("film:3"));
        rig.Wait(3);
        Assert.True(rig.Sources.Single().Sound);
    });

    [Fact]
    public void Previews_are_on_and_muted_by_default()
    {
        var s = new Couch.Core.Settings.CouchSettings();
        Assert.True(s.Previews);
        Assert.False(s.PreviewSound);
        // And the preview mpv itself: no sound device at all unless Preview sound is on.
        Assert.Contains(("ao", "null"), MpvPreviewSource.SoundOptions(false));
        Assert.Contains(("mute", "yes"), MpvPreviewSource.SoundOptions(false));
        Assert.Contains(("volume", "0"), MpvPreviewSource.SoundOptions(false));
        Assert.Contains(("vo", "libmpv"), MpvPreviewSource.Options);
        Assert.Contains(("loop-file", "inf"), MpvPreviewSource.Options);
        Assert.DoesNotContain(MpvPreviewSource.Options, o => o.Name is "ao" or "mute" or "volume");
    }

    [Fact]
    public void The_synthetic_source_hands_over_one_frame_at_a_time()
    {
        using var source = new SyntheticPreviewSource();
        using var ready = new ManualResetEventSlim();
        source.FrameReady += ready.Set;
        source.Start("", sound: false);
        Assert.True(ready.Wait(TimeSpan.FromSeconds(5)));
        var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(source.Width * 4 * source.Height);
        try
        {
            Thread.Sleep(200); // several ticks pass; none overwrites the frame waiting
            Assert.Equal(1, source.Counts.Made);
            Assert.True(source.CopyFrame(buffer, source.Width * 4));
            Assert.False(source.CopyFrame(buffer, source.Width * 4));
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
    }
}
