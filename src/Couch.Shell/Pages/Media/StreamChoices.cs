using System;
using System.Collections.Generic;

namespace Couch.Shell.Pages.Media;

/// <summary>One line of the player's Quality tab: its id, and the words it shows.</summary>
public sealed record StreamChoice(string Id, string Label);

/// <summary>A subtitle file a server keeps beside a streamed file: where the player reads it, and its language (mpv's).</summary>
public sealed record StreamSubtitle(string Address, string? Language);

/// <summary>
/// Where a streamed file (Plex, Pages/Plex) is opened from, and at what quality: the player's
/// Quality tab lists <see cref="Choices"/>, and <see cref="Address"/> is what mpv opens for the
/// request (the file itself, or the server's converted copy). A file on this PC never comes here.
/// </summary>
public interface IStreamChoices
{
    /// <summary>The qualities for this file; fewer than two: no Quality tab.</summary>
    IReadOnlyList<StreamChoice> Choices(PlayRequest request);

    /// <summary>The choice in use (the id of one of <see cref="Choices"/>).</summary>
    string Chosen(PlayRequest request);

    /// <summary>Remembers a choice for the files after this one too.</summary>
    void Choose(string id);

    /// <summary>What the player opens for the request, from <paramref name="at"/>.</summary>
    string Address(PlayRequest request, TimeSpan? at);

    /// <summary>The player stopped reading what <see cref="Address"/> gave (closed, or another file).</summary>
    void Stopped();

    /// <summary>What <see cref="Address"/> gave for this file would not open: the next <see cref="Address"/> gives the file itself.</summary>
    void Failed(PlayRequest request, TimeSpan at) { }

    /// <summary>Subtitle files the server keeps beside this file, to add to the player's list; empty when none or not known in time.</summary>
    System.Threading.Tasks.Task<IReadOnlyList<StreamSubtitle>> SubtitlesAsync(PlayRequest request) =>
        System.Threading.Tasks.Task.FromResult<IReadOnlyList<StreamSubtitle>>([]);

    /// <summary>Where this file's end credits start, as its server found them; null when not known.</summary>
    System.Threading.Tasks.Task<TimeSpan?> CreditsStartAsync(long fileId) => System.Threading.Tasks.Task.FromResult<TimeSpan?>(null);
}
