using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using D = Couch.Core.Design.DesignTokens.Desk;

namespace Couch.Shell.Desk;

/// <summary>
/// The "Network shares" section: Add a network share (its address,
/// and a user name and password when it needs one; the password box never shows what is typed),
/// then the shares among the media folders with whether a sign-in is saved and Remove, then the
/// shares Windows already has mapped, to fill in the address. Desk scale, Fluent's controls.
/// </summary>
public sealed partial class DeskSettingsView
{
    /// <summary>The Tag on the shares lists, so the wording check reads them as values (addresses as they are).</summary>
    public const string SharesListTag = "network-shares-list";

    /// <summary>The section's model, made when the section is first shown (null without <see cref="DeskContext.Shares"/>).</summary>
    public DeskSharesModel? SharesModel { get; private set; }

    private string _shareAddress = "", _shareUser = "";

    private void BuildShares()
    {
        if (_ctx.Shares is not { } access) return;
        SharesModel ??= new DeskSharesModel(_model.Get(nameof(Couch.Core.Settings.CouchSettings.MediaFolders)), access.Vault, access.Network, _ctx.Log);
        _rows.Children.Add(AddShareBlock(SharesModel));
        _rows.Children.Add(SharesBlock(SharesModel));
        if (SharesModel.Known is { Count: > 0 } known) _rows.Children.Add(KnownSharesBlock(known));
        _status.Text = SharesModel.Status;
    }

    private void RedrawShares()
    {
        if (ShownSection != DeskSharesModel.SectionKey) return;
        double offset = _scroll.Offset.Y;
        _rows.Children.Clear();
        BuildShares();
        _scroll.Offset = new Vector(0, offset);
    }

    private Control AddShareBlock(DeskSharesModel shares)
    {
        var address = new TextBox { Text = _shareAddress, PlaceholderText = @"\\nas\films", Tag = SharesListTag };
        var user = new TextBox { Text = _shareUser, PlaceholderText = "Optional" };
        var password = new TextBox { PasswordChar = '•', PlaceholderText = "Optional", RevealPassword = false };
        address.TextChanged += (_, _) => _shareAddress = address.Text ?? "";
        user.TextChanged += (_, _) => _shareUser = user.Text ?? "";
        var add = new Button { Content = DeskSharesModel.AddLabel, Classes = { "accent" } };
        add.Click += (_, _) =>
        {
            bool ok = shares.Add(address.Text ?? "", user.Text, password.Text);
            password.Text = ""; // never kept in the window once it has gone to Windows
            if (ok) { _shareAddress = ""; _shareUser = ""; RedrawShares(); }
            _status.Text = shares.Status;
        };
        return Block(DeskSharesModel.AddTitle, DeskSharesModel.AddHelp,
            Field(DeskSharesModel.AddressLabel, address), Field(DeskSharesModel.UserLabel, user), Field(DeskSharesModel.PasswordLabel, password), add);
    }

    private Control SharesBlock(DeskSharesModel shares)
    {
        var list = shares.Shares;
        if (list.Count == 0)
            return Block(DeskSharesModel.ListTitle, DeskSharesModel.ListHelp, Wrapped(DeskSharesModel.NoSharesText, "caption tertiary"));
        var box = new ListBox { Height = D.ListHeight, SelectionMode = SelectionMode.Single, Tag = SharesListTag };
        foreach (var share in list)
        {
            box.Items.Add(new ListBoxItem
            {
                Tag = share.Path,
                Padding = new Thickness(D.Gap.S, D.Gap.Xs),
                Content = new StackPanel { Spacing = 0, Children = { Text(share.Path, "body"), Text(DeskSharesModel.Describe(share), "caption tertiary") } },
            });
        }
        var remove = new Button { Content = DeskSharesModel.RemoveLabel, IsEnabled = false };
        box.SelectionChanged += (_, _) => remove.IsEnabled = box.SelectedItem is not null;
        remove.Click += (_, _) =>
        {
            if (box.SelectedItem is ListBoxItem { Tag: string path } && shares.Remove(path)) RedrawShares();
            _status.Text = shares.Status;
        };
        return Block(DeskSharesModel.ListTitle, DeskSharesModel.ListHelp, box, remove);
    }

    private Control KnownSharesBlock(IReadOnlyList<string> known)
    {
        var box = new ListBox { Height = D.ListHeight * 0.6, SelectionMode = SelectionMode.Single, Tag = SharesListTag };
        foreach (var k in known) box.Items.Add(new ListBoxItem { Tag = k, Content = k, Padding = new Thickness(D.Gap.S, D.Gap.Xs) });
        var use = new Button { Content = DeskSharesModel.UseLabel, IsEnabled = false };
        box.SelectionChanged += (_, _) => use.IsEnabled = box.SelectedItem is not null;
        use.Click += (_, _) =>
        {
            if (box.SelectedItem is not ListBoxItem { Tag: string path }) return;
            _shareAddress = path;
            RedrawShares();
        };
        return Block(DeskSharesModel.KnownTitle, DeskSharesModel.KnownHelp, box, use);
    }

    /// <summary>Shows the section with the address and user filled in, as typed (captures and tests).</summary>
    public void ShowShares(string address = "", string user = "")
    {
        _shareAddress = address;
        _shareUser = user;
        Select(DeskSharesModel.SectionKey);
        RedrawShares();
    }
}
