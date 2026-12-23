using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using Couch.Shell.Design;
using Couch.Shell.Design.Controls;
using Couch.Shell.Gallery;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// What is drawn over the video, on the 1920 x 1080 canvas, the tvOS way: nothing while it
/// plays; on a press the transport bar (the title at the top, a thin progress line with the
/// chapters' gaps, elapsed and remaining time at the bottom); paused, the same over a dimmed
/// picture with the playhead's dot; scrubbing, the time rides above the playhead; Down, the
/// menu standing on the progress line (Info, Audio, Subtitles, Speed: tab names over a line of
/// cards, the picture left clear above them); the up-next card; the loading state (the
/// same layout, a spinner in the middle); and, when the player cannot play, the error notice.
/// It only shows the view model's state: the overlay never takes focus, so "focused" controls
/// are drawn with the shared focus look from the view model's own focus.
/// </summary>
public sealed class PlayerOverlayView : UserControl
{
    // The menu's cards: a tab's in one line that scrolls sideways to keep the focused one in the safe
    // area, as a shelf does. The room round them is the focus look's, inside the scroller so it is not cut.
    private readonly StackPanel _rows = new()
    {
        Orientation = Orientation.Horizontal, Spacing = T.Space.S,
        Margin = new Thickness(T.SafeArea.Horizontal, T.Focus.GlowRoomTop, T.SafeArea.Horizontal, T.Focus.GlowRoomBottom),
    };
    private readonly ScrollViewer _rowsScroller;
    private readonly List<(int Item, Control Line)> _lines = new();
    private PanelTab? _rowsTab;

    private readonly PlayerViewModel _vm;
    private readonly Border _dim = new() { Background = G.Brush("PlayerPauseDim") };
    // Behind the menu: ink from the foot of the picture, so its names and cards read over any frame.
    private readonly Border _ink = new() { Background = G.Brush("PlayerBottomScrim"), Height = T.Size.PlayerMenuInk, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Panel _top = new();
    private readonly Panel _bottom = new();
    private readonly TextBlock _subtitle = G.Text("", "body secondary");
    private readonly TextBlock _title = G.Text("", "title");
    private readonly StackPanel _titleStack = new() { Spacing = T.Space.Xs };
    // Cast on a pause that lasts (PlayerViewModel.PausedCast): who is in it, and where else in this library.
    private readonly TextBlock _starring = G.Text("", "body secondary");
    private readonly TextBlock _alsoIn = G.Text("", "caption tertiary");
    private readonly StackPanel _cast = new() { Spacing = T.Space.Xxs, Margin = new Thickness(0, T.Space.S, 0, 0), Opacity = 0 };
    private readonly CouchProgressBar _progress = new() { Width = T.Size.PlayerBarWidth, Eases = false };
    private readonly TextBlock _scrubTime = G.Text("", "subtitle numeric");
    // Scrub thumbnails: the picture above the scrub time, with the chapter's name over it. In a
    // canvas of no height at the top of the scrub row, so it grows upwards over the film and the
    // bar, the times and the scrim never move when it shows.
    private readonly Canvas _previewLayer = new() { Height = 0, VerticalAlignment = VerticalAlignment.Top, ClipToBounds = false };
    private readonly StackPanel _preview = new() { Spacing = T.Space.S };
    private readonly TextBlock _previewChapter = G.Text("", "body");
    private readonly Image _thumbImage = new() { Stretch = Stretch.Fill };
    private readonly Border _thumb = new() { CornerRadius = new CornerRadius(T.Radius.Card), ClipToBounds = true, Width = T.Size.ScrubThumbWidth, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly CouchToast _toast = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
    private readonly CouchHintBar _hints = new() { FadeWhenIdle = false, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock _position = G.Text("", "caption numeric");
    private readonly TextBlock _remaining = G.Text("", "caption secondary numeric");
    private readonly TextBlock _status = G.Text("", "caption secondary");
    private readonly CouchSpinner _spinner = new() { HorizontalAlignment = HorizontalAlignment.Center };
    // Under the spinner while a stream (Plex) fills: "Buffering 42%".
    private readonly TextBlock _waitingText = G.Text("", "body numeric");
    private readonly GlassPanel _waitingPill = new() { HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(T.Space.L, T.Space.S) };
    private readonly StackPanel _waiting = new() { Spacing = T.Space.L, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _panel = new() { VerticalAlignment = VerticalAlignment.Bottom };
    // The names' own room at their sides is outside the safe edge: the first word stands on it.
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(T.SafeArea.Horizontal - T.Space.M, 0, 0, T.Space.L) };
    private readonly Panel _tabContent = new();
    private readonly GlassPanel _upNext = new();
    private readonly TextBlock _upNextTitle = G.Text("", "subtitle");
    private readonly TextBlock _upNextHeading = G.Text("Up next", "body secondary");
    private readonly TextBlock _upNextHint = G.Text("", "caption tertiary");
    private readonly CouchButton _skip = new() { Focusable = false };
    private readonly Panel _problem = new();
    // P6: "Find subtitles" over the film, in the panel's place while it is open.
    private readonly Panel _search = new();
    private SubtitleSearchView? _searchView;

    public PlayerOverlayView(PlayerViewModel vm)
    {
        _vm = vm;
        Width = T.ReferenceWidth;
        Height = T.ReferenceHeight;
        ClipToBounds = true;
        IsHitTestVisible = false;
        Focusable = false;

        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _titleStack.Children.Add(_subtitle);
        _titleStack.Children.Add(_title);
        _starring.TextTrimming = TextTrimming.CharacterEllipsis;
        _alsoIn.TextTrimming = TextTrimming.CharacterEllipsis;
        _cast.Children.Add(_starring);
        _cast.Children.Add(_alsoIn);
        _titleStack.Children.Add(_cast);
        _top.Children.Add(new Border
        {
            Background = G.Brush("PlayerTopScrim"),
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, T.Space.Huge + T.Space.Xxl),
            Child = _titleStack,
        });

        // The time above the playhead while scrubbing: its row is always there, so nothing moves when
        // it shows.
        _scrubTime.HorizontalAlignment = HorizontalAlignment.Left;
        _thumb.Background = G.Brush("BgBase");
        _thumb.Child = _thumbImage;
        _previewChapter.TextTrimming = TextTrimming.CharacterEllipsis;
        _previewChapter.HorizontalAlignment = HorizontalAlignment.Center;
        _previewChapter.MaxWidth = T.Size.ScrubThumbWidth * 1.5;
        _preview.Children.Add(_previewChapter);
        _preview.Children.Add(_thumb);
        _previewLayer.Children.Add(_preview);
        var scrubRow = new Panel { Width = T.Size.PlayerBarWidth, Margin = new Thickness(0, 0, 0, T.Space.M), Children = { _scrubTime, _previewLayer } };
        // Equal outer columns, so "Paused" and "Loading" sit under the middle of the bar whatever the
        // times' widths.
        var timeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Margin = new Thickness(0, T.Space.S, 0, 0) };
        _remaining.HorizontalAlignment = HorizontalAlignment.Right;
        _status.HorizontalAlignment = HorizontalAlignment.Center;
        _status.TextWrapping = TextWrapping.NoWrap;
        timeRow.Children.Add(_position);
        Grid.SetColumn(_status, 1);
        timeRow.Children.Add(_status);
        Grid.SetColumn(_remaining, 2);
        timeRow.Children.Add(_remaining);
        _bottom.Children.Add(new Border
        {
            Background = G.Brush("PlayerBottomScrim"),
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(T.SafeArea.Horizontal, T.Space.Huge + T.Space.Xxl, T.SafeArea.Horizontal, T.SafeArea.Vertical),
            Child = new StackPanel { Children = { scrubRow, _progress, timeRow } },
        });

        // Over video the glass is solid: the overlay is its own window, so its frost cannot blur
        // the film under it, and credits or subtitles showed through the up-next card.
        _upNext.Classes.Add("solid");
        _panel.Margin = new Thickness(0, 0, 0, T.Size.PlayerMenuFoot(ShellAccessibility.Current.TextScale));
        _rowsScroller = new ScrollViewer
        {
            Content = _rows,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, -T.Focus.GlowRoomTop, 0, -T.Focus.GlowRoomBottom),
            Focusable = false,
        };
        _panel.Children.AddRange([_tabs, _tabContent]);
        _rowsScroller.LayoutUpdated += (_, _) => KeepFocusedLineInView();

        var playNow = new CouchButton { Content = G.IconAndText("IconPlay", "Play now"), Focusable = false, HorizontalAlignment = HorizontalAlignment.Left };
        playNow.Classes.Add("primary");
        playNow.Classes.Add("focus-preview");
        // Room for the sill under the pill: the line below stood on it.
        playNow.Margin = new Thickness(0, T.Space.Xs, 0, T.Floor.SillGap);
        _upNext.Width = T.Size.UpNextWidth;
        _upNext.HorizontalAlignment = HorizontalAlignment.Right;
        _upNext.VerticalAlignment = VerticalAlignment.Bottom;
        _upNext.Margin = new Thickness(0, 0, T.SafeArea.Horizontal, T.SafeArea.Vertical + T.Space.Huge * 2 + T.Space.Xxl);
        _upNext.Content = new StackPanel
        {
            Spacing = T.Space.M,
            Children = { _upNextHeading, _upNextTitle, playNow, _upNextHint },
        };

        // Skip intro: one calm button where the up-next card sits (they never show together), drawn
        // focused because A presses it while it shows. Not primary: the accent stays for Play.
        _skip.Classes.Add("focus-preview");
        _skip.HorizontalAlignment = HorizontalAlignment.Right;
        _skip.VerticalAlignment = VerticalAlignment.Bottom;
        _skip.Margin = _upNext.Margin;

        // Shell toasts over the film: the frame's own toast is in the shell's window, under the
        // video. Same control, same place (top right in the safe area), solid as the panel is.
        _toast.Classes.Add("solid");
        _toast.Margin = new Thickness(0, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0);
        // The player's own hints while paused (no hint bar over a film): A, Y "What did they say?", B.
        _hints.Margin = new Thickness(0, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0);
        _hints.Hints = ReplayWords.PlayerHints;

        _waitingPill.Content = _waitingText;
        _waiting.Children.Add(_spinner);
        _waiting.Children.Add(_waitingPill);
        // The panel on a layer of its own, over the rest (nothing else stands where it does): a press
        // in it draws the panel alone, not the whole picture with it (MpvOverlayPresenter).
        RestLayer = new Panel { Children = { _dim, _ink, _top, _bottom, _waiting, _upNext, _skip, _hints, _search, _problem, _toast } };
        PanelLayer = new Panel { Children = { _panel } };
        // Words in plain grey smoothing. The default colours each letter's edges for an opaque screen, and
        // on a see-through picture it leaves no alpha: mpv then drew nothing of any word up to 48 pixels
        // high (the age rating's box stood empty on the TV, 2026-12-22). On the layers themselves,
        // because each is drawn on its own and takes nothing from what is above it.
        foreach (var layer in new[] { RestLayer, PanelLayer }) TextOptions.SetTextRenderingMode(layer, TextRenderingMode.Antialias);
        // As high as the menu can be, at the foot: what is drawn for a press is no more than that.
        var foot = new Panel { Height = T.Size.PlayerMenuRoom, VerticalAlignment = VerticalAlignment.Bottom, Children = { PanelLayer } };
        Content = new Panel { Children = { RestLayer, foot } };
        foreach (var c in new Control[] { _dim, _ink, _top, _bottom, _waiting, _panel, _upNext, _skip, _preview }) Fades(c);

        _vm.Changed += Render;
        Render();
    }

    /// <summary>Stops following the view model.</summary>
    public void Detach() => _vm.Changed -= Render;

    /// <summary>True when something is on screen (the overlay window hides itself otherwise).</summary>

    public bool HasContent => _vm.Phase == PlayerPhase.Failed || _vm.Overlay != OverlayMode.Hidden || _vm.UpNextVisible || _vm.SkipVisible || _vm.IsLoading || _vm.SubtitleSearch is not null
        || _vm.Toast is not null;

    /// <summary>The scrub preview as drawn: the thumbnail's frame, its picture, the chapter's name
    /// (for tests).</summary>
    public Border PreviewThumb => _thumb;
    public Image PreviewImage => _thumbImage;
    public TextBlock PreviewChapter => _previewChapter;
    public Control Preview => _preview;
    public TextBlock ScrubTime => _scrubTime;

    /// <summary>The toast over the film (for tests).</summary>
    public CouchToast ToastView => _toast;

    /// <summary>The player's own hints (paused), for tests.</summary>
    public CouchHintBar HintsView => _hints;

    /// <summary>The Skip intro button as drawn (for tests).</summary>
    public CouchButton SkipButton => _skip;

    public event Action? ContentChanged;

    /// <summary>Everything but the menu, filling the canvas, and the menu, filling the foot of it (Size.PlayerMenuRoom).</summary>
    public Panel RestLayer { get; }
    public Panel PanelLayer { get; }

    /// <summary>Go up when their layer has something else to draw: a press in the panel leaves the rest
    /// as it was, and the clock the panel.</summary>
    public int RestVersion { get; private set; }
    public int PanelVersion { get; private set; }

    /// <summary>The panel is open (it may still be fading in; closed, still fading out).</summary>
    public bool PanelOpen => _vm.Overlay == OverlayMode.Panel && _vm.SubtitleSearch is null && _vm.Phase != PlayerPhase.Failed;

    private int _restState;
    private bool _panelWasOpen;

    /// <summary>The view follows the state just rendered: which layers changed, then whoever draws them.</summary>
    private void Announce()
    {
        var h = new HashCode();
        h.Add(_vm.Phase); h.Add(_subtitle.Text); h.Add(_title.Text); h.Add(_titleStack.Margin);
        h.Add(_cast.Opacity); h.Add(_starring.Text); h.Add(_alsoIn.Text);
        h.Add(_progress.Value); foreach (var mark in _progress.Marks ?? []) h.Add(mark); h.Add(_progress.ShowHead);
        h.Add(_position.Text); h.Add(_remaining.Text); h.Add(_status.Text);
        h.Add(_scrubTime.Text); h.Add(_scrubTime.Margin); h.Add(_preview.Opacity); h.Add(_thumbImage.Source); h.Add(_thumb.IsVisible);
        h.Add(_previewChapter.Text); h.Add(Canvas.GetLeft(_preview));
        h.Add(_vm.Toast); h.Add(_hints.Opacity); h.Add(_vm.Overlay != OverlayMode.Hidden); h.Add(_vm.IsPaused); h.Add(_vm.RefreshNote);
        h.Add(_vm.IsLoading); h.Add(_vm.WaitingText); h.Add(_vm.UpNextVisible); h.Add(_upNextTitle.Text); h.Add(_upNextHeading.Text); h.Add(_upNextHint.Text);
        h.Add(_hints.Hints); h.Add(_vm.SkipVisible); h.Add(_skip.Tag); h.Add(_vm.Overlay == OverlayMode.Panel);
        int state = h.ToHashCode();
        // The subtitle search draws itself from its own view model: any change may be one of its.
        if (state != _restState || _vm.SubtitleSearch is not null) RestVersion++;
        _restState = state;
        if (PanelOpen != _panelWasOpen) PanelVersion++;
        _panelWasOpen = PanelOpen;
        ContentChanged?.Invoke();
    }

    /// <summary>The panel's tab names as drawn (for tests).</summary>
    public IReadOnlyList<CouchChip> TabChips => _tabs.Children.OfType<CouchChip>().ToList();

    /// <summary>The open tab's cards that stand whole on screen (for tests).</summary>
    public IReadOnlyList<CouchListRow> PanelRowsShown => PanelRowsAll.Where(IsInView).ToList();

    /// <summary>Every card of the open tab, on screen or scrolled past (for tests).</summary>
    public IReadOnlyList<CouchListRow> PanelRowsAll => _rowsScroller.Parent is null ? [] : _rows.Children.OfType<CouchListRow>().ToList();

    /// <summary>The panel itself (for tests).</summary>
    public Control PanelView => _panel;

    /// <summary>True when the card stands whole on the screen.</summary>
    private bool IsInView(Control line)
    {
        double left = _rows.Margin.Left + line.Bounds.X - _rowsScroller.Offset.X;
        return left >= -0.5 && left + line.Bounds.Width <= _rowsScroller.Viewport.Width + 0.5;
    }

    // Drawn again once in the tree: the scrub time is placed by its measured width, which needs the styles.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Render();
    }

    /// <summary>
    /// Drawn inside the video (MpvOverlayPresenter): the pause's dim changes in one step, not a
    /// fade. The overlay reaches mpv in bands, one command each; a fade over the whole picture
    /// changed every band on every frame, and mpv showed them landing one after another, lines
    /// running down the screen as it darkened.
    /// </summary>
    public void DimInOneStep() => _dim.Transitions = null;

    private static void Fades(Control c)

    {
        c.Opacity = 0;
        c.Transitions = CouchMotion.FadeIn();
    }

    private void Render()
    {
        if (_vm.Phase == PlayerPhase.Failed && _vm.Problem is { } p)
        {
            _dim.Opacity = _ink.Opacity = _top.Opacity = _bottom.Opacity = _waiting.Opacity = _panel.Opacity = _upNext.Opacity = _skip.Opacity = 0;
            _waiting.IsVisible = _spinner.IsVisible = false;
            if (_problem.Children.Count == 0)
            {
                var back = new CouchButton { Content = G.IconAndText("IconBack", "Back"), Focusable = false, HorizontalAlignment = HorizontalAlignment.Left };
                back.Classes.Add("focus-preview");
                _problem.Children.Add(new Border { Background = G.Brush("Scrim") });
                // The one error pattern (as the error screens): what happened, what to do, Back.
                _problem.Children.Add(new CouchErrorView { Title = p.Title, Message = p.Text, Steps = p.Steps, Detail = p.Detail, Content = back });
            }
            Announce();
            return;
        }

        bool panel = _vm.Overlay == OverlayMode.Panel;
        bool transport = _vm.Overlay != OverlayMode.Hidden;
        _subtitle.Text = _vm.Subtitle;
        _title.Text = _vm.Title;
        RenderCast();
        _progress.Value = _vm.Progress;
        _progress.Marks = _vm.ChapterMarks;
        _progress.ShowHead = _vm.ShowsPlayhead;
        _position.Text = _vm.IsLoading && _vm.Position == TimeSpan.Zero ? "" : _vm.PositionText;
        _remaining.Text = _vm.RemainingLine;
        _status.Text = _vm.RefreshNote ?? _vm.ReplayNote ?? (_vm.IsLoading ? (_vm.Phase == PlayerPhase.Starting ? "Loading" : "Buffering") : _vm.IsPaused ? "Paused" : "");

        bool preview = _vm.PreviewVisible;
        _scrubTime.Text = preview ? _vm.PositionText : "";
        _scrubTime.Opacity = preview ? 1 : 0;
        // Measured only once in the tree: a TextBlock measured before it is styled keeps the unstyled size.
        if (preview && TopLevel.GetTopLevel(this) is not null)
        {

            // Centred over the playhead, kept inside the bar's width.
            _scrubTime.Measure(Size.Infinity);
            double w = _scrubTime.DesiredSize.Width - _scrubTime.Margin.Left - _scrubTime.Margin.Right; // DesiredSize includes the margin

            _scrubTime.Margin = new Thickness(PreviewX(_vm.Progress, w), 0, 0, 0);
        }
        RenderPreview(preview);
        RenderToast();
        // A toast takes the top right while it shows.
        bool hints = (_vm.IsPaused && transport || panel) && _vm.Phase == PlayerPhase.Playing && _vm.SubtitleSearch is null && _vm.Toast is null;
        _hints.Opacity = hints ? 1 : 0;
        // The words stay as they were while they fade out.
        if (hints) _hints.Hints = panel ? _vm.Adjusting ? PlayerMenuWords.AdjustHints : PlayerMenuWords.Hints : ReplayWords.PlayerHints;
        // The title gives the hints their room (top right) while they show; it is cut with an
        // ellipsis before it reaches them.
        double room = 0;
        if (hints && TopLevel.GetTopLevel(this) is not null)
        {
            _hints.Measure(Size.Infinity);
            room = _hints.DesiredSize.Width - _hints.Margin.Right + T.Space.Xl;
        }
        _titleStack.Margin = new Thickness(0, 0, room, 0);

        // The menu leaves the picture clear above it, and has its own ink at the foot.
        _dim.Opacity = _vm.IsPaused && transport && !(panel && PanelOpen) && _vm.RefreshNote is null ? 1 : 0;
        _ink.Opacity = PanelOpen ? 1 : 0;
        _top.Opacity = transport && !panel ? 1 : 0;
        _bottom.Opacity = transport ? 1 : 0;
        _waiting.Opacity = _vm.IsLoading ? 1 : 0;
        // The spinner too: it asks for frames while it is visible itself, all through the film.
        _waiting.IsVisible = _spinner.IsVisible = _vm.IsLoading;
        _waitingText.Text = _vm.WaitingText ?? "";
        _waitingPill.IsVisible = _vm.WaitingText is not null;
        RenderSearch();
        _panel.Opacity = PanelOpen ? 1 : 0;
        if (panel) RenderPanel();

        _upNext.Opacity = _vm.UpNextVisible ? 1 : 0;
        _upNextTitle.Text = _vm.UpNextTitle;
        // "Still watching?" asks in the same card, so the screen keeps one place for what comes next.
        bool asking = _vm.UpNextVisible && _vm.AskingStillWatching;
        _upNextHeading.Text = asking ? "Still watching?" : "Up next";
        // The B line names a button, so it follows the pad rule (CouchHintBar.PadOnly); the
        // still-watching line names none and always shows.
        _upNextHint.Text = asking ? "Otherwise playback stops after this episode"
            : $"{CouchButtonGlyph.WordFor(HintButton.B, CouchButtonGlyph.Family)} to keep watching";
        _upNextHint.IsVisible = asking || CouchHintBar.HintsShown;

        // The label stays while it fades out, so the words do not change as it leaves.
        if (_vm.SkipLabel is { } skip && (_skip.Tag as string) != skip)
        {
            _skip.Content = G.IconAndText("IconNext", skip);
            _skip.Tag = skip;
        }
        _skip.Opacity = _vm.SkipVisible ? 1 : 0;
        Announce();
    }

    /// <summary>Where something <paramref name="width"/> wide sits on the bar so it is centred over
    /// the playhead, kept inside the bar.</summary>
    public static double PreviewX(double progress, double width) =>
        Math.Clamp(progress * T.Size.PlayerBarWidth - width / 2, 0, Math.Max(0, T.Size.PlayerBarWidth - width));

    /// <summary>
    /// The thumbnail and the chapter's name above the scrub time, centred over the playhead and
    /// kept inside the bar. Without a strip (not made yet) only the time and the name show. The
    /// picture is the strip's own crop, never decoded here (TrickplayStrip).
    /// </summary>
    private void RenderPreview(bool preview)
    {
        var tile = _vm.PreviewTile;
        var image = tile is { } t && _vm.Strip is { } strip ? strip.Image(t) : null;
        if (tile is { } size)
        {
            _thumb.Height = Math.Round(T.Size.ScrubThumbWidth * size.Height / Math.Max(1, size.Width));
            // A sheet still decoding keeps the last picture rather than flashing empty.
            if (image is not null) _thumbImage.Source = image;
        }
        else if (_vm.Strip is null) _thumbImage.Source = null;
        _thumb.IsVisible = tile is not null && _thumbImage.Source is not null;
        _previewChapter.Text = _vm.PreviewChapter ?? "";
        _previewChapter.IsVisible = _vm.PreviewChapter is not null;
        _preview.Opacity = preview && (_thumb.IsVisible || _previewChapter.IsVisible) ? 1 : 0;
        if (!preview) return;
        double width = _thumb.IsVisible ? T.Size.ScrubThumbWidth : 0;
        double chapterHeight = 0;
        if (_previewChapter.IsVisible && TopLevel.GetTopLevel(this) is not null)
        {
            _previewChapter.Measure(Size.Infinity);
            width = Math.Max(width, _previewChapter.DesiredSize.Width);
            chapterHeight = _previewChapter.DesiredSize.Height;
        }
        _preview.Width = width;
        // Its foot a small gap above the scrub time's row; centred over the playhead.
        double height = (_thumb.IsVisible ? _thumb.Height : 0) + (_previewChapter.IsVisible ? chapterHeight + (_thumb.IsVisible ? T.Space.S : 0) : 0);
        Canvas.SetLeft(_preview, PreviewX(_vm.Progress, width));
        Canvas.SetTop(_preview, -height - T.Space.S);
    }

    private void RenderToast()
    {
        if (_vm.Toast is { } toast)
        {
            if ((_toast.Content as TextBlock)?.Text != toast.Text) _toast.Content = new TextBlock { Text = toast.Text, TextWrapping = TextWrapping.Wrap };
            _toast.Kind = toast.Kind;
            _toast.IsOpen = true;
        }
        else _toast.IsOpen = false;
    }

    /// <summary>The subtitle search's list (its own view follows its view model), shown while it is
    /// open.</summary>
    private void RenderSearch()
    {
        if (ReferenceEquals(_searchView?.ViewModel, _vm.SubtitleSearch)) return;
        _searchView?.Detach();
        _search.Children.Clear();
        _searchView = _vm.SubtitleSearch is { } s ? new SubtitleSearchView(s) : null;
        if (_searchView is not null) _search.Children.Add(_searchView);
    }

    /// <summary>The subtitle search's list as drawn, or null (for tests).</summary>
    public SubtitleSearchView? SearchShown => _searchView;

    private void RenderCast()
    {
        var cast = _vm.PausedCast;
        _cast.Opacity = cast.Count > 0 ? 1 : 0;
        if (cast.Count == 0) return;
        _starring.Text = PauseCast.Starring(cast);
        _alsoIn.Text = PauseCast.AlsoIn(cast) ?? "";
        _alsoIn.IsVisible = _alsoIn.Text.Length > 0;
    }

    private sealed record PanelState(PanelTab Tab, bool OnTabs, bool Adjusting, int Focused, int TabCount, string? Title, string? Subtitle, string? Info, string? Certification, string? Sound, string? Overview, IReadOnlyList<PanelItem> Items)
    {
        public bool Same(PanelState? o) => o is not null && this == (o with { Items = Items }) && Items.SequenceEqual(o.Items);
    }

    private PanelState? _panelState;

    private void RenderPanel()
    {
        // The film's clock and the player's own events come here too: only a change in the panel builds it again.
        var state = new PanelState(_vm.Tab, _vm.FocusOnTabs, _vm.Adjusting, _vm.FocusedItem, _vm.Tabs.Count, _vm.Title, _vm.Subtitle, _vm.InfoLine, _vm.Certification, _vm.SoundBadge, _vm.Overview, _vm.Items);
        if (state.Same(_panelState)) return;
        _panelState = state;
        PanelVersion++;
        _tabs.Children.Clear();
        foreach (var tab in _vm.Tabs)
        {
            var chip = new CouchChip { Content = PlayerViewModel.TabName(tab), Focusable = false, IsSelected = tab == _vm.Tab };
            chip.Classes.Add("still"); // made anew on every press: the new look at once, no fade to wait for
            chip.Classes.Add("view");
            chip.Classes.Add("name");
            chip.Classes.Add("tab");
            if (tab == _vm.Tab && _vm.FocusOnTabs) chip.Classes.Add("focus-preview");
            _tabs.Children.Add(chip);
        }

        _rows.Children.Clear();
        _lines.Clear();
        if (_vm.Tab == PanelTab.Info)
        {
            _rowsTab = null;
            _tabContent.Children.Clear();
            _tabContent.Children.Add(InfoTab());
            // Laid out now: the frame drawn for this press already shows it.
            if (TopLevel.GetTopLevel(this) is not null) UpdateLayout();
            return;
        }
        // The scroller stays in the tree while a tab with cards is open: only its cards change.
        if (_rowsScroller.Parent is null)
        {
            _tabContent.Children.Clear();
            _tabContent.Children.Add(_rowsScroller);
        }
        // Another tab starts at the head of its line.
        if (_rowsTab != _vm.Tab) _rowsScroller.Offset = default;
        _rowsTab = _vm.Tab;
        var items = _vm.Items;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            // A group is a wider gap in the line; what it is stands on its cards ("Small", "Size").
            if (item.IsHeading) continue;
            var row = PanelCard(item);
            if (_rows.Children.Count > 0 && (item.StartsGroup || items[i - 1].IsHeading)) row.Margin = new Thickness(T.Space.Xl, 0, 0, 0);
            row.Classes.Add("still");
            if (i == _vm.FocusedItem && !_vm.FocusOnTabs)
            {
                row.Classes.Add("focus-preview");
                if (_vm.Adjusting) row.Classes.Add("held");
            }
            _rows.Children.Add(row);
            _lines.Add((i, row));
        }
        if (_vm.Tab == PanelTab.Audio && !items.Any(x => x.Kind == PanelItemKind.Audio)) 
            _rows.Children.Add(new TextBlock { Text = "No sound tracks in this file", Height = T.Size.PlayerCardHeight, Classes = { "body", "secondary" } });
        // Laid out now when on screen, so the list never draws a frame at the old offset.
        if (TopLevel.GetTopLevel(this) is not null)
        {
            UpdateLayout();
            KeepFocusedLineInView();
        }
    }

    /// <summary>
    /// Moves the line of cards just enough to stand the focused one whole inside the safe area.
    /// Nothing moves while it already does; on the tab names the line stays.
    /// </summary>
    private void KeepFocusedLineInView()
    {
        if (_vm.Overlay != OverlayMode.Panel || _vm.Tab == PanelTab.Info || _vm.FocusOnTabs || _rowsScroller.Parent is null) return;
        int at = _lines.FindIndex(l => l.Item == _vm.FocusedItem);
        if (at < 0) return;
        var card = _lines[at].Line.Bounds;
        double viewport = _rowsScroller.Viewport.Width;
        if (viewport <= 0 || card.Width <= 0) return;
        double x = _rowsScroller.Offset.X;
        // The cards' line starts a safe margin in, and keeps one after its last card.
        double end = card.Right + 2 * T.SafeArea.Horizontal - viewport;
        if (card.Left < x) x = card.Left;
        else if (end > x) x = end;
        x = Math.Clamp(x, 0, Math.Max(0, _rowsScroller.Extent.Width - viewport));
        if (Math.Abs(x - _rowsScroller.Offset.X) > 0.5) _rowsScroller.Offset = new Vector(x, 0);
    }

    /// <summary>
    /// A card of the menu, in the quick menu's shape (theme PlayerCard): the choice in use has the
    /// wood tick, a switch that is on too; Sync and Timing carry their value, between chevrons while
    /// held (class "held").
    /// </summary>
    internal static CouchListRow PanelCard(PanelItem item)
    {
        var (name, under) = item.Words;
        var card = new CouchListRow
        {
            Theme = Host.ScreenCanvas.Resource<Avalonia.Styling.ControlTheme>("PlayerCard"),
            Title = name,
            Value = under,
            Icon = item.IsSelected ? G.Icon("IconCheck") : item.Kind switch
            {
                PanelItemKind.WhatDidTheySay => G.Icon("IconRestart"),
                PanelItemKind.AudioSync or PanelItemKind.SubtitleTiming => G.Icon("IconClock"),
                PanelItemKind.FindSubtitles => G.Icon("IconSearch"),
                _ => null,
            },
            Focusable = false,
        };
        if (item.IsSelected) card.Classes.Add("chosen");
        return card;
    }

    /// <summary>The Tag on the Info tab's sound badge ("Dolby Atmos", "DTS:X"), for tests and
    /// screenshots.</summary>
    public const string SoundBadgeTag = "sound-badge";

    /// <summary>
    /// Info: the title and its facts on one line (the certification's and the sound's badges at its
    /// ends), the story under it, in the cards' height so the tab names stay where they are.
    /// </summary>
    private StackPanel InfoTab()
    {
        var column = new StackPanel
        {
            Spacing = T.Space.S, MinHeight = T.Size.PlayerCardHeight, Width = T.Size.PlayerInfoWidth,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(T.SafeArea.Horizontal, 0, 0, 0),
        };
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.S };
        if (_vm.Certification is { } c) meta.Children.Add(new RatingBadge { Text = c, VerticalAlignment = VerticalAlignment.Center });
        // An episode's line ("S1 · E3 · Pilot") or a film's part; a film's year is already on the meta line.
        string? sub = _vm.Subtitle is { Length: > 0 } x && x != _vm.Current.Info.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture) ? x : null;
        string facts = string.Join(" · ", new[] { sub, _vm.InfoLine }.Where(words => words is not null));
        if (facts.Length > 0) meta.Children.Add(Fact(facts));
        // Sound going to the receiver as it is: the same outlined badge as the certification's.
        if (_vm.SoundBadge is { } sound) meta.Children.Add(new RatingBadge { Text = sound, Tag = SoundBadgeTag, VerticalAlignment = VerticalAlignment.Center });
        var title = G.Text(_vm.Title, "subtitle");
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.TextWrapping = TextWrapping.NoWrap;
        title.Margin = new Thickness(0, 0, T.Space.L, 0);
        // The facts keep their room; a long title is cut before them.
        var head = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left };
        DockPanel.SetDock(meta, Dock.Right);
        head.Children.Add(meta);
        head.Children.Add(title);
        column.Children.Add(head);
        if (_vm.Overview is { Length: > 0 } overview)
        {
            var text = G.Text(overview, "body");
            text.TextWrapping = TextWrapping.Wrap;
            text.MaxLines = InfoLines;
            text.TextTrimming = TextTrimming.WordEllipsis;
            column.Children.Add(text);
        }
        return column;

        static TextBlock Fact(string words)
        {
            var text = G.Text(words, "body secondary");
            text.VerticalAlignment = VerticalAlignment.Center;
            text.TextWrapping = TextWrapping.NoWrap;
            return text;
        }
    }

    private const int InfoLines = 3;
}

/// <summary>What the buttons do while the player's menu is open.</summary>
public static class PlayerMenuWords
{
    public static readonly IReadOnlyList<ButtonHint> Hints = [new(HintButton.A, "Choose"), new(HintButton.B, "Close"), new(HintButton.RB, "Next tab")];

    /// <summary>Sync or Timing is held: Left and Right change it.</summary>
    public static readonly IReadOnlyList<ButtonHint> AdjustHints = [new(HintButton.A, "Done")];
}
