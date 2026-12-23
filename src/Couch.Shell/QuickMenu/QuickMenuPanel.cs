using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Couch.Core.Power;
using Couch.Core.QuickMenu;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.QuickMenu;

/// <summary>
/// What the quick menu looks like: a dock at the foot of the screen, over
/// what is in front and a rise of ink. The game's or app's name, the time and how long it has run; at the
/// right what plays and what B and View do; a wood floor line; under it one row of cards: set apart
/// at the start Go to (on Maru's pages) or Back to Maru (over a web app), then the Volume (Up and Down change it, A mutes; "Speakers" while surround plays), where the sound plays,
/// Mouse mode, the FPS counter, and set apart Quit game, Exit to desktop and Power.
/// Left and Right move along the dock. A list (sound devices, power, the speakers) and a question
/// take the name's place over the floor while the dock stays, quiet, under it; B goes back to the
/// card that opened it. A press that only changes a value updates the cards in place, so the focus
/// stays. Built from the design system only (the rows' dock looks, Design/Controls.axaml).
/// </summary>
public sealed class QuickMenuPanel : UserControl
{
    private readonly QuickMenuModel _model;
    // Over the floor (the name, or a list or a question), and the dock's cards under it.
    private readonly Panel _upper = new() { Margin = new Thickness(T.SafeArea.Horizontal, 0, T.SafeArea.Horizontal, T.Floor.DockNameGap) };
    private readonly StackPanel _dock = new() { Orientation = Orientation.Horizontal, Spacing = T.Floor.DockGap, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Panel _foot = new() { MinHeight = T.Type.Caption.LineHeight };
    private readonly NowPlayingSection _music;
    private readonly double _scale = Design.ShellAccessibility.Current.TextScale;
    // The time line (QuickMenuShowsTime) and its clock: read again every few seconds while the menu is up.
    private TextBlock? _time;
    private readonly Avalonia.Threading.DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(5) };

    // The menu as last built, so a change of a value only updates it (the focus stays).
    private QuickMenuView _built = QuickMenuView.Closed;
    private string _dockShape = "";
    private readonly List<CouchPressable> _cards = [];
    private CouchSliderRow? _volume;
    private CouchListRow? _soundRow;
    private CouchToggleRow? _mouseRow, _fpsRow;
    private TextBlock? _message, _footer, _hint;
    // The card that opened a list, focused again when the list goes back (tvOS focus memory).
    private QuickMenuItem? _menuReturn;
    private PowerChoice? _powerReturn;

    /// <summary>The sliders: the volume, or one per speaker in the speakers' list (tests and screenshots).</summary>
    public List<CouchStepperRow> Sliders { get; } = [];

    /// <summary>The one volume slider (null while surround plays; tests).</summary>
    public CouchSliderRow? VolumeSlider => _volume;

    public QuickMenuPanel(QuickMenuModel model)
    {
        _model = model;
        _music = new NowPlayingSection(model) { HorizontalAlignment = HorizontalAlignment.Right };
        Width = T.ReferenceWidth;
        Height = T.ReferenceHeight;
        ClipToBounds = false; // the ink reaches past the foot while the menu slides
        _dock.Margin = new Thickness(T.SafeArea.Horizontal, T.Floor.DockCardY - T.Floor.DockLineY - T.Floor.WoodLineHeight, T.SafeArea.Horizontal, 0);
        // The hints' line is centred at DockHintY; with bigger text it grows upwards, and the dock with it.
        double half = T.Type.Caption.LineHeight / 2;
        _foot.Margin = new Thickness(T.SafeArea.Horizontal, T.Floor.DockHintY - half - T.Floor.DockCardY - T.Floor.DockCardHeight, T.SafeArea.Horizontal, T.ReferenceHeight - T.Floor.DockHintY - half);
        var column = new StackPanel { Children = { _upper, new FloorLine(), _dock, _foot } };
        // The ink rises with what stands on it, so a list over the floor has the same dark behind it as the name.
        // A little past the foot too: the slide's spring overshoots, and the game showed as a strip under it.
        var ink = new Border { Margin = new Thickness(0, -T.Floor.DockFadeRoom, 0, -T.Space.M), IsHitTestVisible = false };
        ink.Bind(Border.BackgroundProperty, ink.GetResourceObservable("DockScrim"));
        Content = new Panel { VerticalAlignment = VerticalAlignment.Bottom, Children = { ink, column } };
        SidePanelMotion.SetFromFoot(this, true);
        model.Changed += Rebuild;
        model.MusicChanged += OnMusicChanged;
        _clock.Tick += (_, _) => { if (_time is not null) _time.Text = _model.TimeLine() ?? ""; };
        AttachedToVisualTree += (_, _) => { if (_model.ShowsTime) _clock.Start(); };
        DetachedFromVisualTree += (_, _) => _clock.Stop();
        // The line under the dock names what the focused card does with other buttons (the volume).
        AddHandler(GotFocusEvent, (_, _) => WriteHint(), Avalonia.Interactivity.RoutingStrategies.Bubble);
        Rebuild();
    }

    /// <summary>The time and how long the game has run, beside the title (null when the setting is off; tests).</summary>
    public TextBlock? TimeView => _time;

    /// <summary>Now playing, over the floor at the right (tests and screenshots).</summary>
    public NowPlayingSection Music => _music;

    /// <summary>What B and View do, at the right over the floor (tests).</summary>
    public TextBlock? FooterView => _footer;

    /// <summary>The line under the dock: what the other buttons do on the focused card (tests).</summary>
    public TextBlock? HintView => _hint;

    /// <summary>The dock's cards, left to right, whatever is open over them (tests).</summary>
    public IReadOnlyList<CouchPressable> Cards => _cards;

    /// <summary>What plays changed: only that section follows, so the focus stays; it goes without a word, the focus then on the first row.</summary>
    private void OnMusicChanged()
    {
        bool focusedIn = _music.IsKeyboardFocusWithin;
        _music.Show();
        if (focusedIn && !_music.IsVisible) FocusFirst();
    }

    /// <summary>What can have focus now: the dock's cards, or the cards or buttons of what is open over it.</summary>
    public List<CouchPressable> Pressables { get; } = [];

    /// <summary>Focus on the first card (or Cancel on the question, the safe choice).</summary>
    public void FocusFirst()
    {
        // The question opens on Cancel, the safe choice, which comes first (as in every question).
        var target = Pressables.Count > 0 ? Pressables[0] : null;
        target?.Focus(NavigationMethod.Directional);
    }

    /// <summary>Focus where this view was left: the card that opened the list just closed, else the first.</summary>
    private void FocusRemembered()
    {
        object? tag = _model.View switch
        {
            QuickMenuView.Menu => _menuReturn,
            QuickMenuView.Power => _powerReturn,
            // On the space you are in, so A does nothing surprising.
            QuickMenuView.Places => _model.Places.FirstOrDefault(p => p.Here),
            _ => null,
        };
        var target = tag is null ? null : Pressables.Find(p => Equals(p.Tag, tag));
        if (target is null) FocusFirst();
        else target.Focus(NavigationMethod.Directional);
    }

    /// <summary>For screenshots: the focus look on one of them without taking focus.</summary>
    public void PreviewFocus(int index)
    {
        if (index >= 0 && index < Pressables.Count) Pressables[index].Classes.Add("focus-preview");
        WriteHint(index >= 0 && index < Pressables.Count ? Pressables[index] : null);
    }

    /// <summary>What decides the dock's cards: with the same shape they stay and only take new values.</summary>
    private string Shape() => $"{string.Join(',', _model.Items)}|{_model.Over}|{_model.VolumeOnTv}";

    private void Rebuild()
    {
        // Closed: the window hides in the same turn and the next open makes a new model and panel,
        // so the cards are left as they were (building them again read the sound devices twice).
        if (!_model.IsOpen && Pressables.Count > 0) return;
        bool menu = _model.View == QuickMenuView.Menu;
        string shape = Shape();
        bool sameDock = shape == _dockShape && _cards.Count > 0;
        // A value changed on the menu (the volume, a switch the agent could not flip): the cards
        // stay and take the new values, so the focus stays on the card pressed.
        if (menu && _built == QuickMenuView.Menu && sameDock)
        {
            RefreshMenu();
            return;
        }
        bool hadFocus = Pressables.Exists(p => p.IsFocused);
        Pressables.Clear();
        Sliders.Clear();
        _upper.Children.Clear();
        _time = _message = _footer = null;
        if (!sameDock) BuildDock();
        _dockShape = shape;
        _dock.IsEnabled = menu;
        foreach (var card in _cards) card.Classes.Set("selected", !menu && Equals(card.Tag, _menuReturn));
        switch (_model.View)
        {
            case QuickMenuView.ConfirmQuit: BuildQuestion(); break;
            case QuickMenuView.ConfirmDesk: BuildDeskQuestion(); break;
            case QuickMenuView.Power: BuildPower(); break;
            case QuickMenuView.ConfirmPower: BuildPowerQuestion(); break;
            case QuickMenuView.SleepTimer: BuildTimer(); break;
            case QuickMenuView.Sound: BuildSound(); break;
            case QuickMenuView.Speakers: BuildSpeakers(); break;
            case QuickMenuView.Places: BuildPlaces(); break;
            default: BuildMenu(); break;
        }
        // Another list over the floor fades up where the last one stood; the dock under it stays. The menu's
        // first words come in with the panel itself.
        if (_built != _model.View && _built != QuickMenuView.Closed && IsLoaded) Design.CouchMotion.Arrive(_upper);
        _built = _model.View;
        WriteHint();
        if (hadFocus) Avalonia.Threading.Dispatcher.UIThread.Post(FocusRemembered, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>The menu itself: the game's name and the time over the floor, the dock's cards with the focus.</summary>
    private void BuildMenu()
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Spacing = T.Space.Xs };
        string? time = _model.TimeLine();
        // With no game the time is the heading; with neither, the floor starts the menu.
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.L };
        if (_model.Over is { } over)
        {
            var name = Text(over, "title");
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.MaxWidth = T.Size.TopShelfTextWidth;
            line.Children.Add(name);
        }
        if (time is not null)
        {
            _time = Text(time, _model.Over is null ? "title numeric" : "body secondary numeric");
            _time.VerticalAlignment = VerticalAlignment.Bottom;
            // On the name's baseline.
            if (_model.Over is not null) _time.Margin = new Thickness(0, 0, 0, T.Space.Xs);
            line.Children.Add(_time);
        }
        if (line.Children.Count > 0) words.Children.Add(line);
        _message = Text(_model.Message ?? "", "caption secondary");
        _message.IsVisible = _model.Message is not null;
        words.Children.Add(_message);
        bool game1 = _model.Game is not null;
        _footer = CouchHintBar.PadOnly(Text("", "caption tertiary"), family => Footer(family, game1));
        // What plays on the PC, only while there is something (NowPlayingSection), over what B and View do.
        Over(words, _music, _footer);
        _music.Show();
        Pressables.AddRange(_cards);
        Sliders.AddRange(_cards.OfType<CouchStepperRow>());
        RefreshMenu();
    }

    /// <summary>Puts this over the floor: the words at the left, and at the right these, one over the other.</summary>
    private void Over(Control left, params Control[] right)
    {
        var side = new StackPanel { Spacing = T.Space.M, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var c in right)
        {
            // The music section is kept from view to view.
            (c.Parent as Panel)?.Children.Remove(c);
            c.HorizontalAlignment = HorizontalAlignment.Right;
            side.Children.Add(c);
        }
        // The last line at the right stands on the name's baseline.
        if (right[^1] is TextBlock last) last.Margin = new Thickness(0, 0, 0, T.Space.Xs);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = T.Space.Xl, Children = { left, side } };
        Grid.SetColumn(side, 1);
        _upper.Children.Add(grid);
    }

    private void BuildDock()
    {
        _dock.Children.Clear();
        _cards.Clear();
        _volume = null;
        _soundRow = null;
        _mouseRow = _fpsRow = null;
        var items = _model.Items;
        // Where to: apart at the start, as leaving is at the end.
        foreach (var item in new[] { QuickMenuItem.BackToMaru, QuickMenuItem.GoTo })
        {
            if (!items.Contains(item)) continue;
            var row = Row(item);
            row.Margin = new Thickness(0, 0, T.Floor.DockGroupGap, 0);
            _cards.Add(row);
        }
        int groups = _cards.Count + 1;
        if (_model.ShowsChannels)
        {
            var speakers = Dress(new CouchListRow { Title = SpeakersTitle, Value = "Surround", Icon = ScreenCanvas.Resource<Geometry>("IconSound"), Tag = QuickMenuItem.ChannelSoundbar });
            speakers.Click += (_, _) => { _menuReturn = QuickMenuItem.ChannelSoundbar; _model.ShowSpeakers(); };
            _cards.Add(speakers);
        }
        else if (items.Contains(QuickMenuItem.VolumeUp)) _cards.Add(_volume = NewVolumeSlider());
        if (items.Contains(QuickMenuItem.Sound)) _cards.Add(_soundRow = Row(QuickMenuItem.Sound));
        if (items.Contains(QuickMenuItem.MouseMode)) _cards.Add(_mouseRow = Toggle(QuickMenuItem.MouseMode, _model.MouseModeOn));
        if (items.Contains(QuickMenuItem.FpsCounter)) _cards.Add(_fpsRow = Toggle(QuickMenuItem.FpsCounter, _model.FpsCounterOn));
        // Leaving: the game, couch mode, the PC. Set apart from the controls.
        bool first = true;
        foreach (var item in new[] { QuickMenuItem.QuitGame, QuickMenuItem.BackToDesk, QuickMenuItem.Power })
        {
            if (!items.Contains(item)) continue;
            var row = Row(item);
            if (item is QuickMenuItem.QuitGame or QuickMenuItem.BackToDesk) row.Classes.Add("destructive");
            if (first) row.Margin = new Thickness(T.Floor.DockGroupGap, 0, 0, 0);
            first = false;
            _cards.Add(row);
        }
        // Every card the same width, the volume wider; with bigger text as much wider as fits.
        int small = _cards.Count - (_volume is null ? 0 : 1);
        double room = T.ReferenceWidth - 2 * T.SafeArea.Horizontal - groups * T.Floor.DockGroupGap - T.Floor.DockGap * (_cards.Count - 1) - (_volume is null ? 0 : T.Floor.DockWideWidth);
        double width = Math.Min(T.Floor.DockCardWidth * _scale, Math.Floor(room / small));
        foreach (var card in _cards)
        {
            card.Width = ReferenceEquals(card, _volume) ? T.Floor.DockWideWidth : width;
            card.Height = T.Floor.DockCardHeight * _scale;
            _dock.Children.Add(card);
        }
    }

    /// <summary>The row in its card look.</summary>
    private static TRow Dress<TRow>(TRow row) where TRow : CouchListRow
    {
        row.Theme = ScreenCanvas.Resource<Avalonia.Styling.ControlTheme>(row is CouchSliderRow ? "DockSlider" : row is CouchToggleRow ? "DockToggle" : "DockCard");
        if (row is CouchSliderRow slider) slider.Upright = true;
        return row;
    }

    /// <summary>Values only, the cards kept: the volume, the switches, the device in use and the line over them.</summary>
    private void RefreshMenu()
    {
        if (_volume is not null) ShowVolume(_volume);
        if (_mouseRow is not null) _mouseRow.IsOn = _model.MouseModeOn ?? false;
        if (_fpsRow is not null) _fpsRow.IsOn = _model.FpsCounterOn ?? false;
        if (_soundRow is not null) _soundRow.Value = _model.SoundName;
        if (_message is not null)
        {
            _message.Text = _model.Message ?? "";
            _message.IsVisible = _model.Message is not null;
        }
    }

    /// <summary>A list over the floor: its title, a line about it, then its cards in a row like the dock's (on a second one when they are many; never with <paramref name="oneLine"/>, for short names).</summary>
    private void BuildList(string title, string? note, IReadOnlyList<CouchListRow> rows, bool oneLine = false)
    {
        var words = new StackPanel { Spacing = T.Space.Xs, Children = { Text(title, "title") } };
        if (note is not null) words.Children.Add(Text(note, "caption secondary"));
        var cards = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = T.Floor.DockGap, LineSpacing = T.Floor.DockGap + T.Floor.SillGap };
        double room = T.ReferenceWidth - 2 * T.SafeArea.Horizontal;
        double width = rows.Count == 0 ? 0 : Math.Clamp(Math.Floor((room + T.Floor.DockGap) / rows.Count) - T.Floor.DockGap, T.Floor.DockCardWidth * _scale, T.Floor.DockRowWidth * _scale);
        if (oneLine) width = Math.Min(T.Floor.DockCardWidth * _scale, Math.Floor((room - T.Floor.DockBackRoom * _scale + T.Floor.DockGap) / Math.Max(1, rows.Count)) - T.Floor.DockGap);
        foreach (var row in rows)
        {
            Dress(row);
            row.Width = width;
            row.Height = T.Floor.DockCardHeight * _scale;
            Pressables.Add(row);
            if (row is CouchStepperRow s) Sliders.Add(s);
            cards.Children.Add(row);
        }
        Over(new StackPanel { Spacing = T.Space.L, Children = { words, cards } }, CouchHintBar.PadOnly(Text("", "caption tertiary"), BackLine));
    }

    /// <summary>The Go to card and the title of its list.</summary>
    public const string GoToTitle = "Go to";

    /// <summary>The web app's way back.</summary>
    public const string BackToMaruTitle = "Back to " + Couch.Core.Brand.AppName;

    /// <summary>Maru's spaces, each with its icon; the focus is on the one you are in.</summary>
    private void BuildPlaces()
    {
        var rows = new List<CouchListRow>();
        foreach (var place in _model.Places)
        {
            var row = new CouchListRow { Title = place.Title, Icon = ScreenCanvas.Resource<Geometry>(place.Icon), Value = place.Here ? HereValue : null, Tag = place };
            row.Click += (_, _) => _model.ChoosePlace(place);
            rows.Add(row);
        }
        BuildList(GoToTitle, null, rows, oneLine: true);
    }

    /// <summary>The value of the space you are in.</summary>
    public const string HereValue = "You are here";

    private void BuildSpeakers() =>
        BuildList(SpeakersTitle, null, [.. _model.Items.Where(i => QuickMenuModel.ChannelsOf(i).Count > 0).Select(ChannelSlider)]);

    /// <summary>The speakers' card and the title of their list, while surround plays.</summary>
    public const string SpeakersTitle = "Speakers";

    /// <summary>The volume slider's title.</summary>
    public const string VolumeTitle = "Volume";

    /// <summary>The volume slider's value while muted.</summary>
    public const string MutedValue = "Muted";

    /// <summary>
    /// The one volume row, in place of Volume up, Volume down and Mute: Up and Down step it (5 %,
    /// in Windows, or the TV's own keys), A mutes and unmutes. Its bar shows the level; muted, the
    /// bar fades and the value says Muted. On the TV's own volume (its level unknown) it has no bar.
    /// </summary>
    private CouchSliderRow NewVolumeSlider()
    {
        var slider = Dress(new CouchSliderRow
        {
            Title = VolumeTitle,
            Minimum = 0,
            Maximum = 100,
            Step = (int)Math.Round(VolumeControl.Step * 100),
            Tag = QuickMenuItem.VolumeUp,
        });
        slider.StepBy = direction =>
        {
            if (!_model.VolumeOnTv && _model.Volume is { } v && !v.Muted
                && ((direction > 0 && v.Percent >= 100) || (direction < 0 && v.Percent <= 0))) return false;
            _ = _model.Choose(direction > 0 ? QuickMenuItem.VolumeUp : QuickMenuItem.VolumeDown);
            return true;
        };
        slider.Click += async (_, _) => await _model.Choose(QuickMenuItem.Mute);
        ShowVolume(slider);
        return slider;
    }

    private void ShowVolume(CouchSliderRow slider)
    {
        bool muted = _model.Volume?.Muted ?? false;
        slider.Icon = ScreenCanvas.Resource<Geometry>(muted ? "IconMute" : "IconSound");
        slider.ShowsLevel = !_model.VolumeOnTv && _model.Volume is not null;
        slider.Dimmed = muted;
        if (_model.Volume is { } v) slider.Number = v.Percent;
        slider.Formatter = _ => VolumeValue() ?? "";
        slider.Value = VolumeValue();
    }

    private string? VolumeValue() => _model.VolumeOnTv ? TvVolumeValue
        : _model.Volume is not { } v ? null
        : v.Muted ? MutedValue
        : $"{v.Percent}%";

    /// <summary>A speaker's slider while surround plays: Up and Down change it, heard at once.</summary>
    private CouchSliderRow ChannelSlider(QuickMenuItem item)
    {
        var slider = new CouchSliderRow
        {
            Title = QuickMenuModel.ChannelTitle(item),
            Minimum = Couch.Core.Audio.Surround.SurroundAuto.MinLevelDb,
            Maximum = Couch.Core.Audio.Surround.SurroundAuto.MaxLevelDb,
            Step = 1,
            Formatter = db => db > 0 ? $"+{db} dB" : $"{db} dB",
            Number = _model.ChannelLevel(item),
            Icon = ScreenCanvas.Resource<Geometry>("IconSound"),
            Tag = item,
        };
        slider.NumberChanged += db => _model.SetChannel(item, db);
        return slider;
    }

    private CouchListRow Row(QuickMenuItem item)
    {
        var row = Dress(new CouchListRow { Title = Title(item), Icon = ScreenCanvas.Resource<Geometry>(IconOf(item)), Tag = item });
        row.Click += async (_, _) =>
        {
            if (item is QuickMenuItem.GoTo or QuickMenuItem.Sound or QuickMenuItem.Power or QuickMenuItem.QuitGame or QuickMenuItem.BackToDesk) _menuReturn = item;
            await _model.Choose(item);
        };
        return row;
    }

    private CouchToggleRow Toggle(QuickMenuItem item, bool? on)
    {
        var row = Dress(new CouchToggleRow { Title = Title(item), Icon = ScreenCanvas.Resource<Geometry>(IconOf(item)), IsOn = on ?? false, Tag = item });
        row.Click += async (_, _) => await _model.Choose(item);
        return row;
    }

    /// <summary>
    /// One step with the stick or the arrows. The music stands at the far right over a dock that may
    /// be short, out of reach of a step by place: Up from any card goes to its play or pause, and
    /// Down from it back to the card left. False at an edge.
    /// </summary>
    public bool Move(Input.NavAction direction)
    {
        var focused = Host.FocusController.Focused(this);
        if (direction == Input.NavAction.Up && focused is CouchPressable card && _cards.Contains(card) && _music.IsVisible)
        {
            _underMusic = card;
            return _music.PlayPause.Focus(NavigationMethod.Directional);
        }
        if (direction == Input.NavAction.Down && focused is not null && _music.IsVisualAncestorOf(focused))
            return (_underMusic is { } back && _cards.Contains(back) ? back : _cards[0]).Focus(NavigationMethod.Directional);
        return Host.FocusController.Move(this, direction);
    }

    private CouchPressable? _underMusic;

    private void WriteHint() => WriteHint(Pressables.Find(p => p.IsFocused));

    /// <summary>The line under the dock, and the pads with their batteries at its right end.</summary>
    private void WriteHint(Control? focused)
    {
        if (_hint is null)
        {
            _hint = Text("", "caption tertiary");
            _foot.Children.Add(CouchHintBar.PadOnly(_hint, family => Hint(family, _hintFor)));
            // The pads and their batteries (player numbers with more than one), read only.
            if (ShellPads.Current.Pads.Count > 0)
            {
                var pads = PadStatusView.Strip(ShellPads.Current);
                pads.HorizontalAlignment = HorizontalAlignment.Right;
                _foot.Children.Add(pads);
            }
        }
        _hintFor = focused;
        _hint.Text = Hint(CouchButtonGlyph.Family, focused);
    }

    private Control? _hintFor;

    /// <summary>On a level: what Up and Down do, and on the volume what A does, the one card whose A is not written on it.</summary>
    private static string Hint(Couch.Core.Input.PadFamily family, Control? focused) => focused switch
    {
        CouchSliderRow { Tag: QuickMenuItem.VolumeUp } => $"▲ ▼ volume · {CouchButtonGlyph.WordFor(HintButton.A, family)} mutes",
        CouchSliderRow => "▲ ▼ volume",
        _ => "",
    };

    /// <summary>Beside a list's cards: "B goes back", "Circle goes back"; hidden with no pad.</summary>
    public static string BackLine(Couch.Core.Input.PadFamily family) => $"{CouchButtonGlyph.WordFor(HintButton.B, family)} goes back";

    /// <summary>Over the dock, in the words of the pad in use: "B closes · View returns to game"; with no game, B alone.</summary>
    public static string Footer(Couch.Core.Input.PadFamily family, bool game = true)
    {
        string closes = $"{CouchButtonGlyph.WordFor(HintButton.B, family)} closes";
        return game ? $"{closes} · {CouchButtonGlyph.WordFor(HintButton.View, family)} returns to game" : closes;
    }

    private void BuildQuestion()
    {
        string name = _model.Game?.Name ?? "the game";
        var quit = new CouchButton { Content = "Quit game" };
        quit.Classes.Add("primary");
        quit.Click += (_, _) => _model.ConfirmQuit();
        var cancel = new CouchButton { Content = "Cancel" };
        cancel.Click += (_, _) => _model.CancelQuit();
        Ask($"Quit {name}?", "Anything the game has not saved is lost.", cancel, quit);
    }

    /// <summary>A question over the floor. The one layout: the safe choice first, a row from the left (as every dialog).</summary>
    private void Ask(string title, string body, CouchButton safe, CouchButton act)
    {
        Pressables.Add(safe);
        Pressables.Add(act);
        _upper.Children.Add(new StackPanel { Spacing = T.Space.Xs, Children = { Text(title, "title"), Text(body, "body secondary"), QuestionButtons(safe, act) } });
    }

    /// <summary>
    /// "Exit to desktop?" in the words B on Home uses, Stay first and focused (the safe choice).
    /// </summary>
    private void BuildDeskQuestion()
    {
        var exit = new CouchButton { Content = Couch.Core.Support.PlainWords.ReturnHome };
        exit.Classes.Add("primary");
        exit.Click += async (_, _) => await _model.ConfirmDesk();
        var stay = new CouchButton { Content = Couch.Core.Support.PlainWords.Stay };
        stay.Click += (_, _) => _model.CancelDesk();
        Ask(Couch.Core.Support.PlainWords.ExitQuestion, Couch.Core.Support.PlainWords.ExitQuestionBody, stay, exit);
    }

    /// <summary>
    /// A question's two buttons, the safe one first. They wrap to a second line when the panel is
    /// too narrow for both (Larger text: "Stay" and "Exit to desktop" ran past the panel's edge,
    /// overnight sweep 2026-12-14).
    /// </summary>
    internal static WrapPanel QuestionButtons(CouchButton safe, CouchButton act) => new()
    {
        Orientation = Orientation.Horizontal,
        ItemSpacing = T.Space.L,
        LineSpacing = T.Space.M,
        Margin = new Thickness(0, T.Space.L, 0, 0),
        Children = { safe, act },
    };

    /// <summary>The Power rows (PowerMenuModel), with Switch profile first where there are profiles.</summary>
    private void BuildPower()
    {
        var power = _model.PowerMenu!;
        var rows = new List<CouchListRow>();
        if (_model.Profile is { } profile)
        {
            var row = new CouchListRow { Title = Pages.Profiles.ProfileFlow.SwitchProfile, Icon = ScreenCanvas.Resource<Geometry>("IconPerson"), Value = profile.Current };
            row.Click += (_, _) => _model.SwitchProfile();
            rows.Add(row);
        }
        foreach (var choice in power.Choices)
        {
            var row = new CouchListRow
            {
                Title = PowerMenuModel.Words(choice),
                Icon = ScreenCanvas.Resource<Geometry>(PowerMenuModel.Icon(choice)),
                Value = power.Value(choice),
                Tag = choice,
            };
            row.Click += (_, _) => { _powerReturn = choice; _model.ChoosePower(choice); };
            rows.Add(row);
        }
        BuildList(PowerMenuModel.Title, _model.Message, rows);
    }

    /// <summary>The question before a power action: Cancel first and focused, as every question.</summary>
    private void BuildPowerQuestion()
    {
        var q = PowerMenuModel.Question(_model.PendingPower ?? PowerChoice.Sleep);
        var confirm = new CouchButton { Content = q.Confirm };
        confirm.Classes.Add("primary");
        confirm.Click += async (_, _) => await _model.ConfirmPower();
        var cancel = new CouchButton { Content = PowerQuestion.Cancel };
        cancel.Click += (_, _) => _model.Back();
        Ask(q.Title, q.Body, cancel, confirm);
    }

    /// <summary>The sleep timer's choices; the one in use is ticked.</summary>
    private void BuildTimer()
    {
        var power = _model.PowerMenu!;
        var rows = new List<CouchListRow>();
        foreach (var choice in power.TimerChoices())
        {
            var row = new CouchListRow
            {
                Title = choice.Title,
                Icon = ScreenCanvas.Resource<Geometry>(choice.Current ? "IconCheck" : "IconBlank"),
                Tag = choice,
            };
            row.Click += (_, _) => _model.ChooseTimer(choice);
            rows.Add(row);
        }
        BuildList(PowerMenuModel.Words(PowerChoice.SleepTimer), null, rows);
    }

    /// <summary>The Sound row and its list: where the sound plays (the TV, headphones, ...).</summary>
    public const string SoundTitle = "Sound";

    /// <summary>The playback devices; the one in use is ticked. Choosing one moves the sound there until couch mode ends.</summary>
    private void BuildSound()
    {
        var rows = new List<CouchListRow>();
        for (int i = 0; i < _model.SoundDevices.Count; i++)
        {
            var device = _model.SoundDevices[i];
            var row = new CouchListRow
            {
                Title = _model.SoundDeviceNames[i],
                Icon = ScreenCanvas.Resource<Geometry>(device.Id == _model.SoundCurrentId ? "IconCheck" : "IconBlank"),
                Tag = device,
            };
            row.Click += (_, _) => _model.ChooseSound(device);
            rows.Add(row);
        }
        BuildList(SoundTitle, rows.Count == 0 ? "No sound devices were found." : "Desk sound comes back when you choose Exit to desktop.", rows);
    }

    /// <summary>The row for mouse mode: the stick moves the pointer, A clicks.</summary>
    public const string MouseModeTitle = "Mouse mode";

    /// <summary>The FPS counter's row: frames per second of the game, in a small mark at the top left.</summary>
    public const string FpsCounterTitle = "FPS counter";

    /// <summary>The volume rows' value while they press the TV's own keys (its level is not known).</summary>
    public const string TvVolumeValue = "On the TV";

    /// <summary>
    /// Mute's value: On or Off, as Mouse mode and FPS counter beside it. It said "Muted" when on
    /// ("Mute  Muted") and "Off" when off, two words for one switch.
    /// </summary>
    public static string MuteValue(bool muted) => muted ? "On" : "Off";

    private static string Title(QuickMenuItem item) => item switch
    {
        QuickMenuItem.VolumeUp => "Volume up",
        QuickMenuItem.VolumeDown => "Volume down",
        QuickMenuItem.Mute => "Mute",
        QuickMenuItem.BackToDesk => "Exit to desktop",
        QuickMenuItem.QuitGame => "Quit game",
        QuickMenuItem.Power => PowerMenuModel.Title,
        QuickMenuItem.MouseMode => MouseModeTitle,
        QuickMenuItem.Sound => SoundTitle,
        QuickMenuItem.FpsCounter => FpsCounterTitle,
        QuickMenuItem.GoTo => GoToTitle,
        QuickMenuItem.BackToMaru => BackToMaruTitle,
        _ => "Close",
    };

    private static string IconOf(QuickMenuItem item) => item switch
    {
        QuickMenuItem.VolumeUp => "IconSound",
        QuickMenuItem.VolumeDown => "IconVolumeDown",
        QuickMenuItem.Mute => "IconMute",
        QuickMenuItem.BackToDesk => "IconDesk",
        QuickMenuItem.QuitGame => "IconQuit",
        QuickMenuItem.Power => "IconPower",
        QuickMenuItem.MouseMode => "IconPointer",
        QuickMenuItem.Sound => "IconHeadphones",
        QuickMenuItem.FpsCounter => "IconGauge",
        QuickMenuItem.GoTo => "IconMenu",
        QuickMenuItem.BackToMaru => "IconHome",
        _ => "IconClose",
    };

    private static TextBlock Text(string text, string classes)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        foreach (var c in classes.Split(' ')) t.Classes.Add(c);
        return t;
    }
}
