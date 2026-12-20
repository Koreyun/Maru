using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using Couch.Core.Design;

namespace Couch.Shell.Design.Controls;

/// <summary>
/// The base of every focusable core control (button, tile, list row, keyboard key). It carries
/// the one focus look (Design/Theme.axaml styles every CouchPressable the same way) and plays
/// the sound set: Move when focus arrives by controller or keyboard, Select when activated.
///
/// The class "focus-preview" shows the focused look without taking focus, for the gallery.
/// </summary>
public abstract class CouchPressable : Button
{
    private Border? _outline;

    protected CouchPressable()
    {
        Focusable = true;
        Classes.CollectionChanged += (_, _) => UpdateOutline();
    }

    /// <summary>
    /// The high-contrast focus outline (FocusOutlineThickness, 4 px in the accent; 0 otherwise):
    /// the top layer of every template, shown while the control has the focus look.
    /// </summary>
    public Border? FocusOutline => _outline;

    protected override void OnApplyTemplate(Avalonia.Controls.Primitives.TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _outline = null;
        if (this.GetVisualChildren() is not { } children || System.Linq.Enumerable.FirstOrDefault(children) is not Panel root) return;
        _outline = new Border { Name = "PART_FocusOutline", IsHitTestVisible = false, IsVisible = false };
        _outline.Bind(Border.BorderThicknessProperty, _outline.GetResourceObservable("FocusOutlineThickness"));
        _outline.Bind(Border.BorderBrushProperty, _outline.GetResourceObservable("FocusOutline"));
        _outline.Bind(Border.CornerRadiusProperty, this.GetObservable(CornerRadiusProperty));
        root.Children.Add(_outline);
        UpdateOutline();
    }

    /// <summary>The press dip (FocusFeedback.Press): pseudo-class :pressing for the Press motion.</summary>
    public bool IsPressing => PseudoClasses.Contains(":pressing");

    internal void SetPressing(bool on) => PseudoClasses.Set(":pressing", on);

    public static readonly StyledProperty<Avalonia.Media.ITransform?> NudgeProperty =
        AvaloniaProperty.Register<CouchPressable, Avalonia.Media.ITransform?>(nameof(Nudge));

    /// <summary>Where the edge bump holds the control while :bumping (FocusFeedback.Bump).</summary>
    public Avalonia.Media.ITransform? Nudge { get => GetValue(NudgeProperty); private set => SetValue(NudgeProperty, value); }

    private IDisposable? _nudge;

    /// <summary>The edge bump: held at <paramref name="to"/> for this long, then let go (a new bump starts the time again).</summary>
    internal void NudgeTo(Avalonia.Media.ITransform to, TimeSpan time)
    {
        _nudge?.Dispose();
        Nudge = to;
        PseudoClasses.Set(":bumping", true);
        _nudge = DispatcherTimer.RunOnce(() => PseudoClasses.Set(":bumping", false), time);
    }

    /// <summary>The control shows the focus look: focused by controller or keyboard, or the gallery's preview.</summary>
    public bool ShowsFocus => Classes.Contains(":focus-visible") || Classes.Contains("focus-preview");

    private void UpdateOutline()
    {
        if (_outline is not null) _outline.IsVisible = ShowsFocus;
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (e.NavigationMethod is NavigationMethod.Directional or NavigationMethod.Tab && CouchSounds.FocusTicks && !CouchSounds.Quiet)
            CouchSounds.Player.Play(UiSound.Move);
    }

    protected override void OnClick()
    {
        CouchSounds.Player.Play(UiSound.Select);
        // A menu or dialog this press opens clicks once, not twice (NavigationFrame.OpenOverlay).
        bool outer = CouchSounds.Pressing;
        CouchSounds.Pressing = true;
        try { base.OnClick(); }
        finally { CouchSounds.Pressing = outer; }
    }
}

/// <summary>
/// Where the shell's controls send their sounds. Silent until the host sets a real player
/// (Couch.Platform.Windows.Sound.WindowsSoundPlayer) at start-up.
/// </summary>
public static class CouchSounds
{
    public static ISoundPlayer Player { get; set; } = SilentSoundPlayer.Instance;

    /// <summary>
    /// True while a pressed control's click runs: its Select has already sounded, so a menu or
    /// dialog it opens does not play Select again (two at once mixed to one louder click than
    /// the same menu opened by X or Start).
    /// </summary>
    public static bool Pressing { get; internal set; }

    /// <summary>
    /// True while a page just shown takes its first focus: the press that showed it (LB/RB, A,
    /// B) has already sounded, so the focus landing plays no Move of its own (seen on a TV,
    /// 2026-12-14: every LB/RB clicked twice).
    /// </summary>
    public static bool Quiet { get; internal set; }

    /// <summary>
    /// True while a press that moves focus is handled (InputRouter): the only time focus arriving
    /// plays Move. Pages also move focus on their own, often after the press is over (Search puts
    /// it on the first key once laid out, Home and Games put it back after their rows are filled
    /// again), and each was a second click after LB/RB, only sometimes (seen on a TV, 2026-12-15).
    /// </summary>
    public static bool FocusTicks { get; private set; }

    /// <summary>The press being handled, until disposed; <paramref name="moves"/>: it is one that moves focus.</summary>
    internal static PressScope ForPress(bool moves)
    {
        var scope = new PressScope(FocusTicks);
        FocusTicks = moves;
        return scope;
    }

    internal readonly struct PressScope(bool before) : IDisposable
    {
        public void Dispose() => FocusTicks = before;
    }
}
