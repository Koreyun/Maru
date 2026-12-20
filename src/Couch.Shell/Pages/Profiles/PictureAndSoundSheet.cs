using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using Couch.Core.Displays;
using Couch.Core.Profiles;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;

namespace Couch.Shell.Pages.Profiles;

/// <summary>
/// X, then "Picture and sound" on a game, a film or a show: one
/// sheet of four rows, each with its value at the right (Resolution, Refresh rate, HDR, Sound),
/// and "Use the TV as it is" once something is set. A row opens the pick-one sheet of its
/// choices (the one in use ticked); choosing saves at once and comes back to this sheet on that
/// row. The TV's own modes are offered when it is a screen now, the usual 4K TV modes otherwise.
/// Nothing changes on the TV here: the profile applies when the title starts in couch mode.
/// </summary>
public static class PictureAndSoundSheet
{
    public const string Label = "Picture and sound";
    public const string Resolution = "Resolution", RefreshRate = "Refresh rate", Hdr = "HDR", Sound = "Sound", Reset = "Use the TV as it is";
    public const string TvOwn = "The TV's own", AsItIs = "As it is", CouchSound = "Couch mode's";

    /// <summary>The X row that opens the sheet, with the profile's summary as its value.</summary>
    public static MenuChoice Choice(Control origin, TitleProfilesShell titles, string key, string title) =>
        new(Label, "IconScreen", () => Dispatcher.UIThread.Post(() => Open(origin, titles, key, title)), Summary(titles.Get(key)));

    /// <summary>"Set" when the title has its own picture or sound, else null (the X row's value).</summary>
    public static string? Summary(TitleProfile? p) => p is { IsEmpty: false } ? "Set" : null;

    /// <summary>The sheet's rows for a title, in order (tests and the gallery read them without a frame).</summary>
    public static IReadOnlyList<MenuChoice> Rows(Control origin, TitleProfilesShell titles, string key, string title)
    {
        var p = titles.Get(key) ?? TitleProfile.Empty;
        var rows = new List<MenuChoice>
        {
            new(Resolution, "IconScreen", () => Post(() => PickSize(origin, titles, key, title)), p.SizeText ?? TvOwn),
            new(RefreshRate, "IconClock", () => Post(() => PickRate(origin, titles, key, title)), p.RefreshRate is { } r ? r.Label + " Hz" : TvOwn),
            new(Hdr, "IconAppearance", () => Post(() => PickHdr(origin, titles, key, title)), p.Hdr is { } h ? (h ? "On" : "Off") : AsItIs),
            new(Sound, "IconSound", () => Post(() => PickSound(origin, titles, key, title)), p.AudioDeviceId is null ? CouchSound : Couch.Core.Setup.SwitchPreview.DeviceName(p.AudioDeviceName ?? p.AudioDeviceId)),
        };
        if (!p.IsEmpty)
            rows.Add(new(Reset, "IconRestart", () =>
            {
                titles.Set(key, null);
                Sheets.FrameOf(origin)?.ShowToast($"{title} plays as the TV is", ToastKind.Success);
            }));
        return rows;
    }

    public static void Open(Control origin, TitleProfilesShell titles, string key, string title, int focus = 0) =>
        Sheets.Open(origin, Label, title, Rows(origin, titles, key, title), focus);

    private static void Post(Action a) => Dispatcher.UIThread.Post(a);

    private static void Save(Control origin, TitleProfilesShell titles, string key, string title, TitleProfile p, int row)
    {
        titles.Set(key, p);
        Post(() => Open(origin, titles, key, title, row));
    }

    /// <summary>The TV's own, then each size the TV offers, biggest first.</summary>
    public static IReadOnlyList<SheetChoice> SizeChoices(Control origin, TitleProfilesShell titles, string key, string title)
    {
        var p = titles.Get(key) ?? TitleProfile.Empty;
        var sizes = TitleProfileRules.Sizes(titles.TvModes(out _));
        return
        [
            new(TvOwn, p.SizeText is null, () => Save(origin, titles, key, title, WithSize(titles, p, null, null), 0)),
            .. sizes.Select(s => new SheetChoice($"{s.Width} x {s.Height}", p.Width == s.Width && p.Height == s.Height,
                () => Save(origin, titles, key, title, WithSize(titles, p, s.Width, s.Height), 0))),
        ];
    }

    /// <summary>The size chosen, with the rate only when the TV has it there: 120 Hz kept from 1080p at a 4K that stops at 60 would set neither.</summary>
    private static TitleProfile WithSize(TitleProfilesShell titles, TitleProfile p, int? width, int? height)
    {
        var sized = p with { Width = width, Height = height };
        var modes = titles.TvModes(out _);
        // The TV's own size: its biggest, as the list of rates takes it.
        var size = width is { } w && height is { } h ? (w, h) : TitleProfileRules.Sizes(modes).FirstOrDefault();
        return p.RefreshRate is { } rate && !TitleProfileRules.Rates(modes, size.Item1, size.Item2).Any(r => r.SameAs(rate))
            ? sized with { Rate = null } : sized;
    }

    /// <summary>The TV's own, then the rates the TV offers at the chosen size (else at its biggest), lowest first.</summary>
    public static IReadOnlyList<SheetChoice> RateChoices(Control origin, TitleProfilesShell titles, string key, string title)
    {
        var p = titles.Get(key) ?? TitleProfile.Empty;
        var modes = titles.TvModes(out _);
        var size = p.Width is > 0 && p.Height is > 0 ? (p.Width.Value, p.Height!.Value) : TitleProfileRules.Sizes(modes).FirstOrDefault();
        var rates = TitleProfileRules.Rates(modes, size.Item1, size.Item2);
        var set = p.RefreshRate;
        return
        [
            new(TvOwn, set is null, () => Save(origin, titles, key, title, p with { Rate = null }, 1)),
            .. rates.Select(r => new SheetChoice(r.Label + " Hz", set is { } s && s.SameAs(r), () => Save(origin, titles, key, title, p with { Rate = r.Label }, 1))),
        ];
    }

    private static void PickSize(Control origin, TitleProfilesShell titles, string key, string title) =>
        Sheets.Pick(origin, Resolution, title, SizeChoices(origin, titles, key, title));

    private static void PickRate(Control origin, TitleProfilesShell titles, string key, string title) =>
        Sheets.Pick(origin, RefreshRate, title, RateChoices(origin, titles, key, title));

    private static void PickHdr(Control origin, TitleProfilesShell titles, string key, string title)
    {
        var p = titles.Get(key) ?? TitleProfile.Empty;
        Sheets.Pick(origin, Hdr, title,
        [
            new(AsItIs, p.Hdr is null, () => Save(origin, titles, key, title, p with { Hdr = null }, 2)),
            new("On", p.Hdr == true, () => Save(origin, titles, key, title, p with { Hdr = true }, 2)),
            new("Off", p.Hdr == false, () => Save(origin, titles, key, title, p with { Hdr = false }, 2)),
        ]);
    }

    private static void PickSound(Control origin, TitleProfilesShell titles, string key, string title)
    {
        var p = titles.Get(key) ?? TitleProfile.Empty;
        var devices = titles.Devices();
        Sheets.Pick(origin, Sound, title,
        [
            new(CouchSound, p.AudioDeviceId is null, () => Save(origin, titles, key, title, p with { AudioDeviceId = null, AudioDeviceName = null }, 3)),
            .. devices.Select(d => new SheetChoice(Couch.Core.Setup.SwitchPreview.DeviceName(d.Name), string.Equals(p.AudioDeviceId, d.Id, StringComparison.OrdinalIgnoreCase),
                () => Save(origin, titles, key, title, p with { AudioDeviceId = d.Id, AudioDeviceName = d.Name }, 3))),
        ]);
    }
}
