using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Couch.Core.Profiles;
using D = Couch.Core.Design.DesignTokens.Desk;
using P = Couch.Core.Design.DesignTokens.Profiles;

namespace Couch.Shell.Desk;

/// <summary>
/// The "Profiles" section: each profile with its name, its picture, Kids
/// and a Kids profile's limits; Add a profile; and the PIN, typed twice in password boxes and
/// never shown. Desk scale, Fluent's controls.
/// </summary>
public sealed partial class DeskSettingsView
{
    /// <summary>The section's model, made when it is first shown (null without <see cref="DeskContext.Profiles"/>).</summary>
    public DeskProfilesModel? ProfilesModel { get; private set; }

    /// <summary>What was typed and not saved yet, kept when saving one block draws the section again.</summary>
    private sealed record ProfileDrafts(Dictionary<string, UserProfile> Changed, string NewName, bool NewKids);

    private void BuildProfiles(ProfileDrafts? drafts = null)
    {
        if (_ctx.Profiles is not { } made) return;
        var m = ProfilesModel ??= made;
        var name = new TextBox { PlaceholderText = "A name: Mia, Sam", Text = drafts?.NewName ?? "" };
        var kids = new CheckBox { Content = DeskProfilesModel.KidsLabel, IsChecked = drafts?.NewKids == true };
        var typed = new Dictionary<string, System.Func<UserProfile>>();
        foreach (var p in m.Profiles) _rows.Children.Add(ProfileBlock(m, p));

        var add = new Button { Content = DeskProfilesModel.AddLabel, Classes = { "accent" } };
        add.Click += (_, _) => { if (m.Add(name.Text ?? "", kids.IsChecked == true) is not null) { name.Text = ""; kids.IsChecked = false; Redraw(); } else _status.Text = m.Status; };
        _rows.Children.Add(Block(DeskProfilesModel.AddLabel, "A name and a picture; no account, nothing leaves this PC.", Field("Name", name), kids, add));

        var first = new TextBox { PasswordChar = '•', MaxLength = PinLock.Length, PlaceholderText = m.HasPin ? "Set" : "Not set" };
        var again = new TextBox { PasswordChar = '•', MaxLength = PinLock.Length, PlaceholderText = "Again" };
        var savePin = new Button { Content = DeskProfilesModel.SaveLabel, Classes = { "accent" } };
        var clearPin = new Button { Content = "Clear", IsEnabled = m.HasPin };
        savePin.Click += (_, _) => { bool ok = m.SetPin(first.Text ?? "", again.Text ?? ""); first.Text = again.Text = ""; if (ok) Redraw(); else _status.Text = m.Status; };
        clearPin.Click += (_, _) => { m.ClearPin(); Redraw(); };
        _rows.Children.Add(Block(DeskProfilesModel.PinLabel, DeskProfilesModel.PinHelp, Field("PIN", first), Field("Again", again),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = D.Gap.S, Children = { savePin, clearPin } }));
        _status.Text = m.Status;

        // saved: the block just saved, drawn as it was saved; the others keep what was typed in them.
        void Redraw(string? saved = null)
        {
            if (ShownSection != DeskProfilesModel.SectionKey) return;
            var kept = new ProfileDrafts(typed.Where(t => t.Key != saved).ToDictionary(t => t.Key, t => t.Value()), name.Text ?? "", kids.IsChecked == true);
            _rows.Children.Clear();
            BuildProfiles(kept);
        }

        Control ProfileBlock(DeskProfilesModel model, UserProfile stored)
        {
            var p = drafts?.Changed.GetValueOrDefault(stored.Id) ?? stored;
            var nameBox = new TextBox { Text = p.Name, IsEnabled = !p.IsEveryone };
            var picture = new ComboBox { ItemsSource = P.Avatars.Select(a => a.Name).ToList(), SelectedIndex = System.Math.Max(0, P.Avatars.ToList().FindIndex(a => a.Key == p.Picture)) };
            var isKids = new CheckBox { Content = DeskProfilesModel.KidsLabel, IsChecked = p.Kids, IsEnabled = !p.IsEveryone };
            var esrb = new ComboBox { ItemsSource = RatingRules.EsrbChoices, SelectedItem = p.Limits.Esrb };
            var pegi = new ComboBox { ItemsSource = RatingRules.PegiChoices, SelectedItem = p.Limits.Pegi };
            var film = new ComboBox { ItemsSource = RatingRules.CanadianFilmChoices, SelectedItem = p.Limits.CanadianFilm };
            var limits = new StackPanel { Spacing = D.Gap.S, IsVisible = p.Kids, Children = { Field("Games up to ESRB", esrb), Field("Games up to PEGI", pegi), Field("Films and shows up to", film, "Canada's ratings: G, PG, 14A, 18A, R.") } };
            isKids.IsCheckedChanged += (_, _) => limits.IsVisible = isKids.IsChecked == true;
            var save = new Button { Content = DeskProfilesModel.SaveLabel, Classes = { "accent" } };
            UserProfile Typed() => stored with
                {
                    Name = nameBox.Text ?? p.Name,
                    Picture = P.Avatars[System.Math.Max(0, picture.SelectedIndex)].Key,
                    Kids = isKids.IsChecked == true,
                    Limits = new RatingLimits { Esrb = esrb.SelectedItem as string ?? p.Limits.Esrb, Pegi = pegi.SelectedItem as string ?? p.Limits.Pegi, CanadianFilm = film.SelectedItem as string ?? p.Limits.CanadianFilm },
                };
            typed[stored.Id] = Typed;
            save.Click += (_, _) => { if (model.Update(Typed())) Redraw(stored.Id); else _status.Text = model.Status; };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = D.Gap.S, Children = { save } };
            if (!p.IsEveryone)
            {
                var remove = new Button { Content = DeskProfilesModel.RemoveLabel };
                remove.Click += (_, _) => { model.Remove(p.Id); Redraw(); };
                buttons.Children.Add(remove);
            }
            p = stored; // the block's own heading says what is saved
            string help = p.IsEveryone ? "Everyone sees the whole library, and keeps what Maru kept before profiles." : p.Kids ? $"Kids: {p.Limits}." : "Its own favourites, Continue row and play stats.";
            return Block(p.Name, help, Field("Name", nameBox), Field("Picture", picture), isKids, limits, buttons);
        }
    }
}
