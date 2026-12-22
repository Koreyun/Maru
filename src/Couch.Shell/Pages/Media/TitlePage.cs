using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using G = Couch.Shell.Gallery.G;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Media;

/// <summary>
/// The frame a film's and a show's own page share: its picture
/// over the whole page under the same ink as Watch's, the tabs and the clock at the top, and one
/// wood floor. The page puts its words, buttons and what stands on the floor in <see cref="Body"/>.
/// </summary>
public abstract class TitlePage : MediaPage
{
    private readonly TopShelf _picture = new() { Ambient = true, Floor = true };
    private readonly FloorLine _line;
    private string? _art;

    protected TitlePage(MediaShell shell, double floorY) : base(shell)
    {
        _picture.Instant = shell.Capture;
        _line = new FloorLine { Margin = new Thickness(0, floorY, 0, 0) };
        var corner = new StatusCorner(shell.Capture, shell.Log) { VerticalAlignment = VerticalAlignment.Top };
        // No tab opens a Plex server's own pages: the corner stands there alone, as on its Watch.
        Control top = shell.Remote ? corner : new TabBarRow(PageParts.TopTabs(ShellRoutes.Media), corner) { Ink = true };
        top.Margin = new Thickness(T.SafeArea.Horizontal, T.SafeArea.Vertical, T.SafeArea.Horizontal, 0);
        top.VerticalAlignment = VerticalAlignment.Top;
        Canvas.Children.AddRange([_picture, Body, _line, top]);
        Frost.SetSource(Canvas, _picture.Frost);
    }

    /// <summary>Everything of this film or show, made again by Build.</summary>
    protected Panel Body { get; } = new();

    /// <summary>An empty page, or the notice that says why there is nothing on it.</summary>
    protected void Clear(EmptyState? missing = null)
    {
        Body.Children.Clear();
        _line.IsVisible = missing is null;
        if (missing is not null) Body.Children.Add(EmptyNotice(missing));
    }

    protected void ShowPicture(string? art)
    {
        if (art == _art) return;
        _art = art;
        if (art is null) { _picture.ArtworkPath = null; _picture.Source = null; return; }
        Shell.Artwork.Now(art, T.ReferenceWidth, img =>
        {
            if (_art != art) return;
            _picture.ArtworkPath = art;
            _picture.Source = img;
        });
    }

    /// <summary>The name in words, on up to <paramref name="lines"/> lines; <see cref="MediaPage.TitleLogo"/> puts the logo in its place.</summary>
    protected static CouchTitleText NameText(string name, int lines)
    {
        var t = new CouchTitleText
        {
            Text = name, TextWrapping = TextWrapping.Wrap, MaxLines = lines, TextTrimming = TextTrimming.WordEllipsis,
            MaxWidth = T.Floor.WordsWidth, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            FontWeight = (FontWeight)(int)T.Type.Display.Weight,
        };
        t.Classes.Add("headline");
        return t;
    }

    /// <summary>The one line of facts under the name, cut with an ellipsis, never a second line.</summary>
    protected static TextBlock MetaText(string? text)
    {
        var t = G.Text("", "body secondary numeric");
        t.TextWrapping = TextWrapping.NoWrap;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        SetText(t, text);
        return t;
    }

    /// <summary>What it is about, on up to <paramref name="lines"/> standard lines (fewer of bigger text).</summary>
    protected static TextBlock SynopsisText(string? text, int lines)
    {
        var t = G.Text("", "body");
        t.MaxLines = Design.ShellAccessibility.Current.Lines(lines, lines * T.Type.Body.LineHeight, T.Type.Body);
        t.TextTrimming = TextTrimming.WordEllipsis;
        t.MaxWidth = T.Floor.WordsWidth;
        t.HorizontalAlignment = HorizontalAlignment.Left;
        SetText(t, text);
        return t;
    }

    /// <summary>The certification's badge (never focusable) and the line of facts beside it.</summary>
    protected static Control MetaLine(TextBlock details, string? rating)
    {
        if (string.IsNullOrEmpty(rating)) return details;
        details.VerticalAlignment = VerticalAlignment.Center;
        var badge = new RatingBadge { Text = rating, Margin = ScreenCanvas.Resource<Thickness>("InsetRatingBadge"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(badge, Dock.Left);
        return new DockPanel { LastChildFill = true, Children = { badge, details } };
    }
}
