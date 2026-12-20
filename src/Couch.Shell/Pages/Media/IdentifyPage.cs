using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Couch.Core.Logging;
using Couch.Media.Metadata;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Media;

public enum IdentifyState
{
    /// <summary>Nothing asked yet.</summary>
    Idle,
    Searching,
    Done,
    /// <summary>No TMDB key: there is nothing to search.</summary>
    NoService,
    /// <summary>TMDB could not be asked (offline, refused, slow).</summary>
    Unreachable,
}

/// <summary>
/// Identify without Avalonia: the
/// search words (the film's or show's name, editable) and an optional year, TMDB's answers, and
/// what choosing one or Undo identify does. The page draws it.
/// </summary>
public sealed class IdentifyViewModel
{
    private readonly IMediaLibrary _library;
    private readonly Func<MediaIdentify> _identify;
    private MediaIdentify? _service;

    public IdentifyViewModel(IMediaLibrary library, Func<MediaIdentify> identify, IdentifyKind kind, long id)
    {
        _library = library;
        _identify = identify;
        Kind = kind;
        Id = id;
        if (kind == IdentifyKind.Film && library.Film(id) is { } f) { Name = f.Title; Query = f.Title; Year = f.Year; Identified = f.Identified; }
        else if (kind == IdentifyKind.Show && library.Show(id) is { } s) { Name = s.Title; Query = s.Title; Year = s.Year; Identified = s.Identified; }
    }

    public IdentifyKind Kind { get; }
    public long Id { get; }

    /// <summary>The film's or show's name as the library shows it now.</summary>
    public string Name { get; private set; } = "";

    public string Query { get; set; } = "";
    public int? Year { get; set; }

    /// <summary>Pinned by hand (Undo identify is offered).</summary>
    public bool Identified { get; private set; }

    public IdentifyState State { get; private set; } = IdentifyState.Idle;
    public IReadOnlyList<IdentifyChoice> Results { get; private set; } = [];

    private MediaIdentify Service => _service ??= _identify();

    public const string Title = "Identify";
    public const string UndoLabel = "Undo identify";
    public const string AnyYear = "Any year";

    public string KindWord => Kind == IdentifyKind.Film ? "film" : "show";

    /// <summary>The header's line when no answer has the focus.</summary>
    public string Prompt => State switch
    {
        IdentifyState.Searching => "Searching TMDB…",
        IdentifyState.Done when Results.Count > 0 => $"Which {KindWord} is “{Name}”? Choose the right one.",
        _ => $"Which {KindWord} is “{Name}”?",
    };

    public string YearLabel => Year is { } y ? "Year " + y.ToString(CultureInfo.InvariantCulture) : AnyYear;

    /// <summary>The notice in place of the answers, or null when there are answers (or nothing was asked yet).</summary>
    public EmptyState? Empty => State switch
    {
        IdentifyState.NoService => new("Identify needs TMDB", "Add a TMDB key in Settings › " + Settings.ApiKeysPage.Title + " to search for the right one.", NoticeKind.Info, EmptyAction.OpenSettings),
        IdentifyState.Unreachable => new("TMDB could not be reached", "Check the network, then search again.", NoticeKind.Error),
        IdentifyState.Done when Results.Count == 0 => new($"Nothing found for “{Query.Trim()}”", Year is null ? "Try other words." : "Try other words, or any year."),
        IdentifyState.Searching => new("Searching TMDB", $"Looking for “{Query.Trim()}”.", NoticeKind.Busy),
        _ => null,
    };

    /// <summary>A tile's second line: the year, else nothing.</summary>
    public static string? YearOf(IdentifyChoice c) => c.Year?.ToString(CultureInfo.InvariantCulture);

    /// <summary>The synopsis line for a focused answer.</summary>
    public static string SynopsisOf(IdentifyChoice c) => c.Overview ?? "No synopsis on TMDB.";

    private int _asked;

    /// <summary>Asks TMDB with the words and year as they are now. An answer that comes after a newer search was asked is left.</summary>
    public async Task SearchAsync()
    {
        int ask = ++_asked;
        if (!Service.IsAvailable) { State = IdentifyState.NoService; Results = []; return; }
        State = IdentifyState.Searching;
        try
        {
            var found = await Service.SearchAsync(Kind, Query, Year).ConfigureAwait(true);
            if (ask != _asked) return;
            Results = found;
            State = IdentifyState.Done;
        }
        catch (MetadataUnavailableException)
        {
            if (ask != _asked) return;
            Results = [];
            State = IdentifyState.Unreachable;
        }
    }

    /// <summary>The person chose one: pinned, details and art fetched. False when TMDB could not be reached for the details (the choice stays).</summary>
    public async Task<bool> ChooseAsync(IdentifyChoice choice)
    {
        var r = await Service.ChooseAsync(Kind, Id, choice, rows: Rows()).ConfigureAwait(true);
        Identified = true;
        Name = choice.Title;
        return !r.WentOffline;
    }

    /// <summary>A film's rows (its versions filed under other names): all are identified together.</summary>
    private IReadOnlyCollection<long>? Rows() => Kind == IdentifyKind.Film ? _library.Film(Id)?.RowIds : null;

    public async Task<bool> UndoAsync()
    {
        var r = await Service.UndoAsync(Kind, Id, rows: Rows()).ConfigureAwait(true);
        Identified = false;
        Name = Kind == IdentifyKind.Film ? _library.Film(Id)?.Title ?? Name : _library.Show(Id)?.Title ?? Name;
        return !r.WentOffline;
    }
}

/// <summary>
/// Identify on the TV (X on a film or show: Identify…; P4): the page header with one line (the
/// question, or the focused answer's synopsis), a toolbar with the search words (A opens the
/// on-screen keyboard), the year (the keyboard too; empty is any year) and Undo identify when it
/// was identified by hand; under it TMDB's answers as poster tiles with their year, in the films
/// grid's sizes. A on an answer chooses it, fetches its details and art and goes back.
/// </summary>
public sealed class IdentifyPage : MediaPage, IInitialFocus
{
    private readonly IdentifyViewModel _vm;
    private readonly TextBlock _line = PageParts.Subtitle("");
    private readonly StackPanel _toolbar = new() { Orientation = Orientation.Horizontal, Spacing = T.Space.M, VerticalAlignment = VerticalAlignment.Center };
    private WrapPanel? _grid;
    private bool _searched;

    public IdentifyPage(MediaShell shell, IdentifyKind kind, long id) : base(shell)
    {
        _vm = new IdentifyViewModel(shell.Library, shell.Identify, kind, id);
        _line.MaxLines = 1;
        _line.TextWrapping = TextWrapping.NoWrap;
        _line.TextTrimming = TextTrimming.CharacterEllipsis;
    }

    public IdentifyViewModel ViewModel => _vm;

    /// <summary>The first search, started when the page opens (tests and captures wait on it).</summary>
    public Task Searched { get; private set; } = Task.CompletedTask;

    /// <summary>The cursor starts on the first answer, else on the search words.</summary>
    public InputElement? InitialFocus => (_grid?.Children.FirstOrDefault() ?? _toolbar.Children.FirstOrDefault()) as InputElement;

    /// <summary>The answer tiles on show (tests).</summary>
    public IReadOnlyList<CouchTile> Tiles => _grid?.Children.OfType<CouchTile>().ToList() ?? [];

    protected override void Build()
    {
        Canvas.Children.Clear();
        (_toolbar.Parent as Panel)?.Children.Remove(_toolbar);
        (_line.Parent as Panel)?.Children.Remove(_line);
        if (!_searched)
        {
            // The first search starts as the page opens; the page shows "Searching" until it answers.
            _searched = true;
            var first = _vm.SearchAsync();
            Searched = first.IsCompleted ? Task.CompletedTask : AfterFirstSearch(first);
        }
        BuildToolbar();
        _line.Text = _vm.Prompt;
        var header = PageParts.GridHeader(PageParts.PageHeader(IdentifyViewModel.Title, _line), _toolbar);
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        layout.Children.Add(header);
        _grid = null;
        if (_vm.Empty is { } empty)
        {
            var notice = EmptyNotice(empty);
            Grid.SetRow(notice, 1);
            layout.Children.Add(notice);
        }
        else if (_vm.Results.Count > 0)
        {
            _grid = PageParts.TileGrid();
            _grid.Margin = PageParts.GridMargin;
            foreach (var choice in _vm.Results) _grid.Children.Add(PageParts.GridTile(AnswerTile(choice)));
            var scroller = Scroller(_grid, horizontal: false);
            PageParts.GridAboveHints(scroller);
            Grid.SetRow(scroller, 1);
            layout.Children.Add(scroller);
        }
        Canvas.Children.Add(layout);
    }

    private void BuildToolbar()
    {
        _toolbar.Children.Clear();
        var words = Button("IconSearch", _vm.Query.Trim().Length > 0 ? _vm.Query.Trim() : "Search", false, () => _ = AskWords());
        words.Tag = "identify-words";
        Host.HintText.SetActivate(words, "Change");
        var year = Button("IconChevron", _vm.YearLabel, false, () => _ = AskYear());
        year.Tag = "identify-year";
        Host.HintText.SetActivate(year, "Change");
        _toolbar.Children.Add(words);
        _toolbar.Children.Add(year);
        if (_vm.Identified)
        {
            var undo = Button("IconRestart", IdentifyViewModel.UndoLabel, false, () => _ = Undo());
            undo.Tag = "identify-undo";
            Host.HintText.SetActivate(undo, "Undo");
            _toolbar.Children.Add(undo);
        }
    }

    /// <summary>One answer: its poster, its title on the placeholder until the poster comes, the year under it. The synopsis shows in the header line while it has the focus.</summary>
    private CouchTile AnswerTile(IdentifyChoice choice)
    {
        var tile = new CouchTile { Title = choice.Title, Subtitle = IdentifyViewModel.YearOf(choice), Tag = ("identify", choice.TmdbId) };
        Host.HintText.SetActivate(tile, "Choose");
        Shell.Artwork.Lazy(tile, choice.PosterUrl, T.Size.TileWidth, img => tile.Source = img);
        tile.GotFocus += (_, _) => _line.Text = IdentifyViewModel.SynopsisOf(choice);
        tile.Click += (_, _) => _ = Choose(choice);
        return tile;
    }

    private async Task AfterFirstSearch(Task search)
    {
        await search.ConfigureAwait(true);
        Rebuild();
        if (!Shell.Capture) Dispatcher.UIThread.Post(() => InitialFocus?.Focus(NavigationMethod.Directional), DispatcherPriority.Background);
    }

    private async Task Search(bool focus)
    {
        var task = _vm.SearchAsync();
        if (!task.IsCompleted)
        {
            Rebuild();
            await task.ConfigureAwait(true);
        }
        Rebuild();
        if (focus && !Shell.Capture) Dispatcher.UIThread.Post(() => InitialFocus?.Focus(NavigationMethod.Directional), DispatcherPriority.Background);
    }

    private async Task AskWords()
    {
        if (Sheets.FrameOf(this) is not { } frame) return;
        var page = new Couch.Shell.Controls.Keyboard.KeyboardPage($"Search for the {_vm.KindWord}", _vm.Query, placeholder: _vm.Name, goBack: () => frame.GoBack());
        frame.Push(page);
        Dispatcher.UIThread.Post(() => page.Keyboard.FocusKey(), DispatcherPriority.Loaded);
        if (await page.Result is not { } words || words.Trim().Length == 0) return;
        _vm.Query = words.Trim();
        await Search(focus: true).ConfigureAwait(true);
    }

    private async Task AskYear()
    {
        if (Sheets.FrameOf(this) is not { } frame) return;
        var page = new Couch.Shell.Controls.Keyboard.KeyboardPage("The year it came out", _vm.Year?.ToString(CultureInfo.InvariantCulture) ?? "",
            placeholder: IdentifyViewModel.AnyYear, autoCapitalize: false, maxLength: 4, goBack: () => frame.GoBack());
        frame.Push(page);
        Dispatcher.UIThread.Post(() => page.Keyboard.FocusKey(), DispatcherPriority.Loaded);
        if (await page.Result is not { } text) return;
        _vm.Year = int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int y) && y is >= 1870 and <= 2200 ? y : null;
        await Search(focus: true).ConfigureAwait(true);
    }

    // A choice is being saved: a second A, or Undo, waits (each one went back a page, so the
    // film's own page was popped too).
    private bool _busy;

    /// <summary>Still the page on top: B during a slow fetch already went back, and going back again would leave the film's page too.</summary>
    private bool StillOnTop() =>
        TopLevel.GetTopLevel(this) is not null
        && (Sheets.FrameOf(this) is not { } frame || ReferenceEquals(frame.CurrentPage, this));

    private async Task Choose(IdentifyChoice choice)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            _line.Text = $"Fetching “{choice.Title}”…";
            bool fetched = await _vm.ChooseAsync(choice).ConfigureAwait(true);
            Shell.Changes.Changed("identified");
            Sheets.FrameOf(this)?.ShowToast(fetched ? $"Identified as {choice.Title}" : $"Identified as {choice.Title}. Its details come with the next look online.",
                fetched ? ToastKind.Success : ToastKind.Info);
            if (StillOnTop()) Shell.GoBack();
        }
        catch (Exception ex)
        {
            Shell.Log.Warn($"identify: choosing {choice.Title} ({choice.TmdbId}) failed: {ex.GetType().Name}: {ex.Message}");
            _line.Text = $"“{choice.Title}” could not be saved. Try again.";
        }
        finally { _busy = false; }
    }

    private async Task Undo()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            bool fetched = await _vm.UndoAsync().ConfigureAwait(true);
            Shell.Changes.Changed("identify undone");
            Sheets.FrameOf(this)?.ShowToast(fetched ? "Back to automatic matching" : "Back to automatic matching. Details come with the next look online.", ToastKind.Success);
            if (StillOnTop()) Shell.GoBack();
        }
        catch (Exception ex)
        {
            Shell.Log.Warn($"identify: back to automatic matching failed: {ex.GetType().Name}: {ex.Message}");
            _line.Text = "Back to automatic matching did not work. Try again.";
        }
        finally { _busy = false; }
    }
}
