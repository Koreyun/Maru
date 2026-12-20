using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Threading;
using Couch.Media.Subtitles;
using Couch.Shell.Design.Controls;
using Couch.Shell.Input;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// "Find subtitles" from X on a film or an episode: the film's backdrop, the results list
/// (<see cref="SubtitleSearchView"/>) over it, A downloads the focused subtitle and keeps it by
/// the path rules, and the list says it is ready; the player then opens the film with it (beside
/// the film mpv finds it by itself; in Maru's folder the player adds it). B goes back.
/// </summary>
public sealed class SubtitleSearchPage : MediaPage, INavActionHandler, Host.IButtonHints
{
    private readonly PlayRequest _request;
    private readonly string? _backdropArt;
    private readonly Backdrop _backdrop = new();
    private SubtitleSearchView? _view;
    private bool _started;

    public SubtitleSearchPage(MediaShell shell, PlayRequest request, string? backdrop, SubtitleFinder? finder = null, SubtitlePreferences? prefs = null)
        : base(shell)
    {
        _request = request;
        _backdropArt = backdrop;
        var target = SubtitleServices.TargetFor(shell, request) ?? new SubtitleTarget(request.FileId, request.Path, request.Title);
        ViewModel = new SubtitleSearchViewModel(finder ?? SubtitleServices.Finder(shell.Log), target, prefs ?? SubtitleServices.Preferences(shell.Log),
            shell.UtcNow, a => Dispatcher.UIThread.Post(a), shell.Log)
        {
            For = SubtitleServices.ForLine(request),
        };
        ViewModel.Sound += s => CouchSounds.Player.Play(s);
        ViewModel.Closed += () => Shell.GoBack();
        ViewModel.Saved += (saved, result) =>
        {
            Shell.Log.Information("{Line:l}", $"subtitles page: {SubtitleLanguages.Name(result.Language)} kept at {saved.Path}");
            Remember(shell.FileMemory, request.FileId, result.Language, Shell.Log);
        };
    }

    public SubtitleSearchViewModel ViewModel { get; }

    /// <summary>
    /// The page says the subtitles show when the film plays: kept as its choice, as the same
    /// download inside the player is. With no subtitle language set (or subtitles off the last
    /// time) the film otherwise opened without them. The rest it remembers stays.
    /// </summary>
    public static void Remember(Couch.Media.Data.IFileSettingsStore store, long fileId, string language, Serilog.ILogger log)
    {
        try
        {
            store.SaveFileSettings(fileId, (store.GetFileSettings(fileId) ?? Couch.Media.Data.FileSettings.None) with
            {
                SubtitleChosen = true,
                SubtitleTrack = Couch.Media.Playback.TrackChoice.Downloaded,
                SubtitleLanguage = SubtitleLanguages.ForPlayer(language),
            });
        }
        catch (Exception ex) { log.Warning("{Line:l}", $"subtitles page: the choice could not be kept ({ex.Message}); the language settings decide"); }
    }

    protected override void Build()
    {
        Canvas.Children.Clear();
        Canvas.Children.Add(_backdrop);
        _backdrop.Show(Shell.Artwork, _backdropArt);
        _view?.Detach();
        _view = new SubtitleSearchView(ViewModel);
        Canvas.Children.Add(_view);
        if (_started) return;
        _started = true;
        _ = ViewModel.StartAsync();
    }

    public bool HandleAction(NavAction action) => ViewModel.Handle(action);

    public IReadOnlyList<ButtonHint>? Hints(Avalonia.Input.InputElement? focused) =>
        ViewModel.State == SubtitleSearchState.Results
            ? [new ButtonHint(HintButton.A, "Download"), new ButtonHint(HintButton.B, "Back")]
            : [new ButtonHint(HintButton.B, "Back")];

    /// <summary>
    /// X's "Find subtitles" for something that plays (a film's or episode's Play target), or null
    /// for a trailer: the one line film and show pages add to their choices.
    /// </summary>
    public static MenuChoice? Choice(MediaShell shell, MediaTarget? play, string? backdrop) =>
        play is Play { Request: { IsExtra: false } request }
            ? new MenuChoice(SubtitleWords.Heading, "IconSubtitles", () => shell.Navigate(new SubtitleSearchPage(shell, request, backdrop)))
            : null;

    /// <summary>The film or episode the list is for (tests).</summary>
    public PlayRequest Request => _request;
}
