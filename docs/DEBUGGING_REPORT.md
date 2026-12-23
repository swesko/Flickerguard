# FlickerGuard v0.2 debugging and validation report

Dec 23, 2026

## Summary

A full review of FlickerGuard v0.2.0 found 11 bugs (3 high, 4 medium, 4 low), all fixed in **v0.2.1**. The two most important explain the tester’s report that the app looked calm while the Claude desktop app flickered badly. First, slow apps were measured with the desktop’s frames. Second, G-SYNC changes made outside the app were never re-read. Since then, 40 new unit tests cover the risk formula, the VRR verdict, frame-doubling math, PresentMon parsing and the undo journal, and all pass. The Windows build compiles cleanly. The G-SYNC driver setting IDs were cross-checked against NVIDIA Profile Inspector and are correct.

Still unverified: everything that only runs on Windows. That covers the window, driver writes, refresh switching and live capture, because the testing machine runs Linux. The checklist under “Not verified yet” covers those parts in about 10 minutes on the real PC.

## Scope and method

FlickerGuard is a Windows app, and the test machine runs Linux, so testing combined four checks that don’t need Windows. Behavior that does need Windows is listed separately under “Not verified yet”.

1. **Line-by-line code review** of all 13 source files (about 2,500 lines of C#), looking for logic errors, state that drifts out of sync, threading problems and anything the UI shows that the code doesn’t back up.
2. **Cross-checking driver setting IDs** against NVIDIA’s public `NvApiDriverSettings.h` header and the setting names in NVIDIA Profile Inspector.
3. **Automated unit tests** on the platform-independent logic: the flicker-risk formula, the VRR verdict, frame-doubling (LFC) math, PresentMon CSV parsing and the undo journal. To make this possible, that logic was moved into its own file with no Windows dependencies.
4. **Replaying a tester’s earlier session logs** (2,326 rows) through the new risk formula, to check that it now matches what the tester saw: severe flicker in the Claude desktop app, none in Firefox.

Every fix was rebuilt as a Windows release with the .NET 8 SDK, with zero compiler errors and warnings.

## Bugs found and fixed in v0.2.1

The review found 11 bugs: 3 high, 4 medium and 4 low. All are fixed in v0.2.1. The top two can explain why the app felt wrong for slow desktop apps like Claude.

| # | Severity | What the tester sees | Root cause | Fix | Verified by |
| --- | --- | --- | --- | --- | --- |
| 1 | High | A desktop app that redraws only now and then (Claude while idle) looks calm, even when it flickers | With fewer than 2 frames in the last 1 s, the app fell back to the desktop compositor’s numbers | Slow apps get a 3 s window, and the data source says when the app sent no frames | Code review, build |
| 2 | High | The VRR verdict stays wrong after G-SYNC is changed in NVIDIA Control Panel or the NVIDIA App | Driver settings were read only at startup and when the Fixes tab opened | Re-read every 30 s, including per-app settings | Code review, build |
| 3 | High | A refresh rate picked by hand on the Fixes tab switches back within 2 s | The game-profile watcher kept forcing the “Desktop refresh rate” every 2 s | Applied once at startup and when a profiled game closes | Code review, build |
| 4 | Medium | Exclusive-fullscreen games count as “VRR off” when G-SYNC is fullscreen only | Only “Independent Flip” was treated as fullscreen. Exclusive fullscreen shows up as “Legacy Flip” | Both count as the fullscreen path | Unit test |
| 5 | Medium | Wrong VRR verdict when an app sends no frames | The desktop compositor’s present mode was read as if it were the app’s | The desktop’s present mode is labeled as such and ignored for the app | Code review, unit test |
| 6 | Medium | Memory keeps growing while monitoring is paused | PresentMon frames kept queuing with nothing reading them | Frames are dropped while paused | Code review |
| 7 | Medium | After “Undo everything”, Game profiles still show FPS caps and G-SYNC off. The next Save re-applies them without saying so | Undo restored the driver but not the profile table | Undo everything also clears those columns | Code review |
| 8 | Low | An empty “FlickerGuard - app.exe” profile can be left in the NVIDIA driver | Undoing one change could drop the note to delete the profile at the end | That note passes to the next change still using the profile | Code review, unit test (journal) |
| 9 | Low | Apps set to ULMB count as VRR on | Application State 3 (ULMB) wasn’t treated as off | Treated as off | Unit test |
| 10 | Low | “Resume monitoring” text gets cut off | Buttons didn’t resize when their text changed | Buttons grow to fit | Code review |
| 11 | Low | The window always says v0.2.0 | Version text was typed by hand | Read from the build | Build |

**Checked and found correct:** the G-SYNC setting IDs v0.2.0 writes match NVIDIA Profile Inspector’s names: Global Mode `0x1094F1F7`, Application Mode `0x1194F158` and Application State `0x10A879CF` ([Profile Inspector setting list](https://github.com/Orbmu2k/nvidiaProfileInspector)). The frame-cap ID `0x10835002` matches NVIDIA’s [NvApiDriverSettings.h](https://github.com/NVIDIA/nvapi).

## Validation results

All 40 unit tests pass, and the v0.2.1 Windows build compiles with 0 errors and 0 warnings. Replaying the old log confirms that the old score missed Claude only because of a wrong VRR verdict.

**Unit tests** (`tests/`, run with `dotnet test`, any OS)

| Area | Tests | What they prove |
| --- | --- | --- |
| VRR verdict | 13 | Global vs per-app G-SYNC mode, force off / ULMB / fixed refresh, “disallow”, the fullscreen paths (Independent Flip and Legacy Flip), unreadable driver |
| LFC frame doubling | 9 | Multiplier at 240, 62, 61, 30, 2 and 0 fps. Idle 31x→32x changes don’t count as crossings |
| Risk score | 9 | Steady 237 fps is low, VRR off caps the score at 25, the Claude-like pattern scores 75+, spikes alone raise it, pure black is ignored, the score never passes 100, missing values don’t break it |
| PresentMon parsing | 7 | PresentMon 1.x and 2.x columns, “NA” cells, short or bad lines, header read once, French-style decimal commas on Windows |
| Undo journal and settings | 2 | The first original value is kept through later changes, and settings and profiles save and load |

**Replay of the earlier log** (only rows with PresentMon frames, average risk out of 100)

| App | Rows | Old score (v0.1) | v0.2.1 if VRR is on | v0.2.1 if VRR is off |
| --- | --- | --- | --- | --- |
| claude.exe | 811 | 10 | 95 | 24 |
| firefox.exe | 475 | 8 | 73 | 18 |
| explorer.exe | 100 | 65 | 76 | 19 |
| NVIDIA App.exe | 81 | 11 | 98 | 25 |

With VRR on, Claude now scores 95, which matches the severe flicker the tester saw. The old score was 10 only because v0.1 trusted a driver profile entry that said G-SYNC was off for Claude.

The replay can’t separate Claude from Firefox. In the v0.1 log, Firefox’s numbers mix several swap chains (page, video, overlays), so its frame-time variation looks huge, with a median of 376%. v0.2.1 measures only the busiest swap chain and records the present mode and the VRR verdict per row. One new log is enough to confirm which apps really run with VRR on.

**Build checks:** `dotnet publish` (win-x64, self-contained, single file) succeeded for v0.2.1. The new GitHub workflow runs the tests on Linux and builds the exe on Windows for every push.

## Not verified yet (needs the real PC)

None of the Windows-only parts have run on a real PC under test: the window and its new look, the NVIDIA driver writes, the refresh-rate switch, PresentMon capture and the screen sampler. They compile, and the code paths were reviewed. Please run this checklist on the PC with v0.2.1 and report any line that fails.

- [ ] The app opens with tabs, a violet accent and a dark title bar. Text isn’t cut off at your Windows scaling.
- [ ] The pills at the top show your monitor, the real G-SYNC mode and “PresentMon: live”.
- [ ] Change G-SYNC in NVIDIA Control Panel while FlickerGuard runs. The G-SYNC pill updates within 30 s.
- [ ] Pick a refresh rate on the Fixes tab. It stays put and doesn’t switch back after a few seconds.
- [ ] With Claude in front and idle, the “VRR for this app” tile and the CSV `present_mode` column show what Windows does with its window. “Independent Flip” would confirm the theory from the earlier logs.
- [ ] Fixes → G-SYNC off for one app → `claude.exe`, then restart Claude. The flicker stops, and the Changes / Undo page lists the change.
- [ ] Undo that change. NVIDIA Profile Inspector shows no leftover “FlickerGuard - claude.exe” profile.
- [ ] Pause monitoring for a few minutes. Memory use in Task Manager stays flat, and Resume works.

Known limits that remain: exclusive-fullscreen games can block the screenshot used for the dark-gray measurement, the panel refresh shown is an estimate, and the MPO switch may be ignored by Windows 11 24H2 and newer.

## Repository and how others can help

The code lives in this repository.

What goes in it:

- `src/`: the app (C#, .NET 8, WinForms)
- `tests/`: the 40 unit tests, which run on any OS
- `.github/workflows/build.yml`: runs the tests and builds `FlickerGuard.exe` on Windows for every push
- `README.md`, with a code map, plus this report as `docs/DEBUGGING_REPORT.md`

What stays out: release zips, build output and all personal session logs (`session_*.csv` is in `.gitignore`).

**How collaborators can help debug**

1. Build with `dotnet publish src/FlickerGuard.csproj -c Release -o out`, or download the exe from the latest GitHub Actions run.
2. Run the app as admin, reproduce the problem, then open an issue with three things: what they saw, `%LOCALAPPDATA%\FlickerGuard\app.log`, and a short CSV log from the same minutes (from `%LOCALAPPDATA%\FlickerGuard\logs`).
3. For logic changes, add a test in `tests/` and run `dotnet test` before pushing.
