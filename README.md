# FlickerGuard: OLED VRR flicker monitor and fixer

Made for an **LG 27GR95QE (240 Hz OLED)** with an **NVIDIA RTX 5080**. It works with other G-SYNC / VRR monitors too.

## Screenshots

Screenshots from a real Windows PC are coming soon. The app was built on Linux, where its window can't be shown, so there aren't any yet. To add one, save a PNG in `docs/screenshots/` and link it here.

## What it does

1. **Measures**, twice a second:
   - FPS and frame times of the program in front (exact numbers once PresentMon is installed, see step 3 below)
   - an **estimate** of the real panel refresh (VRR plus NVIDIA frame doubling)
   - how much of the screen is **dark gray**, which is where OLED VRR flicker shows
   - a **flicker risk score from 0 to 100**, with the reason ("frame times vary 40%", "FPS crossing the frame-doubling point", and so on)
2. **Shows it on a dashboard**: live charts (FPS vs. panel Hz with the frame-doubling "flip zone" marked, risk, frame time, dark-gray share) and a frame-time histogram. Hover over a chart for exact values. You can pick 1, 5 or 30 minutes of history.
3. **Logs everything to CSV** (2 rows per second) so you can analyze it in Excel, Power BI or Python.
4. **Suggests fixes and applies them with one click.** Every change can be undone.
   - Switch the Windows refresh rate (manually, or automatically per game)
   - Cap FPS globally or per game (NVIDIA "Max Frame Rate", stored in the driver)
   - G-SYNC mode: off, fullscreen only, or fullscreen and windowed. Fullscreen only stops desktop and browser flicker.
   - Turn VRR off for one specific game (fixed refresh)
   - Turn off Windows' own "Variable refresh rate" for windowed games
   - **Frame-doubling fix (LFC):** stops the 60↔120 Hz flip for games near 60 fps by making NVIDIA double frames only below the monitor's 48 Hz minimum (needs a display-driver restart, one button)
5. **Undo page**: lists every change with its original value. "Undo everything" puts it all back.

## Versions: stable, pre-release and alpha

| Branch | What it's for |
| --- | --- |
| `main` | Stable. Tested on a real PC. |
| `pre-release` | The next stable version, being tested. Tags look like `v0.3.0-beta.1`. |
| `alpha` | New ideas first. Expect rough edges. Tags look like `v0.4.0-alpha.1`. |

Work moves in one direction: `alpha`, then `pre-release`, then `main`. Tags with a dash are published as pre-releases, so they never replace the latest stable download.

## How to run it

1. Download the latest `FlickerGuard-vX.Y.Z-win-x64.zip` from [Releases](https://github.com/swesko/Flickerguard/releases/latest), unzip it, and copy **`FlickerGuard.exe`** anywhere, for example `C:\Tools\FlickerGuard\`.
2. Double-click it and click **Yes** when Windows asks for admin rights. Admin is needed to save NVIDIA settings and read frame times.
   - If Windows SmartScreen says "Windows protected your PC", click **More info → Run anyway**. This happens because the file isn't code-signed.
3. *(Recommended)* For exact game frame times, get **Intel PresentMon** (free):
   - Go to https://github.com/GameTechDev/PresentMon/releases
   - Download the **console** file, named like `PresentMon-2.x.x-x64.exe`. You don't need the big installer.
   - Put it in the **same folder as FlickerGuard.exe**, or leave it in Downloads. It is found automatically.
   - In FlickerGuard: **Setup → Save & restart capture**.
4. Use your PC normally for about 30 seconds (the desktop, a game menu), then open **Fixes**.

Nothing to install: the .exe contains everything it needs, including .NET.

## New in v0.4.0-alpha.2

A bug hunt, a cleaner look and a smaller, lighter app. No new features.

**Fixed**
- **Undo list and settings can't get lost any more.** They are written to a new file first and then swapped in. A damaged file is kept as `.unreadable` instead of being overwritten.
- **Only one FlickerGuard at a time.** Two open copies overwrote each other's undo list. Starting it again now brings the open window to the front.
- **Game profiles:** the desktop refresh rate list was empty until something else filled it. After a game, the refresh rate now goes back to what it was right before the game, on the right monitor. "Add the last game" no longer throws away rows you typed, and wrong numbers are reported.
- **Screen changes are noticed.** A new resolution, refresh rate or monitor (set in Windows or by a game) used to be ignored until a restart.
- **Dark-gray reading behind a game:** when FlickerGuard was maximized and a game covered it, the reading froze at an old value.
- **Frame-doubling fix:** it asked for a driver restart even when the setting was already running, and the score then used the wrong value.
- **Fixes tab:** a number you were typing was reset every 30 seconds, and old suggestion cards were never cleaned up.
- **Charts:** long time ranges skipped measurements and could hide spikes; now every pixel shows its lowest and highest value. Pauses are gaps instead of straight lines. The "flip zone" follows your monitor and driver setting.
- **One drawing error or a full disk** no longer stops the measuring. PresentMon problems are shown on the Setup tab.

**Look**
- Real black background with outlined cards. Black OLED pixels are off, so FlickerGuard's own window can't flicker.
- Works at 125%, 150% and more Windows scaling. Dark scroll bars and lists. Shorter texts. `Ctrl+Tab` and `Ctrl+1` to `Ctrl+7` switch tabs.

**Lighter**
- Download: 38 MB instead of 64 MB. Memory: about 17 MB instead of 70 MB. Processor: about 2% of one core instead of 3%. (Old and new version side by side on the same Windows machine, just running.) The unzipped exe is bigger on disk, 93 MB instead of 72 MB, because it is no longer compressed: that is what saves most of the memory.
- Doesn't draw while a game covers it or it is minimized, copies 1/36 of the pixels for the dark-gray reading, and keeps single frame times for one minute instead of thirty.
- Doesn't look through all running programs unless you use the smart cap.
- Now on .NET 10, because Microsoft stopped security updates for .NET 8 in November 2026.

## New in v0.4.0-alpha.1

- **New Brightness tab: peak brightness per game or app, in SDR and HDR.** Press **Start reading** and play. It keeps the highest peak, the usual peak and the whole-picture brightness for each game, with a live chart, a bar chart to compare games, and a hint such as "sends more than the screen reports" or "the game probably runs in SDR".
- **No other software needed.** It reads the picture through Windows' own screen-capture interface (DXGI Desktop Duplication). Nothing is put into the game. Only numbers are saved, never the picture.
- **HDR values are nits.** In SDR a game only sends "percent of white", so nits are an estimate based on the SDR white level you type in.
- **It measures the picture sent to the monitor, not the light coming off it.** An OLED dims large bright areas by itself, so the screen can show less. The "reported peak" is what the monitor tells Windows, and some monitors report it wrongly.
- The peak is the level that only 0.01% of the pixels go above, so a stray pixel doesn't set the record.
- **CSV:** new `hdr_on`, `peak_nits`, `avg_nits` (HDR) and `peak_pct_of_sdr_white` (SDR) columns.
- **To check on a real PC:** HDR readings, and whether reading changes how G-SYNC behaves. Reading is off until you press the button, and `present_mode` in the CSV shows a change.

## New in v0.3.0

- **Smart cap (experimental).** A frame cap that follows the game's load. It watches frame times and GPU time (PresentMon) twice a second:
  - the game stops keeping up: the cap drops to just under what it can hold, within about a second
  - the GPU has room again: the cap climbs in small steps, and waits longer after a raise that didn't work
  - it never parks where NVIDIA switches frame doubling on and off
  - a single hitch or a loading screen doesn't change it
- **New Smart cap tab** with a per-game switch and a live chart of FPS against the cap.
- **CSV:** new `gpu_ms`, `smart_cap` and `smart_cap_state` columns.
- **Needs** [RTSS](https://www.guru3d.com/download/rtss-rivatuner-statistics-server-download) 7.3.7 or newer, because its limiter accepts a new cap while the game runs. FlickerGuard changes only the frame limit in that game's RTSS profile and puts it back when the game closes.
- **Limits:** it can't create frames, so sudden drops are shortened, not removed. It stays off with Frame Generation. It is not G-SYNC Pulsar, which needs special LCD backlight hardware.
- **Anti-cheat safeguard.** RTSS hooks into games, and some anti-cheats block that. FlickerGuard opens RTSS only while a game you chose is running and closes it afterwards. It refuses, or switches off, when it sees a known online game, a running anti-cheat, or anti-cheat files in the game's folder. The list can't be complete, so there is also a "Never for this game" button. If you start RTSS yourself, FlickerGuard only warns you; it doesn't close it. For online games, use the fixed FPS cap on the Game profiles tab.
- **Simulation only so far:** with a made-up game load (5 runs), refresh-rate movement fell by more than half and average FPS by about 16%. Real games will differ.

## New in v0.2.4

- **Built-in frame-doubling (LFC) fix.** NVIDIA's driver starts frame doubling at ~58 fps and stops at ~62 fps on a 240 Hz panel, so games near 60 fps flip the OLED between ~60 and ~120 Hz. FlickerGuard can now set the driver's hidden `vrrFrameSplitBehavior` value to "lowest multiplier" (`0x80010055`) so doubling only happens below the monitor's VRR minimum. It finds the right NVIDIA driver key (no guessing `0000`), saves the old value on the Undo page, and restarts the display driver for you with one button.
- **Driver-accurate LFC model.** The panel-refresh estimate and risk score now simulate the driver's real choice, including its "stickiness", and reproduce the published switch points (240 Hz: on at 58.4 fps, off at 61.6 fps). When the fix is active they show the new behaviour.
- **Advice card** for games sitting in the flip zone now applies the fix directly.
- **CSV:** new `lfc_mode` column (`default` / `lowest`).
- Credit: the driver behaviour comes from Orbmu2k's analysis in [NVIDIA G-SYNC Tweaks](https://github.com/Orbmu2k/NvidiaGsyncTweaks/blob/master/docs/DRIVER-ANALYSIS.md). FlickerGuard's code is its own.

## New in v0.2.3

- **Fixes tab keeps its advice** while you read it, instead of going back to "Collecting data..." after ~30 s.
- **Frame-time chart stays on your game** when you click FlickerGuard, and shows the newest frames.
- **Static dark-gray timer** ignores paused or sleep time, failed screenshots, and time when FlickerGuard covers the whole screen.
- **DLSS / FSR / XeSS Frame Generation frames** are no longer dropped with PresentMon 2.x.
- **Undo everything** also clears per-game refresh switching, so closing FlickerGuard doesn't change the refresh rate again.

## New in v0.2.2

- **Dark-gray share is more accurate:** bright saturated colors (pure blue or red) no longer count as dark gray, and FlickerGuard's own window is left out of the measurement.
- **"Undo selected" keeps Game profiles in sync**, so an undone setting can't be re-applied by accident.
- **No more false risk spikes every 30 seconds** for apps with G-SYNC turned off.
- **Frame-doubling (LFC) and FPS-cap advice respect 60/120 Hz** and games running under 70 fps.
- **New: static dark-gray detection.** It measures how long a big dark-gray area stays unchanged (`static_dark_pct`, `static_dark_s` in the CSV) and explains OLED near-black crush when it lasts 45 s or more.
- **Downloads:** every `v*` tag now publishes a GitHub Release with the Windows zip.

## New in v0.2.1 (bug-fix release)
- Slow desktop apps (like Claude while idle) are measured from their own frames instead of the desktop's.
- G-SYNC changes made in NVIDIA Control Panel or the NVIDIA App are picked up within 30 seconds.
- A refresh rate you pick by hand no longer switches back after 2 seconds.
- Exclusive-fullscreen games count as fullscreen for G-SYNC.
- Undo and pause fixes. The full list is in `docs/DEBUGGING_REPORT.md`.

## New in v0.2.0
- New look: tabs along the top, a violet accent, rounded cards, status pills and a dark title bar.
- **G-SYNC off for one app** (Fixes tab, or "Off" in Game profiles). It sets NVIDIA's "G-SYNC Application Mode" to Off for that .exe only, which is the method Blur Busters recommends. Use it for desktop apps that flicker even when you're only looking at them, like Claude, Discord or Spotify.
- A **Multi-Plane Overlay (MPO) off** switch for flicker in Chromium/Electron apps. It needs a restart and may be ignored on Windows 11 24H2 and newer.
- Smarter VRR detection: it now reads the NVIDIA global and per-app G-SYNC settings plus PresentMon's present mode. "Independent Flip" means G-SYNC treats the window as fullscreen.
- The risk score now reacts to frame-time spikes. The CSV log has new columns: present_mode, vrr_state, spike_ratio and the G-SYNC settings.

## Recommended order of fixes for VRR flicker

1. **G-SYNC: fullscreen only.** Fixes desktop, browser and launcher flicker.
2. **Global cap of about 234 fps** (a few fps under 240). This is standard G-SYNC advice.
3. **Per-game cap** for games whose menus or loading screens make FPS swing.
4. If a game sits **around 55–68 fps**: use the **frame-doubling fix** on the Fixes tab (then restart the driver with games closed), or cap it at 50.
5. If one dark game or app still flickers: **G-SYNC off for that app**. For a game, turn V-Sync on in the game.
6. Keep the monitor firmware up to date. Some flicker is built into OLED panels, and no software removes 100% of it.

## Where the files are

`%LOCALAPPDATA%\FlickerGuard\`
- `logs\session_*.csv`: your measurements
- `undo-journal.json`: original values of everything that was changed
- `settings.json`: profiles and options
- `app.log`: technical log (send this if something goes wrong)

## Honest notes

- **This alpha needs testing on a real gaming PC.** Every build opens on a Windows machine at GitHub that checks the screen readings and the layout, but that machine has no NVIDIA card, no HDR and no games.
- "Panel refresh" is an **estimate**. Windows has no way to read the real panel Hz. Your monitor's OSD Hz counter is the real number.
- Exclusive-fullscreen games may block the screenshot used for the dark-gray measurement. Borderless windowed works best.
- A G-SYNC mode change applies to games started afterwards.
- The frame-doubling fix writes an **undocumented** NVIDIA driver value. It applies to every monitor on the GPU, needs a driver restart (screens go black briefly; close games and recording apps first) and may stop working or change meaning in a future driver. A driver update or clean install can also reset it. Use Undo or "NVIDIA default" to remove it.

## Notes for collaborators

- **Status:** v0.4.0-alpha.2. The logic is covered by 110 unit tests (`tests/`), and every push runs them and builds the Windows exe in GitHub Actions (download it from the run's *Artifacts*). The window, driver writes and refresh switching have only been tested on one PC so far.
- **Debugging history:** [docs/DEBUGGING_REPORT.md](docs/DEBUGGING_REPORT.md) lists every bug found, how it was fixed and what's still unverified.
- **Reporting a bug:** open an issue with what you saw, `%LOCALAPPDATA%\FlickerGuard\app.log`, your GPU/monitor/driver version and, if possible, a short CSV log from the same minutes. Please don't commit your own logs: `session_*.csv` is git-ignored on purpose.
- **Changing the risk score or VRR check:** that logic lives in `src/RiskModel.cs` with no Windows code in it, so you can work on it from any OS. Add a test in `tests/RiskModelTests.cs` and run `dotnet test tests/FlickerGuard.Tests.csproj`.
- **Safety rule:** every change to Windows or the NVIDIA driver must go through the undo journal (`UndoJournal.Record` before writing).

## Building from source

You need the .NET 10 SDK (Windows, or Linux/macOS with cross-targeting).
- App: `dotnet publish src/FlickerGuard.csproj -c Release -o out` produces `out/FlickerGuard.exe` (single file, self-contained).
- Tests: `dotnet test tests/FlickerGuard.Tests.csproj` runs on any OS. They cover the risk model, VRR verdict, LFC math, PresentMon parsing and the undo journal.
- CI: every push runs the tests and a Windows build. The exe is attached to the GitHub Actions run.

## Code map
| File | What it does |
| --- | --- |
| `src/RiskModel.cs` | Flicker-risk formula, VRR verdict, LFC math (`LfcModel` simulates the driver), PresentMon CSV parser (no Windows code, unit tested) |
| `src/Metrics.cs` | Turns live frames + screen samples into a `Tick` twice a second; CSV logger |
| `src/Samplers.cs` | PresentMon process, DWM frame counter, screen darkness sampler |
| `src/NvidiaManager.cs` | NVIDIA driver settings (DRS) read/write with undo |
| `src/SmartCap.cs` | Smart-cap controller (no Windows code, tested against a simulated game) |
| `src/AntiCheat.cs` | Which games the smart cap must leave alone (list, processes, files) |
| `src/Rtss.cs` | Sets one game's RTSS frame limit, with undo; starts and stops the smart cap |
| `src/NvidiaLfc.cs` | Frame-doubling fix: finds each NVIDIA adapter's driver key via SetupAPI, writes `vrrFrameSplitBehavior` with undo, restarts the driver with pnputil |
| `src/DisplayManager.cs`, `WindowsVrr.cs`, `WindowsMpo.cs` | Refresh rate, Windows VRR flag, MPO switch, all with undo |
| `src/Advisor.cs` | Turns the last 30 s into suggested fixes; undo-all |
| `src/Storage.cs` | Safe file saving (`JsonFile`), settings, game profiles, undo journal (`%LOCALAPPDATA%\FlickerGuard`) |
| `src/MainForm.cs`, `MainForm.Pages.cs`, `BrightnessPage.cs` | Window and measuring loop; the tabs |
| `src/Charts.cs`, `BrightnessChart.cs`, `Ui.cs` | Charts; colors, fonts, buttons and tabs. Everything drawn by hand uses 100%-scaling pixels (`DrawnControl`) |

## License

FlickerGuard is released under the [MIT License](LICENSE).

It uses [NvAPIWrapper](https://github.com/falahati/NvAPIWrapper) by Soroush Falahati, which is licensed under the **GNU LGPL-3.0**, and the .NET runtime (MIT). The license texts and how to replace NvAPIWrapper with your own build are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

FlickerGuard is not affiliated with or endorsed by NVIDIA, LG or Microsoft.
