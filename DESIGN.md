---
name: Maru design
status: chosen by Noah 2026-12-15 ("D3 Floor, lamplight"); being built
---

# Maru design

This file sits above docs/DESIGN-SYSTEM.md. That doc keeps the measured rules (sizes, focus
navigation, motion timings, sound, the TV checklist and their tests). This one says what Maru
looks like and why. Where the two disagree on look, this file wins, and DESIGN-SYSTEM.md is
updated to match.

Mockups Noah approved: `docs/design/mockups/` (d3-home-lamplight, d-games, d-details,
d-quick-menu, round3-compared). They are HTML renders at 1920 x 1080 design pixels, so their
numbers can be read straight off.

## 1. Context

- **Artifact:** a 10-foot TV shell (console launcher and media player), controller first, read
  from 3 m on a 65" OLED, plus a small desk settings window.
- **Audience:** Noah first, then anyone who downloads Maru from GitHub.
- **Primary action:** pick something and play it in two presses.
- **Positioning:** calm, personal, at home. Not a storefront, not gamer RGB.
- **Adjectives:** calm, warm, crafted, quiet, at home.
- **Essence:** lamplit wooden hall.
- **References:** tvOS (focus, restraint), the hanok maru (warm floor, light through hanji),
  a console's shelf of boxes. Transposed, never copied.

## 2. Aesthetic: "Floor, lamplight"

The game's own art fills the screen, graded down into warm ink. The library stands on a floor:
one line of wood across the screen, covers standing on it, and a warm pool of lamplight on the floor
under the cover that has focus. Words sit on the left over the art; the game's logo art is the
title. Nothing is boxed that does not need to be.

Rounds that were turned down, for the record: recolouring the current layout (Noah: "the
changes aren't big enough"), an editorial type list (E) and a centred cover stack (F).
Reflections on the floor (D1) and a wooden floor plane with seams (D2) were also turned down for
the quieter D3.

**Signature move: the floor and its lamp.** Every collection of things stands on a floor line,
and focus is a pool of warm light on that floor plus the cover rising (larger, outlined in
paper). The quick menu stands on the same floor along the bottom of the game. The small wood
sill (24 x 4, radius 2) under a focused pill or tab is the same lamp in miniature.

**The lamp lights the room.** A pool on the floor, a softer glow up the wall behind the cover, and
the floor's line bright where they meet (`Floor.LampHeight`, `LampReach`, `LampWall`).

**White means focus, and only focus.** Paper fill is the thing A acts on now. What is chosen but
not focused (a filter, a season, a tab) is wood-tinted or simply the brighter word.

## 3. Typography

| Role | Family | Notes |
|---|---|---|
| Everything | **Wanted Sans** (SIL OFL 1.1) | Shipped in `src/Couch.Shell/Assets/Fonts`, subset to Latin, punctuation and 마루 (about 80 KB a weight). Has `tnum`. |

Steps keep their sizes (24 / 29 / 32 / 48 / 64 / 96). Page titles (Games, Settings) are Title
or Headline in Bold with -3 % tracking. Hero titles are the game's logo art; without one, the
name in ExtraBold at Display with -4.5 % tracking. Meta lines are Body Regular, secondary,
joined with " · ". Shelf captions (the focused cover's name under the floor) are Caption-plus:
24 SemiBold, primary.

## 4. Colour

60 / 30 / 10: warm ink / paper text and the art / wood.

| Role | Token | Hex | OKLCH |
|---|---|---|---|
| bg | BgBase | `#0D0B09` | 0.15 0.006 65 |
| surface | BgRaised | `#191512` | 0.20 0.009 65 |
| overlay | BgOverlay | `#231E1A` | 0.24 0.010 65 |
| control | BgControl | `#2F2A26` | 0.29 0.011 65 |
| fg | TextPrimary | `#F5F1E9` | 0.96 0.012 85 |
| fg 2 / 3 / off | TextSecondary / Tertiary / Disabled | paper at 68 / 50 / 30 % | |
| focus fill | FocusFill | `#F5F1E9` | |
| text on focus | TextOnFocus | `#120F0C` | |
| accent | Accent (Wood) | `#D18D4E` | 0.70 0.115 62 |
| on accent | TextOnAccent | `#120F0C` (7:1) | |
| success | Success | `#66C7A0` | 0.76 0.11 165 |
| error | Error | `#EB664E` | 0.67 0.17 32 |

Accents offered: Wood (default), Blue, Celadon, Vermilion. Violet dropped. Themes: Ink (was
Dark, default) and Midnight (true black base, same warm text). Graphite and Hanji stay in code
for saved settings but are not promoted.

A chosen filter without focus is `ChosenRest`, paper tinted with wood; never white.

Unfocused buttons over art are paper at 12 % (`rgba(245,241,233,.12)`), not a solid grey slab.

## 5. Shape, space, shadow

- Radius: **10** for covers and cards on the floor, **16** for the dock's cards, **pill** for
  buttons and chips. Nothing else.
- Spacing scale unchanged. Covers on a floor sit 26 apart; groups of dock cards break with an
  extra 36.
- One shadow approach: soft elevation, only on what has focus (`0 24 50 #8C000000`) plus a
  contact shadow on the floor under a focused cover (an ellipse, black 65 %, blurred 10). No
  hairline edge on cards at rest; no edge and shadow together.

## 6. Screens

All numbers are design pixels on 1920 x 1080; safe area 96 left and right.

### Home (d3-home-lamplight)
- Backdrop: the focused game's **screenshot** (shot1..6, else hero, else blurred cover), full
  screen, `saturate .92 brightness .92`. Over it: a left gradient (ink 92 % at 0, 62 % at 30 %,
  0 at 62 %) and a bottom gradient (ink 100 % to 22 % height, 75 % at 40 %, 0 at 62 %). A top
  scrim 220 high (ink 72 % to 0) under the tabs.
- Top bar at y 58: tabs at x 96, 27 px, 42 apart; current tab SemiBold primary with the wood
  sill 14 below; others secondary. Right: controller battery as text ("Controller 80%",
  tertiary, 23) and the clock (primary SemiBold 26).
- Hero block at x 96, y 138: logo art 330 wide; meta line 22 below; buttons 28 below: Play
  (paper pill, ink text, play glyph), Details (paper 12 % pill), a round "+" (76 x 76).
- Shelf labels at y 490: "Continue" primary SemiBold 24, then the other shelves in tertiary,
  30 apart (LB/RB moves between them).
- Floor at y 948: 2 px of wood at 60 %, fading out at both ends. Covers stand on it, 2:3, 150 x 225
  at rest (opacity 0.72 while another has focus), focused 232 x 348 with a 2 px paper outline,
  the elevation shadow, the contact shadow and the lamp (section 2). The focused
  game's name sits 28 below the floor, under its cover.
- When focus moves along the shelf, the cover grows/shrinks with the FocusMove spring and the
  pool slides with it (transform only).

### Games (d-games)
- Title "Games" Headline Bold at y 136, count beside it ("41 installed", tertiary, tabular).
- Filter chips at y 236: 52 high pills, 24 padding; the active one paper with ink text, the
  others paper 10 % with secondary text.
- Shelves: a label (24 SemiBold secondary, count tertiary), then a floor line with covers
  176 x 264 standing on it, focused 196 x 294 with the same lamp as Home. Two shelves fit on
  screen; the page scrolls by shelf.

### Game details (d-details)
- Banner art (hero) across the top 720 high, graded like Home. Logo 460 wide at y 250, meta
  line, then Play (paper pill with the sill), Achievements, Mods and files (paper 12 %).
- A wood floor line at y 746 (wood 85 %, fading out at both ends). Under it the facts in a row,
  300 apart: label Caption tertiary, value 32 SemiBold tabular. Then the description, Body,
  secondary, at most 1300 wide.

### Quick menu (d-quick-menu)
- Over the running game: a bottom gradient 470 high (ink to 0). The game's name (48 Bold) and
  "9:42 PM · playing for 1 h 12 min" at y 688; at the right "B closes · View returns to game".
- A wood floor line at y 788. Under it a dock of cards, 176 high, radius 16, 14 apart: Volume
  (wide, 330, focused in the mock: paper with ink, big "45 %" tabular, wood progress), Sound
  (output name), Screenshot, Mouse mode, FPS counter (value On in wood), then a 36 gap and Quit
  game, Exit to desktop (vermilion icons), Power. Cards at rest are paper 7 %.
- Left/right moves along the dock; up/down on Volume changes it; the sill sits under the
  focused card. Hint line under the dock: "◀ ▶ volume · A mutes · ▼ more".
- Sub-pages (Sound, Power, surround sliders) open as a second row above the floor, same card
  look.

### Watch
Three places by name in one line under the tabs (`PlaceLine`, y 128, 60 high): Up next, Films and
Shows, with how many there are. The one you are in has the wood fill, the one with focus is paper.
Moving along the line changes the place at once; only what is under the line fades.
- **Up next** is Home's own layout with posters: Continue watching, Your watchlist, Recently added
  and New episodes, never more. The name and its buttons start at y 208 to leave the line its room.
  Up from a cover goes to its buttons on every shelf, and Up again to the shelf before (as on Home).
- **Films** and **Shows** are every one of them, on floors (below), with the sort and the filters
  right under the line. A new way to find something is a filter here, not another shelf in Up next.
- From the first shelf: Up, Up, Right is every film; Down from there is the sort. A on a place goes
  to its first cover. B in Films or Shows comes back to Up next.

### All games, films and shows
Covers on floors one under another, nine to a floor (`Floor.Grid`), filling the safe width. The one
with focus rises from the middle of its foot, so none steps aside, and its name stands under it.
The tabs and the clock stay on every one of these pages. Each floor says which part of the list it
holds, by the sort in use ("A to C", "2024 to 2019", "8.7 to 7.9").

### Film and show pages
- A film (`FilmDetailsPage`) is laid out as a game: picture, logo, year and genres, the story, Resume
  and Play from start, and "+" for its options. On the floor at y 746: left to watch (or its length),
  when it ends, IMDb, picture, sound; then its cast on one quiet line.
- A show (`ShowPage`): logo at y 290, the next episode's button, the seasons by name, then the
  season's episodes as 16:9 stills on the floor at y 892 (`Floor.Still`), each named under it. The
  episode with focus says its own facts and story where the show says its own.

### Search
What is typed is the page's title, in the largest type. The keyboard at the left with its filters
beside it, and what was found on Home's floor below.

### Settings
A quiet list: words and hairlines, no boxes. Groups at the left, rows in the middle, and the help
for the row with focus on the floor. Paper appears only under focus.

### Player menu
Over a film, at the foot, so the picture stays clear: tab names, one line of cards 140 high, and the
progress line under them as their floor. Subtitles stand above it while it is open. Left and Right go
along the cards, Up to the names, LB and RB change tab. A takes hold of Sync or Timing; Left and
Right then change it, between chevrons.

### Everything else
Setup, dialogs and the rest take the same tokens. Toggles: on = wood track with ink knob; off =
control track with paper knob.

## 7. Motion

Existing CouchMotion scales and springs stay. The lamp pool and cover growth use FocusMove.
Reduced motion: covers and pool jump, cross-fades only.

## 8. Iconography

Our own Icons.axaml, 2 px strokes at 24, round caps and joins. No change in this pass.

## 9. Imagery

Real game art only. Screenshots behind Home, hero banners on details, covers on floors. Text
over art always has the ink gradients above it.

## 10. Accessibility

AA gate unchanged and re-run (ThemeTests, TvStandardsTests). Focus is never colour alone: the
focused cover is larger and outlined; a focused pill turns paper. Targets 64+ px.

## 11. Slop audit

- Before (rc.52): Inter only face; system blue accent and toggles; Violet option; cold
  blue-grey; pure white text and focus; five radii; glass with edge plus shadow; identical grey
  bars at one spacing; identical 16:9 tile rows under a boxed hero.
- After (mockups): passes the checklist. Remaining risk to check in the build: the lamp pool
  must stay subtle (a coloured glow is only OK because it is the floor's light under focus),
  and covers without art need a designed fallback (ink card with the name).

## 12. Changelog

- 2026-12-15: three mockup rounds; Noah chose D3 "Floor, lamplight" plus the D Games, details
  and quick menu screens. Tokens and font committed (e3cbe1c).
- 2026-12-17: every screen brought in line (pictures in docs/screenshots/d3-polish). Button hints
  without a box on an ink foot; covers without art are ink cards with a wood mark (no hues); films
  and shows go to warm ink instead of the art's colour, with no bright band over the first row; one
  shadow only, on what floats or has focus; the sill has room under every pill; leftover pure
  white and cold black are paper and ink; a very bright picture is calmer on Home's right side and
  behind the clock.
- 2026-12-21: every screen on the floor. Watch, Settings, Search, all games, films and shows, the film
  and show pages and the player's menu got layouts of their own; a stronger lamp that also lights the
  wall; the floor is wood on every screen; white only on what has focus. Noah chose Watch 2a and
  Settings 3a from the mockups.
- 2026-12-21: Watch in three places, Up next, Films and Shows (Noah: too many shelves to go through,
  and the sorting too far away). Up next has four shelves; length, decade and series are filters.
- 2026-12-23: Up from a cover on Home and Up next goes to its buttons on every shelf (Noah: on a lower
  shelf Up went past them to the shelf before, so they could not be reached).
