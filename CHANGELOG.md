# Changes

## 1.0.5-beta.10: test version, small fixes on the couch

This is a **test version**: it is out early and has not been tried on many TVs yet. Prefer the
steadier one? Take [the latest regular version](https://github.com/Koreyun/Maru/releases/latest).

**Not tried on a TV yet:** what is new since the last test version passed Maru's own tests, but
nobody has used it on a real TV yet.

**New since the last test version**

- **The TV's picture stays on while you are on the TV.** Windows turns screens off after a few minutes
  without a press, also in a paused app on the TV, and some TVs did not come back from that. Maru now
  holds that off until you are back at the desk. A paused app therefore stays on the screen; if you
  prefer the old way, switch off Settings, Picture and TV, More options, **Keep the TV's signal on**.
- **No more dark screens when Windows refuses the TV.** Maru went on as if the TV were there, with
  nothing on any screen. It now puts your desk back.

**New in 1.0.5**

- **Your desk's sound comes back right away.** With a monitor of the same make as your TV, Maru could take
  the monitor's own sound for the TV's. Leaving the TV then waited 10 seconds for an older sound device,
  and left the choice to Windows.
- **Leaving the TV no longer gets stuck on another program.** If a program on your desk had stopped
  responding, Maru waited for it without end while putting your windows back, with its loading screen
  over the desk. It now passes over that program's window and puts everything else back.
- **The game behind the menu looks as bright as the game.** With HDR on, the picture behind the menu was
  far too bright.
- **Closing the menu no longer presses a button in the game.** The B that closed the menu also reached
  the game or the app under it.
- **The controller always moves the menu over a game that minimises itself.** Sometimes Windows brought
  another open program forward, and the menu showed but did not react.
- **Every button on Home and Watch can be reached.** Below the first shelf, Up went past Play, Details and
  "+" to the shelf before. Up now goes to the buttons for the cover you are on, and Up again to the
  shelf before. LT still goes straight from shelf to shelf.
- **The menu opens over the game itself.** Some full-screen games minimise themselves as soon as the menu
  opens. What the game was showing now stays behind the menu, and closing it brings the game back.
  Games that stay on screen are still live behind it. Whether a game pauses meanwhile is up to the game.
- **YouTube listens again after the menu closes.** Closing the quick menu left YouTube ignoring the
  controller, because Microsoft Edge went on telling it that it was hidden.
- **No Edge message over Netflix, Disney+ and other apps.** Edge signed itself in with your Windows
  account inside each app, synced your browsing data there and put a message on top that a controller
  could not close. New apps now stay signed out of Edge, and ones it had signed in no longer sync. Your
  sign-in to the app itself is kept.
- **More under Options in Continue watching.** An episode has **Go to show** for its seasons and
  episodes, Play from start, Mark as watched and Remove from Continue. Films can be removed there too,
  and what you remove on Home is gone from Watch as well, until you play it again.
- **Small words over a film are all there.** The age rating in the player's Info could be an empty box
  with a few specks in it. The rating and the other small words in the player's menus now show whole.
- **One menu, everywhere.** The bar at the foot of the screen now does everything. Tap Menu or View in
  Maru, also in a film; hold View + Menu together in a game, YouTube, Netflix or any other app. It is the
  same menu each time: **Go to** in Maru, **Back to Maru** over an app, then volume, sound, power and Exit
  to desktop. Holding the buttons in an app no longer throws you out of it.
- **Desktop icons and the mouse pointer come back too.** After the TV they are where you left them, like
  your windows.
- **"Can you see this?"** The first time Maru uses a new TV it asks. Press A. If nobody answers in 20
  seconds, your desk comes back by itself.
- **Your own buttons.** Settings, Controllers and remote, Button combinations: choose what starts
  Maru, what opens the quick menu, and what goes straight back to the desktop, even in a game. The Xbox
  button (PS or Home) can do it alone. Nothing changes unless you change it.
- **More time for slow projectors.** Settings, Picture and TV, Screens: up to 2 minutes.
- **Links and actions.** `maru://start`, `maru://desk` and `maru://toggle` for a Stream Deck or a
  shortcut, and a web address or script to run as Maru opens on the TV and as you exit. Off until you set them.
- **Get test versions early.** A new switch in Settings, Updates. On: Maru offers versions like this
  one as soon as they are out. Off, as it comes: only the regular ones.
- **Tabs open at once.** Maru gets the other tabs ready while nobody is pressing anything, so there
  is no short wait on LB and RB, even when you press them quickly.
- **B is quicker too.** The page you came from is still there, as you left it.
- **A game, film or show you rest on is ready before you press A.** Nothing is prepared while you
  move along the covers, or while a game runs.
- Preparing pages takes some memory while Maru is open. It is freed while a game runs.
- **No "To exit full screen" message.** Netflix, YouTube and the other apps open without Edge's note
  about the keyboard. You stay signed in.
- **YouTube's "This device no longer fully supports YouTube" is left out** of its home screen. It is only
  the message that goes: Maru still opens YouTube the same way.
- **Clearer music on every speaker.** YouTube, Spotify and stereo films could sound watery and low
  quality when spread over the surround speakers. The front now plays the song whole, with only voices
  moved to the centre, and the room sound is added around you more gently.
- **Hold View + Menu to start.** Maru ignores a controller switched on within 20 seconds of using the
  keyboard or mouse. Now hold those two buttons for 2 seconds and it opens on the TV anyway.
- **PlayStation and Switch Pro controllers can start Maru**, by switching them on or with those two buttons
  (Create + Options, or − and +), and open the quick menu over a game. Before, only Xbox
  controllers could. This has not been tried with a real one yet.
- **Auto HDR on the TV is a normal setting**, in Settings, Picture and TV, More options, and off for new installs. Turn it on
  if your TV goes black or freezes when a game starts. If you already have Maru, it stays on until you
  turn it off.
- **The Music tab is optional.** Turn it on in Settings, Sound. If you have used Spotify in Maru, it
  stays.
- **A smaller log.** After YouTube, Maru could write the same line about Edge's sound every five
  seconds. It now says it once.

**Worth trying**

- Open the quick menu over YouTube and close it with B. Does the controller still work in YouTube?
- Press Options on something in Continue watching, then try Go to show or Remove from Continue.
- Open the player's Info during a film or an episode. Can you read the age rating?
- Go to the TV and back: are the desktop icons where they were?
- Choose the Xbox button in Button combinations. Does one press open Maru? This depends on the
  controller and has not been tried with every kind.
- LB and RB between the tabs, slowly and quickly, and B back from a page.
- Rest on a cover for a moment, then press A.
- Open the quick menu over YouTube, Netflix and a game, then choose Back to Maru, or B to stay.
- Open YouTube: is the message at the top of its home screen gone, and does everything else work?
- Use the keyboard, switch the controller on straight away, then hold View + Menu.
- Have a PlayStation or Switch Pro controller? Start Maru with it.
- Play a game or a film and come back: everything should be where you left it.

Something off? Choose **Report a problem** in Maru's Settings.

**To get it**, download `MaruApp-win-Setup.exe` below and run it over the Maru you have. Your settings
stay as they are. Then switch on **Get test versions early** to be offered the next ones.

The installer is not signed yet, so Windows may say "Windows protected your PC": choose
**More info**, then **Run anyway**.

## 1.0.4: faster Films and Shows

- **Films and Shows are much quicker with a large library.** They open without freezing, and posters
  already on your PC are there while you scroll.
- **Posters are fetched ahead of time**, while Maru is open and nobody is pressing anything. It never
  does this during a film or a game. The first time, give it a few minutes.
- **Changing the sort or a filter keeps you in the list**, at its start, instead of jumping back to
  Up next.
- **Back from a film returns to that film in the list**, even when your library changed meanwhile.
- **Send logs** no longer opens a Windows folder over Maru on the TV. At your desk it opens the
  folder with the file selected.
- **Plex no longer updates its list during a film or a game.** It waits for a quiet moment, at most
  once an hour, so changes made in another Plex app can take an hour or more to show in Maru.
- Maru now writes down when a film loses frames, which helps when you report a film that stutters.

Already have Maru? Choose Check for updates. Your settings stay as they are.

The installer is not signed yet, so Windows may say "Windows protected your PC": choose
**More info**, then **Run anyway**.

## 1.0.3: a new look, and films and shows a few presses away

- **Every screen is redesigned.** Covers stand on a lit floor, white marks only what you have
  selected, and Home shows one shelf at a time so the picture behind it has room.
- **Watch has three places** in a line at the top: **Up next**, **Films** and **Shows**. Up next is
  what you are watching, your watchlist, what was added lately and new episodes. Films and Shows
  open the whole list straight away.
- **Sort and filter at the top of the list**: genre and unwatched, and for films also under 2 hours,
  decade and film series. Combine them as you like; Maru remembers your choice for each list.
- **Settings is a quiet list**, with the explanation of the selected line under it.
- **Search** has larger letters as you type and its filters beside the keyboard.
- **The player's menu** is a row of cards above the progress bar.
- Plainer words in the user guide and in Maru itself.

Already have Maru? Choose Check for updates. Your settings stay as they are.

The installer is not signed yet, so Windows may say "Windows protected your PC": choose
**More info**, then **Run anyway**.

## 1.0.2: fixes and clearer words

- **Maru says exactly when it switches.** Switch the controller on to go to the TV. Choose Exit to
  desktop to come back, or switch the controller off and use the keyboard or mouse. Setup, the user
  guide and the front page now say the same thing.
- **Setup keeps the right desk screens** if you first pick the wrong screen as the TV and then
  correct it. **Check again** no longer moves the cursor.
- **Easier to read:** song names in Music and the last help line in Settings are no longer dimmed.
  With Larger text, long titles are no longer cut off and setup's last page opens at the top.
- **Maru works when it runs as administrator**, as on a PC with User Account Control switched off. Its
  two parts could not reach each other there.
- **The tests are public**, and GitHub runs them on every change.
- New pictures on the front page, and a plainer guide to installing.

The installer is not signed yet, so Windows may say "Windows protected your PC": choose
**More info**, then **Run anyway**.

## 1.0.1: an easier first start

- **Setup opens by itself** after installing, instead of waiting behind a small notification.
- **The likely answers are already ticked**: the TV, what kind of TV it is and its sound. Questions
  with only one possible answer are skipped, and plainer words explain the rest.
- **It ends with how to begin**: how to start Maru on the TV the first time, and how to get back to
  your desk.
- **One-time hints** the first time you open Home, Games and Watch show the buttons worth knowing,
  such as the ones that switch tabs and open the quick menu.
- **Report a problem** in Settings and in the menu of the icon by the clock opens a new report on
  GitHub, with only your Maru and Windows versions filled in. You read it and send it yourself.

Already have Maru? Choose Check for updates. Your settings stay as they are.

The installer is not signed yet, so Windows may say "Windows protected your PC": choose
**More info**, then **Run anyway**.

## 1.0.0: the first public release

Maru turns a Windows gaming PC into a console and media centre on the living-room TV, without
giving up the desk. Pick up the controller and the TV wakes, switches to the PC and opens your
games, films and shows. Put it down and the desk comes back exactly as you left it.

What is in this first release:

- **Couch mode from the controller.** The picture and the sound move to the TV, and the TV wakes
  and switches to the PC's input: Android TV and Google TV, and LG webOS TVs (new). Your screens,
  window positions, sound device, HDR and window animations come back exactly as they were, also
  after a crash or a power cut.
- **Games.** Steam, Epic, GOG, Xbox and game folders in one library with artwork, play time,
  favourites, collections, search, play stats and Steam achievements.
- **Films and shows.** Your folders and your Plex server, with resume (synced with Plex), the next
  episode, IMDb scores, subtitles and chapters, played by mpv. YouTube opens its TV screens, and
  Netflix, Disney+, Prime Video and others open full screen.
- **Music.** Spotify (Premium) on its own tab: playlists, albums, search and what is playing. New in
  this release, so please report anything odd.
- **The room.** The TV's volume from the controller, the TV's refresh rate matched to a film or
  game if you want it, and an optional, experimental router that turns a soundbar and a
  pair of speakers into surround sound, with stereo films, YouTube and Spotify spread like an AV receiver would.
- **Made for a controller.** A quick menu, profiles, themes, larger text and high contrast, a
  screensaver and a phone remote. Xbox, PlayStation and Switch Pro controllers.
- **Updates.** Maru checks this page for new versions. Install one at the desk or from the TV:
  Maru steps back to the desk, updates and returns.
- **Start with Windows**, if you switch it on in setup, so the controller works right after a restart.

Before you start, see [What you need](https://github.com/Koreyun/Maru#what-you-need). Nothing else is needed to move
the picture to the TV; for an Android TV, setup offers to download Google's free Platform-Tools.
Maru works without any account: game artwork comes from the Steam store and scores from IMDb. For
film and show details, posters and subtitles, add your own free keys
([how](https://github.com/Koreyun/Maru/blob/main/docs/ONLINE-KEYS.md)).

The installer is not signed yet, so Windows may say "Windows protected your PC": choose
**More info**, then **Run anyway**.
