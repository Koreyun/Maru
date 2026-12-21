using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Couch.Core.Stats;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using C = Couch.Core.Design.DesignTokens.Chart;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Stats;

/// <summary>
/// Play stats, from Settings: this week and this year (time
/// played and watched, the films and episodes watched to the end), the most played games this
/// year (A opens one), the longest sitting, and a calm bar chart of the hours per month with
/// this month in the accent. "Your year" opens the recap. Built from Core PlayStats; every value
/// from the design system (DESIGN-SYSTEM "Data and charts").
/// </summary>
public sealed class StatsPage : UserControl, IInitialFocus, Couch.Shell.Host.IInkFoot
{
    /// <summary>How many games "most played" shows (the page fits them above the hint bar at every text size).</summary>
    public const int MostPlayedRows = 4;

    public const string Title = "Play stats";
    public const string Subtitle = "What you played and watched. Nothing leaves this PC.";

    private readonly StatsContext _ctx;

    public StatsPage(StatsContext ctx)
    {
        _ctx = ctx;
        Stats = PlayStats.Build(ctx.Records(), ctx.UtcNow(), ctx.Zone, ctx.FirstDay);
        int year = YearRecap.YearFor(ctx.LocalNow);

        RecapButton = new CouchButton { Content = $"Your {year}" };
        RecapButton.Classes.Add("primary");
        RecapButton.Click += (_, _) => _ctx.OpenRecap();

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), ColumnSpacing = T.Space.Xxl, RowSpacing = T.Space.Xs };
        var title = Ui.PageHeader(Title, (string?)null);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        var bar = PageParts.Toolbar(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Children = { RecapButton } });
        Grid.SetColumn(bar, 1);
        header.Children.Add(bar);
        var subtitle = PageParts.Subtitle(Subtitle);
        Grid.SetRow(subtitle, 1);
        Grid.SetColumnSpan(subtitle, 2);
        header.Children.Add(subtitle);

        var body = new StackPanel { Spacing = T.Space.Xxl, Margin = new Thickness(T.Space.L) };
        if (PageParts.StackColumns)
        {
            // Larger text: one column. The week, the year, then the most played (Down from "Your
            // year" goes to them) with each row its own item, then the chart: whatever is cut at
            // the foot is one row, never the whole section (follow-up 1).
            body.Spacing = T.Space.Xl;
            body.Children.Add(Period(Stats.Week));
            body.Children.Add(Period(Stats.Year));
            var most = (StackPanel)MostPlayed();
            var parts = most.Children.ToList();
            most.Children.Clear();
            foreach (var part in parts)
            {
                // Rows fill the page's width from its left edge, like settings rows (not centred at RowMaxWidth).
                if (part is CouchListRow row) row.MaxWidth = double.PositiveInfinity;
                body.Children.Add(part);
            }
            body.Children.Add(Months());
        }
        else
        {
            var periods = Columns(Period(Stats.Week), Period(Stats.Year));
            // The most played sit under "Your year" (both on the right), so Down goes straight to them.
            var lower = Columns(Months(), MostPlayed());
            body.Children.Add(periods);
            body.Children.Add(lower);
        }
        var scroll = Ui.Scroller(body, horizontal: false);
        scroll.Margin = new Thickness(-T.Space.L, 0);
        Design.ScrollEdgeFade.Attach(scroll);

        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = T.Space.L, Margin = ScreenCanvas.Resource<Thickness>("SafeMarginAboveHints") };
        layout.Children.Add(header);
        Grid.SetRow(scroll, 1);
        layout.Children.Add(scroll);
        Content = ScreenCanvas.Wrap(layout);
        Ui.KeepFocusInView(this);
    }

    /// <summary>The numbers shown.</summary>
    public PlayStats Stats { get; }

    /// <summary>"Your 2026": the recap.</summary>
    public CouchButton RecapButton { get; }

    /// <summary>The most played games' rows (A: the game's page).</summary>
    public List<CouchListRow> GameRows { get; } = [];

    /// <summary>The month chart.</summary>
    public BarChart? Chart { get; private set; }

    /// <summary>The longest sitting's line (null when nothing was played this year).</summary>
    public TextBlock? Longest { get; private set; }

    public Avalonia.Input.InputElement? InitialFocus => RecapButton;

    private static Grid Columns(Control left, Control right)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = T.Space.Huge };
        g.Children.Add(left);
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        return g;
    }

    private static Control Period(PeriodSummary p)
    {
        var (number, unit) = PlayTimeText.Split(p.Total);
        var figures = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = C.FigureSpacing, LineSpacing = T.Space.L };
        // Short labels, so the three sit on one line at every text size (the period's name says the rest).
        figures.Children.Add(new StatFigure(number, unit == "min" ? "minutes" : number == "1" ? "hour" : "hours"));
        figures.Children.Add(new StatFigure(Count(p.FilmsWatched), p.FilmsWatched == 1 ? "film" : "films"));
        figures.Children.Add(new StatFigure(Count(p.EpisodesWatched), p.EpisodesWatched == 1 ? "episode" : "episodes"));
        return new StackPanel { Spacing = T.Space.M, Children = { PageParts.RowTitle(p.Name), figures } };
    }

    private Control MostPlayed()
    {
        var list = new StackPanel { Spacing = T.Space.S, Children = { PageParts.RowTitle("Most played this year") } };
        var top = Stats.Year.TopGames.Take(MostPlayedRows).ToList();
        if (top.Count == 0) list.Children.Add(Ui.Text("Games you start from Maru show here, with the time you played them.", "body secondary"));
        foreach (var game in top)
        {
            string id = game.ItemId;
            bool there = _ctx.HasGame(id);
            var row = new CouchListRow { Title = game.Title, Value = PlayTimeText.Hours(game.Played), ShowChevron = there, Tag = id };
            // A game no longer in the library has no page: the row only says what was played.
            HintText.SetActivate(row, there ? "Details" : "");
            if (there) row.Click += (_, _) => _ctx.OpenGame(id);
            GameRows.Add(row);
            list.Children.Add(row);
        }
        return list;
    }

    private Control Months()
    {
        var panel = new StackPanel { Spacing = T.Space.M, Children = { PageParts.RowTitle("Hours by month") } };
        // Each month by its initial (twelve fit at every text size); this month's value over its bar.
        var bars = Stats.Months.Select(m => new ChartBar(m.Label[..1], m.Played.TotalHours, m.IsCurrent, m.IsCurrent ? PlayTimeText.Hours(m.Played) : "")).ToList();
        Chart = new BarChart(bars);
        panel.Children.Add(Chart);
        if (Stats.Year.Longest is { } l)
        {
            var day = System.TimeZoneInfo.ConvertTimeFromUtc(System.DateTime.SpecifyKind(l.StartUtc, System.DateTimeKind.Utc), _ctx.Zone)
                .ToString("d MMMM", System.Globalization.CultureInfo.InvariantCulture);
            // "3.5 h on 25 January" keeps together: a wrap left "January." alone on its line.
            string when = $"{PlayTimeText.Hours(l.Played)} on {day}".Replace(' ', NoBreak);
            Longest = Ui.Text($"Longest sitting this year: {l.Title}, {when}.", "body secondary");
            panel.Children.Add(Longest);
        }
        return panel;
    }

    /// <summary>A space a line never breaks at.</summary>
    public const char NoBreak = ' ';

    private static string Count(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
