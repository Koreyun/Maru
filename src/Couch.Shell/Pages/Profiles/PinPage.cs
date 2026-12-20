using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Couch.Core.Profiles;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Profiles;

/// <summary>
/// The PIN pad that guards leaving a Kids profile: four dots,
/// a pad of the keyboard's keys (1 to 9, then 0 and Delete), and one quiet line for what went
/// wrong. The fourth digit checks it at once (Core PinLock: three wrong tries lock the pad, the
/// wait doubling); right, the new profile is in use. A physical keyboard's digits type too. B
/// deletes a digit, then goes back with the Kids profile still in use.
/// </summary>
public sealed class PinPage : UserControl, INavActionHandler, ITextInputTarget, IButtonHints
{
    public const string Title = "Enter the PIN";

    private readonly ProfilesShell _profiles;
    private readonly Action _right;
    private readonly Func<DateTime> _utcNow;
    private readonly CouchPinDots _dots = new();
    private readonly TextBlock _message;
    private string _typed = "";

    /// <param name="right">The right PIN was typed: the caller makes <paramref name="target"/> the one in use and leaves.</param>
    public PinPage(ProfilesShell profiles, UserProfile target, Action right, Func<DateTime>? utcNow = null, bool capture = false)
    {
        _profiles = profiles;
        _right = right;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        Target = target;
        var heading = Ui.Text(Title, "title");
        heading.HorizontalAlignment = HorizontalAlignment.Center;
        var why = Ui.Text($"{profiles.Current.Name} is on a Kids profile. Enter the PIN to switch to {target.Name}.", "body secondary");
        why.HorizontalAlignment = HorizontalAlignment.Center;
        why.TextAlignment = TextAlignment.Center;
        why.MaxWidth = T.Size.DialogWidth;
        _message = Ui.Text(" ", "body");
        _message.HorizontalAlignment = HorizontalAlignment.Center;
        _message.Foreground = ScreenCanvas.Resource<IBrush>("Error");

        var pad = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions($"{T.Profiles.PinKeyWidth},{T.Profiles.PinKeyWidth},{T.Profiles.PinKeyWidth}"),
            RowDefinitions = new RowDefinitions($"{T.Size.KeySize},{T.Size.KeySize},{T.Size.KeySize},{T.Size.KeySize}"),
            ColumnSpacing = T.Space.M,
            RowSpacing = T.Space.M,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        for (int d = 1; d <= 9; d++) Place(pad, Digit(d), (d - 1) / 3, (d - 1) % 3);
        Place(pad, Digit(0), 3, 1);
        var delete = new CouchKey
        {
            Content = new PathIcon { Data = ScreenCanvas.Resource<Geometry>("IconBackspace"), Width = T.Size.IconSize, Height = T.Size.IconSize },
            Tag = "delete",
            Width = T.Profiles.PinKeyWidth,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        delete.Click += (_, _) => Erase();
        Place(pad, delete, 3, 2);
        Keys.Add(delete);

        // Two columns, as wide screens like: the words and the dots on the left, the pad on the right.
        heading.HorizontalAlignment = HorizontalAlignment.Left;
        why.HorizontalAlignment = HorizontalAlignment.Left;
        why.TextAlignment = TextAlignment.Left;
        why.MaxWidth = T.Size.DialogWidth / 2;
        _dots.HorizontalAlignment = HorizontalAlignment.Left;
        _message.HorizontalAlignment = HorizontalAlignment.Left;
        _message.MaxWidth = T.Size.DialogWidth / 2;
        _message.TextWrapping = TextWrapping.Wrap;
        var words = new StackPanel { Spacing = T.Space.L, VerticalAlignment = VerticalAlignment.Center, Width = T.Size.DialogWidth / 2, Children = { heading, why, _dots, _message } };
        var columns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = T.Space.Huge,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Avalonia.Thickness(0, 0, 0, T.Size.HintBarReserve),
            Children = { words, pad },
        };
        Content = ScreenCanvas.Wrap(new Panel { Children = { columns } });
        ShowLock();
        if (!capture) AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => Keys[0].Focus(NavigationMethod.Directional), DispatcherPriority.Loaded);
    }

    public UserProfile Target { get; }

    /// <summary>The pad's keys: 1 to 9, 0, then Delete (tests).</summary>
    public List<CouchKey> Keys { get; } = [];

    /// <summary>What the line under the dots says now (tests).</summary>
    public string Message => _message.Text ?? "";

    /// <summary>How many digits are typed (tests).</summary>
    public int Typed => _typed.Length;

    private CouchKey Digit(int d)
    {
        var key = new CouchKey
        {
            Content = d.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Tag = d,
            Width = T.Profiles.PinKeyWidth,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        key.Click += (_, _) => Type((char)('0' + d));
        Keys.Add(key);
        return key;
    }

    private static void Place(Grid grid, Control c, int row, int column)
    {
        Grid.SetRow(c, row);
        Grid.SetColumn(c, column);
        grid.Children.Add(c);
    }

    /// <summary>A digit typed (the pad or a keyboard). The fourth checks the PIN.</summary>
    public void Type(char digit)
    {
        if (digit is < '0' or > '9') return;
        if (_profiles.Pin.Locked(out _)) { ShowLock(); return; }
        if (_typed.Length >= PinLock.Length) return;
        _typed += digit;
        _dots.Show(_typed.Length);
        if (_typed.Length < PinLock.Length) { _message.Text = " "; return; }
        var answer = _profiles.TryPin(_typed);
        _typed = "";
        if (answer.Ok)
        {
            _right();
            return;
        }
        _dots.Show(0);
        _message.Text = answer.Words(_utcNow());
    }

    /// <summary>Delete: the last digit goes. False when there was none (B then goes back).</summary>
    public bool Erase()
    {
        if (_typed.Length == 0) return false;
        _typed = _typed[..^1];
        _dots.Show(_typed.Length);
        return true;
    }

    private void ShowLock()
    {
        if (_profiles.Pin.Locked(out var until)) _message.Text = new PinAnswer(PinOutcome.Locked, 0, until).Words(_utcNow());
    }

    private bool _byKeyboard; // the last thing done was typing on a real keyboard

    public bool HandleAction(NavAction action)
    {
        _byKeyboard = false;
        return action == NavAction.Back && Erase();
    }

    public bool HandleKey(Key key)
    {
        if (key == Key.Back) { Erase(); return true; }
        // Enter after a PIN typed there, out of habit: the fourth digit checked it already, and
        // pressing the key in focus would put a stray digit in front of the next try.
        return key == Key.Enter && _byKeyboard;
    }

    public void TypeText(string text)
    {
        _byKeyboard = true;
        foreach (char c in text) Type(c);
    }

    public IReadOnlyList<ButtonHint>? Hints(InputElement? focused) =>
    [
        new(HintButton.A, focused is CouchKey { Tag: "delete" } ? "Delete" : "Type"),
        new(HintButton.B, _typed.Length > 0 ? "Delete" : "Back"),
    ];
}
