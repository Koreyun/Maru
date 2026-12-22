using System;
using System.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.VisualTree;
using Couch.Core.Design;

namespace Couch.Shell.Design.Controls;

/// <summary>A button. Class "primary" for the one main action of a screen.</summary>
public class CouchButton : CouchPressable { }

/// <summary>A keyboard key on the on-screen keyboard. Classes: "wide" (space, shift), "action" (done).</summary>
public class CouchKey : CouchPressable { }

/// <summary>
/// A filter chip: a pill that is either chosen (IsSelected, accent fill with a check) or not.
/// Pressing it is up to the screen (usually toggling IsSelected).
/// </summary>
public class CouchChip : CouchPressable
{
    public static readonly StyledProperty<bool> IsSelectedProperty = AvaloniaProperty.Register<CouchChip, bool>(nameof(IsSelected));

    public bool IsSelected { get => GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }

    public CouchChip() => PseudoClasses.Set(":selected", IsSelected);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsSelectedProperty) PseudoClasses.Set(":selected", change.GetNewValue<bool>());
    }
}

/// <summary>
/// Shows text being typed (search, names): an icon, the text or a quiet placeholder, and the
/// accent caret at the end. Not focusable: the on-screen keyboard (or a physical one) types into it.
/// </summary>
public class CouchTextField : Avalonia.Controls.Primitives.TemplatedControl
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<CouchTextField, string?>(nameof(Text));
    public static readonly StyledProperty<string?> PlaceholderProperty = AvaloniaProperty.Register<CouchTextField, string?>(nameof(Placeholder));
    public static readonly StyledProperty<Geometry?> IconProperty = AvaloniaProperty.Register<CouchTextField, Geometry?>(nameof(Icon));
    public static readonly StyledProperty<string?> HintProperty = AvaloniaProperty.Register<CouchTextField, string?>(nameof(Hint));
    public static readonly StyledProperty<string?> AfterCaretProperty = AvaloniaProperty.Register<CouchTextField, string?>(nameof(AfterCaret));

    /// <summary>Text after the caret, when LT/RT moved it back into the text (Text is what comes before it).</summary>
    public string? AfterCaret { get => GetValue(AfterCaretProperty); set => SetValue(AfterCaretProperty, value); }

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string? Placeholder { get => GetValue(PlaceholderProperty); set => SetValue(PlaceholderProperty, value); }
    public Geometry? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }

    /// <summary>A short hint at the right end, such as the controller shortcuts.</summary>
    public string? Hint { get => GetValue(HintProperty); set => SetValue(HintProperty, value); }
}

/// <summary>A game or film tile: artwork, with its title over the bottom. Class "wide" for 16:9 art.</summary>
public class CouchTile : CouchPressable
{
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<CouchTile, string?>(nameof(Title));
    public static readonly StyledProperty<string?> SubtitleProperty = AvaloniaProperty.Register<CouchTile, string?>(nameof(Subtitle));
    public static readonly StyledProperty<IImage?> SourceProperty = AvaloniaProperty.Register<CouchTile, IImage?>(nameof(Source));
    public static readonly StyledProperty<Geometry?> IconProperty = AvaloniaProperty.Register<CouchTile, Geometry?>(nameof(Icon));

    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Subtitle { get => GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }

    /// <summary>
    /// The artwork. Without it (pseudo-class :placeholder) the tile shows a quiet gradient with
    /// its caption where it always is, the title on up to three lines.
    /// </summary>
    public IImage? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    /// <summary>
    /// An action tile's icon (class "action", with no art): drawn large in the top-left corner,
    /// above the caption, on the TileAction gradient (Surprise me's dice).
    /// </summary>
    public Geometry? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }

    private Image? _art;
    private long _attachedAt;

    public static readonly StyledProperty<IImage?> LogoProperty = AvaloniaProperty.Register<CouchTile, IImage?>(nameof(Logo));

    /// <summary>
    /// The title's logo (visual upgrade 2): with art, it stands bottom left in place of the typed
    /// name (pseudo-class :logo), and the line under it shows only while the tile has focus.
    /// </summary>
    public IImage? Logo { get => GetValue(LogoProperty); set => SetValue(LogoProperty, value); }

    public CouchTile() => PseudoClasses.Set(":placeholder", true);

    protected override void OnApplyTemplate(Avalonia.Controls.Primitives.TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _art = e.NameScope.Find<Image>("PART_Art");
        // The words that come up on focus (a poster's caption, the line under a logo) fade with
        // the focus fill, so they land with the lift.
        // The focus ring and the dim over the other tiles too (Theme.axaml, T.Focus).
        foreach (var name in new[] { "PART_Caption", "PART_Subtitle", "PART_Ring", "PART_Dim" })
            if (e.NameScope.Find<Control>(name) is { } part)
                part.Transitions = [new Avalonia.Animation.DoubleTransition { Property = OpacityProperty,
                    Duration = CouchMotion.Reduced ? CouchMotion.ReducedFadeTime : CouchMotion.FocusFillTime,
                    Easing = CouchMotion.Reduced ? CouchMotion.ReducedFadeEasing : CouchMotion.FocusFillEasing }];
    }

    /// <summary>
    /// The same tile stands for something else from now on (a row of a long grid used again): its art
    /// counts as there from the start if it comes at once, as on a tile just made.
    /// </summary>
    public void StandsAnew()
    {
        _attachedAt = Environment.TickCount64;
        if (_fades == _fadesEnded) return;
        _fadesEnded = _fades;
        _art!.Transitions = null;
        _art.ClearValue(OpacityProperty);
    }

    private int _fades, _fadesEnded;

    private void UpdateLogo() => PseudoClasses.Set(":logo", Logo is not null && Source is not null);

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attachedAt = Environment.TickCount64;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty)
        {
            PseudoClasses.Set(":placeholder", change.NewValue is null);
            UpdateLogo();
            if (change.OldValue is null && change.NewValue is not null) FadeArtIn();
        }
        else if (change.Property == LogoProperty) UpdateLogo();
        else if (change.Property == TitleProperty)
            // Without art a named tile is a cover of its own (DESIGN.md: an ink card with the name, a
            // short wood bar at its head); one with no name is a first scan's placeholder, bare ink.
            PseudoClasses.Set(":named", !string.IsNullOrWhiteSpace(change.GetNewValue<string?>()));
    }

    /// <summary>
    /// Art that arrives after the tile has been on screen (decoded late, downloaded) fades in
    /// over the placeholder with ArtIn, never pops. Art there when the tile is built, or within
    /// a frame or two of it (a cached picture), shows at once: a page never fades in tile by tile.
    /// The fade ends on the art's own styled opacity (a not-installed game's dimmed art).
    /// </summary>
    private void FadeArtIn()
    {
        if (_art is not { } art || _attachedAt == 0 || !this.IsAttachedToVisualTree()
            || Environment.TickCount64 - _attachedAt < ArtInGraceMs || Host.PageLayers.Unseen(this)) return;
        art.ClearValue(OpacityProperty);
        double target = art.Opacity;
        art.Transitions = null;
        art.Opacity = 0;
        art.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = CouchMotion.ArtInTime, Easing = CouchMotion.ArtInEasing }];
        art.Opacity = target;
        int fade = ++_fades;
        Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            if (fade != _fades || fade == _fadesEnded) return; // the tile stands for something else by now
            _fadesEnded = fade;
            art.Transitions = null;
            art.ClearValue(OpacityProperty);
        }, CouchMotion.ArtInTime + TimeSpan.FromMilliseconds(ArtInGraceMs));
    }

    /// <summary>Art set this soon after the tile joined the screen counts as there from the start (two 60 Hz frames).</summary>
    private const int ArtInGraceMs = 34;

    /// <summary>
    /// The class on the page (its slot in PageLayers; the window for a tile on no page) while a tile on
    /// it shows focus: every other tile there dims (Theme.axaml, T.Focus.UnfocusedTileDim). On the page
    /// and not the window: the tiles of the pages kept hidden were restyled and faded on every move
    /// between a tile and a button, hundreds of them.
    /// </summary>
    public const string TileFocusClass = "tile-focus";

    /// <summary>
    /// The class on the tile with focus, kept until focus has landed elsewhere: it dims only if that is
    /// another tile. Without it the cover a menu opened over was dark at once for a frame, then faded back.
    /// </summary>
    public const string HadFocusClass = "had-focus";

    protected override void OnGotFocus(Avalonia.Input.FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        _dims = DimScope(this) ?? top;
        Classes.Set(HadFocusClass, true);
        _dims.Classes.Set(TileFocusClass, ShowsFocus);
    }

    // What this tile dimmed the others on: a page that leaves takes the focus off its tile once the
    // tile is out of the window, and what it was on stayed dim with nothing on it focused.
    private Control? _dims;

    /// <summary>Where <see cref="TileFocusClass"/> goes for this tile: its page's slot, else the window.</summary>
    public static Control? DimScope(Visual tile) => (Control?)Host.PageLayers.SlotOf(tile) ?? TopLevel.GetTopLevel(tile);

    protected override void OnLostFocus(Avalonia.Input.FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        // Focus moving tile to tile takes the class off and on again in one go, which would start
        // every other tile's dim fading; so it comes off only once focus has landed somewhere that is not a tile.
        if ((_dims ?? DimScope(this)) is not { } scope)
        {
            Classes.Set(HadFocusClass, false);
            return;
        }
        _dims = null;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (TopLevel.GetTopLevel(scope)?.FocusManager?.GetFocusedElement() is not CouchTile { ShowsFocus: true } tile || !ReferenceEquals(DimScope(tile), scope))
                scope.Classes.Set(TileFocusClass, false);
            if (!IsFocused) Classes.Set(HadFocusClass, false);
        }, Avalonia.Threading.DispatcherPriority.Input);
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        // A page closing with a tile focused leaves no dim behind on the next page.
        if (IsFocused) _dims?.Classes.Set(TileFocusClass, false);
        base.OnDetachedFromVisualTree(e);
    }
}

/// <summary>
/// A title that wraps to <c>MaxLines</c> and ends with an ellipsis, but never on a line holding
/// only the ellipsis.
/// It lays out with word ellipsis (whole words); if that leaves the last line holding nothing
/// but "…", it cuts the last line by letter instead. The choice is made once per text, width,
/// size and line limit. Styled as a TextBlock (its type classes apply).
/// </summary>
public class CouchTitleText : TextBlock
{
    private (string? Text, double Width, double Size, int Lines)? _decided;

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override Size MeasureOverride(Size availableSize)
    {
        RoomGiven = availableSize.Width;
        var key = (Text, availableSize.Width, FontSize, MaxLines);
        if (_decided != key)
        {
            _decided = key;
            if (!Equals(TextTrimming, TextTrimming.WordEllipsis)) SetCurrentValue(TextTrimmingProperty, TextTrimming.WordEllipsis);
            if (TextWrapping == TextWrapping.WrapWithOverflow) SetCurrentValue(TextWrappingProperty, TextWrapping.Wrap);
            KeptWordsWhole = false;
            var size = base.MeasureOverride(availableSize);
            if (SplitsAWord())
            {
                KeptWordsWhole = true;
                // A word wider than the tile ("Cyberpunk" in a grid tile with larger text) was cut
                // mid-word onto the next line ("Cyberpun / k 2077"). Keep words whole and end the
                // one that does not fit with an ellipsis instead ("Cyberpu… / 2077").
                SetCurrentValue(TextWrappingProperty, TextWrapping.WrapWithOverflow);
                SetCurrentValue(TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                return base.MeasureOverride(availableSize);
            }
            if (!EndsOnLoneEllipsis()) return size;
            SetCurrentValue(TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        }
        return base.MeasureOverride(availableSize);
    }

    /// <summary>The width the last measure offered.</summary>
    public double RoomGiven { get; private set; }

    /// <summary>The last layout had a word wider than the room (it was ended with an ellipsis instead of broken).</summary>
    public bool KeptWordsWhole { get; private set; }

    /// <summary>The widest single word of the text at this font, or 0.</summary>
    public double WidestWord()
    {
        if (string.IsNullOrWhiteSpace(Text)) return 0;
        var face = new Typeface(FontFamily, FontStyle, FontWeight);
        double widest = 0;
        foreach (var word in Text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            widest = Math.Max(widest, new FormattedText(word, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, FontSize, null).WidthIncludingTrailingWhitespace);
        return widest;
    }

    /// <summary>A laid-out line ends inside a word that the next line carries on (a word broken by width).</summary>
    public bool SplitsAWord()
    {
        var text = Text;
        if (string.IsNullOrEmpty(text) || TextWrapping == TextWrapping.NoWrap) return false;
        var lines = TextLayout.TextLines;
        for (int i = 0; i < lines.Count - 1; i++)
        {
            int end = lines[i].FirstTextSourceIndex + lines[i].Length;
            if (end <= 0 || end >= text.Length) continue;
            if (char.IsLetterOrDigit(text[end - 1]) && char.IsLetterOrDigit(text[end])) return true;
        }
        return false;
    }

    /// <summary>The last laid-out line is no wider than the ellipsis itself: "…" on its own.</summary>
    public bool EndsOnLoneEllipsis()
    {
        var lines = TextLayout.TextLines;
        if (lines.Count < 2 || string.IsNullOrWhiteSpace(Text)) return false;
        var face = new Typeface(FontFamily, FontStyle, FontWeight);
        double ellipsis = new FormattedText("…", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, FontSize, null).WidthIncludingTrailingWhitespace;
        return lines[^1].WidthIncludingTrailingWhitespace <= ellipsis + Math.Max(1, LetterSpacing) + 0.5;
    }
}

/// <summary>A row in a list or settings page: optional icon, title, value on the right, optional chevron.</summary>
public class CouchListRow : CouchPressable
{
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<CouchListRow, string?>(nameof(Title));
    public static readonly StyledProperty<string?> ValueProperty = AvaloniaProperty.Register<CouchListRow, string?>(nameof(Value));
    public static readonly StyledProperty<Geometry?> IconProperty = AvaloniaProperty.Register<CouchListRow, Geometry?>(nameof(Icon));
    public static readonly StyledProperty<bool> ShowChevronProperty = AvaloniaProperty.Register<CouchListRow, bool>(nameof(ShowChevron));
    public static readonly StyledProperty<bool> ValueBelowProperty = AvaloniaProperty.Register<CouchListRow, bool>(nameof(ValueBelow));

    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Geometry? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public bool ShowChevron { get => GetValue(ShowChevronProperty); set => SetValue(ShowChevronProperty, value); }

    /// <summary>
    /// The value goes under the title, across the row's whole width, in Caption (pseudo-class
    /// :value-below), and the row grows to fit: for a value that says two things, such as a key
    /// and where it is kept, which half a row would cut.
    /// </summary>
    public bool ValueBelow { get => GetValue(ValueBelowProperty); set => SetValue(ValueBelowProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // With no value there is no second line: an empty one pushed the title off the row's middle.
        if (change.Property == ValueBelowProperty || change.Property == ValueProperty)
            PseudoClasses.Set(":value-below", ValueBelow && !string.IsNullOrEmpty(Value));
    }

    private CouchTitleText? _title;
    private TextBlock? _value;

    protected override void OnApplyTemplate(Avalonia.Controls.Primitives.TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _title = e.NameScope.Find<CouchTitleText>("PART_Title");
        _value = e.NameScope.Find<TextBlock>("PART_Value");
    }

    /// <summary>
    /// The title comes first: when the value on the right leaves the title too narrow for one of
    /// its words (Larger text, "Sound" beside "Denon AVR-X1800H" read "Sou / nd"), the value
    /// gives up the room and ends with an ellipsis instead.
    /// </summary>
    private (string?, string?, double, double, bool, bool)? _fitted;

    protected override Size MeasureOverride(Size availableSize)
    {
        // Decided once per title, value, width and size: changing the value's cap on every pass
        // would invalidate the layout it is part of, pass after pass.
        var key = (Title, Value, availableSize.Width, FontSize, Icon is null, ShowChevron);
        if (_fitted == key) return base.MeasureOverride(availableSize);
        _fitted = key;
        if (_value is not null && this.TryFindResource("RowValueMaxWidth", out var cap) && cap is double max && _value.MaxWidth != max)
            _value.SetCurrentValue(MaxWidthProperty, max);
        var size = base.MeasureOverride(availableSize);
        if (_title is not { KeptWordsWhole: true } || _value is not { IsVisible: true } || string.IsNullOrEmpty(_value.Text)) return size;
        double tooTall = _title.WidestWord() - _title.RoomGiven + 1;
        double room = _value.DesiredSize.Width - _value.Margin.Left - _value.Margin.Right;
        if (tooTall <= 0 || room <= 0) return size;
        _value.SetCurrentValue(MaxWidthProperty, Math.Max(0, room - tooTall));
        return base.MeasureOverride(availableSize);
    }
}

/// <summary>A frosted glass panel: the surface for anything that floats over artwork.</summary>
public class GlassPanel : ContentControl { }

/// <summary>
/// A surface that opens and closes with the Open and Close motion tokens (fade plus a slight
/// grow). Set IsOpen; the transitions are chosen here so opening and closing use their own curves.
/// </summary>
public abstract class CouchSurface : ContentControl
{
    public static readonly StyledProperty<bool> IsOpenProperty = AvaloniaProperty.Register<CouchSurface, bool>(nameof(IsOpen));

    public bool IsOpen { get => GetValue(IsOpenProperty); set => SetValue(IsOpenProperty, value); }

    protected CouchSurface()
    {
        PseudoClasses.Set(":open", IsOpen);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsOpenProperty) return;
        bool open = change.GetNewValue<bool>();
        var time = open ? CouchMotion.OpenTime : CouchMotion.CloseTime;
        var easing = open ? CouchMotion.OpenEasing : CouchMotion.CloseEasing;
        // Closed while it still opens (or the other way round), it goes on from where it is: held there
        // while the look changes, then let go to it (CouchMotion.TakeOver, for values a style gives).
        double opacity = Opacity;
        var transform = RenderTransform;
        Transitions = null;
        PseudoClasses.Set(":open", open);
        Opacity = opacity;
        RenderTransform = transform;
        Transitions =
        [
            new DoubleTransition { Property = OpacityProperty, Duration = time, Easing = open ? OpenFadeEasing : easing },
            new TransformOperationsTransition { Property = RenderTransformProperty, Duration = time, Easing = easing },
        ];
        ClearValue(OpacityProperty);
        ClearValue(RenderTransformProperty);
    }

    /// <summary>
    /// The curve of the fade as the surface opens: eased, never the spring (the growth springs).
    /// A spring overshoots past 1, and an opacity past 1 drew the solid dialog card almost clear
    /// until the fade ended: "Return home?" showed, went dark for about 170 ms, then came back,
    /// the black flash on every message box.
    /// </summary>
    protected virtual Avalonia.Animation.Easings.Easing OpenFadeEasing => CouchMotion.PageChangeEasing;
}

/// <summary>A dialog: title, body (Content) and actions (a row of CouchButtons), on glass.</summary>
public class CouchDialog : CouchSurface
{
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<CouchDialog, string?>(nameof(Title));
    public static readonly StyledProperty<object?> ActionsProperty = AvaloniaProperty.Register<CouchDialog, object?>(nameof(Actions));

    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public object? Actions { get => GetValue(ActionsProperty); set => SetValue(ActionsProperty, value); }
}

public enum ToastKind { Info, Success, Error }

/// <summary>A short message that appears and leaves by itself after DesignTokens.Motion.ToastHold.</summary>
public class CouchToast : CouchSurface
{
    public static readonly StyledProperty<ToastKind> KindProperty = AvaloniaProperty.Register<CouchToast, ToastKind>(nameof(Kind));

    public ToastKind Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }

    public CouchToast() => UpdateKind(Kind);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == KindProperty) UpdateKind(change.GetNewValue<ToastKind>());
    }

    private void UpdateKind(ToastKind kind)
    {
        PseudoClasses.Set(":info", kind == ToastKind.Info);
        PseudoClasses.Set(":success", kind == ToastKind.Success);
        PseudoClasses.Set(":error", kind == ToastKind.Error);
    }
}

/// <summary>
/// An age rating as a small outlined badge ("PEGI 16", "12A") beside a meta line: Caption in a
/// thin TextSecondary outline, never filled and never focusable (a fact, not a control).
/// </summary>
public class RatingBadge : Avalonia.Controls.Primitives.TemplatedControl
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<RatingBadge, string?>(nameof(Text));

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
}

/// <summary>
/// Stands its children on its foot at their full height. A child taller than the panel grows
/// upwards past its top, never downwards past its foot (a bottom-aligned StackPanel too tall for
/// its slot is laid out from the top and runs down: the shelf's buttons over the first row).
/// </summary>
public class BottomAnchoredPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var unbounded = new Size(availableSize.Width, double.PositiveInfinity);
        double width = 0, height = 0;
        foreach (var child in Children)
        {
            child.Measure(unbounded);
            width = Math.Max(width, child.DesiredSize.Width);
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(width, double.IsInfinity(availableSize.Height) ? height : Math.Min(height, availableSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var child in Children)
        {
            double h = child.DesiredSize.Height;
            child.Arrange(new Rect(0, finalSize.Height - h, finalSize.Width, h));
        }
        return finalSize;
    }
}

/// <summary>
/// The home screen's top shelf: the focused item's artwork, large, with its name, a line of
/// details and a short description, fading into the page below. Content is the action row.
///
/// Motion: a new Source cross-fades over the old one with the ArtworkChange token (rapid moves
/// stack a few fades; older layers go once the newest has faded in). With <see cref="Ambient"/>
/// on, the shelf also lays the art's frosted blur (Glass/BlurCache) under the whole page,
/// melts the sharp art into it, and publishes it as <see cref="Frost"/> for the page's glass.
/// </summary>
public class TopShelf : ContentControl
{
    public static readonly StyledProperty<IImage?> SourceProperty = AvaloniaProperty.Register<TopShelf, IImage?>(nameof(Source));
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<TopShelf, string?>(nameof(Title));
    public static readonly StyledProperty<string?> DetailsProperty = AvaloniaProperty.Register<TopShelf, string?>(nameof(Details));
    public static readonly StyledProperty<string?> DescriptionProperty = AvaloniaProperty.Register<TopShelf, string?>(nameof(Description));
    public static readonly StyledProperty<string?> ArtworkPathProperty = AvaloniaProperty.Register<TopShelf, string?>(nameof(ArtworkPath));
    public static readonly StyledProperty<bool> AmbientProperty = AvaloniaProperty.Register<TopShelf, bool>(nameof(Ambient));
    public static readonly StyledProperty<IImage?> LogoProperty = AvaloniaProperty.Register<TopShelf, IImage?>(nameof(Logo));
    public static readonly StyledProperty<bool> CompactProperty = AvaloniaProperty.Register<TopShelf, bool>(nameof(Compact));
    public static readonly StyledProperty<string?> RatingProperty = AvaloniaProperty.Register<TopShelf, string?>(nameof(Rating));
    public static readonly StyledProperty<bool> FullBleedProperty = AvaloniaProperty.Register<TopShelf, bool>(nameof(FullBleed));

    /// <summary>
    /// The sharp art fills the whole page behind the shelf and the first rows (visual upgrade 1),
    /// melting into the frosted backdrop towards the foot. Needs <see cref="Ambient"/>.
    /// </summary>
    public bool FullBleed { get => GetValue(FullBleedProperty); set => SetValue(FullBleedProperty, value); }

    public static readonly StyledProperty<bool> FloorProperty = AvaloniaProperty.Register<TopShelf, bool>(nameof(Floor));

    /// <summary>
    /// "Floor, lamplight" (Home): the shelf is the whole page. The art fills it under ink from the
    /// left, the foot and the top, the name or logo, the details and the buttons stand at the top
    /// left, and there is no synopsis and no compact look. Sets <see cref="FullBleed"/>.
    /// </summary>
    public bool Floor { get => GetValue(FloorProperty); set => SetValue(FloorProperty, value); }

    private Panel? _art, _artClip, _ambientArt, _preview;
    private Control? _full, _compact;
    private TextBlock? _description;
    private CouchTitleText? _title;
    private ContentPresenter? _actions;
    private int _blurRequest;

    public IImage? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Details { get => GetValue(DetailsProperty); set => SetValue(DetailsProperty, value); }
    public string? Description { get => GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }

    /// <summary>The age rating's badge text ("PEGI 16", "12A") before the meta line; null shows none.</summary>
    public string? Rating { get => GetValue(RatingProperty); set => SetValue(RatingProperty, value); }

    /// <summary>
    /// The art's file (for the blur cache's key); set it before Source. Not a file: an id for
    /// art made in memory (the gallery), blurred from Source itself.
    /// </summary>
    public string? ArtworkPath { get => GetValue(ArtworkPathProperty); set => SetValue(ArtworkPathProperty, value); }

    /// <summary>The item's logo art: shown in place of the title text when there is one (the compact shelf keeps the text).</summary>
    public IImage? Logo
    {
        get => GetValue(LogoProperty);
        set { LogoWait.Stop(); SetValue(LogoProperty, value); ShowsName = value is null; }
    }

    public static readonly DirectProperty<TopShelf, bool> ShowsNameProperty =
        AvaloniaProperty.RegisterDirect<TopShelf, bool>(nameof(ShowsName), o => o.ShowsName);

    private bool _showsName = true;

    /// <summary>The name is shown in words: there is no logo, and none is on its way.</summary>
    public bool ShowsName { get => _showsName; private set => SetAndRaise(ShowsNameProperty, ref _showsName, value); }

    private LogoWait? _logoWait;
    private LogoWait LogoWait => _logoWait ??= new LogoWait();

    /// <summary>
    /// The item has a logo, still being read: neither it nor the typed name shows until it comes
    /// (the name flashed first, seen on a TV 2026-12-15). Hand what was read, or null, to the action
    /// returned; nothing happens if the shelf has gone on to another item. See <see cref="LogoWait"/>
    /// for a logo that is slow or missing.
    /// </summary>
    public Action<IImage?> AwaitLogo()
    {
        Logo = null;
        ShowsName = false;
        return LogoWait.Start(img => Logo = img, () => ShowsName = true);
    }

    public static readonly DirectProperty<TopShelf, IImage?> ShownLogoProperty =
        AvaloniaProperty.RegisterDirect<TopShelf, IImage?>(nameof(ShownLogo), o => o.ShownLogo);

    private IImage? _shownLogo;

    /// <summary>The logo as drawn: cropped to its ink (Design/LogoTrim), so it starts on the safe margin like the words under it.</summary>
    public IImage? ShownLogo { get => _shownLogo; private set => SetAndRaise(ShownLogoProperty, ref _shownLogo, value); }

    /// <summary>
    /// Focus has gone down into the rows: the art and the big title fade out, the name and
    /// details stay small at the shelf's lower edge, and the actions cannot take focus. The page
    /// shrinks the shelf's height at the same time (Host/HeroRows).
    /// </summary>
    public bool Compact { get => GetValue(CompactProperty); set => SetValue(CompactProperty, value); }

    /// <summary>Lay the art's frosted blur under the whole page (the shelf must sit at the top of a 1920 x 1080 page).</summary>
    public bool Ambient { get => GetValue(AmbientProperty); set => SetValue(AmbientProperty, value); }

    /// <summary>The frosted art and the element it fills (the page canvas), for glass on this page.</summary>
    public FrostSource Frost { get; } = new();

    /// <summary>Changes land at once (screenshots).</summary>
    public bool Instant { get; set; }

    /// <summary>The blurred art is showing (for screenshots, which wait for it).</summary>
    public bool AmbientReady { get; private set; }

    public TopShelf()
    {
        PseudoClasses.Set(":ambient", Ambient);
        Host.PageLayers.WhileSeen(this, OnSeen);
    }

    protected override void OnApplyTemplate(Avalonia.Controls.Primitives.TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _art = e.NameScope.Find<Panel>("PART_Art");
        _artClip = e.NameScope.Find<Panel>("PART_ArtClip");
        _preview = e.NameScope.Find<Panel>("PART_Preview");
        _ambientArt = e.NameScope.Find<Panel>("PART_AmbientArt");
        _bottomScrim = e.NameScope.Find<Border>("PART_BottomScrim");
        _actions = e.NameScope.Find<ContentPresenter>("PART_Actions");
        if (_actions is not null) _actions.IsEnabled = !Compact;
        // Compact and back: the art fades with the Scroll motion as the rows move; the full and
        // the compact text swap (one out over Swap, then the other in), never both at once.
        if (e.NameScope.Find<Control>("PART_ArtClip") is { } artPart)
            artPart.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = CouchMotion.ScrollTime, Easing = CouchMotion.ScrollEasing }];
        _full = e.NameScope.Find<Control>("PART_Full");
        _compact = e.NameScope.Find<Control>("PART_Compact");
        _description = e.NameScope.Find<TextBlock>("PART_Description");
        _nameBox = e.NameScope.Find<Panel>("PART_NameBox");
        _title = _full?.GetVisualDescendants().OfType<CouchTitleText>().FirstOrDefault()
            ?? (_full as Panel)?.Children.OfType<CouchTitleText>().FirstOrDefault();
        if (_description is not null) _description.IsVisible = !string.IsNullOrEmpty(Description);
        SetSwap(Compact);
        ShowArt(Source, animate: false);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty) ShowArt(change.GetNewValue<IImage?>(), animate: !Instant);
        else if (change.Property == LogoProperty) ShownLogo = Design.LogoTrim.Of(change.GetNewValue<IImage?>());
        else if (change.Property == TitleProperty || change.Property == TopRoomProperty)
        {
            // A new title gets its two lines back (FitText takes one away again if they do not fit).
            _title?.ClearValue(TextBlock.MaxLinesProperty);
            InvalidateMeasure();
        }
        else if (change.Property == DescriptionProperty)
        {
            if (_description is not null) _description.IsVisible = !string.IsNullOrEmpty(change.GetNewValue<string?>());
            InvalidateArrange();
        }
        else if (change.Property == CompactProperty)
        {
            bool compact = change.GetNewValue<bool>();
            SetSwap(compact);
            PseudoClasses.Set(":compact", compact);
            if (_actions is not null) _actions.IsEnabled = !compact;
        }
        else if (change.Property == AmbientProperty)
        {
            PseudoClasses.Set(":ambient", change.GetNewValue<bool>());
            ShowArt(Source, animate: false);
        }
        else if (change.Property == FloorProperty)
        {
            bool floor = change.GetNewValue<bool>();
            PseudoClasses.Set(":floor", floor);
            if (!floor) return;
            FullBleed = true;
            Height = DesignTokens.ReferenceHeight;
        }
        else if (change.Property == FullBleedProperty)
        {
            PseudoClasses.Set(":full-bleed", change.GetNewValue<bool>());
            ShowArt(Source, animate: false);
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Floor) FitFloorName(); else FitText(finalSize.Height);
        return base.ArrangeOverride(finalSize);
    }

    public static readonly StyledProperty<double> TopRoomProperty = AvaloniaProperty.Register<TopShelf, double>(nameof(TopRoom));

    /// <summary>
    /// Height kept clear under the top safe margin for what the page lays over the shelf's top
    /// (the top tabs, PageParts.TopTabs): the full text is fitted below it, the synopsis giving way
    /// first, then the title's second line.
    /// </summary>
    public double TopRoom { get => GetValue(TopRoomProperty); set => SetValue(TopRoomProperty, value); }

    public static readonly StyledProperty<bool> CrowdedProperty = AvaloniaProperty.Register<TopShelf, bool>(nameof(Crowded));

    /// <summary>
    /// The full text does not fit under <see cref="TopRoom"/> even with no synopsis and a one-line
    /// title (Larger text on a short shelf): it keeps the room it needs, and the page fades what it
    /// laid there (the tabs) out of its way, as it does while the shelf is compact.
    /// </summary>
    public bool Crowded { get => GetValue(CrowdedProperty); private set => SetValue(CrowdedProperty, value); }

    private Panel? _nameBox;

    /// <summary>The name is at Title size, not Headline, to fit a short shelf under the tabs (tests).</summary>
    public bool NameStepped { get; private set; }

    /// <summary>The name or logo's box now (ShelfLogoHeight, or less on a short shelf under the tabs; for tests).</summary>
    public double NameBoxHeight => _nameBox?.Bounds.Height ?? 0;

    private double? _fitHeight;

    /// <summary>The full height the shelf is settling to (HeroRows' plan); null: its height as laid out.</summary>
    public double? FitHeight
    {
        get => _fitHeight;
        set { if (_fitHeight == value) return; _fitHeight = value; InvalidateArrange(); }
    }

    /// <summary>The synopsis's lines now (0 when it is hidden for room or has no text; for tests).</summary>
    public int SynopsisLines => _description is { IsVisible: true } d ? d.MaxLines : 0;

    /// <summary>
    /// The full text and actions must fit between the safe margins of the shelf's height: the
    /// synopsis keeps <see cref="DesignTokens.Size.ShelfSynopsisLines"/> lines when they fit, else
    /// fewer, else none (rc.4: on the Watch space the shelf is short over poster rows, and its
    /// text and buttons ran down over "Recently added"). Worked out from what the rest needs, not
    /// from the lines shown now, so the answer is the same on every layout pass (no loop). What
    /// is still too tall grows upwards (BottomAnchoredPanel), never over the rows.
    /// </summary>
    private void FitText(double height)
    {
        if (_full is not StackPanel full || _description is not { } desc || Compact) return;
        bool hasText = !string.IsNullOrEmpty(Description);
        double spacing = full.Spacing;
        // Worked out with the name's box at its full height, whatever it is now (below), so the
        // answer does not depend on the last pass.
        double box = DesignTokens.Size.ShelfLogoHeight;
        double rest = full.DesiredSize.Height - (desc.IsVisible ? desc.DesiredSize.Height + spacing : 0)
            - (_nameBox?.DesiredSize.Height ?? box) + box;
        double lineHeight = desc.LineHeight is > 0 and var lh && !double.IsNaN(lh) ? lh : desc.FontSize * 1.31;
        // The height the shelf is settling to (HeroRows), so the lines do not change while it moves.
        double room = (FitHeight ?? height) - 2 * DesignTokens.SafeArea.Vertical - TopRoom;
        int lines = 0;
        if (hasText)
            for (int k = DesignTokens.Size.ShelfSynopsisLines; k >= 1; k--)
                if (rest + spacing + k * lineHeight <= room + 0.5) { lines = k; break; }
        // Under the top tabs the name, meta line and buttons may still not fit without the
        // synopsis: the Watch space's shelf is short over its posters. The name's box then gives
        // up its spare height, and a name that would have to be cut to one Headline line steps
        // down to Title size, on as many lines as the box holds: the whole name shows, not
        // "Percy Jackson and..." (seen on a TV, 2026-12-14), and the tabs stay. A logo scales down
        // with the box. Only what still does not fit with one Title line makes the shelf Crowded.
        bool tooTall = lines == 0 && TopRoom > 0 && rest > room + 0.5;
        double scale = ShellAccessibility.Current.TextScale;
        double small = DesignTokens.Type.Title.LineHeight * scale, big = DesignTokens.Type.Headline.LineHeight * scale;
        double floor = Math.Min(box, small);
        double want = tooTall ? Math.Max(floor, box - (rest - room)) : box;
        bool over = tooTall && rest - (box - floor) > room + 0.5;
        if (_nameBox is { } nameBox && Math.Abs((double.IsNaN(nameBox.Height) ? box : nameBox.Height) - want) > 0.5)
        {
            if (want >= box) nameBox.ClearValue(HeightProperty); else nameBox.Height = want;
            InvalidateMeasure();
        }
        if (_title is { } title)
        {
            // The lines the box holds at Headline (two at full height); a name that needs more
            // steps down to Title size, where the box holds more lines.
            int bigLines = Math.Min(2, (int)Math.Floor((want + 0.5) / big));
            bool step = NameLines(title, DesignTokens.Type.Headline.Size * scale) > bigLines;
            int maxLines = step ? Math.Max(1, Math.Min(3, (int)Math.Floor((want + 0.5) / small))) : -1;
            if (step != NameStepped || (step && title.MaxLines != maxLines))
            {
                NameStepped = step;
                if (step)
                {
                    title.FontSize = DesignTokens.Type.Title.Size * scale;
                    title.LineHeight = small;
                    title.MaxLines = maxLines;
                }
                else
                {
                    title.ClearValue(TextBlock.FontSizeProperty);
                    title.ClearValue(TextBlock.LineHeightProperty);
                    title.ClearValue(TextBlock.MaxLinesProperty);
                }
                InvalidateMeasure();
            }
        }
        if (Crowded != over) Crowded = over;
        bool show = lines > 0;
        if (show && desc.MaxLines != lines) desc.MaxLines = lines;
        if (desc.IsVisible != show) desc.IsVisible = show;
    }

    /// <summary>
    /// On the floor a name with no logo is Display when it fits one line; a longer one is Headline
    /// on two. The box is one height for both and for a logo, so the line under it never moves. In the
    /// lower box under a line of places ("under-places") the long name is Title, which is two lines there.
    /// </summary>
    private void FitFloorName()
    {
        if (_title is not { } title) return;
        if (_description is { IsVisible: true } description) description.IsVisible = false;
        double scale = ShellAccessibility.Current.TextScale;
        bool step = NameLines(title, DesignTokens.Type.Display.Size * scale) > 1;
        var type = step ? DesignTokens.Type.Headline : DesignTokens.Type.Display;
        int lines = step ? 2 : 1;
        if (Classes.Contains("under-places") && lines * type.LineHeight * scale > DesignTokens.Floor.WatchLogoHeight)
        {
            // The box is lower here: a size down on one line, else two lines of Title that just fill it.
            bool one = NameLines(title, DesignTokens.Type.Headline.Size * scale) <= 1;
            (type, lines, step) = one ? (DesignTokens.Type.Headline, 1, true) : (DesignTokens.Type.Title, 2, true);
            scale = Math.Min(scale, DesignTokens.Floor.WatchLogoHeight / (lines * type.LineHeight));
        }
        double size = type.Size * scale;
        if (title.FontSize == size) return;
        NameStepped = step;
        title.FontSize = size;
        title.LineHeight = type.LineHeight * scale;
        title.MaxLines = lines;
        InvalidateMeasure();
    }

    private readonly TextBlock _nameProbe = new() { TextWrapping = TextWrapping.Wrap };
    private (string? Text, double Width, double Size, int Lines) _nameLines;

    /// <summary>How many lines the name takes at this size in the room it is given (whole, no limit).</summary>
    private int NameLines(CouchTitleText title, double size)
    {
        double width = title.RoomGiven is > 0 and < double.PositiveInfinity and var r ? r : DesignTokens.Size.TopShelfTextWidth;
        if (string.IsNullOrEmpty(Title)) return 0;
        if (_nameLines.Text == Title && Math.Abs(_nameLines.Width - width) < 0.5 && _nameLines.Size == size) return _nameLines.Lines;
        _nameProbe.Text = Title;
        _nameProbe.FontFamily = title.FontFamily;
        _nameProbe.FontWeight = title.FontWeight;
        _nameProbe.LetterSpacing = title.LetterSpacing;
        _nameProbe.FontSize = size;
        _nameProbe.Measure(new Size(width, double.PositiveInfinity));
        int lines = _nameProbe.TextLayout.TextLines.Count;
        _nameLines = (Title, width, size, lines);
        return lines;
    }

    /// <summary>The part going away fades out first; the one coming in waits for it.</summary>
    private void SetSwap(bool compact)
    {
        if (_full is null || _compact is null) return;
        CouchMotion.TakeOver(_full, compact ? CouchMotion.SwapOut() : CouchMotion.SwapIn());
        CouchMotion.TakeOver(_compact, compact ? CouchMotion.SwapIn() : CouchMotion.SwapOut());
    }

    private void ShowArt(IImage? image, bool animate)
    {
        if (_art is null) return;
        Control layer = image is null
            ? new Border { Background = this.FindResource("TilePlaceholder") as IBrush }
            : PagePicture.Smooth(new Image { Source = image, Stretch = Stretch.UniformToFill });
        // With the ambient backdrop the shelf melts into the page: art and the no-art placeholder
        // alike (a placeholder ending on a hard edge was the seam on the empty Home). One mask on
        // the art's panel, not one per layer: every masked layer is drawn off-screen at 4K on
        // every frame of a cross-fade, and quick moves stacked several.
        // Full bleed has no mask at all: a page-sized masked layer is drawn off-screen at 4K on
        // every frame anything moves (the profile's controller pill went from 12 to 42 ms at p95).
        // Its foot is a plain gradient scrim over the art instead (TopShelfFullBleedScrim).
        // On the clip, not the full-size art inside it: the fade then ends where the shelf ends now.
        // On the art, a shelf shorter than TopShelfHeight (Watch over its posters) was cut while
        // still half there, a bright band right across the page over the first row.
        if (_artClip is not null) _artClip.OpacityMask = Ambient && !FullBleed ? this.FindResource("TopShelfFade") as IBrush : null;
        Cross(_art, layer, animate);
        SchedulePush(image is null ? null : layer);
        if (Ambient) RequestAmbient(image, animate);
        else
        {
            _ambientArt?.Children.Clear();
            Frost.Set(null, null);
        }
    }

    private void RequestAmbient(IImage? image, bool animate)
    {
        int request = ++_blurRequest;
        AmbientReady = false;
        string? path = ArtworkPath;
        if (image is null || _ambientArt is null)
        {
            if (_ambientArt is not null) Cross(_ambientArt, new Border(), animate);
            Frost.Set(null, null);
            AmbientReady = true;
            return;
        }
        var frame = new DesignRect(0, 0, DesignTokens.ReferenceWidth, DesignTokens.Size.TopShelfHeight);
        // The art's file when it is there (one look at the disk, in the cache's own check), else the art in memory.
        System.Threading.Tasks.Task<Avalonia.Media.Imaging.Bitmap?> task =
            (path is not null ? Glass.BlurCache.Shared.FromFileIfThere(path, DesignTokens.ReferenceWidth, DesignTokens.ReferenceHeight, frame) : null)
                ?? (image is Avalonia.Media.Imaging.Bitmap bmp
                    ? Glass.BlurCache.Shared.FromBitmap(path ?? "image", bmp, DesignTokens.ReferenceWidth, DesignTokens.ReferenceHeight, frame)
                    : System.Threading.Tasks.Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(null));
        var ui = Avalonia.Threading.Dispatcher.UIThread; // read on the interface thread, not the blur's (ArtworkLoader.Now)
        task.ContinueWith(t =>
        {
            // Read no styled property here: on the blur's worker that throws "a different thread owns it".
            var blurred = t.IsCompletedSuccessfully ? t.Result : null;
            ui.Post(() =>
        {
            if (request != _blurRequest || _ambientArt is null) return;
            Cross(_ambientArt, blurred is null ? new Border() : new Image { Source = blurred, Stretch = Stretch.Fill }, animate);
            Frost.Set(blurred is null ? null : _ambientArt, blurred);
            AmbientReady = true;
        });
        }, System.Threading.Tasks.TaskScheduler.Default);
    }

    private Border? _bottomScrim;
    private Avalonia.Threading.DispatcherTimer? _pushTimer;

    /// <summary>The hero's push has started on the shown art (tests and the profile).</summary>
    public bool Pushing { get; private set; }

    /// <summary>
    /// A living hero (visual upgrade 10): after the focus rests, the full-bleed art pushes in
    /// slowly once, then holds. A new picture (or Compact) starts over; Reduce motion, screenshots
    /// and the non-full-bleed shelves never move. One transform on one layer: the composition's
    /// cost while it runs, nothing at rest once it ends.
    /// </summary>
    private void SchedulePush(Control? layer)
    {
        _pushTimer?.Stop();
        Pushing = false;
        _pushed = layer;
        if (layer is null || !_seen || !FullBleed || Instant || CouchMotion.Reduced) return;
        layer.RenderTransformOrigin = new RelativePoint(0.7, 0.4, RelativeUnit.Relative);
        layer.RenderTransform = CouchMotion.Rest;
        _pushTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(DesignTokens.Material.HeroPushAfterMs) };
        _pushTimer.Tick += (_, _) =>
        {
            _pushTimer?.Stop();
            if (Compact || _art is null || !_art.Children.Contains(layer)) return;
            layer.Transitions = [.. layer.Transitions ?? [], new TransformOperationsTransition
            {
                Property = RenderTransformProperty,
                Duration = CouchMotion.HeroPushTime,
                Easing = CouchMotion.HeroPushEasing,
            }];
            layer.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse(
                FormattableString.Invariant($"scale({DesignTokens.Material.HeroPushScale})"));
            Pushing = true;
        };
        _pushTimer.Start();
    }

    // The art the push is for, and whether the shelf's page can be seen: one hidden under another page
    // stops at once and starts over when it shows again. It went on for its eight seconds there, and
    // the window drew every frame of it with nothing moving on screen.
    private Control? _pushed;
    private bool _seen;

    private void OnSeen(bool seen)
    {
        if (_seen == seen) return;
        _seen = seen;
        if (_pushed is not { } layer) return;
        if (Pushing)
        {
            if (layer.Transitions is { } running) layer.Transitions = [.. running.Where(t => t is not TransformOperationsTransition)];
            layer.RenderTransform = CouchMotion.Rest;
        }
        SchedulePush(layer);
    }

    // ---- the ambient preview ----

    /// <summary>The preview's picture is on the shelf (fading in or shown).</summary>
    public bool PreviewShowing => _preview is { Children.Count: > 0 };

    /// <summary>The preview's layer (tests and the gallery): the picture, then the Preview.Dim layer over it.</summary>
    public Panel? PreviewLayer => _preview;

    /// <summary>
    /// Lays a moving picture over the still art, darkened by Preview.Dim and
    /// under the shelf's own scrims, melting into the page like the art, fading in with
    /// Preview.FadeIn (at once when <paramref name="animate"/> is false: screenshots).
    /// </summary>
    public void ShowPreview(IImage frames, bool animate = true)
    {
        if (_preview is null) return;
        var layer = new Panel
        {
            IsHitTestVisible = false,
            Children =
            {
                new Image { Source = frames, Stretch = Stretch.UniformToFill },
                new Border { Background = new SolidColorBrush(Color.FromUInt32(DesignTokens.Preview.Dim.Argb)) },
            },
        };
        _preview.Children.Clear();
        _preview.IsVisible = true;
        if (animate)
        {
            layer.Opacity = 0;
            layer.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = CouchMotion.PreviewFadeInTime, Easing = CouchMotion.PreviewFadeInEasing }];
            Avalonia.Threading.Dispatcher.UIThread.Post(() => layer.Opacity = 1, Avalonia.Threading.DispatcherPriority.Render);
        }
        _preview.Children.Add(layer);
    }

    /// <summary>The preview goes at once (any press): the still art is underneath, as it was.</summary>
    public void HidePreview()
    {
        if (_preview is null) return;
        _preview.Children.Clear();
        // An empty layer with a mask is still drawn off-screen at 4K on every frame: none at all while nothing plays.
        _preview.OpacityMask = null;
        _preview.IsVisible = false;
    }

    /// <summary>A new frame is in the preview's picture: draw it again.</summary>
    public void PreviewFrameChanged()
    {
        if (_preview is { Children.Count: > 0 } p && p.Children[0] is Panel layer && layer.Children[0] is Image image) image.InvalidateVisual();
    }

    /// <summary>
    /// The most layers a cross-fade keeps: the settled art, the one fading in, and the newest.
    /// Moving faster than ArtworkChange used to stack a layer per move.
    /// </summary>
    public const int MaxArtLayers = 3;

    /// <summary>The layers in the shelf's art and ambient panels now (tests: never more than <see cref="MaxArtLayers"/> each).</summary>
    public (int Art, int Ambient) LayerCount => (_art?.Children.Count ?? 0, _ambientArt?.Children.Count ?? 0);

    /// <summary>Puts a layer on top that fades in (ArtworkChange); the layers under it go once it is in.</summary>
    private static void Cross(Panel host, Control layer, bool animate)
    {
        if (!animate || Host.PageLayers.Unseen(host))
        {
            host.Children.Clear();
            host.Children.Add(layer);
            return;
        }
        // Moving on before the last fade finished: the half-faded layers in between go (the
        // settled one at the bottom stays), so the shelf never draws more than MaxArtLayers.
        while (host.Children.Count >= MaxArtLayers) host.Children.RemoveAt(1);
        layer.Opacity = 0;
        layer.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = CouchMotion.ArtworkChangeTime, Easing = CouchMotion.ArtworkChangeEasing }];
        host.Children.Add(layer);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => layer.Opacity = 1, Avalonia.Threading.DispatcherPriority.Render);
        Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            int index = host.Children.IndexOf(layer);
            if (index > 0) host.Children.RemoveRange(0, index);
        }, CouchMotion.ArtworkChangeTime + TimeSpan.FromMilliseconds(50));
    }
}
