using Avalonia.Controls;
using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Settings;

/// <summary>
/// Settings › Controllers and remote › Phone remote: the switch, Pair a phone and each paired
/// phone under it while it is on, then the port. Windows is asked for the port by the settings
/// page underneath (SettingsPage.OnChanged), wherever the switch was pressed.
/// </summary>
public sealed class PhoneRemotePage(SettingsContext ctx, SettingsViewModel vm, SettingSection section, string? start = null)
    : MoreSettingsPage(ctx, vm, section.Title, section.Help, () => SectionRows(vm, section), start: start)
{
    /// <summary>Pair a phone, then each paired phone, while the remote is on.</summary>
    public StackPanel? RemoteView { get; private set; }

    /// <summary>The row that opens Pair a phone.</summary>
    public const string PairRowTitle = PhoneRemoteSheet.Title;

    // Called while the base class is constructed: only what it has set by then is used here.
    private protected override Control? Under(string name)
    {
        if (name != nameof(CouchSettings.PhoneRemote)) return null;
        return RemoteView = RowFor(name) is CouchToggleRow { IsOn: true } ? Phones() : null;
    }

    private StackPanel Phones()
    {
        // Like every settings row (SettingRows.Build), these fill the column, not a list row's own width.
        var rows = new StackPanel { Spacing = T.Space.S };
        var pair = new CouchListRow { Title = PairRowTitle, Icon = Ui.Icon("IconPhone"), ShowChevron = true, Tag = "remote:pair", MaxWidth = double.PositiveInfinity };
        pair.GotFocus += (_, _) => SetHelp("Shows a code to scan with the phone's camera. The phone must be on the same Wi-Fi as this PC.");
        pair.Click += (_, _) => PhoneRemoteSheet.Open(this, Context.PhoneRemote, () => Rebuild());
        rows.Children.Add(pair);
        foreach (var phone in Context.PhoneRemote.Phones())
        {
            var shown = phone;
            var row = new CouchListRow
            {
                Title = phone.Name,
                Value = "Paired " + phone.PairedUtc.ToLocalTime().ToString("d MMM", System.Globalization.CultureInfo.CurrentCulture),
                Tag = "remote:phone:" + phone.Id,
                MaxWidth = double.PositiveInfinity,
            };
            HintText.SetActivate(row, "Remove");
            row.GotFocus += (_, _) => SetHelp("Remove this phone to stop it pressing anything. It can be paired again.");
            row.Click += (_, _) => Context.Confirm($"Remove {shown.Name}?", "It can no longer press anything. Pair it again to use it.", "Remove", () =>
            {
                bool gone = Context.PhoneRemote.Revoke(shown);
                if (gone) Rebuild(); // else its file is held, and read now it would list none
                if (gone) Toast.Show($"{shown.Name} removed", ToastKind.Success);
                else Toast.Show($"{shown.Name} could not be removed. Try again in a moment.", ToastKind.Error);
            });
            rows.Children.Add(row);
        }
        return rows;
    }
}
