# TV drivers

Maru's session only knows `ITv` (`src/Couch.Core/Session/Ports.cs`): wake the TV and show
the PC, go to the TV's home screen, sleep. Everything brand-specific lives in `src/Couch.Tv`,
one driver per brand, behind `ITvDriver` (`src/Couch.Tv/TvDrivers.cs`):

| Member | Meaning |
|---|---|
| `Name` | The `TvBrand` value that selects the driver |
| `WakeAndShowPc()` | Wake from standby and switch to the PC's input |
| `GoHome()` | The TV's home screen (couch mode ended, `TvOnExit = home`) |
| `Sleep()` | Standby (`TvOnExit = sleep`) |
| `Probe()` | Read only: is it set up and able to send? Must never contact the TV (used by `check tv`) |

Rules every driver follows:

- **Never block the session.** `WakeAndShowPc`, `GoHome` and `Sleep` queue the work and return
  at once. A TV that is off or unreachable must not hold up couch mode.
- **Log before and after.** What is about to be sent, then how the TV answered (or that it did
  not) and how long it took. Never log secrets (keys, pairing tokens).
- **Every workaround is a named setting** that can be switched off, like
  `TvResendInputFromStandby` (LESSONS.md: from standby the TV ignores the first input request).
- **Respect `TvControl = false`**: send nothing.
- **Tests with fakes only.** The socket or process is behind an interface; tests never touch a
  real TV or the network.

## Choosing a driver

`settings.json`:

```jsonc
"TvBrand": "androidtv"   // androidtv (default), lg or none
```

`none` leaves the TV alone: switch it on and pick the input by hand. An unknown name falls back
to `none` with a warning in the log. `TvControl = false` still switches all TV control off,
whatever the brand.

## LG webOS (`lg`)

`src/Couch.Tv/WebOs/` (added 2026-11-29 for the LG OLED65B6GUA, webOS 26; not yet tested at
the TV). `WakeAndShowPc`:

1. A Wake-on-LAN magic packet to the TV's MAC (255.255.255.255 and the TV's /24 broadcast, UDP 9).
   Always sent first: a TV that is on ignores it, so there is no wait to find out.
2. Connect to `wss://<tv>:3001` (self-signed certificate, accepted for that one address), 1.5 s
   per try, every 2.5 s for up to `TvWebOsWakeSeconds` (20). Never answers: logged, given up.
3. `register` with the saved client key and the manifest it was issued for (the one
   pairing used). Refused: logged with how to pair again.
4. Read the power state and the foreground app (logged as the state before). `Screen Off` gets
   `turnOnScreen`. Already on the PC's app (`com.webos.app.hdmi1`): nothing more is sent.
5. `ssap://tv/switchInput {"inputId": TvWebOsInputId}`, then read the foreground app again. If
   the TV was waking and it is not on the input yet, ask once more (`TvResendInputFromStandby`).

`GoHome` launches `TvWebOsHomeAppId` (`com.webos.app.home`) and `Sleep` sends `system/turnOff`
only when the TV says it is Active or Screen Off; neither sends Wake-on-LAN. All work runs in
the background, one job at a time. Ondol pairing (adb) is skipped for this brand.

Which input: the LG's EDID gives the PC the HDMI physical address `1.0.0.0`, that is HDMI 1
directly (not through the sound bar on HDMI 2), so `TvWebOsInputId` defaults to `HDMI_1`.

Pairing: setup's TV step offers LG; **Pair now** (`WebOsPairer`) connects, registers without a
key so the TV shows its Accept prompt, keeps the key it hands back, asks
`ssap://com.webos.service.connectionmanager/getinfo` for the MAC of the connection in use (for
Wake-on-LAN) and saves address, MAC and key to `%LOCALAPPDATA%\Maru\lg-tv.json`. Nothing is sent
to the TV before that press. The same from the desk:

```powershell
# 1. pair (the TV must be on; choose Accept on the TV)
maru-agent tv pair --address 192.168.1.50 --live
# 2. wake it and switch it to the PC once, with each step printed
maru-agent tv setup --live
```

`maru-agent tv setup --from <folder>` still copies a pairing from a folder holding tv.json and
client-key.json.

`maru-agent check tv` shows the pairing and pings the TV without sending anything.

## Android TV (`androidtv`)

`src/Couch.Tv/AndroidTv/AndroidTv.cs` sends Android shell commands (`input keyevent ...`,
`am start ...`) over adb. Two transports carry them, chosen by `TvAdbClient`; both send the same
commands (a test checks this):

| `TvAdbClient` | What it is |
|---|---|
| `adb.exe` (default) | Google's program: `adb connect`, then `adb -s <tv> shell <command>`. Needs Platform-Tools (`AdbPath`). |
| `builtin` | Maru's own adb-over-TCP client (`src/Couch.Tv/Adb`). Nothing to install, and nothing of Google's to redistribute. One connection per command. |

Keys for the built-in client:

- By default Maru makes its own 2048-bit RSA key the first time it is needed:
  `%LOCALAPPDATA%\Maru\adbkey` (PKCS#8 PEM) and `adbkey.pub` (adb's public key format). The TV
  asks once to allow it ("Allow USB debugging?"; tick *Always allow from this computer*).
  `maru-agent tv setup --live` waits 60 s for that.
- `"TvAdbUseSdkKey": true` signs in with the Android SDK's key, `%USERPROFILE%\.android\adbkey`,
  instead. If adb.exe was already allowed on the TV, no new prompt appears. The trade-off: Maru
  then shares one key with every adb tool on the PC, so revoking it on the TV cuts them all off,
  and deleting or regenerating the SDK key (some tools do) silently breaks Couch. Maru only
  reads that file and never writes into `.android`. If the file is missing, Maru's own key is
  used and the log says so.
- Not supported: Android 11+ "Wireless debugging" with pairing codes, which uses TLS. The client
  reports this plainly (the TV answers `STLS`); use `adb.exe` for such TVs, or enable classic
  network debugging on port 5555.

## Adding a brand

1. Add a folder `src/Couch.Tv/<Brand>/` with a class implementing `ITvDriver`, its `Name` a new
   lowercase `TvBrand` value.
2. Put the network or device access behind a small interface (as `IAdbTransport` and
   `IAdbConnector` do for Android TV) so tests can fake the TV.
3. Add the name to `TvDrivers.Create` and to the `TvBrand` comment in `CouchSettings.cs`.
   Brand-specific settings get the brand's prefix (`TvWebOs...`) and go in
   `SettingsLoaderTests.Every_prototype_setting_is_covered` under "added".
4. If the brand needs a one-time pairing step, give it a setup command like
   `AndroidTvSetup` (`maru-agent tv setup`), only run with `--live` by a person at the TV.
   Store pairing secrets in `%LOCALAPPDATA%\Maru`, never in the repository or the log.
5. Tests under `tests/Couch.Tests/Tv/` with a fake transport. Then the owner tests it on that
   TV; until then the driver is not done.

Notes for the likely next drivers (not implemented; check each against current documentation
before writing code):

### LG webOS

- Control is a JSON-over-WebSocket API on the TV (port 3000, or 3001 with TLS on newer
  firmware), with `ssap://` request URIs, for example `ssap://system/turnOff`,
  `ssap://tv/switchInput` with an `inputId` such as `HDMI_3`, and
  `ssap://system.launcher/launch` for the home screen.
- Pairing: the first `register` request shows a prompt on the TV; the TV returns a client key
  that is sent with every later `register`. Store it like the adb key.
- Waking from standby is not possible over the WebSocket, which is off then. Wake-on-LAN (a
  magic packet to the TV's MAC address, with "Turn on via Wi-Fi/mobile" enabled on the TV) is
  the usual way; it needs the MAC address stored at setup.
- `System.Net.WebSockets.ClientWebSocket` is enough; no package needed.

### Samsung Tizen

- Remote-control keys go over a WebSocket at
  `wss://<tv>:8002/api/v2/channels/samsung.remote.control?name=<base64 name>` as
  `ms.remote.control` messages with keys like `KEY_HOME`, `KEY_POWER`, `KEY_HDMI3` (newer
  models vary; `KEY_HDMI` cycles inputs on some).
- The first connection shows an allow prompt and returns a token to send next time.
- The TV uses a self-signed certificate; accept it only for that TV's address.
- Waking from standby: Wake-on-LAN, as with LG. Input switching by key is less reliable than
  LG's, so plan a probe step in setup that tries it while the owner watches.

### HDMI-CEC

- CEC is the HDMI cable's own control bus and works with most brands, but almost no PC
  graphics card (the RTX 3070 included) has a CEC line. It needs a USB-CEC adapter (Pulse-Eight)
  and the libCEC library (GPL-2.0-or-later or commercial licence; check compatibility before
  bundling).
- Commands: "Image View On" / "Active Source" wake the TV and switch it to the PC's input,
  "Standby" sleeps it. "Home" has no standard CEC equivalent; `GoHome` could do nothing and
  log so.
- A CEC driver could also be combined with another brand driver (CEC for input switching,
  network for the rest); keep that as a separate `TvBrand` value rather than a hidden mix.
