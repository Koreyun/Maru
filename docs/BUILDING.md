# Building Maru from source

## What you need

- Windows 10 (1809 or later) or Windows 11, 64-bit.
- The [.NET 10 SDK](https://dotnet.microsoft.com/download).
- Git.

## Build and run

```powershell
git clone https://github.com/Koreyun/Maru.git
cd Maru
dotnet build
dotnet run --project src/Couch.Shell                 # the full-screen interface
dotnet run --project src/Couch.Agent -- help         # maru-agent, the background program
```

`maru-agent` is the program behind the tray icon. Its actions (`couch`, `desk`, `display tv`,
`tv setup` and the rest) only log what they would do unless you add `--live`, so you can try
them safely. Read-only checks such as `check displays`, `check audio` and `check tv` are always
safe.

Settings live in `%LOCALAPPDATA%\Maru\settings.json` and logs in `%LOCALAPPDATA%\Maru\logs`. To run
a copy beside an installed Maru without touching it, set `MARU_INSTANCE=test` and point
`MARU_DATA_ROOT` at an empty folder.

Video needs `libmpv-2.dll`, which is not in the repository. The first film you play offers
**Install video player**, which downloads one checked build into `%LOCALAPPDATA%\Maru\mpv`. You can
also put a Windows "mpv-dev" build's DLL there yourself ([mpv.io](https://mpv.io/installation/)).

Online artwork and film details need your own keys: see [Adding online keys](ONLINE-KEYS.md).
On a development PC you can also keep them in user-secrets, for example
`dotnet user-secrets set Tmdb:ApiKey <key> --project src/Couch.Media`.

## Make the installer

```powershell
powershell -ExecutionPolicy Bypass -File scripts\package.ps1
```

This builds `artifacts\releases\MaruApp-win-Setup.exe` and the update packages with
[Velopack](https://velopack.io). Nothing is installed, signed or uploaded. The version comes from
`Directory.Build.props`.

Releases on GitHub are built the same way by `.github/workflows/release.yml` when a version tag
such as `v1.0.0` is pushed.

## How the code is laid out

| Folder | What is in it |
|---|---|
| `src/Couch.Core` | Rules and models, with no Windows code |
| `src/Couch.Platform.Windows` | Displays, HDR, sound, controllers and windows |
| `src/Couch.Tv` | TV control, one driver per brand ([TV drivers](TV-DRIVERS.md)) |
| `src/Couch.Library` | Store importers, artwork, launching games and noticing when they close |
| `src/Couch.Media` | Folder scanning, film details, mpv playback and resume |
| `src/Couch.Agent` | `maru-agent`: the background program with the tray icon |
| `src/Couch.Shell` | The full-screen interface, built with Avalonia |

The code's namespaces say `Couch`, Maru's working name. Everything people see says Maru.

## Contributing

Contributions are welcome under the project's licence, GPL-3.0-or-later. There is no copyright
assignment.

- The interface and the core rules never call Windows directly: Core defines an interface,
  `Couch.Platform.Windows` implements it.
- Anything that changes the hardware (screens, sound, the TV) logs the state before, what it did,
  and the state after.
- A workaround for a device's quirk is a named setting that can be switched off.
- A new NuGet package goes into `THIRD-PARTY-NOTICES.md` with its licence in the same change.
- Code from Kodi (GPL) may be ported and ideas from Playnite (MIT) reused with its notice, but
  never pasted: rewrite it in Maru's own structure and name the original file in the commit
  message.
