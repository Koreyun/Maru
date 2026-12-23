# Maru user guide

Maru turns your gaming PC into a console on the living-room TV. Turn on the controller and the
TV wakes, switches to the PC and shows your games and films. When you leave, your desk comes back
exactly as it was: the same screens, windows, sound and HDR.

## Install

1. Run `MaruApp-win-Setup.exe`. It needs no administrator rights and installs only for you.
   Windows may say "Windows protected your PC" because the installer is not signed yet: choose
   More info, then Run anyway.
2. Maru's icon (a hanok roof over a wooden floor) appears by the clock, and "Maru" is in the
   Start menu. Nothing starts with Windows until you choose it (setup asks, and it is in Settings, Controllers and remote).

Maru keeps its programs in `%LOCALAPPDATA%\MaruApp` and your settings, library and logs in
`%LOCALAPPDATA%\Maru`.

Maru has no account and collects nothing about you. It does go online for a few things by itself:
game artwork and details from the Steam store, film and show scores from IMDb's public list, the
icons of the apps on Home, and new versions of Maru from its GitHub page. Plex, Spotify, TMDB and
the other services are used only after you sign in or add a key. Each can be turned off in Settings.

## Setup

The controller starts Maru once setup is done. Setup opens by itself the first time Maru starts; click Maru's
icon by the clock to open it again. The likely answers are already ticked, so often you only choose
**Next**. Setup asks for:

- **The screens**: which one is the TV. With more than one other screen, also which are the desk
  and which of them is the main one.
- **The TV**: Android TV or Google TV, LG, or another kind; for the first two its address on your
  network, and pairing (the TV asks once to trust the PC). An LG is paired right there: choose
  **Pair now**, then **Accept** on the TV.
- **The sound**: where it plays while Maru is on the TV.
- **The controller**: which pad starts Maru, and whether Maru starts with Windows.

It then shows what the switch would do, and can rehearse it on the desk without touching the TV.
Choose **Save** at the end. The last page says how to start the first time: leave the mouse and
keyboard alone for 20 seconds and turn the controller on, hold **View + Menu** on it for 2 seconds, or press **Win+Alt+C**. You can run setup
again any time from Settings. Your games are found by themselves.

## Moving the picture to the TV

Maru moves the picture to the TV and back with Windows' own display settings. Your desk layout (which screens are on, where they sit, their
resolution and refresh rate) is saved before each switch and put back afterwards.

## Pairing your TV

Maru wakes the TV and switches it to the PC over your home network. The TV and the PC must be
on the same network, and you need the TV's address: on the TV it is under Settings, then Network
or About (it looks like 192.168.1.50). With any other TV, choose **Another TV, or not sure** in
setup and switch it on and to the PC's input yourself; everything else still works.

### Android TV and Google TV (Hisense, Sony, TCL, Philips and others)

1. On the TV, open Settings, then About (sometimes System, About), and press **Build** seven
   times until it says you are a developer.
2. In the new **Developer options**, turn on **USB debugging** (on some TVs also **Network
   debugging** or **Wireless debugging**).
3. In Maru's setup, choose **Android TV or Google TV**, the HDMI input the PC is plugged into, and the TV's
   address. Maru talks to the TV with Google's free Android tool (SDK Platform-Tools). If it
   is not on the PC, setup's last step offers **Download Google's Android tool**: Maru fetches
   it from Google (dl.google.com, about 7 MB), checks Google's signature on it and puts it in
   `%LOCALAPPDATA%\Maru\tools\platform-tools`.
   You can also download **SDK Platform-Tools for Windows** yourself and unzip it into
   `%LOCALAPPDATA%\Maru\tools`.
4. The first time Maru connects, the TV asks "Allow USB debugging?". Tick **Always allow from
   this computer** and choose **Allow**. To do it straight away rather than the first time you
   pick up the controller, run `maru-agent tv setup --address <the TV's address> --live` at the
   TV.
5. In the TV's settings, keep **Network standby** (or "Wake on network") on, so the PC can wake
   it.

### LG (webOS)

1. On the TV, turn on **Turn on via Wi-Fi** or **Wake on LAN** (under General, Devices, or
   Connection, depending on the model), so the PC can wake it from standby.
2. Turn the TV on.
3. In Maru's setup, choose **LG**, the HDMI input the PC is plugged into, and the TV's address.
4. Choose **Pair now**. The TV asks whether to accept Maru: choose **Accept**. It asks only once.
   Setup says **Paired** when it is done.

LG support is new and has not yet been tried on every model. If it does not work, the log
(Settings, Send logs) says what the TV answered.

## The buttons

| Button | What it does |
|---|---|
| Left stick, D-pad | Move. Hold to repeat. |
| A | Select or confirm. In the player: play or pause. |
| B | Back. On Home it asks "Exit to desktop?" |
| X | Options for the focused item: Play, Details, Favourite, Hide, Mark watched. |
| Y | Search. In the player: "What did they say?" |
| Menu (Start) or View | The quick menu, on every screen and in a film: Go to, volume, sound, Power, Exit to desktop. |
| View + Start, held | The quick menu anywhere, over games, YouTube, Netflix and other apps too. At the desk, hold them for 2 seconds to open Maru on the TV. |
| LB, RB | The top tabs: Home, Games, Watch, Music, Search, Settings. On a show's page, the season before or after (Left and Right on an episode do the same). |
| LT, RT | A page up or down in long lists. In the player: the chapter before or after. |
| Right stick | Scroll long text. |

The About screen (Settings, About) lists the same map.

## The quick menu

One menu at the foot of the screen, the same everywhere. Tap Menu (Start) or View in Maru; in a game or an
app, where those buttons belong to the game, hold View + Start together for half a second. Left and Right
move along it, A chooses, and B, Menu or View closes it.

The first card depends on where you are:

- **Go to**, in Maru: Home, Games, Watch, Music, Search, Settings and Surprise me.
- **Back to Maru**, over YouTube, Netflix and other web apps.

Then come the volume, where the sound plays, what is playing, mouse mode and the FPS counter, and at the
end Quit game (over a game), Exit to desktop and Power. Power has the sleep timer, the TV, the PC and,
with more than one profile, **Switch profile**. A card shows only when it can do something.

While the on-screen keyboard is open, a tap on Menu (Start) means Done; hold View + Start for the menu.
A few games run in exclusive full screen, where Windows lets nothing show over them. If the menu does not
appear, choose borderless or windowed full screen in the game's own settings. Some games also keep reading
the controller while the menu is open.

## Games

Home shows what to play next from both games and films. **Games** has rows for continuing,
recently played, favourites, your collections, installed games, each store and each genre.
Press A on a game to see its details, and A on **Play** to start it. Maru covers the switch with
its loading screen and steps aside when the game's window is in front. When the game ends, Maru
comes back. Play time is counted for you.

Sort and filter a grid with the chips at the top. Add a game to a collection with X.

## Web apps and mouse mode

The last row on Home, **Apps**, opens Netflix, YouTube, Disney+, Prime Video, Twitch and Plex full
screen in Microsoft Edge, with the same loading screen as a game. Each app keeps its own sign-in,
apart from your own Edge. To come back to Maru, hold View and Start and choose **Back to Maru**,
the first card of the quick menu. B closes the menu and leaves you in the app. On the way back the app closes, or stays open in the background if you choose so in Settings (Games and apps,
Web apps, "When you leave an app"). B always belongs to the app. Add your own sites, hide apps or change their
pictures in the desk's Settings window, **Web apps**: a name and an address starting with https://.
A tile shows the site's own icon, fetched from the site when you add it, or its first letter.

YouTube opens the screens it shows on TVs, up to 4K. The stick and D-pad move, A selects, B goes back
and X plays or pauses; search is at the top of its home screen. Sign in once by scanning the code with
your phone. YouTube offers these screens to TVs only, so Maru says it is one; if YouTube ever stops
accepting that, you get its desktop site instead.

Some launchers and sites need a mouse. **Mouse mode** turns the controller into one: hold View and
click a stick, or choose Mouse mode in the quick menu. The left stick moves the pointer, the right
stick scrolls, A clicks and B is the right button. It turns off by itself when Maru comes back. Speed,
acceleration and which stick points are in Settings, Controllers and remote, More options, Mouse mode.

## Watch and the player

**Watch** shows the films and shows in the folders you chose in Settings, named from their file
and folder names. A started film resumes where you left it; the next episode is offered at the end.

Watch has three places, named in a line under the tabs. Go Up to the line, then Left or Right:

- **Up next**: what you are watching, your watchlist, what was added lately and new episodes. Down
  goes to the next shelf; Up goes to the buttons for the cover you are on, and Up again to the shelf
  before. Home works the same way.
- **Films** and **Shows**: every one of them. Press Down for the sort (A to Z, recently added, year,
  highest rated) and the filters: genre, unwatched, and for films also under 2 hours, decade and
  film series. Filters work together, and Maru remembers the sort and filters of each list.

A on a place goes straight to its first cover. B in Films or Shows goes back to Up next.

The first time you play something, Maru may say "Films and shows cannot play yet". Choose
**Install video player**: Maru downloads one pinned build of mpv, checks it, and keeps it in
`%LOCALAPPDATA%\Maru\mpv`. Without internet, the screen shows how to do it by hand.

In the player:

- A plays or pauses. Left and Right skip; held, they scrub with a small picture of the film above
  the playhead (made the first time a film plays, and for the rest while Maru is idle).
- LT and RT jump between chapters, showing the chapter's name.
- Y, "What did they say?": back 10 seconds with subtitles on, then they go back as they were.
- Down opens the panel: Info, Audio, Subtitles (with size) and Speed.
- B stops and goes back. The place you stopped is kept.

Film details and posters come from TMDB when a TMDB key is set ([Adding online keys](ONLINE-KEYS.md)).

## Music

The Music tab is off until you turn it on: Settings, Sound, **Music tab**. It plays your Spotify
(Premium) through Spotify's own app on this PC. Choose **Set up Spotify** in the tab once, at the desk; [Adding online keys](ONLINE-KEYS.md#spotify-the-music-tab)
has the steps. Up and Down go between the buttons and the
shelves, Y searches Spotify, and X on a cover offers Shuffle and the songs. The speaker button moves
the music to another of your Spotify devices. With surround set up, the music plays from every
speaker. Profiles for kids have no Music.

## Surround from separate speakers

Experimental, and off until you set it up. Films with 5.1 or 7.1 sound can play from the TV or a
soundbar in front and from other speakers beside you, such as a pair of desk speakers plugged into
the PC.

1. Install [VB-CABLE](https://vb-audio.com/Cable/), a free virtual sound device (donationware, not
   part of Maru), and set **CABLE Input** to 5.1 in Windows' Sound settings.
2. In Settings, Sound, More options, open **Surround from several speakers**, choose the front,
   left and right devices, and turn it on. One stereo pair can be both sides: choose it for left and for right, and
   turn on **Swap the pair**, under More surround settings, if its left speaker stands on your right.
3. Open **Line them up** and line the speakers up by ear, with a voice or the metronome.

A soundbar gets real 5.1 as Dolby Digital when ffmpeg is on the PC; without it the front is stereo.

Stereo films and shows are spread the same way, so every speaker plays; **Stereo on all speakers**
in the player's Audio tab switches it for what is playing, and **Upmix stereo films** in Settings
for all of them.

YouTube and Spotify are stereo too, so Maru spreads them over every speaker the way an AV receiver
does: voices from the centre, the room from the sides. YouTube's picture waits a moment so it stays
with the sound. **YouTube and Spotify**, under More surround settings, offers an AI voice split as
an experiment instead, and Off plays them in plain stereo.
A setup like this depends on the speakers, so expect to adjust it once by ear.

## Settings and the tray

**On the TV**: Settings is the last top tab. Every setting has a short line saying what it does.
Move with the stick, change a value with A or Left and Right.

**At the desk**: the icon by the clock is Maru's tray. Its menu:

- **Open Maru**: the full-screen library on the desk screen.
- **Settings…**: the same settings in a normal window on the desk.
- **Check for updates**: see "Updates" below.
- **TV mode** and **Desk mode**: switch by hand. The current one is ticked.
- **Open the video player folder**.
- **Help > Open logs**.
- **Quit**. On the TV it asks first and puts the desk back before it quits.

The keyboard shortcut Win+Alt+C switches between TV and desk. Change it in Settings
(Controllers and remote, More options).

**Your own buttons.** Settings, Controllers and remote, **Button combinations**: choose what starts Maru
on the TV, what opens the quick menu, and what goes straight back to the desktop. Pick View + Menu, the
Xbox button (PS on PlayStation, Home on Switch) or **Off**, or choose **Press your own buttons** and hold the ones you want.
A combination is two to four buttons; only the Xbox button works alone. If you choose the Xbox button,
turn off its own actions in Windows' settings for controllers and in Steam, or both may answer.

**Start with Windows** is off until you switch it on: on setup's controller step, or later in
Settings, Controllers and remote. Maru then starts in the background when you sign in, so the controller
works right after a restart. Switching it off takes Maru out of Windows' startup apps again.

## Links and actions

Settings, Controllers and remote, **Links and actions**, for a home automation system, a Stream Deck or a
shortcut.

- **Open links**, off until you turn it on. `maru://start` opens Maru on the TV, `maru://desk` goes back to the
  desktop, `maru://toggle` does whichever applies. Maru must be running (its icon by the clock). Any
  program or web page on this PC can open these links; a browser asks first.
- **When the TV starts** and **When you exit to the desktop**: a web address, or the full path of a
  program or script (.exe, .cmd, .bat, .ps1). Maru sends an address `{"event":"start"}` or `{"event":"stop"}`;
  a script finds the same word in `MARU_EVENT`. Maru waits up to 10 seconds and carries on whatever
  the answer is. The address may hold a password of its own, so it is never written in the log or in Send logs.

## Phone remote

A phone on your home Wi-Fi can be a remote. It is off until you turn it on in
Settings, Controllers and remote, **Phone remote**. Turning it on asks Windows once, with an administrator prompt, for
two things an ordinary program may not do: to listen on the port (8765, setting Phone remote port)
and a firewall rule for **private** networks only. Answer it with the mouse; a controller cannot.
Turning it off asks to remove both.

Then choose **Pair a phone**: point the phone's camera at the code on the TV, open the page, and
type the six digits shown. The phone keeps a long random key in its browser from then on; the PC
keeps only a fingerprint of it (phone-remote.json), never the key, and the log names phones, never
keys. Paired phones are listed under Pair a phone; choose one to remove it, and it stops working
at its next press.

The remote can do what the controller does and nothing more: move, A, B, X, Y, Menu, play
and pause and 10 seconds in the player, typing into Search, the TV's volume (only when the quick menu offers it too), and asking "Exit to desktop?". It
cannot open files, change settings or reach the PC itself.

How safe it is: the page is plain HTTP on your home network, not HTTPS. A certificate Maru made
itself would make every phone show a full-page warning, and a real one is impossible for a home
address, so HTTP with a key is the honest choice. Someone who can read your Wi-Fi traffic could
copy a phone's key and press buttons; on a home network with a WPA2/WPA3 password that is not
easy. What protects you: nothing works without pairing; a code works once, for 5 minutes, and
burns after 10 wrong tries; one address may try 5 times in 5 minutes; requests must name this PC
by its address (other web pages and names are refused) and come from the remote's own page;
the key cookie cannot be read by scripts; and removing a phone ends its key at once.

## Screensaver and play stats

**Screensaver**: after 10 minutes without a press on a Maru page, the TV shows slow artwork from
your games and films with a small clock in a corner. Never during a game or a film. Any button
brings you back to exactly where you were. After 10 more minutes
it dims to protect the TV. Change the times, the dimmed brightness, or have it turn the TV off
in Settings (Controllers and remote, Screensaver and sleep); "Screensaver after" at 0 turns it off.

**Turning the TV on again**: after Power, then Turn off the TV (or the screensaver's TV off), press
any button on the controller, or switch it on if it switched itself off, and the TV wakes on the
PC's picture.

**Play stats**: Settings, then **Play stats** in the list under the settings pages: this week and this year,
your most played games, the films and episodes you watched, your longest sitting, and the hours
per month. **Your year** shows a few cards about the year; Left and Right move between them.
In December Maru mentions it once. Only what you play and watch through Maru counts.

## Updates

Maru looks for updates only where **Update source** says (the tray's Settings…, Updates): the installer from
GitHub sets it to Maru's GitHub page, and a copy you built yourself looks nowhere until you set it
(a folder on this PC, an https folder, or a GitHub project). The tray's **Check for updates**
shows "Update available" with **Install and restart**, or "Maru is up to date".

From the TV, Settings, Updates has the same **Install and restart**: Maru goes back to the desk,
installs the update and returns to the TV by itself, in about half a minute. Your settings, library and logs are not touched by an update.

**Get test versions early**, on the same page, also offers new versions before everyone gets them. They
are less tested, so something may not work. It is off unless you switch it on, and shows only while
updates come from GitHub. Switch it off and you keep the version you have until the next regular one
is out.

## Going back to the desk

Any of these puts the desk back exactly as it was:

- Menu, **Exit to desktop**, or B on Home.
- Turn the controller off, then use the keyboard or mouse. This works from 90 seconds after Maru
  opened on the TV, and not while a film is open, so a bumped mouse does not end it.
- Close the library (or quit the game and then the library).
- The tray's **Desk mode**, or Win+Alt+C.
- Buttons of your own on the controller, also in a game (Settings, Controllers and remote, Button combinations).

If Maru or the PC stopped while on the TV, Maru puts the desk back the next time it starts.

## When something goes wrong

**The desk did not come back.** Use the tray's **Desk mode**. If the tray is not there, open
PowerShell and run:

```powershell
& "$env:LOCALAPPDATA\MaruApp\current\maru-agent.exe" fixdesk --live
```

It puts the screens, sound, HDR and windows back from what was saved before couch mode.

**The TV does not wake or switch input.** Check the TV is on the same network, then choose **Set up again** in
Settings and check its address. Network standby must be on in the TV's
settings. On an LG, turn on "Turn on via Wi-Fi" or "Wake on LAN" so the PC can wake it, and if
the TV forgot Maru (after a reset), choose **Pair again** in setup's TV step.

**"Can you see this?"** The first time Maru uses a TV it asks this for 20 seconds. Press A (or Enter). If
nobody answers, the desk comes back by itself, and Maru asks again next time. Switch it off in
Settings, Picture and TV, **Screens**.

**A projector or TV that takes long to start.** Settings, Picture and TV, Screens, **Wait for a slow TV**
gives it up to 2 minutes more before Maru goes back to the desk.

**Desktop icons are in the wrong place.** Maru remembers the icons and the mouse pointer before the TV and puts
them back after it (Settings, Picture and TV, **Windows and icons**). Windows places the icons itself
when "Auto arrange icons" is on, and Maru then leaves them alone.

**The TV goes black or freezes when a game starts.** Some TVs do this when a game without HDR
starts on a TV in HDR. Turn on Settings, Picture and TV, More options, **Auto HDR on the TV**: Maru then turns on
Windows' Auto HDR while you are on the TV, and puts your own setting back at the desk. Games without
HDR are then shown in HDR, so their colours can look a little different.

**Controller battery.** Home shows each wireless pad's battery in the top right corner, the
quick menu and Settings › Controllers and remote list every pad with its player number, and a pad
running low says so once. Xbox, PlayStation (DualSense, DualShock 4) and Switch Pro pads are
recognised, and the button icons follow the pad you last pressed; on a Switch pad the bottom
button (B) selects, as A does on an Xbox pad. `maru-agent check pads` lists them (read only).

**The controller does nothing.** While the keyboard or mouse was used in the last 20 seconds, Maru
ignores a controller that is switched on, so it never takes your desk away while you work. Hold
View + Menu (the two small buttons in the middle; Create + Options on PlayStation, − and + on
Switch) for 2 seconds, and Maru opens anyway. Setup must be done (the tray offers **Set up Maru…**
until it is). If the tray says "controller watching stopped", quit Maru and start it again from the Start
menu.

**A film will not play.** Choose Install video player when asked, or put `libmpv-2.dll` in
`%LOCALAPPDATA%\Maru\mpv`.

**Something else.** Settings, **Send logs** (also on every error screen) makes a zip on your
Desktop with the logs, your settings and what Maru saw, with the TV's address hidden. Then choose
**Report a problem** beside it (also under Help in the tray icon's menu): it opens a new report on
Maru's GitHub page, on your phone if you are at the TV. Say what happened and when, and attach the
zip if you are happy to share it; anyone can read the report. Nothing is sent until you submit it.

## Where things are

| What | Where |
|---|---|
| Programs | `%LOCALAPPDATA%\MaruApp\current` (`Maru.exe`, `maru-agent.exe`) |
| Settings | `%LOCALAPPDATA%\Maru\settings.json` |
| Logs | `%LOCALAPPDATA%\Maru\logs\maru-YYYYMMDD.log` (the tray's Help > Open logs) |
| Loading screen log | `%LOCALAPPDATA%\Maru\curtain.log` |
| Library | `%LOCALAPPDATA%\Maru\library.db`, `media.db`, `artwork` |
| Video player | `%LOCALAPPDATA%\Maru\mpv\libmpv-2.dll` |
| Licences | `LICENSE.txt`, `THIRD-PARTY-NOTICES.md` and `licenses` beside the programs |

## Uninstalling

Settings > Apps > Maru > Uninstall. It removes the programs, the Start menu entry and start with
Windows. **Your settings, library, artwork, logs and the TV's pairing key are kept** in
`%LOCALAPPDATA%\Maru`, so a reinstall picks up where you left off and the TV does not ask again.

To remove everything, either turn on Settings, Controllers and remote, More options, **Delete my library and settings when
Maru is uninstalled** before uninstalling (the uninstaller then deletes only that folder and
writes its log to `%TEMP%\maru-uninstall`), or delete `%LOCALAPPDATA%\Maru` by hand afterwards.
