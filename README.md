<div align="center">

# Maru

**An open-source living-room interface for Windows.**

Turn your gaming PC into a console and media centre, without giving up your desk. Pick up the
controller and the TV wakes, switches to your PC and opens your games, films and shows. Put it
down and your desk comes back exactly as you left it.

[![Download Maru for Windows](https://img.shields.io/badge/Download-Maru%20for%20Windows-b8732f?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/Koreyun/Maru/releases/latest/download/MaruApp-win-Setup.exe)

Free and open source · Windows 10 and 11 · [All releases](https://github.com/Koreyun/Maru/releases)

![Maru's home screen](docs/images/home.jpg)

</div>

## What it does

- **One button to the couch.** Maru watches for your controller. When you pick it up, it moves
  the picture and the sound to the TV, wakes the TV and switches it to your PC's input.
- **Your desk, untouched.** When you are done, your screens, window positions, sound device, HDR
  and window animations go back to exactly how they were. If something goes wrong (a crash, a
  power cut), Maru puts the desk back the next time it starts.
- **All your games in one place.** Steam, Epic, GOG, Xbox and any folder of games, with artwork,
  play time, favourites, collections and search. Maru steps aside while a game runs and comes
  back when it closes.
- **Films and shows.** Point Maru at your folders, or sign in to your Plex server, and it names
  everything, remembers where you stopped (on Plex too) and offers the next episode. Playback
  uses mpv, with subtitles, chapters and a "What did they say?" button.
- **Music.** Your Spotify playlists, albums and search on the TV, played through Spotify's own app
  (Premium, with a [client ID you make yourself](docs/ONLINE-KEYS.md#spotify-the-music-tab)).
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

Pictures: invented games, films and music, so no store art is shown.

## Install

1. [Download the installer](https://github.com/Koreyun/Maru/releases/latest/download/MaruApp-win-Setup.exe)
   and run it. It installs just for you and needs no administrator rights.
2. Windows may say "Windows protected your PC", because the installer is not signed yet. Choose
   **More info**, then **Run anyway**.
3. Setup opens by itself and takes about two minutes. If you close it, click Maru's icon by the
   clock to open it again.

Setup asks which screen is the TV, what kind of TV it is and where the sound should play, with the
likely answers already ticked. It ends by showing you how to start Maru on the TV and how to get
back to your desk. Your games are found by themselves.

Updates come from this page. You can install one from the TV too: Maru steps back to the desk,
updates and comes back on its own. To have Maru ready after a restart, switch on **Start with
Windows** in setup.

## What you need

- A Windows 10 (1809 or later) or Windows 11 PC, 64-bit.
- A TV connected to the PC by HDMI.
- A controller: Xbox, PlayStation (DualSense, DualShock 4) or Switch Pro.
- For the TV to wake and switch input by itself: an Android TV, Google TV or LG webOS TV on the
  same network ([how to pair it](docs/USER-GUIDE.md#pairing-your-tv)). LG support is new. With
  any other TV, Maru does everything else; you switch the TV on and pick the input yourself.
  For an Android TV, setup offers to download Google's free Platform-Tools for you.

Nothing else to download: Maru moves the picture to the TV with Windows' own display settings.

## Artwork and film details

Maru works without any account. Game artwork and details come from the Steam store by default, and
film and show scores from IMDb's public list.
For film and show details, posters, extra game artwork or subtitles, you can add free keys from
TMDB, SteamGridDB, IGDB and OpenSubtitles, and Spotify for the Music tab. Each takes a few minutes:
[how to get and add each key](docs/ONLINE-KEYS.md).

## FAQ

### How is this different from Steam Big Picture or Xbox mode?

Those give you a full-screen interface. Maru also handles the room: it moves the picture and sound
to the TV, can wake the TV and switch its input, and puts your monitors, windows, sound and HDR
back afterwards. It also plays your own films and Plex.

### Will it work with my TV?

Any TV connected by HDMI works. Android TV, Google TV and LG webOS TVs can also wake and switch
input by themselves. With others, including Samsung and Roku, you use the TV's own remote for that.

### Why does Windows warn me about the installer?

It is not signed yet. Choose **More info**, then **Run anyway**. If you would rather not, you can
[build Maru yourself](docs/BUILDING.md).

### Do I need an account? Does it track me?

No account and no tracking. Maru goes online for game artwork from Steam, IMDb scores, app icons
and its own updates. Plex, Spotify and the other services are used only if you connect them.

### What if it crashes and leaves my monitors off?

Maru saves your desk before it switches and puts it back the next time it starts. You can also press
**Win+Alt+C**, or choose **Desk mode** from the icon by the clock.

### Can I use Netflix, YouTube and Spotify?

Yes. YouTube opens its TV screens. Netflix, Disney+ and Prime Video open full screen, with the
controller as a mouse where a site needs one. Spotify needs Premium and a free
[client ID you make yourself](docs/ONLINE-KEYS.md#spotify-the-music-tab).

### Is there a Linux or Mac version?

No, Maru is for Windows 10 and 11 only.

## Help

The [user guide](docs/USER-GUIDE.md) covers the buttons, every part of Maru, and what to do when
something goes wrong. If the desk ever does not come back, choose **Desk mode** from the tray
icon.

Found a bug or have an idea? Choose **Report a problem** in Maru's Settings, or
[open an issue](https://github.com/Koreyun/Maru/issues) here. **Send logs**, beside it, makes a zip you
can look through and attach, with your TV's address hidden.

## Build it yourself

Maru is written in C# on .NET 10, with Avalonia for the interface. See
[building from source](docs/BUILDING.md).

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
