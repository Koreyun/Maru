using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Couch.Core.Design;
using Couch.Shell.Input;

namespace Couch.Shell.Design.Controls;

/// <summary>A row with an on/off switch at its end. Pressing it flips IsOn (and raises Click).</summary>
public class CouchToggleRow : CouchListRow
{
    public static readonly StyledProperty<bool> IsOnProperty = AvaloniaProperty.Register<CouchToggleRow, bool>(nameof(IsOn));

    public bool IsOn { get => GetValue(IsOnProperty); set => SetValue(IsOnProperty, value); }

    public CouchToggleRow() => PseudoClasses.Set(":on", IsOn);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsOnProperty) PseudoClasses.Set(":on", change.GetNewValue<bool>());
    }

    protected override void OnClick()
    {
        IsOn = !IsOn;
        base.OnClick();
    }
}

/// <summary>
/// A row for a number: Left and Right make it smaller or larger by Step, inside Minimum and
/// Maximum (a press past either end plays Error). The value shows between two chevrons.
/// </summary>
public class CouchStepperRow : CouchListRow, INavActionHandler
{
    public static readonly StyledProperty<int> NumberProperty = AvaloniaProperty.Register<CouchStepperRow, int>(nameof(Number));
    public static readonly StyledProperty<int> MinimumProperty = AvaloniaProperty.Register<CouchStepperRow, int>(nameof(Minimum), int.MinValue);
    public static readonly StyledProperty<int> MaximumProperty = AvaloniaProperty.Register<CouchStepperRow, int>(nameof(Maximum), int.MaxValue);
    public static readonly StyledProperty<int> StepProperty = AvaloniaProperty.Register<CouchStepperRow, int>(nameof(Step), 1);

    public int Number { get => GetValue(NumberProperty); set => SetValue(NumberProperty, value); }
    public int Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public int Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public int Step { get => GetValue(StepProperty); set => SetValue(StepProperty, value); }

    /// <summary>How the number is written on the row ("20 s"); plain digits when not set.</summary>
    public Func<int, string>? Formatter { get; set; }

    /// <summary>The number changed by Left or Right.</summary>
    public event Action<int>? NumberChanged;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == NumberProperty) Value = Formatter?.Invoke(Number) ?? Number.ToString();
    }

    protected override void OnAttachedToLogicalTree(Avalonia.LogicalTree.LogicalTreeAttachmentEventArgs e)
    {
        base.OnAttachedToLogicalTree(e);
        Value = Formatter?.Invoke(Number) ?? Number.ToString();
    }

    public bool HandleAction(NavAction action)
    {
        int direction = action switch { NavAction.Left => -1, NavAction.Right => 1, _ => 0 };
        if (direction == 0) return false;
        int next = (int)Math.Clamp((long)Number + direction * (long)Step, Minimum, Maximum);
        if (next == Number)
        {
            // Past a limit is an edge, as on the player's Sync and Timing steppers: the Bump (held,
            // the controller repeats, and Error's two knocks would nag), with the edge nudge.
            FocusFeedback.Bump(this, action);
            CouchSounds.Player.Play(UiSound.Bump);
            return true;
        }
        Number = next;
        CouchSounds.Player.Play(UiSound.Move);
        NumberChanged?.Invoke(next);
        return true;
    }
}

/// <summary>
/// A row for a level (the quick menu's volume and speakers): the stepper row's title and value,
/// with a thin bar under them filled to the level, as tvOS and iOS draw a volume. Left and Right
/// change it; A is the row's Click (the volume mutes). <see cref="StepBy"/> lets the owner make
/// the step itself (the volume steps in Windows and reads the level back). <see cref="Dimmed"/>
/// fades the bar (muted). Look in Design/Controls.axaml; the bar follows the row's Foreground,
/// so it turns dark with the white focus fill like the words.
/// </summary>
public class CouchSliderRow : CouchStepperRow, INavActionHandler
{
    public static readonly DirectProperty<CouchSliderRow, double> FractionProperty =
        AvaloniaProperty.RegisterDirect<CouchSliderRow, double>(nameof(Fraction), o => o.Fraction);
    public static readonly StyledProperty<bool> DimmedProperty = AvaloniaProperty.Register<CouchSliderRow, bool>(nameof(Dimmed));
    public static readonly StyledProperty<bool> ShowsLevelProperty = AvaloniaProperty.Register<CouchSliderRow, bool>(nameof(ShowsLevel), true);

    public static readonly StyledProperty<bool> UprightProperty = AvaloniaProperty.Register<CouchSliderRow, bool>(nameof(Upright));
    public static readonly DirectProperty<CouchSliderRow, string?> ValueNumberProperty =
        AvaloniaProperty.RegisterDirect<CouchSliderRow, string?>(nameof(ValueNumber), o => o.ValueNumber);
    public static readonly DirectProperty<CouchSliderRow, string?> ValueUnitProperty =
        AvaloniaProperty.RegisterDirect<CouchSliderRow, string?>(nameof(ValueUnit), o => o.ValueUnit);

    private double _fraction;
    private string? _valueNumber, _valueUnit;

    /// <summary>Up and Down change it, not Left and Right: for a level in a row of cards, where Left and Right go to the next card.</summary>
    public bool Upright { get => GetValue(UprightProperty); set => SetValue(UprightProperty, value); }

    /// <summary>The value's number ("45"), drawn large on a card; null when the value is a word.</summary>
    public string? ValueNumber => _valueNumber;

    /// <summary>What follows the number ("%", "dB"), or the whole value when it is a word ("Muted").</summary>
    public string? ValueUnit => _valueUnit;

    private NavAction Turned(NavAction action) => !Upright ? action : action switch
    {
        NavAction.Up => NavAction.Right,
        NavAction.Down => NavAction.Left,
        _ => NavAction.Activate, // Left and Right are the row of cards'
    };

    /// <summary>How full the bar is, 0 to 1: Number between Minimum and Maximum.</summary>
    public double Fraction => _fraction;

    /// <summary>The bar fades (the volume is muted).</summary>
    public bool Dimmed { get => GetValue(DimmedProperty); set => SetValue(DimmedProperty, value); }

    /// <summary>The bar shows (false when the level is not known, such as the TV's own volume).</summary>
    public bool ShowsLevel { get => GetValue(ShowsLevelProperty); set => SetValue(ShowsLevelProperty, value); }

    /// <summary>
    /// The owner's own step, given -1 or +1: true when something changed (a Move), false at an
    /// end (a Bump). Null: the stepper's step inside Minimum and Maximum.
    /// </summary>
    public Func<int, bool>? StepBy { get; set; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == NumberProperty || change.Property == MinimumProperty || change.Property == MaximumProperty)
        {
            double span = (double)Maximum - Minimum;
            double f = span <= 0 ? 0 : Math.Clamp((Number - (double)Minimum) / span, 0, 1);
            SetAndRaise(FractionProperty, ref _fraction, f);
        }
        if (change.Property == ValueProperty)
        {
            string v = change.GetNewValue<string?>() ?? "";
            int end = 0;
            while (end < v.Length && (char.IsDigit(v[end]) || v[end] is '+' or '-')) end++;
            SetAndRaise(ValueNumberProperty, ref _valueNumber, end > 0 ? v[..end] : null);
            SetAndRaise(ValueUnitProperty, ref _valueUnit, v[end..].Trim());
        }
        if (change.Property == DimmedProperty) PseudoClasses.Set(":dimmed", change.GetNewValue<bool>());
    }

    public new bool HandleAction(NavAction action)
    {
        var pressed = action;
        action = Turned(action);
        if (StepBy is null) return base.HandleAction(action);
        int direction = action switch { NavAction.Left => -1, NavAction.Right => 1, _ => 0 };
        if (direction == 0) return false;
        if (StepBy(direction)) CouchSounds.Player.Play(UiSound.Move);
        else
        {
            FocusFeedback.Bump(this, pressed);
            CouchSounds.Player.Play(UiSound.Bump);
        }
        return true;
    }

    bool INavActionHandler.HandleAction(NavAction action) => HandleAction(action);
}

/// <summary>
/// An error screen's panel: an alert icon, what happened (Title and Message), what to do
/// (numbered Steps), a small Detail line and the actions (Content), on glass.
/// </summary>
public class CouchErrorView : ContentControl
{
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<CouchErrorView, string?>(nameof(Title));
    public static readonly StyledProperty<string?> MessageProperty = AvaloniaProperty.Register<CouchErrorView, string?>(nameof(Message));
    public static readonly StyledProperty<IReadOnlyList<string>?> StepsProperty = AvaloniaProperty.Register<CouchErrorView, IReadOnlyList<string>?>(nameof(Steps));
    public static readonly StyledProperty<string?> DetailProperty = AvaloniaProperty.Register<CouchErrorView, string?>(nameof(Detail));

    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Message { get => GetValue(MessageProperty); set => SetValue(MessageProperty, value); }

    /// <summary>What to do, in order. Shown numbered.</summary>
    public IReadOnlyList<string>? Steps { get => GetValue(StepsProperty); set => SetValue(StepsProperty, value); }
    public string? Detail { get => GetValue(DetailProperty); set => SetValue(DetailProperty, value); }

    /// <summary>The steps with their numbers, for the template (CouchNumberedStep: the words hang clear of the number).</summary>
    public static readonly DirectProperty<CouchErrorView, IReadOnlyList<NumberedStepItem>> NumberedStepsProperty =
        AvaloniaProperty.RegisterDirect<CouchErrorView, IReadOnlyList<NumberedStepItem>>(nameof(NumberedSteps), o => o.NumberedSteps);

    private IReadOnlyList<NumberedStepItem> _numbered = [];
    public IReadOnlyList<NumberedStepItem> NumberedSteps => _numbered;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != StepsProperty) return;
        // One step is an instruction, not a list: "1." in front of it read like a page torn off.
        var list = CouchNumberedStep.Numbered(Steps ?? []);
        SetAndRaise(NumberedStepsProperty, ref _numbered, list);
    }
}
