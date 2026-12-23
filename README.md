<div align="center">

# Maru

**An open-source living-room interface for Windows.**

Turn your gaming PC into a console and media centre, without giving up your desk. Switch on your
controller and the TV wakes, changes to your PC and opens your games, films and shows. Choose
**Exit to desktop** and your desk comes back exactly as you left it.

[![Download Maru for Windows](https://img.shields.io/badge/Download-Maru%20for%20Windows-b8732f?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/Koreyun/Maru/releases/latest/download/MaruApp-win-Setup.exe)

Free and open source · Windows 10 and 11 · [Website](https://koreyun.github.io/Maru/) · [All releases](https://github.com/Koreyun/Maru/releases)

[![See Maru in action](docs/images/trailer.webp)](https://youtu.be/cMOWz3ScYYc)

![Maru's home screen](docs/images/home.jpg)

</div>

## What it does

- **One button to the couch.** Switch the controller on, and Maru moves the picture and the sound
  to the TV, wakes the TV and changes it to your PC's input. If you are busy at the desk, it stays
  out of your way ([when it switches](#when-does-it-switch-by-itself)).
- **Your desk, untouched.** When you go back, your screens, window positions, sound device, HDR
  and window animations go back to exactly how they were. If something goes wrong (a crash, a
  power cut), Maru puts the desk back the next time it starts.
- **All your games in one place.** Steam, Epic, GOG, Xbox and any folder of games, with artwork,
  play time, favourites, collections and search. Maru steps aside while a game runs and comes
  back when it closes.
- **Films and shows.** Point Maru at your folders, or sign in to your Plex server, and it names
  everything, remembers where you stopped (on Plex too) and offers the next episode. Playback
  uses mpv, with subtitles, chapters and a "What did they say?" button.
- **Music.** Your Spotify playlists, albums and search on the TV, played through Spotify's own app
  (Premium, off until you turn it on, with a [client ID you make yourself](docs/ONLINE-KEYS.md#spotify-the-music-tab)).
- **Streaming apps.** YouTube opens the screens it shows on TVs, driven by the controller.
  Netflix, Disney+, Prime Video and others open full screen, and the controller works as a mouse
  when a site needs one.
- **The whole room, handled.** The TV's volume from the controller, the TV's refresh rate matched
  to each game if you want it, and an optional, experimental router that turns a soundbar and a
  pair of ordinary speakers into [surround sound](docs/USER-GUIDE.md#surround-from-separate-speakers).
- **Made for a controller.** Every screen works from the sofa: big, clear and quick, with a quick
  menu for volume and power, profiles for everyone at home, themes, play stats, Steam
  achievements, a screensaver and a phone remote.

| | |
|---|---|
| ![All your games](docs/images/games.jpg) | ![The quick menu over a game](docs/images/quick-menu.jpg) |
| ![Films and shows](docs/images/watch.jpg) | ![The player](docs/images/player.jpg) |
| ![Music](docs/images/music.jpg) | ![A game's page](docs/images/game.jpg) |

The games, films and music in these pictures are invented.

## Install

You need no account and no key to start.

1. [Download the installer](https://github.com/Koreyun/Maru/releases/latest/download/MaruApp-win-Setup.exe)
   and run it. It installs just for you and needs no administrator rights.
2. Windows will probably show a blue "Windows protected your PC" box. It does this for new
   programs that have not bought a signing certificate yet, and Maru has not. Choose **More info**,
   then **Run anyway**. ([Is that safe?](#why-does-windows-warn-me-about-the-installer))
3. Setup opens by itself and takes about two minutes. If you close it, click Maru's icon by the
   clock to open it again.

Setup asks which screen is the TV, what kind of TV it is and where the sound should play, with the
likely answers already ticked. It ends by showing you how to start Maru on the TV and how to get
back to your desk. Your games are found by themselves.

Updates come from this page. You can install one from the TV too: Maru steps back to the desk,
updates and comes back on its own. To have Maru ready after a restart, switch on **Start with
Windows** in setup.

### Try new versions early

New versions come out as test versions first, marked **Pre-release** on the
[releases page](https://github.com/Koreyun/Maru/releases). Once one has proved itself, it goes out to
everyone as a regular version. To help test:

1. Open the newest **Pre-release** there, download its `MaruApp-win-Setup.exe` and run it. If you
   already have Maru, it updates it and keeps your settings.
2. In Maru, open **Settings**, then **Updates**, and switch on **Get test versions early**. The next
   ones are then offered like any update.
3. If something is wrong, choose **Report a problem** in Settings and say which version you have.

To stop, switch it off. You keep the version you have until the next regular one is out.

## What you need

- A Windows 10 (1809 or later) or Windows 11 PC, 64-bit.
- A TV connected to the PC by HDMI.
- A controller: Xbox, PlayStation (DualSense, DualShock 4) or Switch Pro (over Bluetooth). Xbox
  controllers are the ones tried on a real TV. Starting Maru with a PlayStation or Switch controller
  is new and has not been tried with a real one yet, so
  [tell me](https://github.com/Koreyun/Maru/issues) how it goes.
- For the TV to wake and switch input by itself: an Android TV, Google TV or LG webOS TV on the
  same network ([how to pair it](docs/USER-GUIDE.md#pairing-your-tv)). LG support is new. With
  any other TV, Maru does everything else; you switch the TV on and pick the input yourself.
  For an Android TV, setup offers to download Google's free Platform-Tools for you.

## Optional extras

Some services give each person a free key (a kind of password for one app) that you paste into Maru
once. The one worth getting first is TMDB, if you have films or shows.

| If you want | Get a free key from |
|---|---|
| Posters and descriptions for films and shows | TMDB |
| More artwork and details for games that are not on Steam | SteamGridDB, IGDB |
| Subtitles to download while you watch | OpenSubtitles |
| The Music tab | Spotify (Premium) |

Each takes a few minutes, and [the guide goes through them step by step](docs/ONLINE-KEYS.md).

## FAQ

### How is this different from Steam Big Picture or Xbox mode?

Those give you a full-screen interface. Maru also handles the room: it moves the picture and sound
to the TV, can wake the TV and switch its input, and puts your monitors, windows, sound and HDR
back afterwards. It also plays your own films and Plex.

### When does it switch by itself?

**To the TV:** when you switch the controller on and nobody has touched the keyboard or mouse for
20 seconds, so a controller that connects while you work never takes your desk away. In a hurry? Hold
**View + Menu** for 2 seconds and Maru opens anyway (**Create + Options** on PlayStation, **−** and
**+** on Switch).

**Back to the desk:** when you choose **Exit to desktop** (or press **B** on Home). Or switch the
controller off and use the keyboard or mouse. That second way waits until Maru has been open for a
minute and a half, and never interrupts a film.

**Win+Alt+C** switches either way at any time.

### Will it work with my TV?

Any TV connected by HDMI works. Android TV, Google TV and LG webOS TVs can also wake and switch
input by themselves. With others, including Samsung and Roku, you use the TV's own remote for that.

### Why does Windows warn me about the installer?

Windows warns about any program it has not seen many people use, unless the maker pays for a signing
certificate. Maru is new and free and does not have one yet, so the warning says who made it is
unknown, not that something was found. Choose **More info**, then **Run anyway**.

All the code is on this page, and GitHub's own computers build the installer from it,
[in the open](https://github.com/Koreyun/Maru/actions). You can also
[build it yourself](docs/BUILDING.md). If Windows gives you no **Run anyway** at all, **Smart App
Control** is on. It blocks every unsigned program, and I would leave it on and wait for a signed
Maru.

### Do I need an account? Does it track me?

No account and no tracking. Maru goes online for game artwork from Steam, IMDb scores, app icons
and its own updates. Plex, Spotify and the other services are used only if you connect them.

### What if it crashes and leaves my monitors off?

Maru saves your desk before it switches and puts it back the next time it starts. You can also press
**Win+Alt+C**, or choose **Desk mode** from the icon by the clock.

### My TV goes black or freezes when a game starts

Some TVs do this when a game without HDR starts while the TV is in HDR. In Maru's Settings, open
**Picture and TV**, **More options**, and turn on **Auto HDR on the TV**. It is off by default, because it changes how
games without HDR look. Your own Windows setting comes back at the desk.

### Can I use Netflix, YouTube and Spotify?

Yes. YouTube opens its TV screens. Netflix, Disney+ and Prime Video open full screen, with the
controller as a mouse where a site needs one. Spotify needs Premium, the
**Music tab** turned on in Settings, Sound, and a free
[client ID you make yourself](docs/ONLINE-KEYS.md#spotify-the-music-tab).

### Is there a Linux or Mac version?

No, Maru is for Windows 10 and 11 only.

## Help

The [user guide](docs/USER-GUIDE.md) covers the buttons, every part of Maru, and what to do when
something goes wrong.

Found a bug or have an idea? Choose **Report a problem** in Maru's Settings, or
[open an issue](https://github.com/Koreyun/Maru/issues) here. **Send logs**, beside it, makes a zip you
can look through and attach, with your TV's address hidden.

## Build it yourself

Maru is written in C# on .NET 10, with Avalonia for the interface. See
[building from source](docs/BUILDING.md). The tests are in [tests](tests/Couch.Tests), and GitHub runs them on
every change.

## Licence

Copyright (C) 2026 Noah Gam.

Maru is free software: you can redistribute it and change it under the terms of the
[GNU General Public License](LICENSE), version 3 or (at your option) any later version. It comes
with no warranty.

Maru uses and credits other open-source work, including Avalonia, mpv, FFmpeg, SQLite and the
Wanted Sans and Inter typefaces, and learned from Kodi and Playnite. They are all listed, with their licences, in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Film and show details come from TMDB; Maru is
not endorsed or certified by TMDB. Scores: information courtesy of IMDb (https://www.imdb.com).
Used with permission.
