# Third-party notices

Maru is free software: you can redistribute it and/or modify it under the terms of the GNU
General Public License as published by the Free Software Foundation, either version 3 of the
License, or (at your option) any later version. See [LICENSE](LICENSE) (shipped as
`LICENSE.txt`).

Maru includes, links to, or was informed by the components below. Each has its own licence;
nothing here changes those licences. This file ships next to `maru-agent.exe` in every
install, with the `licenses` folder beside it (scripts/package.ps1 copies both).

Format, for the About screen and the tests: every component is a level-2 heading (`## `)
in one of the sections marked by a level-1 heading (`# `). Under each heading the first lines
are `- Key: value` fields, always in this order where they apply: `Version`, `Packages` (the
exact NuGet package ids this heading covers), `Licence` (an SPDX id), `Source`, `Copyright`,
`Used for`. Free text may follow the fields. The full text of every licence named here is in
"Licence texts" at the end, or, where a component carries a long notices file of its own, in
the `licenses` folder named under it.

`NoticesCoverPackagesTests` reads every package that Maru.exe, maru-agent.exe and the libraries
they are built from restore (`obj/project.assets.json`, direct and transitive) and fails when one
is not named here with its version. So a new or upgraded package cannot ship unlisted: add it
here in the same commit.

# Programs and libraries shipped with Maru

## .NET runtime
- Version: 10.0.15
- Licence: MIT
- Source: https://github.com/dotnet/runtime
- Copyright: Copyright (c) .NET Foundation and Contributors
- Used for: both programs are self-contained, so the .NET and Windows Desktop runtimes ship with them.

The runtime contains third-party code with its own notices, shipped in full as
`licenses\dotnet-runtime-THIRD-PARTY-NOTICES.txt` (the runtime pack's own file).

## Avalonia
- Version: 12.1.6
- Packages: Avalonia, Avalonia.Desktop, Avalonia.Win32, Avalonia.Skia, Avalonia.HarfBuzz, Avalonia.Themes.Fluent, Avalonia.Fonts.Inter, Avalonia.Remote.Protocol, Avalonia.Native, Avalonia.X11, Avalonia.FreeDesktop, Avalonia.FreeDesktop.AtSpi
- Licence: MIT
- Source: https://github.com/AvaloniaUI/Avalonia
- Copyright: Copyright (c) The AvaloniaUI Project
- Used for: the full-screen interface (Maru.exe). Avalonia.Native, Avalonia.X11, Avalonia.FreeDesktop and Avalonia.FreeDesktop.AtSpi come with Avalonia.Desktop and are not used on Windows.

## ANGLE
- Version: 2.1.27548.20260419
- Packages: Avalonia.Angle.Windows.Natives
- Licence: BSD-3-Clause
- Source: https://chromium.googlesource.com/angle/angle
- Copyright: Copyright 2018 The ANGLE Project Authors
- Used for: OpenGL ES on Direct3D for the interface's drawing.

## SkiaSharp and Skia
- Version: 3.119.4
- Packages: SkiaSharp, SkiaSharp.NativeAssets.Win32, SkiaSharp.NativeAssets.Linux, SkiaSharp.NativeAssets.macOS, SkiaSharp.NativeAssets.WebAssembly
- Licence: MIT (SkiaSharp); BSD-3-Clause (Skia)
- Source: https://github.com/mono/SkiaSharp
- Copyright: Copyright (c) 2015-2016 Xamarin, Inc.; Copyright (c) 2017-2018 Microsoft Corporation; Copyright (c) 2011 Google Inc.
- Used for: 2D drawing under Avalonia. Only the Win32 native assets reach the installer; the Linux, macOS and WebAssembly packages carry no Windows files.

The native library (libSkiaSharp.dll) contains Skia and the libraries Skia uses (libpng,
libjpeg-turbo, libwebp, FreeType, expat, ICU, zlib and others), each with its own notice. They
ship in full as `licenses\SkiaSharp-HarfBuzzSharp-native-THIRD-PARTY-NOTICES.txt` (the native
asset package's own file).

## HarfBuzzSharp and HarfBuzz
- Version: 8.3.1.3
- Packages: HarfBuzzSharp, HarfBuzzSharp.NativeAssets.Win32, HarfBuzzSharp.NativeAssets.Linux, HarfBuzzSharp.NativeAssets.macOS, HarfBuzzSharp.NativeAssets.WebAssembly
- Licence: MIT (HarfBuzzSharp); MIT-Modern-Variant, HarfBuzz's "Old MIT" (HarfBuzz)
- Source: https://github.com/mono/SkiaSharp (HarfBuzzSharp), https://github.com/harfbuzz/harfbuzz
- Copyright: Copyright (c) 2015-2016 Xamarin, Inc.; Copyright (c) 2017-2018 Microsoft Corporation; Copyright © 2010-2012 Google, Inc. and the other HarfBuzz authors (listed with the licence text below)
- Used for: text shaping under Avalonia.

## MicroCom.Runtime
- Version: 0.11.6
- Licence: MIT
- Source: https://github.com/kekekeks/MicroCom
- Copyright: Copyright 2021 Nikita Tsukanov
- Used for: COM interop inside Avalonia.

## Tmds.DBus.Protocol
- Version: 0.94.1
- Licence: MIT
- Source: https://github.com/tmds/Tmds.DBus
- Copyright: Copyright (c) Tom Deseyn
- Used for: comes with Avalonia's Linux support; not used on Windows.

## QRCoder
- Version: 1.8.1
- Licence: MIT
- Source: https://github.com/Shane32/QRCoder
- Copyright: Copyright (c) 2013-2025 Raffael Herrmann; Copyright (c) 2024-2025 Shane Krueger
- Used for: the QR codes on a game's "Open on your phone" (its store page, PCGamingWiki, HowLongToBeat), made on the PC; only its encoder is used, none of its image renderers.

## System.Drawing.Common
- Version: 6.0.0 (Microsoft.Win32.SystemEvents 6.0.0)
- Packages: System.Drawing.Common, Microsoft.Win32.SystemEvents
- Licence: MIT
- Source: https://github.com/dotnet/runtime
- Copyright: Copyright (c) .NET Foundation and Contributors
- Used for: comes with QRCoder (its image renderers need it); Maru draws the codes itself and does not call it. Their third-party notices are the runtime's (`licenses\dotnet-runtime-THIRD-PARTY-NOTICES.txt`).

## Microsoft.Data.Sqlite
- Version: 10.0.15
- Packages: Microsoft.Data.Sqlite, Microsoft.Data.Sqlite.Core
- Licence: MIT
- Source: https://github.com/dotnet/efcore
- Copyright: Copyright (c) .NET Foundation and Contributors
- Used for: the game and media libraries (library.db, media.db).

## SQLitePCLRaw
- Version: 2.1.13
- Packages: SQLitePCLRaw.bundle_e_sqlite3, SQLitePCLRaw.core, SQLitePCLRaw.provider.e_sqlite3, SQLitePCLRaw.lib.e_sqlite3
- Licence: Apache-2.0
- Source: https://github.com/ericsink/SQLitePCL.raw
- Copyright: Copyright 2014-2024 SourceGear, LLC
- Used for: the bridge to SQLite.

## SQLite (e_sqlite3.dll)
- Version: the build inside SQLitePCLRaw.lib.e_sqlite3 2.1.13
- Licence: blessing
- Source: https://www.sqlite.org/copyright.html
- Copyright: none; SQLite is in the public domain.
- Used for: the database engine.

## Microsoft.Extensions.Configuration
- Version: 10.0.15 (Logging.Abstractions and DependencyInjection.Abstractions 8.0.0)
- Packages: Microsoft.Extensions.Configuration, Microsoft.Extensions.Configuration.Abstractions, Microsoft.Extensions.Configuration.FileExtensions, Microsoft.Extensions.Configuration.Json, Microsoft.Extensions.Configuration.UserSecrets, Microsoft.Extensions.FileProviders.Abstractions, Microsoft.Extensions.FileProviders.Physical, Microsoft.Extensions.FileSystemGlobbing, Microsoft.Extensions.Primitives, Microsoft.Extensions.Logging.Abstractions, Microsoft.Extensions.DependencyInjection.Abstractions
- Licence: MIT
- Source: https://github.com/dotnet/runtime
- Copyright: Copyright (c) .NET Foundation and Contributors
- Used for: reading the artwork and TMDB keys from user secrets. Their third-party notices are the runtime's (`licenses\dotnet-runtime-THIRD-PARTY-NOTICES.txt`).

## System.Security.Cryptography.ProtectedData
- Version: 10.0.15
- Licence: MIT
- Source: https://github.com/dotnet/runtime
- Copyright: Copyright (c) .NET Foundation and Contributors
- Used for: encrypting the API key store (keys.dat) with Windows DPAPI for the current user.

## System.Speech
- Version: 10.0.15
- Licence: MIT
- Source: https://github.com/dotnet/runtime
- Copyright: Copyright (c) .NET Foundation and Contributors
- Used for: the Speaker sync page's spoken line, said by one of Windows' own voices (docs/SURROUND.md).

## NAudio
- Version: 3.3.0
- Packages: NAudio.Wasapi, NAudio.Core
- Licence: MIT
- Source: https://github.com/naudio/NAudio
- Copyright: Copyright (c) Mark Heath
- Used for: the experimental surround router's WASAPI loopback capture and playback (docs/SURROUND.md).

## ONNX Runtime
- Version: 1.32.0
- Packages: Microsoft.ML.OnnxRuntime, Microsoft.ML.OnnxRuntime.Managed
- Licence: MIT
- Source: https://github.com/microsoft/onnxruntime
- Copyright: Copyright (c) Microsoft Corporation
- Used for: running the AI voice split's model on the processor (Upmix style, AI voice split).

## DeepFilterNet (model weights and the torchDF streaming port)
- Version: DeepFilterNet3 weights; torchDF from grazder/DeepFilterNet, torchDF-changes, 1097015
- Licence: MIT or Apache-2.0, at your option (used under MIT)
- Source: https://github.com/Rikorose/DeepFilterNet, https://github.com/grazder/DeepFilterNet
- Copyright: Copyright (c) 2021 Hendrik Schröter
- Used for: models\voice-split.onnx, the AI voice split's model, made from these weights by tools/voice-split/make-model.py (its README says how).

## System.Numerics.Tensors
- Version: 9.0.0
- Licence: MIT
- Source: https://github.com/dotnet/runtime
- Copyright: Copyright (c) .NET Foundation and Contributors
- Used for: NAudio.Core's vector arithmetic (a dependency of NAudio, above).

## Microsoft.IO.RecyclableMemoryStream
- Version: 3.0.1
- Licence: MIT
- Source: https://github.com/microsoft/Microsoft.IO.RecyclableMemoryStream
- Copyright: Copyright (c) Microsoft Corporation
- Used for: comes with Velopack.

## Serilog
- Version: 4.4.0 (Serilog.Sinks.File 7.0.0)
- Packages: Serilog, Serilog.Sinks.File
- Licence: Apache-2.0
- Source: https://github.com/serilog/serilog, https://github.com/serilog/serilog-sinks-file
- Copyright: Copyright (c) Serilog Contributors
- Used for: the logs in %LOCALAPPDATA%\Maru\logs.

## Velopack
- Version: 1.2.161
- Licence: MIT
- Source: https://github.com/velopack/velopack
- Copyright: Copyright (c) Velopack Ltd.
- Used for: the installer, the uninstaller and updates: the Velopack library inside maru-agent.exe, and `Update.exe` beside the install folder (see the next heading).

## Velopack Update.exe and Setup.exe
- Version: 1.2.161 (from the vpk tool of the same version)
- Licence: MIT
- Source: https://github.com/velopack/velopack (the Rust programs under src/bins)
- Copyright: Copyright (c) Velopack Ltd.
- Used for: `Setup.exe` installs Maru; `Update.exe`, kept in %LOCALAPPDATA%\MaruApp, applies updates and uninstalls.

Both are Rust programs that build in Rust crates from crates.io, each under the MIT licence,
the Apache-2.0 licence, or either (the exact list and versions are in Velopack's `Cargo.lock` at
the tag of this version). Both licence texts are below under "Licence texts". The vpk package's
own vendor notice (`vendor/THIRD_PARTY_NOTICES.md`) covers only tools used while building the
installer (signtool, zstd, WiX), none of which is shipped.

## Wanted Sans (typeface)
- Licence: OFL-1.1
- Source: https://github.com/wanteddev/wanted-sans
- Copyright: Copyright 2024 The Wanted Sans Project Authors (https://github.com/wanteddev/wanted-sans)
- Used for: every word on Maru's screens, and the two Hangul characters of its name (마루). The copies in Maru.exe are cut down to Latin letters, punctuation and those two characters. The licence ships as `licenses\WantedSans-OFL.txt`.

## Inter (typeface)
- Version: the copy inside Avalonia.Fonts.Inter 12.1.6
- Licence: OFL-1.1
- Source: https://github.com/rsms/inter
- Copyright: Copyright (c) 2016 The Inter Project Authors (https://github.com/rsms/inter)
- Used for: subtitles and the loading screen. The font is embedded in Avalonia.Fonts.Inter.dll; the package itself is MIT. The SIL Open Font License 1.1 is below under "Licence texts" and ships as `licenses\Inter-OFL-1.1.txt`.

Not shipped, used from Windows: the two Hangul characters on the loading screen (마루) are drawn in Malgun Gothic, the Korean system font of Windows 10 and 11 (Microsoft), because Inter has no Hangul. Maru never bundles, copies or redistributes it; it asks Windows for the font by name at run time and leaves the Hangul out if it is missing, so there is no licence to carry here.

## mpv and libmpv
- Version: the build "Install video player" downloads (shinchiro's mpv-winbuild-cmake release 20261111, mpv git bcde6b93cc, `mpv-dev-x86_64`; only `libmpv-2.dll` is taken from it, with a note `libmpv-2.maru.txt` beside it naming the build and its source), one the user put there by hand, or the one bundled (see licenses\libmpv.txt in the install folder when present)
- Licence: GPL-2.0-or-later (LGPL-2.1-or-later only when built without its GPL parts)
- Source: https://github.com/mpv-player/mpv
- Copyright: Copyright (c) the mpv developers (see mpv's Copyright file)
- Used for: video playback. Maru loads libmpv-2.dll at run time. It is not in the installer unless the packager bundles one (`scripts\package.ps1 -BundleLibMpv` or `-LibMpv`, off by default; docs/PACKAGING.md, "Bundling libmpv"); otherwise "Install video player" downloads the pinned build when the person asks, checked against its SHA-256.
- Build source: https://github.com/shinchiro/mpv-winbuild-cmake/releases/tag/20261111 (the build scripts; mpv, FFmpeg and the libraries at the versions they fetch)

The common Windows builds (for example shinchiro's mpv-winbuild-cmake, linked from mpv.io)
include FFmpeg configured with `--enable-gpl --enable-version3` and GPL libraries such as x264
and x265, which makes that DLL GPL-3.0-or-later as a whole. That is compatible with Maru's
GPL-3.0-or-later, and the GNU GPL version 3 text that covers it is Maru's own `LICENSE.txt`
("or later" lets GPL-2.0-or-later code be used under version 3). Whoever ships the DLL must
also offer its complete corresponding source.

## FFmpeg
- Version: the one inside libmpv-2.dll
- Licence: GPL-3.0-or-later in the usual libmpv builds (LGPL-2.1-or-later when built without GPL parts)
- Source: https://ffmpeg.org/
- Copyright: Copyright (c) the FFmpeg developers
- Used for: decoding video and audio, inside libmpv.

# Code ported or studied

## Kodi
- Licence: GPL-2.0-or-later
- Source: https://github.com/xbmc/xbmc
- Copyright: Copyright (C) 2005-2024 Team Kodi
- Used for: logic ported (not pasted) into Maru's media library (Couch.Media): film and episode name parsing and the "clean string" rules (xbmc/video/VideoInfoScanner.cpp, xbmc/settings/AdvancedSettings.cpp, xbmc/Util.cpp), and the resume and watched rules (ignoresecondsatstart and related advanced settings). Kodi's GPL-2.0-or-later allows use under GPL-3.0-or-later, Maru's licence, whose text is LICENSE.

## SDL
- Licence: zlib
- Source: https://github.com/libsdl-org/SDL
- Copyright: Copyright (C) 1997-2026 Sam Lantinga
- Used for: studied for the layout of the PlayStation and Switch controllers' reports (src/joystick/hidapi: SDL_hidapi_ps4.c, SDL_hidapi_ps5.c, SDL_hidapi_switch.c), which HidPads reads. No code was copied.

## Playnite
- Licence: MIT
- Source: https://github.com/JosefNemec/Playnite
- Copyright: Copyright (c) 2020 Josef Nemec
- Used for: studied for store importers, play tracking and the fullscreen frontend. Any logic reused from it is under this notice:

```
MIT License

Copyright (c) 2020 Josef Nemec

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

# Online services

## TMDB
- Source: https://www.themoviedb.org/
- Used for: film and show details and artwork, only when a TMDB key is set.

This product uses the TMDB API but is not endorsed or certified by TMDB.

TMDB's terms also ask for the TMDB logo, less prominent than Maru's own name, wherever its
data is credited (the About screen). No TMDB logo is shipped: the About screen credits TMDB
in words only. TMDB's API is free
for non-commercial use under its terms (https://www.themoviedb.org/api-terms-of-use); Maru is
free and shows no ads.

## IMDb
- Source: https://datasets.imdbws.com/ (title.ratings.tsv.gz)
- Used for: film and show scores, unless UseImdbRatings is off.

Information courtesy of IMDb (https://www.imdb.com). Used with permission.

IMDb offers this file for personal and non-commercial use
(https://developer.imdb.com/non-commercial-datasets/). Maru never ships or republishes it: each
PC fetches its own copy from IMDb, and Maru is free and shows no ads.

## IGDB
- Source: https://www.igdb.com/ (sign-in through Twitch: https://dev.twitch.tv/)
- Used for: game covers and artwork, only when IGDB keys are set.

Game data and artwork from IGDB.com. Use of the IGDB API is subject to the Twitch Developer
Services Agreement (https://www.twitch.tv/p/legal/developer-agreement/).

## SteamGridDB
- Source: https://www.steamgriddb.com/
- Used for: game covers, heroes and logos, only when a SteamGridDB key is set.

Artwork from SteamGridDB, made by its community. Each image belongs to its creator.

## Steam store
- Source: https://store.steampowered.com/
- Used for: game genres, descriptions and artwork from the store's public pages (no key), unless UseSteamStoreMetadata is off.

Game details and images from the Steam store. Steam is a trademark of Valve Corporation; the
images belong to the games' publishers.

## Store names and artwork
- Used for: showing the user's own Steam, Epic, GOG and Xbox library.

Steam, Epic Games, GOG and Xbox are trademarks of their owners. Maru is not affiliated with
or endorsed by any of them.

# Build-only tools (not in the installer)

## Microsoft.Windows.CsWin32
- Version: 0.3.371 (with the metadata packages it uses: Win32Docs 0.1.42-alpha, SDK.Win32Metadata 71.0.45-preview, WDK.Win32Metadata 0.13.25-experimental)
- Packages: Microsoft.Windows.CsWin32, Microsoft.Windows.SDK.Win32Docs, Microsoft.Windows.SDK.Win32Metadata, Microsoft.Windows.WDK.Win32Metadata
- Licence: MIT
- Source: https://github.com/microsoft/CsWin32
- Copyright: Copyright (c) Microsoft Corporation
- Used for: generates the Windows API declarations at build time.

## vpk
- Version: 1.2.161
- Licence: MIT
- Source: https://github.com/velopack/velopack
- Copyright: Copyright (c) Velopack Ltd.
- Used for: building the installer (scripts/package.ps1).

## Avalonia.BuildServices and AvaloniaUI.DiagnosticsSupport
- Version: 11.3.2 and 2.2.3
- Packages: Avalonia.BuildServices, AvaloniaUI.DiagnosticsSupport
- Licence: MIT (Avalonia.BuildServices); AvaloniaUI's own terms (DiagnosticsSupport)
- Source: https://avaloniaui.net/
- Used for: build tooling, and the developer tools in Debug builds only. DiagnosticsSupport is excluded from Release builds (Couch.Shell.csproj), so it is not shipped.

# Programs and services Maru works with but does not ship

None of these is in the repository or the installer. Maru uses them only when you have them
(or, for the online services, when you sign in or give your own key), and each keeps its own
licence or terms.

## Android SDK Platform-Tools (adb)
- Licence: Android SDK terms (Google)
- Source: https://developer.android.com/tools/releases/platform-tools
- Copyright: Google LLC and the Android Open Source Project
- Used for: one of the two ways to reach an Android TV (the prototype's way). Maru also has its own built-in connection that needs no adb.
- How you get it: setup can download it from Google (https://dl.google.com/android/repository/platform-tools-latest-windows.zip) when you choose to, after showing what it fetches and Google's terms; or you download it yourself. Maru does not ship it.

## VB-CABLE Virtual Audio Device
- Licence: Donationware (VB-Audio)
- Source: https://vb-audio.com/Cable/
- Copyright: Vincent Burel, VB-Audio Software
- Used for: the optional surround router, which listens to the virtual cable and sends the channels to your speakers. You install it yourself.

## Microsoft Edge
- Licence: Microsoft software licence terms
- Source: https://www.microsoft.com/edge
- Copyright: Microsoft Corporation
- Used for: opening web apps (Netflix, Disney+, Prime Video, YouTube and others) full screen. Maru starts the Edge already on the PC.

## Plex
- Licence: Plex terms of service
- Source: https://www.plex.tv/about/privacy-legal/plex-terms-of-service/
- Copyright: Plex, Inc.
- Used for: playing films and shows from your own Plex server after you sign in. Maru is not made or endorsed by Plex.

## Spotify
- Licence: Spotify developer terms
- Source: https://developer.spotify.com/terms
- Copyright: Spotify AB
- Used for: the Music tab, after you sign in with your own client ID. Music plays through Spotify's own app on this PC; names and covers come from Spotify. Spotify is a trademark of Spotify AB. Maru is not made or endorsed by Spotify.

# Licence texts

Each text applies with the copyright lines given under the components above. The GNU GPL
version 3 is Maru's own licence, in LICENSE (LICENSE.txt in the install folder).

## MIT licence text
```
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## BSD-3-Clause licence text
```
Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.
2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.
3. Neither the name of the copyright holder nor the names of its contributors
   may be used to endorse or promote products derived from this software
   without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## HarfBuzz "Old MIT" licence text
```
HarfBuzz is licensed under the so-called "Old MIT" license.  Details follow.
For parts of HarfBuzz that are licensed under different licenses see individual
files names COPYING in subdirectories where applicable.

Copyright © 2010,2011,2012  Google, Inc.
Copyright © 2012  Mozilla Foundation
Copyright © 2011  Codethink Limited
Copyright © 2008,2010  Nokia Corporation and/or its subsidiary(-ies)
Copyright © 2009  Keith Stribley
Copyright © 2009  Martin Hosken and SIL International
Copyright © 2007  Chris Wilson
Copyright © 2006  Behdad Esfahbod
Copyright © 2005  David Turner
Copyright © 2004,2007,2008,2009,2010  Red Hat, Inc.
Copyright © 1998-2004  David Turner and Werner Lemberg

For full copyright notices consult the individual files in the package.


Permission is hereby granted, without written agreement and without
license or royalty fees, to use, copy, modify, and distribute this
software and its documentation for any purpose, provided that the
above copyright notice and the following two paragraphs appear in
all copies of this software.

IN NO EVENT SHALL THE COPYRIGHT HOLDER BE LIABLE TO ANY PARTY FOR
DIRECT, INDIRECT, SPECIAL, INCIDENTAL, OR CONSEQUENTIAL DAMAGES
ARISING OUT OF THE USE OF THIS SOFTWARE AND ITS DOCUMENTATION, EVEN
IF THE COPYRIGHT HOLDER HAS BEEN ADVISED OF THE POSSIBILITY OF SUCH
DAMAGE.

THE COPYRIGHT HOLDER SPECIFICALLY DISCLAIMS ANY WARRANTIES, INCLUDING,
BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND
FITNESS FOR A PARTICULAR PURPOSE.  THE SOFTWARE PROVIDED HEREUNDER IS
ON AN "AS IS" BASIS, AND THE COPYRIGHT HOLDER HAS NO OBLIGATION TO
PROVIDE MAINTENANCE, SUPPORT, UPDATES, ENHANCEMENTS, OR MODIFICATIONS.
```

## SQLite blessing
```
The author disclaims copyright to this source code. In place of
a legal notice, here is a blessing:

   May you do good and not evil.
   May you find forgiveness for yourself and forgive others.
   May you share freely, never taking more than you give.
```

## Apache-2.0 licence text
Also shipped as `licenses\Apache-2.0.txt`.
```
Apache License

Version 2.0, January 2004

http://www.apache.org/licenses/

TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

1. Definitions.

"License" shall mean the terms and conditions for use, reproduction, and
distribution as defined by Sections 1 through 9 of this document.

"Licensor" shall mean the copyright owner or entity authorized by the
copyright owner that is granting the License.

"Legal Entity" shall mean the union of the acting entity and all other
entities that control, are controlled by, or are under common control with
that entity. For the purposes of this definition, "control" means (i) the
power, direct or indirect, to cause the direction or management of such
entity, whether by contract or otherwise, or (ii) ownership of fifty
percent (50%) or more of the outstanding shares, or (iii) beneficial
ownership of such entity.

"You" (or "Your") shall mean an individual or Legal Entity exercising
permissions granted by this License.

"Source" form shall mean the preferred form for making modifications,
including but not limited to software source code, documentation
source, and configuration files.

"Object" form shall mean any form resulting from mechanical transformation
or translation of a Source form, including but not limited to compiled
object code, generated documentation, and conversions to other media types.

"Work" shall mean the work of authorship, whether in Source or Object
form, made available under the License, as indicated by a copyright
notice that is included in or attached to the work (an example is
provided in the Appendix below).

"Derivative Works" shall mean any work, whether in Source or Object
form, that is based on (or derived from) the Work and for which the
editorial revisions, annotations, elaborations, or other modifications
represent, as a whole, an original work of authorship. For the purposes
of this License, Derivative Works shall not include works that remain
separable from, or merely link (or bind by name) to the interfaces of,
the Work and Derivative Works thereof.

"Contribution" shall mean any work of authorship, including the original
version of the Work and any modifications or additions to that Work or
Derivative Works thereof, that is intentionally submitted to Licensor
for inclusion in the Work by the copyright owner or by an individual or
Legal Entity authorized to submit on behalf of the copyright owner. For
the purposes of this definition, "submitted" means any form of electronic,
verbal, or written communication sent to the Licensor or its
representatives, including but not limited to communication on electronic
mailing lists, source code control systems, and issue tracking systems that
are managed by, or on behalf of, the Licensor for the purpose of discussing
and improving the Work, but excluding communication that is conspicuously
marked or otherwise designated in writing by the copyright owner as "Not
a Contribution."

"Contributor" shall mean Licensor and any individual or Legal Entity on
behalf of whom a Contribution has been received by Licensor and subsequently
incorporated within the Work.

2. Grant of Copyright License. Subject to the terms and conditions of this
License, each Contributor hereby grants to You a perpetual, worldwide,
non-exclusive, no-charge, royalty-free, irrevocable copyright license to
reproduce, prepare Derivative Works of, publicly display, publicly perform,
sublicense, and distribute the Work and such Derivative Works in Source or
Object form.

3. Grant of Patent License. Subject to the terms and conditions of this
License, each Contributor hereby grants to You a perpetual, worldwide,
non-exclusive, no-charge, royalty-free, irrevocable (except as stated in
this section) patent license to make, have made, use, offer to sell, sell,
import, and otherwise transfer the Work, where such license applies only to
those patent claims licensable by such Contributor that are necessarily
infringed by their Contribution(s) alone or by combination of their
Contribution(s) with the Work to which such Contribution(s) was submitted.
If You institute patent litigation against any entity (including a cross-claim
or counterclaim in a lawsuit) alleging that the Work or a Contribution
incorporated within the Work constitutes direct or contributory patent
infringement, then any patent licenses granted to You under this License
for that Work shall terminate as of the date such litigation is filed.

4. Redistribution. You may reproduce and distribute copies of the Work or
Derivative Works thereof in any medium, with or without modifications, and
in Source or Object form, provided that You meet the following conditions:

You must give any other recipients of the Work or Derivative Works a copy of
this License; and
You must cause any modified files to carry prominent notices stating that
You changed the files; and
You must retain, in the Source form of any Derivative Works that You
distribute, all copyright, patent, trademark, and attribution notices
from the Source form of the Work, excluding those notices that do not
pertain to any part of the Derivative Works; and
If the Work includes a "NOTICE" text file as part of its distribution,
then any Derivative Works that You distribute must include a readable
copy of the attribution notices contained within such NOTICE file, excluding
those notices that do not pertain to any part of the Derivative Works, in
at least one of the following places: within a NOTICE text file distributed
as part of the Derivative Works; within the Source form or documentation, if
provided along with the Derivative Works; or, within a display generated by
the Derivative Works, if and wherever such third-party notices normally
appear. The contents of the NOTICE file are for informational purposes
only and do not modify the License. You may add Your own attribution
notices within Derivative Works that You distribute, alongside or as
an addendum to the NOTICE text from the Work, provided that such additional
attribution notices cannot be construed as modifying the License.

You may add Your own copyright statement to Your modifications and may provide
additional or different license terms and conditions for use, reproduction, or
distribution of Your modifications, or for any such Derivative Works as a
whole, provided Your use, reproduction, and distribution of the Work otherwise
complies with the conditions stated in this License.
5. Submission of Contributions. Unless You explicitly state otherwise, any
Contribution intentionally submitted for inclusion in the Work by You to the
Licensor shall be under the terms and conditions of this License, without any
additional terms or conditions. Notwithstanding the above, nothing herein
shall supersede or modify the terms of any separate license agreement you
may have executed with Licensor regarding such Contributions.

6. Trademarks. This License does not grant permission to use the trade names,
trademarks, service marks, or product names of the Licensor, except as
required for reasonable and customary use in describing the origin of the
Work and reproducing the content of the NOTICE file.

7. Disclaimer of Warranty. Unless required by applicable law or agreed to
in writing, Licensor provides the Work (and each Contributor provides its
Contributions) on an "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF
ANY KIND, either express or implied, including, without limitation, any
warranties or conditions of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or
FITNESS FOR A PARTICULAR PURPOSE. You are solely responsible for determining
the appropriateness of using or redistributing the Work and assume any risks
associated with Your exercise of permissions under this License.

8. Limitation of Liability. In no event and under no legal theory, whether in
tort (including negligence), contract, or otherwise, unless required by
applicable law (such as deliberate and grossly negligent acts) or agreed to
in writing, shall any Contributor be liable to You for damages, including
any direct, indirect, special, incidental, or consequential damages of any
character arising as a result of this License or out of the use or inability
to use the Work (including but not limited to damages for loss of goodwill,
work stoppage, computer failure or malfunction, or any and all other
commercial damages or losses), even if such Contributor has been advised
of the possibility of such damages.

9. Accepting Warranty or Additional Liability. While redistributing the
Work or Derivative Works thereof, You may choose to offer, and charge a
fee for, acceptance of support, warranty, indemnity, or other liability
obligations and/or rights consistent with this License. However, in accepting
such obligations, You may act only on Your own behalf and on Your sole
responsibility, not on behalf of any other Contributor, and only if You
agree to indemnify, defend, and hold each Contributor harmless for any
liability incurred by, or claims asserted against, such Contributor by
reason of your accepting any such warranty or additional liability.

END OF TERMS AND CONDITIONS
```

## SIL Open Font License 1.1 text (Inter)
Also shipped as `licenses\Inter-OFL-1.1.txt`.
```
Copyright (c) 2016 The Inter Project Authors (https://github.com/rsms/inter)

This Font Software is licensed under the SIL Open Font License, Version 1.1.
This license is copied below, and is also available with a FAQ at:
http://scripts.sil.org/OFL

-----------------------------------------------------------
SIL OPEN FONT LICENSE Version 1.1 - 26 February 2007
-----------------------------------------------------------

PREAMBLE
The goals of the Open Font License (OFL) are to stimulate worldwide
development of collaborative font projects, to support the font creation
efforts of academic and linguistic communities, and to provide a free and
open framework in which fonts may be shared and improved in partnership
with others.

The OFL allows the licensed fonts to be used, studied, modified and
redistributed freely as long as they are not sold by themselves. The
fonts, including any derivative works, can be bundled, embedded,
redistributed and/or sold with any software provided that any reserved
names are not used by derivative works. The fonts and derivatives,
however, cannot be released under any other type of license. The
requirement for fonts to remain under this license does not apply
to any document created using the fonts or their derivatives.

DEFINITIONS
"Font Software" refers to the set of files released by the Copyright
Holder(s) under this license and clearly marked as such. This may
include source files, build scripts and documentation.

"Reserved Font Name" refers to any names specified as such after the
copyright statement(s).

"Original Version" refers to the collection of Font Software components as
distributed by the Copyright Holder(s).

"Modified Version" refers to any derivative made by adding to, deleting,
or substituting -- in part or in whole -- any of the components of the
Original Version, by changing formats or by porting the Font Software to a
new environment.

"Author" refers to any designer, engineer, programmer, technical
writer or other person who contributed to the Font Software.

PERMISSION AND CONDITIONS
Permission is hereby granted, free of charge, to any person obtaining
a copy of the Font Software, to use, study, copy, merge, embed, modify,
redistribute, and sell modified and unmodified copies of the Font
Software, subject to the following conditions:

1) Neither the Font Software nor any of its individual components,
in Original or Modified Versions, may be sold by itself.

2) Original or Modified Versions of the Font Software may be bundled,
redistributed and/or sold with any software, provided that each copy
contains the above copyright notice and this license. These can be
included either as stand-alone text files, human-readable headers or
in the appropriate machine-readable metadata fields within text or
binary files as long as those fields can be easily viewed by the user.

3) No Modified Version of the Font Software may use the Reserved Font
Name(s) unless explicit written permission is granted by the corresponding
Copyright Holder. This restriction only applies to the primary font name as
presented to the users.

4) The name(s) of the Copyright Holder(s) or the Author(s) of the Font
Software shall not be used to promote, endorse or advertise any
Modified Version, except to acknowledge the contribution(s) of the
Copyright Holder(s) and the Author(s) or with their explicit written
permission.

5) The Font Software, modified or unmodified, in part or in whole,
must be distributed entirely under this license, and must not be
distributed under any other license. The requirement for fonts to
remain under this license does not apply to any document created
using the Font Software.

TERMINATION
This license becomes null and void if any of the above conditions are
not met.

DISCLAIMER
THE FONT SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO ANY WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT
OF COPYRIGHT, PATENT, TRADEMARK, OR OTHER RIGHT. IN NO EVENT SHALL THE
COPYRIGHT HOLDER BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY,
INCLUDING ANY GENERAL, SPECIAL, INDIRECT, INCIDENTAL, OR CONSEQUENTIAL
DAMAGES, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
FROM, OUT OF THE USE OR INABILITY TO USE THE FONT SOFTWARE OR FROM
OTHER DEALINGS IN THE FONT SOFTWARE.
```
