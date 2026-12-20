using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Couch.Core.WebApps;
using D = Couch.Core.Design.DesignTokens.Desk;

namespace Couch.Shell.Desk;

/// <summary>
/// The "Web apps" section: Add a web app (a name and an https address)
/// at the top; then every app in a list, and for the one chosen On Home, its picture (the site's
/// own icon, a picture file, or its letter) and, for the person's own, its name and address and
/// Remove. Desk scale, Fluent's controls. The settings around the apps (how they open, what Guide
/// does to them) are in Games and frontend.
/// </summary>
public sealed partial class DeskSettingsView
{
    /// <summary>The Tag on the apps list, so the wording check reads it as values (sites' names and addresses as they are).</summary>
    public const string AppsListTag = "web-apps-list";

    private void BuildWebApps()
    {
        if (_ctx.WebApps is not { } apps) return;
        _rows.Children.Add(AddAppBlock(apps));
        _rows.Children.Add(AppsBlock(apps));
        _status.Text = apps.Status;
    }

    private void RedrawWebApps()
    {
        if (ShownSection != DeskWebAppsModel.SectionKey) return;
        double offset = _scroll.Offset.Y;
        _rows.Children.Clear();
        BuildWebApps();
        _scroll.Offset = new Vector(0, offset);
    }

    private Control AddAppBlock(DeskWebAppsModel apps)
    {
        var name = new TextBox { PlaceholderText = "The site's name" };
        var address = new TextBox { PlaceholderText = "https://" };
        var add = new Button { Content = DeskWebAppsModel.AddLabel, Classes = { "accent" } };
        add.Click += async (_, _) =>
        {
            add.IsEnabled = false;
            _status.Text = "Adding…";
            bool ok = await apps.AddAsync(name.Text ?? "", address.Text ?? "");
            add.IsEnabled = true;
            if (ok) RedrawWebApps();
            else _status.Text = apps.Status;
        };
        return Block(DeskWebAppsModel.AddTitle, DeskWebAppsModel.AddHelp, Field("Name", name), Field("Address", address), add);
    }

    private Control AppsBlock(DeskWebAppsModel apps)
    {
        var list = new ListBox { Height = D.ListHeight, SelectionMode = SelectionMode.Single, Tag = AppsListTag };
        foreach (var app in apps.Apps)
        {
            var item = new ListBoxItem
            {
                Tag = app.Id,
                Padding = new Thickness(D.Gap.S, D.Gap.Xs),
                Content = new StackPanel { Spacing = 0, Children = { Text(app.Name, "body"), Text(DeskWebAppsModel.Describe(app), "caption tertiary") } },
            };
            list.Items.Add(item);
            if (app.Id == apps.SelectedId) list.SelectedItem = item;
        }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is ListBoxItem { Tag: string id } && id != apps.SelectedId)
            {
                apps.Select(id);
                RedrawWebApps();
            }
        };
        return apps.Selected is { } chosen
            ? Block(DeskWebAppsModel.ListTitle, DeskWebAppsModel.ListHelp, list, AppEditor(apps, chosen))
            : Block(DeskWebAppsModel.ListTitle, DeskWebAppsModel.ListHelp, list);
    }

    private Control AppEditor(DeskWebAppsModel apps, WebApp app)
    {
        var onHome = new ToggleSwitch { OnContent = "On", OffContent = "Off", IsChecked = app.OnHome };
        onHome.IsCheckedChanged += (_, _) =>
        {
            if (onHome.IsChecked is bool on && apps.SetOnHome(app.Id, on)) RedrawWebApps();
            else _status.Text = apps.Status;
        };
        var rows = new StackPanel { Spacing = D.Gap.M, Children = { Field(DeskWebAppsModel.OnHomeLabel, onHome) } };

        if (!app.BuiltIn)
        {
            var name = new TextBox { Text = app.Name };
            var address = new TextBox { Text = app.Url };
            var save = new Button { Content = DeskWebAppsModel.SaveLabel, Classes = { "accent" } };
            save.Click += (_, _) =>
            {
                if (apps.SaveDetails(app.Id, name.Text ?? "", address.Text ?? "")) RedrawWebApps();
                else _status.Text = apps.Status;
            };
            var remove = new Button { Content = DeskWebAppsModel.RemoveLabel };
            remove.Click += (_, _) =>
            {
                if (apps.Remove(app.Id)) RedrawWebApps();
                else _status.Text = apps.Status;
            };
            rows.Children.Add(Field("Name", name));
            rows.Children.Add(Field("Address", address));
            rows.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = D.Gap.S, Children = { save, remove } });
        }
        rows.Children.Add(AppPicture(apps, app));
        return rows;
    }

    /// <summary>The tile's picture: what it shows now, and the three ways to change it.</summary>
    private Control AppPicture(DeskWebAppsModel apps, WebApp app)
    {
        double side = D.ListHeight * 0.3;
        var preview = new Border
        {
            Width = side,
            Height = side,
            CornerRadius = new CornerRadius(D.Corner.Cover),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        preview.Bind(Border.BackgroundProperty, preview.GetResourceObservable("BgControl"));
        if (app.IconFile is { } icon)
        {
            var image = new Image { Stretch = Stretch.Uniform };
            preview.Child = image;
            _deskArt ??= new Pages.Media.ArtworkLoader(_ctx.Log);
            _deskArt.Now(icon, side, img => image.Source = img);
        }
        else preview.Child = new TextBlock
        {
            Text = WebAppRules.Monogram(app.Name),
            Classes = { "subtitle" },
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = D.Gap.S };
        if (apps.CanFetchIcons)
        {
            var fetch = new Button { Content = DeskWebAppsModel.FetchIconLabel };
            fetch.Click += async (_, _) =>
            {
                fetch.IsEnabled = false;
                _status.Text = "Asking the site for its icon…";
                await apps.FetchIconAsync(app.Id);
                RedrawWebApps();
            };
            buttons.Children.Add(fetch);
        }
        var file = new Button { Content = DeskWebAppsModel.ChooseFileLabel };
        file.Click += async (_, _) =>
        {
            if (await PickPicture("A picture for " + app.Name) is { } path)
            {
                apps.UseIconFile(app.Id, path);
                RedrawWebApps();
            }
        };
        buttons.Children.Add(file);
        if (app.IconFile is not null)
        {
            var letter = new Button { Content = DeskWebAppsModel.UseLetterLabel };
            letter.Click += (_, _) => { apps.UseLetter(app.Id); RedrawWebApps(); };
            buttons.Children.Add(letter);
        }
        return new StackPanel
        {
            Spacing = D.Gap.Xs,
            Children = { Text("Picture", "body"), Wrapped("The site's own icon, a picture of yours, or its first letter. Logos are never shipped with " + Couch.Core.Brand.AppName + ".", "caption secondary"), preview, buttons },
        };
    }

    /// <summary>Shows the section with this app chosen (captures and tests).</summary>
    public void SelectWebApp(string id)
    {
        if (_ctx.WebApps is not { } apps) return;
        apps.Select(id);
        Select(DeskWebAppsModel.SectionKey);
        RedrawWebApps();
    }
}
