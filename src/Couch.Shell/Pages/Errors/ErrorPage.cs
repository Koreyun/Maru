using System;
using Avalonia.Controls;
using Avalonia.Layout;
using Couch.Core.Support;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using Couch.Shell.Pages.Settings;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Errors;

/// <summary>
/// A full error screen: the design system's CouchErrorView over the page background, with
/// the error's one action and "Send logs" (B goes back, as everywhere: no on-screen Back). Open it with
/// <c>host.Navigate(ShellRoutes.Error, CouchErrorKind.AgentNotRunning)</c> (or a CouchError
/// for a detail line), or build it with SettingsContext.ErrorPage.
/// </summary>
public sealed class ErrorPage : UserControl
{
    private readonly PageToast _toast = new();

    public ErrorPage(SettingsContext ctx, CouchError error, Action? tryAgain = null)
    {
        Error = error;
        View = ErrorPanel(ctx, error, tryAgain, _toast);
        // Centred in the screen above the hint bar's band: its buttons never sit under the bar.
        View.Margin = new Avalonia.Thickness(0, T.SafeArea.Vertical, 0, T.Size.HintBarReserve);
        Content = ScreenCanvas.Wrap(new Panel { Children = { View, _toast.View } });
    }

    public CouchError Error { get; }
    public CouchErrorView View { get; }

    /// <summary>The panel on its own, for pages that show an error in place (setup does).</summary>
    internal static CouchErrorView ErrorPanel(SettingsContext ctx, CouchError error, Action? tryAgain, PageToast toast, bool showBack = false)
    {
        var action = new CouchButton { Content = error.ActionLabel };
        action.Classes.Add("primary");
        action.Click += (_, _) =>
        {
            switch (error.Action)
            {
                case CouchErrorAction.OpenSetup: ctx.OpenSetup(); break;
                case CouchErrorAction.OpenSettings: ctx.OpenSettings(); break;
                // Installed: Done goes back past this screen too, to where the film was chosen.
                case CouchErrorAction.InstallVideoPlayer: ctx.Push(new VideoPlayerInstallPage(ctx, () => { ctx.Pop(); ctx.Pop(); })); break;

                default:
                    if (tryAgain is not null) tryAgain();
                    else ctx.Pop();
                    break;
            }
        };
        var logs = new CouchButton { Content = "Send logs" };
        bool sending = false;
        logs.Click += async (_, _) =>
        {
            if (sending) return; // never switched off: the cursor is on it
            sending = true;
            toast.Show("Gathering the logs…");
            var (ok, message) = await ctx.SendLogs();
            toast.Show(message, ok ? ToastKind.Success : ToastKind.Error);
            sending = false;
        };
        // The row wraps: a long action and Send logs that do not fit the panel side by side put Send
        // logs on a line of its own rather than past the panel's edge.
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = T.Space.L, LineSpacing = T.Space.L, Children = { action, logs } };
        if (showBack)
        {
            var back = new CouchButton { Content = "Back" };
            back.Click += (_, _) => ctx.Pop();
            actions.Children.Add(back);
        }
        return new CouchErrorView
        {
            Title = error.Title,
            Message = error.WhatHappened,
            Steps = error.WhatToDo,
            Detail = error.Detail,
            Content = actions,
        };
    }
}
