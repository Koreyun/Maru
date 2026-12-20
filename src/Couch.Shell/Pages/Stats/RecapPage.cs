using System.Collections.Generic;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Couch.Core.Stats;
using Couch.Shell.Design;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Input;
using Couch.Shell.Pages.Games;
using R = Couch.Core.Design.DesignTokens.Recap;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Stats;

/// <summary>
/// "Your year": a few full-screen cards over the year's own
/// art (the top game's hero, a film's backdrop) under the recap's dim: a small line, a big
/// figure, what it is, one sentence. Left and Right move between cards (an edge bumps), A is
/// Next and on the last card Done, B goes back. Dots under the button say which card this is.
/// </summary>
public sealed class RecapPage : UserControl, INavActionHandler, IInitialFocus, IButtonHints
{
    private readonly StatsContext _ctx;
    private readonly Image _art = PagePicture.Smooth(new() { Stretch = Stretch.UniformToFill, IsHitTestVisible = false });
    private readonly TextBlock _eyebrow = Ui.Text("", "subtitle secondary");
    private readonly TextBlock _big = Ui.Text("", "display");
    private readonly TextBlock _title = Ui.Text("", "headline");
    private readonly TextBlock _line = Ui.Text("", "body secondary");
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, Spacing = R.DotGap };
    private readonly StackPanel _words;

    public RecapPage(StatsContext ctx)
    {
        _ctx = ctx;
        Year = YearRecap.YearFor(ctx.LocalNow);
        Cards = YearRecap.Cards(ctx.Records(), Year, ctx.Zone, ctx.UtcNow());
        Next = new CouchButton();
        Next.Classes.Add("primary");
        Next.Click += (_, _) => { if (!Move(+1)) _ctx.GoBack(); };
        _big.TextWrapping = TextWrapping.NoWrap;
        _words = new StackPanel
        {
            Spacing = T.Space.M,
            MaxWidth = R.TextWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _eyebrow, _big, _title, _line },
        };
        var column = new StackPanel
        {
            Spacing = T.Space.Xxl,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _words, new StackPanel { Spacing = T.Space.Xxl, HorizontalAlignment = HorizontalAlignment.Left, Children = { Next, _dots } } },
        };
        var safe = new Panel { Margin = ScreenCanvas.Resource<Thickness>("SafeMarginAboveHints"), Children = { column } };
        _art.Transitions = ctx.Capture ? null : [new DoubleTransition { Property = OpacityProperty, Duration = CouchMotion.ArtworkChangeTime, Easing = CouchMotion.ArtworkChangeEasing }];
        _words.Transitions = ctx.Capture ? null : [new DoubleTransition { Property = OpacityProperty, Duration = CouchMotion.SwapTime, Easing = CouchMotion.SwapEasing }];
        Content = ScreenCanvas.Wrap(new Panel
        {
            Children =
            {
                _art,
                new Border { Background = ScreenCanvas.Resource<IBrush>("RecapBackdropDim"), IsHitTestVisible = false },
                safe,
            },
        });
        Show(0);
    }

    public int Year { get; }

    public IReadOnlyList<RecapCard> Cards { get; }

    /// <summary>The card shown (0 is the first).</summary>
    public int Index { get; private set; }

    /// <summary>A: the next card, or Done on the last.</summary>
    public CouchButton Next { get; }

    /// <summary>The card's words as shown (tests).</summary>
    public (string Eyebrow, string Big, string Title, string Line) Shown => (_eyebrow.Text ?? "", _big.Text ?? "", _title.Text ?? "", _line.Text ?? "");

    public InputElement? InitialFocus => Next;

    public IReadOnlyList<ButtonHint>? Hints(InputElement? focused) =>
        [new(HintButton.A, Index < Cards.Count - 1 ? "Next" : "Done"), new(HintButton.B, "Back")];

    public bool HandleAction(NavAction action) => action switch
    {
        NavAction.Right => Move(+1),
        NavAction.Left => Move(-1),
        _ => false,
    };

    /// <summary>To the card <paramref name="by"/> away; false at either end (the frame bumps).</summary>
    public bool Move(int by)
    {
        int to = Index + by;
        if (to < 0 || to >= Cards.Count) return false;
        Show(to);
        return true;
    }

    private void Show(int index)
    {
        Index = index;
        var card = Cards[index];
        _eyebrow.Text = card.Eyebrow;
        _big.Text = card.Big;
        _title.Text = card.Title;
        _line.Text = card.Line;
        Next.Content = index < Cards.Count - 1 ? "Next" : "Done";
        _dots.Children.Clear();
        for (int i = 0; i < Cards.Count; i++)
            _dots.Children.Add(new Border
            {
                Width = R.Dot,
                Height = R.Dot,
                CornerRadius = new CornerRadius(R.Dot / 2),
                Background = ScreenCanvas.Resource<IBrush>(i == index ? "TextPrimary" : "TextDisabled"),
            });
        if (!_ctx.Capture)
        {
            _words.Opacity = 0;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _words.Opacity = 1, Avalonia.Threading.DispatcherPriority.Render);
        }
        LoadArt(card);
    }

    private async void LoadArt(RecapCard card)
    {
        if (card.Art is not { Length: > 0 } path) { _art.Source = null; return; }
        try
        {
            var picture = await _ctx.LoadArt(path);
            // Still the card that asked (a quick Right does not show the one before's picture).
            if (ReferenceEquals(Cards[Index], card)) _art.Source = picture;
        }
        catch (System.Exception)
        {
            if (ReferenceEquals(Cards[Index], card)) _art.Source = null;
        }
    }
}
