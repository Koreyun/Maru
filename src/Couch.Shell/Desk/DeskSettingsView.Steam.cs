using Avalonia.Controls;
using Avalonia.Layout;
using D = Couch.Core.Design.DesignTokens.Desk;

namespace Couch.Shell.Desk;

/// <summary>
/// The "Steam library" section: the Steam Web API key (a password
/// box; the saved key only ever shown masked) and the optional Steam ID. Desk scale, Fluent's controls.
/// </summary>
public sealed partial class DeskSettingsView
{
    /// <summary>The section's model, made when it is first shown (null without <see cref="DeskContext.Keys"/>).</summary>
    public DeskSteamModel? SteamModel { get; private set; }

    private void BuildSteam()
    {
        if (_ctx.Keys is not { } keys) return;
        var m = SteamModel ??= new DeskSteamModel(keys, _ctx.Log);
        var key = new TextBox { PasswordChar = '•', PlaceholderText = m.KeyMasked };
        var saveKey = new Button { Content = DeskSteamModel.SaveLabel, Classes = { "accent" } };
        var clearKey = new Button { Content = DeskSteamModel.ClearLabel, IsEnabled = m.HasKey };
        saveKey.Click += (_, _) => { if (m.SaveKey(key.Text ?? "")) Redraw(); else _status.Text = m.Status; key.Text = ""; };
        clearKey.Click += (_, _) => { m.ClearKey(); Redraw(); };
        var id = new TextBox { Text = m.SteamId, PlaceholderText = "Found by itself" };
        var saveId = new Button { Content = DeskSteamModel.SaveLabel };
        saveId.Click += (_, _) => { if (m.SaveId(id.Text ?? "")) Redraw(); else _status.Text = m.Status; };
        _rows.Children.Add(Block(DeskSteamModel.KeyLabel, DeskSteamModel.KeyHelp, Field(DeskSteamModel.KeyLabel, key),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = D.Gap.S, Children = { saveKey, clearKey } }));
        _rows.Children.Add(Block(DeskSteamModel.IdLabel, DeskSteamModel.IdHelp, Field(DeskSteamModel.IdLabel, id), saveId));
        _status.Text = m.Status;

        void Redraw()
        {
            if (ShownSection != DeskSteamModel.SectionKey) return;
            _rows.Children.Clear();
            BuildSteam();
        }
    }
}
