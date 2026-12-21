using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Couch.Core.Support;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Settings;

/// <summary>
/// "Report a problem" on the TV, laid out like "Pair a phone": the QR code of a new report on
/// Maru's GitHub page on the left (ProblemReport.Url), what it is on the right, and a button that
/// saves the logs to the Desktop for the person to look through and attach. Nothing opens on the
/// TV and nothing is sent. Done or B closes it.
/// </summary>
public sealed class ReportProblemSheet : ContentControl
{
    private readonly TextBlock _said = Ui.Text("", "body secondary");
    private bool _saving;

    /// <param name="url">The report's address.</param>
    /// <param name="saveLogs">Makes the logs zip on the Desktop and says so (SettingsContext.SendLogs).</param>
    public ReportProblemSheet(string url, Func<Task<(bool Ok, string Message)>> saveLogs)
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Code = new QrCodeView { Text = url };
        var where = Ui.Text(new Uri(url).Host, "caption tertiary");
        where.TextAlignment = Avalonia.Media.TextAlignment.Center;
        where.Width = T.Size.QrSide;

        Done = new CouchButton { Content = "Done" };
        Done.Classes.Add("primary");
        HintText.SetActivate(Done, "Done");
        Done.Click += (_, _) => Sheets.FrameOf(this)?.CloseOverlay();
        SaveLogs = new CouchButton { Content = "Save the logs" };
        SaveLogs.Click += async (_, _) =>
        {
            if (_saving) return;
            _saving = true;
            Say("Gathering the logs…");
            Say((await saveLogs()).Message);
            _saving = false;
        };
        _said.IsVisible = false;
        var words = new StackPanel { Spacing = T.Space.M, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Ui.Text("Point your phone's camera at the code.", "body"));
        foreach (var fact in ProblemReport.Facts) words.Children.Add(Ui.Text(fact, "body secondary"));
        words.Children.Add(_said);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = T.Space.Xl };
        grid.Children.Add(new StackPanel { Spacing = T.Space.S, Children = { Code, where } });
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        Dialog = new CouchDialog
        {
            // Centred in what is left above the hint bar's band, inside the safe area (as GameLinksSheet).
            Margin = new Thickness(0, T.SafeArea.Vertical, 0, T.Size.HintBarReserve),
            Title = ProblemReport.Title,
            Content = grid,
            Actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = T.Space.L, Children = { Done, SaveLogs } },
        };
        Content = Dialog;
    }

    public CouchDialog Dialog { get; }
    public CouchButton Done { get; }
    public CouchButton SaveLogs { get; }
    public QrCodeView Code { get; }

    /// <summary>What saving the logs said ("" before).</summary>
    public string Said => _said.Text ?? "";

    private void Say(string text) { _said.Text = text; _said.IsVisible = text.Length > 0; }

    /// <summary>This Maru's report on this Windows.</summary>
    public static string UrlHere(bool forQrCode = false) => ProblemReport.Url(AboutInfo.Version(), Environment.OSVersion.Version, forQrCode);

    /// <summary>Opens it over the page <paramref name="from"/> is on; false outside a frame (screenshots).</summary>
    public static bool Open(Control from, Func<Task<(bool Ok, string Message)>> saveLogs)
    {
        if (Sheets.FrameOf(from) is not { } frame) return false;
        var sheet = new ReportProblemSheet(UrlHere(forQrCode: true), saveLogs);
        frame.OpenOverlay(sheet, sheet.Done, closed: () => sheet.Dialog.IsOpen = false);
        Dispatcher.UIThread.Post(() => sheet.Dialog.IsOpen = true, DispatcherPriority.Render);
        return true;
    }
}
