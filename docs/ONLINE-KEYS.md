# Adding online keys

Maru works without any of these. Game artwork, genres and descriptions come from the Steam store
with no key at all. Each key below adds something extra, is free, and takes a few minutes to get.
You only need the ones you want.

| Key | What it adds |
|---|---|
| [TMDB](#tmdb-film-and-show-details) | Titles, posters, backdrops, cast and descriptions for your films and shows |
| [SteamGridDB](#steamgriddb-game-artwork) | Covers, banners and logos for games the Steam store has no art for |
| [IGDB](#igdb-game-details) | Descriptions, developers, release dates and age ratings for games outside Steam |
| [OpenSubtitles](#opensubtitles-subtitles) | Subtitles you can search for and download from the player |
| [Steam Web API](#steam-web-api-games-you-own-but-have-not-installed) | Your Steam games that are not installed, so you can install them from the couch |
| [Spotify](#spotify-the-music-tab) | The Music tab: your playlists, albums and search, with a Premium account |

Your keys stay on your PC. Maru keeps them encrypted for your Windows account in
`%LOCALAPPDATA%\Maru\keys.dat`. They are never written to the settings file or the logs, and
**Send logs** leaves them out.

## Where to type a key

It is easiest at the desk, where you can paste:

1. Click Maru's icon by the clock and choose **Open Maru**.
2. Go to **Settings**, then **Online artwork** in the list under the settings pages.
3. Choose the key's row, paste the key (Ctrl+V) and confirm.
4. Choose **Test** under it. Maru sends one small request to check the key works.

You can also do this from the couch: the on-screen keyboard opens when you choose a row.

## TMDB: film and show details

1. Make a free account at [themoviedb.org](https://www.themoviedb.org/signup) and confirm the
   email it sends you.
2. Open your account **Settings**, then **API** in the menu on the left.
3. Request a key and choose **Developer**. Describe your use as personal, for example "Maru on
   my home PC". Fill in the short form.
4. Copy the **API Key** (the shorter one). The longer "Read Access Token" is not needed.
5. In Maru: Settings, Online artwork, **TMDB key**.

Your films and shows are looked up again the next time Maru scans your folders.

Maru uses the TMDB API but is not endorsed or certified by TMDB.

## SteamGridDB: game artwork

1. Sign in at [steamgriddb.com](https://www.steamgriddb.com/) (with your Steam account, for
   example).
2. Open your profile's **Preferences**, then the **API** tab, and generate a key.
3. In Maru: Settings, Online artwork, **SteamGridDB key**.

## IGDB: game details

IGDB is run by Twitch, so its key is made in Twitch's developer console. It needs two values: a
client ID and a client secret.

1. Sign in at [dev.twitch.tv/console](https://dev.twitch.tv/console) with a Twitch account. Twitch
   asks you to turn on two-factor authentication first if it is off.
2. Choose **Applications**, then **Register Your Application**.
3. Give it any name (for example "Maru on my PC"), set the OAuth Redirect URL to
   `http://localhost`, choose the category **Application Integration** and the client type
   **Confidential**, then **Create**.
4. Choose **Manage** on the new application. Copy the **Client ID**, then choose **New Secret** and
   copy the **Client Secret** straight away (Twitch shows it only once).
5. In Maru: Settings, Online artwork, **IGDB client id** and **IGDB client secret**.

## OpenSubtitles: subtitles

1. Make a free account at [opensubtitles.com](https://www.opensubtitles.com/).
2. Open your profile, then **API consumers**, and create a new consumer with any name. Its **API
   key** is shown there.
3. In Maru: Settings, Online artwork, **OpenSubtitles key**.

Then choose **Find subtitles** on a film or episode (X), or in the player's Subtitles tab. With a
free key you can download a few subtitles a day; Maru shows how many are left.

## Steam Web API: games you own but have not installed

1. Sign in at [steamcommunity.com/dev/apikey](https://steamcommunity.com/dev/apikey). Steam asks
   for a domain name; any name works, for example `localhost`.
2. Copy the key it shows.
3. At the desk, open Maru's **Settings** window from the tray icon, go to the Steam library part
   and paste the key there.

## Spotify: the Music tab

Music needs Spotify **Premium**, Spotify's own app on this PC, and a client ID of your own.
Spotify lets a small app like Maru have only a handful of users, so everyone makes their own.
A client ID is not a password: you sign in on Spotify's site, and Maru never sees your password.

1. Sign in at [developer.spotify.com/dashboard](https://developer.spotify.com/dashboard) and choose
   **Create app**. Any name will do.
2. As the redirect URI, add `http://127.0.0.1:8888/callback`, and tick **Web API**. Save.
3. Copy the **Client ID** from the app's settings. You do not need the client secret.
4. At the desk, in Maru: Settings, **Spotify**, and paste the client ID.
5. Choose **Open the browser**, sign in and choose **Agree**.
6. Open Spotify's own app once and sign in with the same account. Maru plays through it.

Spotify ends a sign-in after about six months. Music then asks you to sign in again.

## If a key stops working

Choose **Test** under it. If the service refuses it, make a new key on the service's site and
replace the old one. **Clear** removes a key from this PC.
