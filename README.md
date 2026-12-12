<p align="center"><img src="docs/icon.png" width="96" alt="WHIP CURSOR icon"></p>

# WHIP DAT CURSOR

A native Windows desktop app that replaces your mouse pointer, system-wide, with a black leather flogger. The strands swing with real physics, and a fast strike makes the whip crack.

*Eine native Windows-App, die den Mauszeiger systemweit durch eine schwarze Lederpeitsche ersetzt. Die Riemen schwingen physikalisch, und ein schneller Schlag lässt die Peitsche knallen.*

![Preview](docs/preview.png)

<img src="docs/master.png" alt="Master whip" height="360" align="right">

## Features

- **System-wide**: a transparent, click-through, always-on-top overlay. It works over the desktop, browsers and every other app.
- **The real pointer is hidden** while the whip is active. The original pointer always comes back, even if the app crashes or is killed (a small watchdog process restores it).
- **Physics**: Verlet strands with gravity, speed-dependent air drag and leather stiffness (a momentum-conserving bending constraint). The handle is a spring-damped pendulum. You get inertia, follow-through and snappy direction changes.
- **Crack sound**: it fires when a strand tip overtakes the hand faster than a threshold while the hand is actually striking. The sound is synthesized (sonic-boom N-wave, crackle and room reverb), or you can use your own `.wav` files.
- **Controls**: on/off, volume, sensitivity and size. Press `Ctrl + Alt + W` to toggle from anywhere. A tray icon keeps it running in the background.
- **Low CPU**: renders once per display refresh (paced by `DwmFlush`) only while something moves, and costs about 0% at rest. It only uploads the whip's bounding box through `UpdateLayeredWindow`. Per-monitor DPI aware.

## Build & run

Requires Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet run -c Release
```

Single-file exe (needs the .NET 10 Desktop Runtime on the target PC):

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o publish
```

## Usage

| Action | How |
|---|---|
| Whip on/off | `Ctrl + Alt + W`, the big button, or the tray menu |
| Settings | left-click the tray icon |
| Quit | tray menu → *Beenden* |
| Click point | the pointed tip of the pommel (top end of the handle) |
| Master whip | unlocks after 10,000 real cracks (counter in the settings window); switch between *Leder* and *Meister* there. The counter is stored DPAPI-encrypted in `%APPDATA%\WhipCursor\progress.dat`, bound to your Windows account; a modified file resets it to 0 |
| Custom sound | *Eigener Sound…* in the settings window: pick an MP3, WAV, M4A/AAC, WMA or FLAC (decoded by Windows Media Foundation, trimmed, max. 3 s); *Standard-Knall* goes back to the built-in crack |
| Sound folder | or put `.wav`/`.mp3` files in a `sounds` folder next to the exe (one is picked at random per crack) |
| Emergency pointer restore | `WhipCursor.exe --restore-cursor` |

Settings are stored in `%APPDATA%\WhipCursor\settings.json`.

## Developer options

- `WhipCursor.exe --self-test <dir>`: runs the physics offscreen with a scripted mouse path. It logs crack events, rest detection and render time, and writes a contact sheet, a close-up and a sample crack WAV.
- `WhipCursor.exe --make-icon whip.ico`: regenerates the app icon.

## Limitations

- Only the standard Windows pointers are replaced. Apps that draw their own pointer images (some websites and games) still show them.
- Exclusive-fullscreen games cover any overlay.
- When an app hides the pointer (video players, games, "hide pointer while typing"), the whip hides too.

## How it works

| File | Purpose |
|---|---|
| `WhipPhysics.cs` | fixed-timestep (240 Hz) Verlet simulation and crack detection |
| `WhipRenderer.cs` | GDI+ drawing: shadow, rim, leather strands, sheen, braided handle, crack flash |
| `WhipRenderer.Master.cs` | the golden master whip: carved handle, jade scales, feathers, braided lash, serpent head |
| `OverlayWindow.cs` | layered click-through window, premultiplied DIB, `UpdateLayeredWindow` |
| `CursorHider.cs` | swaps system cursors for a blank one (`SetSystemCursor`) and restores them (`SPI_SETCURSORS`) |
| `CrackAudio.cs` | crack synthesis, WAV loader, polyphonic WinMM `waveOut` playback |
| `WhipApp.cs` | tray icon, hotkey, idle-aware frame loop |
| `SettingsForm.cs` | dark settings window |
| `MediaDecoder.cs` | MP3/M4A/WMA/FLAC decoding via Media Foundation's source reader |
| `Progress.cs` | crack counter + unlock, encrypted and tamper-checked with Windows DPAPI |
