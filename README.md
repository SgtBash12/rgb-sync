# Control Center

Called RgbSync until 2.0. The settings folder, the Windows tasks and the code keep that name, so updating keeps everything.

Synced ARGB effects for my PC (Corsair FRAME 4000D build). Control Center places every LED on a map of the case
(RAM, graphics card, motherboard, pump and every fan) and plays one effect across all of them, so a wave
really flows from the front fans, over the RAM and GPU, to the rear.

It uses [OpenRGB](https://openrgb.org) as the hardware layer and talks to it over the OpenRGB SDK.
Since 2.0 it also shows how the PC is doing: temperatures, fan speeds, history and drive health. Since 2.1 it can run
the fans on your own curves. That is off until you turn it on; until then the BIOS runs the fans.

## What it does

### Monitoring

- **Overview:** a picture of the PC with live temperatures and fan speeds at their places, and one line that says if everything is well.
- **Cooling:** every fan header with its speed. Name each one, so alerts and graphs use your names. *Find* runs one fan at full speed so you can hear which it is.
- **Fan curves:** each fan follows the CPU, the graphics card or the hotter of the two. Drag the points of the curve; changes apply at once and are kept with *Save*. A noisy range can be skipped.
- **Calibration:** measures the lowest stable and the top speed of every fan, one to two minutes per fan. The CPU header never goes below 30%, because the pump can be on it.
- **History:** temperature, fan speed and power for the last hour up to 30 days, with Blender renders shaded. Export as CSV.
- **Alerts:** a Windows-style message when the pump or a fan stops, something overheats, or a drive wears out or fills up. Limits are under Health.
- **Drive health:** life left, temperature and free space of each SSD.
- **Cooling check:** a ten-minute measurement you start yourself, compared with the first one, so you see when the filters need cleaning. A reminder comes monthly.
- **Crash log:** after a freeze or a sudden restart, the last readings before it.
- **Desktop readout:** a small always-on-top line with temperatures. Off until you turn it on in Settings.

### Lighting

- **Effects:** static, gradient, wave, rainbow, a small rainbow in every fan, Christmas, fireworks, gold, breathing, colour cycle, fan spin, and your own keyframe patterns.
- **Live preview** of the whole case while you edit.
- **Profiles** you can save, switch from the tray, and import or export as `.rgbprofile.json` files. Switching
  blends the old profile into the new one over 4 seconds (adjustable under Settings → Transitions).
- **Favourites:** pin profiles with ☆ next to the profile list. They come first in the list and the tray menu, and as buttons in the tray panel.
- **Tray panel:** one click on the tray icon opens a small panel with brightness, favourites, focus and pause. Double-click opens the full window.
- **Parts:** give the RAM, the graphics card or the keyboard and mouse their own effect (a still colour, slow breathing, slow colour cycle or off), saved with the profile.
- **Live effect previews:** hover over an effect in the gallery to see it move with your colours.
- **Evening warmth** (Automation): colours slowly turn warmer and a little dimmer in the evening and are back to normal by morning. Off until you turn it on.
- **Find your fans:** a guided setup walks every ARGB header, lights one fan at a time in white, and you click
  where it sits in the case picture. No need to know which fan is plugged in where.
- **Any case:** pick a case type (FRAME 4000D, mid-tower, compact, dual chamber or empty), then move, resize,
  rename, add or remove the fan places under Case map → Your case. Fans already found follow their place.
- **Philips Hue:** lamps in a room or zone follow the case effects through the bridge on your network. Each lamp
  takes the colour the effect has at its place around the PC and fades there softly (1.5 s by default). They go
  back to how they were before Control Center while Windows is locked and when the PC shuts down. They show as named bulbs on the map.
- **Case map:** click a fan, the pump or a strip in the preview and drag it (or use the arrow keys) to adjust.
- **Screen sync:** the case follows your screen (whole-screen average or mapped by position). The capture is a
  48×27 image kept in memory only, and only while that effect runs.
- **Monitor mode:** colour follows GPU temperature, GPU load or CPU load (no kernel drivers needed).
- **Automatic profiles:** for example calm white while SolidWorks is in front, something livelier in Blender.
- **Render alerts:** with the included Blender add-on (`extras/blender`), the case pulses green when a render
  finishes and red when it is cancelled.
- **Night dimming** on a schedule, and lights off while Windows is locked, or left on, with or without dimming
  when you're away (Automation page).
- **Dim when away:** after 10 minutes (adjustable) without keyboard or mouse input the lights fade down, and they
  come back as soon as you return. Screen sync never dims.
- **Focus mode:** Ctrl+Alt+F, the Focus button or the tray menu sets one calm, still white everywhere and pauses
  effects and automatic profiles.
- **Keyboard and mouse** (Corsair Strafe MK.2, Razer DeathAdder Elite) join the effects, placed below the case on
  the map. Keys use OpenRGB's key matrix, so waves sweep across the keyboard. Close Razer Synapse if the mouse stays dark.
- **Get started guide** on first start: connect OpenRGB, start with Windows, find your fans, pick a look.
- **Brightness per device** (Case map → Devices), for RAM or a logo that outshines the fans.
- **Type exact values** into the box next to every slider.
- **Copy fan map** (Case map) and **Copy diagnostics** (Settings → About) put a readable report on the clipboard.
- **Settings backups** before each new version first starts, with Restore under Settings → Advanced.
- **Error log** in `%APPDATA%\RgbSync\log.txt`. On a crash the lights are left on the fallback colour.
- **OpenRGB starts by itself** in the background whenever it isn't running (through the sign-in task, no prompt).
- **Shortcuts:** Alt+1 to Alt+7 switch pages. Ctrl+Alt+→/← profile, Ctrl+Alt+↑/↓ brightness, Ctrl+Alt+F focus, Ctrl+Alt+P pause. Brightness presets in the tray.
- **Tray app** that starts with Windows, reconnects on its own if OpenRGB restarts, and leaves everything
  on one fallback colour (white by default) when you exit it. On shut down, restart, sleep and hibernate the
  lights are turned off first, because many boards keep the ARGB headers powered while the PC is off.

## Safety

- **Transition time** (Settings → Transitions, default 400 ms, up to 2 s) sets how fast a light can go from off to on. Raise it for a
  softer look, or set it to 0 for instant changes.
- **OpenRGB stays local:** the setup button adds a Windows Firewall rule that blocks OpenRGB's SDK port from the
  network. Control Center connects over 127.0.0.1 only.
- **No permanent writes:** Control Center never saves to the RAM's or board's own memory.
- **Privacy:** nothing leaves your home network. *Find bridge* on the Hue page is the one exception: it asks Philips' website
  for the address of your bridge. Screen capture is never saved. Readings are kept for 30 days in `%APPDATA%\RgbSync`.
- **Sensor helper:** CPU, fan and drive readings need administrator rights, so a small separate program does only that. It is
  installed to `C:\Program Files\RgbSync` after one administrator prompt, started by a scheduled task, and takes one kind of
  command: a speed per fan header. It uses the signed [PawnIO](https://pawnio.eu) driver, not WinRing0. Control Center itself runs without
  administrator rights. Remove the helper again under Settings.
- **Fan safety:** the helper has the last word. Pump and CPU headers never go below 30%. All fans run at full speed at 97 °C on the CPU or
  90 °C on the graphics card. The BIOS gets the fans back when Control Center closes, hangs for five seconds, the PC sleeps, or the CPU
  temperature is lost. If the helper itself is killed, the board can't return to BIOS control before a restart; the next helper then
  holds a safe 70% until a curve or a restart takes over. Don't use the fan control of Gigabyte Control Center at the same time.
- **Administrator rights:** both setup buttons start Control Center itself once with administrator rights. No scripts are used, and only an
  administrator can change the two scheduled tasks. Keep `ControlCenter.exe` and OpenRGB in `C:\Program Files`: anywhere else, a
  harmful program could replace them and get those rights at the next prompt or sign-in. `ControlCenter.exe` isn't signed.
- **Philips Hue:** the bridge is only contacted at an address in your home network. The connection is encrypted, and
  Control Center checks the bridge's Philips certificate and id before it sends anything. A bridge that is too old for this has to be updated in
  the Hue app first; the round first-generation bridge doesn't work. The bridge key is stored in `%APPDATA%\RgbSync\settings.json`.

## Setup

1. **Remove or disable RGB Fusion** (Gigabyte Control Center can stay for drivers and BIOS updates).
   Two programs controlling the same lights makes them flicker.
2. Put **OpenRGB 1.0** in `C:\Program Files\OpenRGB\`. In OpenRGB, open *SDK Server* and click *Start Server* (port 6742).
3. Download `ControlCenter-<version>.exe` from the newest release on the repository's **Releases** page
   and put it somewhere permanent, best `C:\Program Files\Control Center\`.
   To update, exit the old version from its icon next to the clock and start the new file. Starting with Windows and
   the Start menu then use the new one.
4. Start Control Center. In **Settings**:
   - tick *Start Control Center when I sign in to Windows*,
   - browse to `OpenRGB.exe` and click *Start OpenRGB at sign-in* (one administrator prompt; OpenRGB needs
     admin rights for the RAM).
5. In **Case map → Find your fans**, click *Start*. For each fan that lights up white, click where it is in the
   picture. Click *Nothing lit up* when a header has no more fans. Use *Fewer/More LEDs* or *Shift* if only part
   of a fan lights up. The map is saved at the end.
6. Pick an effect in **Effects** and save it as a profile.
7. On **Overview**, click *Set it up* for temperatures and fan speeds, and install PawnIO if it asks for it.

## Making a release

Publish a new release on GitHub from `main` (for example tag `v1.0.1`). GitHub Actions builds the app and attaches
`ControlCenter-1.0.1.exe` to it. The version comes from the tag, which has to look like `v1.0.1`.

## Build from source

```
dotnet test tests/RgbSync.Tests
dotnet publish src/RgbSync.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

The app targets Windows (.NET 10, WPF). The core library and tests run on any OS.

## Layout

| Path | What |
| --- | --- |
| `src/RgbSync.Core` | Colours, effects, case map, OpenRGB backend, render engine, settings storage |
| `src/RgbSync.App` | Windows tray app and editor (WPF) |
| `src/RgbSync.Sensors` | Small helper with administrator rights that reads the sensors and sets fan speeds within fixed limits |
| `tests/RgbSync.Tests` | Unit tests for the core |

Settings and profiles are stored in `%APPDATA%\RgbSync`.
