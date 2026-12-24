namespace FlickerGuard;

public class Recommendation
{
    public string Title = "";
    public string Detail = "";
    public int Priority;                 // higher = more important
    public string ActionLabel;           // null = info only
    public Func<string> Apply;           // returns error text or null
    public string Link;                  // optional web page
}

/// <summary>Looks at the last 30 seconds and suggests fixes, most useful first.</summary>
public static class Advisor
{
    public const string GsyncTweaksUrl = "https://github.com/Orbmu2k/NvidiaGsyncTweaks";
    public const string PresentMonUrl = "https://github.com/GameTechDev/PresentMon/releases";

    public static List<Recommendation> Build(MetricsEngine m, AppSettings cfg, DisplayInfo display)
    {
        var list = new List<Recommendation>();
        var recent = m.Last(30).Where(t => !t.App.Equals("flickerguard.exe", StringComparison.OrdinalIgnoreCase)).ToList(); // ignore our own window
        var window = m.Last(120).Where(t => !t.App.Equals("flickerguard.exe", StringComparison.OrdinalIgnoreCase)).ToList(); // keep advice visible while reading this tab
        int maxHz = display?.RefreshHz ?? 240;
        bool nv = NvidiaManager.Available;

        if (window.Count < 6)
        {
            list.Add(new Recommendation { Title = "Collecting data...", Detail = "Use your PC normally (desktop, a game menu) for ~30 seconds. Time spent looking at FlickerGuard itself is not counted.", Priority = 0 });
            return list;
        }

        // Prefer the last game seen in the past 2 minutes (you are probably looking at FlickerGuard right now)
        var game = window.Where(t => !MetricsEngine.IsDesktop(t.App)).GroupBy(t => t.App)
            .Where(g => g.Count() >= 10).OrderByDescending(g => g.Max(t => t.T)).FirstOrDefault();
        var activePool = recent.Count >= 6 ? recent : window;
        var byApp = game ?? activePool.GroupBy(t => t.App).OrderByDescending(g => g.Count()).First();
        string app = byApp.Key;
        var ticks = byApp.ToList();
        double avgRisk = ticks.Average(t => t.Risk);
        double avgDark = ticks.Average(t => t.DarkGrayPct);
        var fpsSorted = ticks.Select(t => t.Fps).Where(f => f > 0).OrderBy(f => f).ToList();
        double medFps = fpsSorted.Count > 0 ? fpsSorted[fpsSorted.Count / 2] : 0;
        double p10Fps = fpsSorted.Count > 0 ? fpsSorted[(int)(fpsSorted.Count * 0.1)] : 0;
        double avgJit = ticks.Average(t => t.JitterPct);
        bool isDesktop = MetricsEngine.IsDesktop(app);

        // 1) G-SYNC on for windowed apps -> the desktop and browsers run with VRR and flicker
        if (nv && m.GsyncMode == 2)
            list.Add(new Recommendation
            {
                Title = "Turn G-SYNC off for windowed apps (desktop flicker fix)",
                Detail = "G-SYNC is set to 'fullscreen and windowed', so the desktop, browsers and launchers run with VRR. " +
                         "Their frame rate jumps between ~0 and 240 fps, which makes dark grays flicker on OLED. " +
                         "'Fullscreen only' keeps VRR in games and gives the desktop a steady refresh.",
                Priority = isDesktop ? 100 : 70,
                ActionLabel = "Set G-SYNC to fullscreen only",
                Apply = () => { var e = NvidiaManager.SetGlobalGsyncMode(1); if (e == null) m.GsyncMode = 1; return e; }
            });

        // 2) No global cap -> recommended G-SYNC setup: cap a few fps under max refresh
        uint? globalCap = m.GlobalCap;
        if (nv && (globalCap ?? 0) == 0)
        {
            int cap = Math.Max(60, maxHz - Math.Max(3, maxHz / 40));
            list.Add(new Recommendation
            {
                Title = $"Set a global frame cap of {cap} fps",
                Detail = $"Standard G-SYNC advice: keep FPS a little under the {maxHz} Hz maximum so VRR never drops out at the top. " +
                         "Menus that run at 500+ fps also stop bouncing in and out of the VRR range.",
                Priority = 50,
                ActionLabel = $"Cap all games at {cap} fps",
                Apply = () => { var e = NvidiaManager.SetGlobal(NvidiaManager.FRL_FPS, (uint)cap); if (e == null) m.GlobalCap = (uint)cap; return e; }
            });
        }

        // Irregular, low-rate presents (typical for Electron/Chromium desktop apps: Claude, Discord, Spotify, VS Code...)
        double avgSpike = ticks.Average(t => t.SpikeRatio);
        bool alreadyOff = cfg.Profiles.Any(p => p.Exe.Equals(app, StringComparison.OrdinalIgnoreCase) && p.Vrr == "Off");
        if (!isDesktop && nv && !alreadyOff && medFps < 45 && (avgJit > 50 || avgSpike > 3))
            list.Add(new Recommendation
            {
                Title = $"Turn G-SYNC off just for {app}",
                Detail = $"{app} draws only now and then ({medFps:0} fps median, frame times vary {avgJit:0}%, spikes {avgSpike:0.0}x the average). " +
                         "Under VRR every irregular frame changes the panel's refresh rate, and on OLED that shows as dark grays pulsing, even when you just look at the window. " +
                         $"VRR state seen here: {ticks.Last().VrrState}. This sets NVIDIA's 'G-SYNC Application Mode' to Off for {app} only; games keep G-SYNC. Restart {app} afterwards.",
                Priority = 98,
                ActionLabel = $"G-SYNC off for {app}",
                Apply = () => SaveProfile(cfg, app, p => p.Vrr = "Off")
            });

        if (Chromiumish(app) && !WindowsMpo.IsDisabled() && (avgJit > 50 || avgSpike > 3))
            list.Add(new Recommendation
            {
                Title = "If it still flickers: turn off Multi-Plane Overlay (MPO)",
                Detail = "Chromium/Electron apps hand their window to the GPU as an 'overlay plane'. NVIDIA's support site has recommended turning MPO off when desktop apps flicker. " +
                         "Needs a restart. On Windows 11 24H2 and newer this switch may be ignored. Undo is on the Changes page.",
                Priority = 45,
                ActionLabel = "Turn MPO off (restart needed)",
                Apply = () => WindowsMpo.SetDisabled(true)
            });

        if (!isDesktop && avgRisk > 25)
        {
            // 3) Unstable FPS in a game/menu -> per-game cap at a level it can hold
            if (avgJit > 12 && nv && RiskModel.SuggestSteadyFpsCap(medFps, p10Fps, maxHz, cfg.LfcThresholdHz) is int cap)
            {
                string lfcNote = cap >= cfg.LfcThresholdHz + 8
                    ? $" Kept at {cap}+ fps to stay clear of frame doubling."
                    : $" Kept under {maxHz} Hz at a rate {app} can actually hold.";
                list.Add(new Recommendation
                {
                    Title = $"Cap {app} at {cap} fps to steady it",
                    Detail = $"FPS in {app} swings a lot (frame time variation {avgJit:0}%, 10% of the time below {p10Fps:0} fps). " +
                             "A cap the game can hold keeps the refresh rate steady, so brightness stays steady." + lfcNote,
                    Priority = 90,
                    ActionLabel = $"Cap {app} at {cap} fps",
                    Apply = () => SaveProfile(cfg, app, p => p.FpsCap = cap)
                });
            }

            // 4) FPS sits where NVIDIA's frame doubling (LFC) switches on and off -> panel flips ~60 <-> ~120 Hz
            var (engage, release) = nv ? LfcModel.Thresholds(cfg.VrrMinHz, maxHz, m.ActiveLfcSplit) : (cfg.LfcThresholdHz - 4.0, cfg.LfcThresholdHz + 0.0);
            bool lowestActive = nv && LfcModel.IsLowest(m.ActiveLfcSplit);
            if (engage > 0 && !lowestActive && medFps > engage - 6 && medFps < release + 8)
            {
                bool pending = m.LfcSplitPending && LfcModel.IsLowest(m.LfcSplit ?? 0);
                list.Add(new Recommendation
                {
                    Title = pending ? "Frame-doubling fix is set: restart the driver to use it" : "FPS sits where NVIDIA frame doubling flips on and off",
                    Detail = $"{app} runs at about {medFps:0} fps. With NVIDIA's default, frame doubling (LFC) switches on below ~{engage:0.#} fps and off above ~{release:0.#} fps " +
                             $"on this {maxHz} Hz monitor, so the panel jumps between ~{medFps:0} Hz and ~{medFps * 2:0} Hz. OLEDs show that jump as gamma flicker. " +
                             (nv ? $"FlickerGuard's frame-doubling fix makes the driver double only below the monitor's {cfg.VrrMinHz} Hz minimum. " +
                                   "It applies after a display-driver restart (Fixes tab, close games first) or a Windows restart. Other option: cap the game at 50 fps."
                                 : "Cap at 50 fps (doubling always on) or lower settings to stay above 70 fps."),
                    Priority = 85,
                    ActionLabel = nv && !pending ? "Use frame-doubling fix (lowest multiplier)" : null,
                    Apply = nv && !pending ? () => { var e = NvidiaLfc.Set(LfcModel.LowestMultiplier); if (e == null) { m.LfcSplit = LfcModel.LowestMultiplier; m.LfcSplitPending = true; NvidiaLfc.MarkPending(cfg, true); } return e; } : null,
                });
            }

            // 5) Dark + risky for a long time -> VRR off for this one app
            if (avgDark > 25 && avgRisk > 45 && nv)
                list.Add(new Recommendation
                {
                    Title = $"Turn VRR off just for {app}",
                    Detail = $"{app} shows lots of dark gray ({avgDark:0}% of the screen) and the risk stays high. " +
                             $"Running it at a fixed {maxHz} Hz removes VRR flicker completely; turn on V-Sync in the game or cap FPS to avoid tearing.",
                    Priority = 60,
                    ActionLabel = $"VRR off for {app}",
                    Apply = () => SaveProfile(cfg, app, p => p.Vrr = "FixedRefresh")
                });
        }

        // 6) Windows' own VRR for windowed games
        if (WindowsVrr.Get("VRROptimizeEnable") != false && (isDesktop || ticks.Any(t => !t.Fullscreen && t.VrrLikely)) && avgRisk > 15)
            list.Add(new Recommendation
            {
                Title = "Turn off Windows 'Variable refresh rate' for windowed games",
                Detail = "Windows can force VRR on older DirectX games running in a window. If flicker shows up in windowed or borderless games, turning this off helps. " +
                         "(Same switch as Settings > System > Display > Graphics > Advanced graphics settings.)",
                Priority = 40,
                ActionLabel = "Turn off Windows VRR boost",
                Apply = () => WindowsVrr.Set("VRROptimizeEnable", false)
            });

        // 7) No PresentMon -> desktop-level data only
        if (activePool.All(t => t.Source.StartsWith("DWM")))
            list.Add(new Recommendation
            {
                Title = "Install PresentMon for exact game frame times",
                Detail = "Right now only the desktop frame counter is measured. Download the 'PresentMon-x.y.z-x64.exe' console file, put it next to FlickerGuard.exe (or pick it on the Setup tab), and restart monitoring.",
                Priority = 30,
                Link = PresentMonUrl
            });

        // 7b) A big dark-gray area that hasn't changed for a long time -> OLED static dimming can crush near-black
        var staticPool = recent.Count >= 6 ? recent : window;
        var staticTicks = staticPool.Where(t => t.StaticDarkSec > 0).ToList();
        double longestStatic = staticPool.Count > 0 ? staticPool.Max(t => t.StaticDarkSec) : 0;
        if (longestStatic >= 45 && staticTicks.Count > 0 && staticTicks.Average(t => t.StaticDarkPct) >= 25)
            list.Add(new Recommendation
            {
                Title = "Static dark-gray screen: near-black may crush",
                Detail = $"About {staticTicks.Average(t => t.StaticDarkPct):0}% of the screen has been the same dark gray for {longestStatic:0} s. " +
                         "OLED monitors slowly dim static images to protect against burn-in, and on dark grays this can look like a dark patch that grows, " +
                         "then snaps back when the picture moves. This is not VRR flicker, so G-SYNC fixes won't change it. " +
                         "Moving the mouse or the menu resets it. Check the monitor's static-image brightness protection settings (on LG: in the OSD under Picture or General).",
                Priority = 55
            });

        // 8) Always-useful tips
        list.Add(new Recommendation
        {
            Title = "Monitor-side tips for the LG 27GR95QE",
            Detail = "Keep the monitor firmware up to date (LG releases fixes via LG Switch / OnScreen Control). " +
                     "VRR flicker comes from the panel itself: no software removes it 100%. The best results come from steady FPS (caps), " +
                     "fixed refresh on the desktop, and avoiding the 58-65 fps zone.",
            Priority = 1
        });

        if (avgRisk < 10 && list.All(r => r.Priority < 50))
            list.Insert(0, new Recommendation { Title = "Looking good", Detail = $"Average flicker risk over the last 30 s is {avgRisk:0}/100 for {app}.", Priority = 200 });

        return list.OrderByDescending(r => r.Priority).ToList();
    }

    static readonly string[] ChromiumApps = { "claude", "chrome", "msedge", "discord", "slack", "spotify", "code", "teams", "ms-teams", "notion", "obsidian", "steamwebhelper", "nvidia app", "brave", "opera", "electron" };
    public static bool Chromiumish(string exe) => ChromiumApps.Any(a => (exe ?? "").ToLowerInvariant().StartsWith(a));

    /// <summary>Create/update a per-game profile and apply its driver settings right away.</summary>
    public static string SaveProfile(AppSettings cfg, string exe, Action<AppProfile> change)
    {
        var p = cfg.Profiles.FirstOrDefault(x => x.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase));
        if (p == null) { p = new AppProfile { Exe = exe.ToLowerInvariant() }; cfg.Profiles.Add(p); }
        change(p);
        cfg.Save();
        return ApplyDriverParts(p);
    }

    /// <summary>FPS cap and VRR on/off are stored inside the NVIDIA driver for that exe (they work even when FlickerGuard is closed).</summary>
    public static string ApplyDriverParts(AppProfile p)
    {
        if (!NvidiaManager.Available) return "NVIDIA driver API not available.";
        string err = p.FpsCap > 0
            ? NvidiaManager.SetApp(p.Exe, NvidiaManager.FRL_FPS, (uint)p.FpsCap)
            : NvidiaManager.ClearApp(p.Exe, NvidiaManager.FRL_FPS);
        if (err != null) return err;
        // "Off" = G-SYNC Application Mode off for this exe (the Blur Busters / Profile Inspector way, no screen blanking on focus change)
        // "FixedRefresh" = G-SYNC Application State "fixed refresh"
        return p.Vrr switch
        {
            "Off" => NvidiaManager.SetApp(p.Exe, NvidiaManager.VRR_MODE, 0) ?? NvidiaManager.ClearApp(p.Exe, NvidiaManager.VRR_APP_OVERRIDE),
            "FixedRefresh" => NvidiaManager.SetApp(p.Exe, NvidiaManager.VRR_APP_OVERRIDE, 4) ?? NvidiaManager.ClearApp(p.Exe, NvidiaManager.VRR_MODE),
            _ => NvidiaManager.ClearApp(p.Exe, NvidiaManager.VRR_MODE) ?? NvidiaManager.ClearApp(p.Exe, NvidiaManager.VRR_APP_OVERRIDE)
        };
    }

    public static string UndoAll()
    {
        var errors = new List<string>();
        foreach (var rec in UndoJournal.Items.Reverse())
        {
            string err = rec.Kind switch
            {
                "refresh" => DisplayManager.Restore(rec),
                "registry" => WindowsVrr.Restore(rec),
                "registry-mpo" => WindowsMpo.Restore(rec),
                "registry-lfc" => NvidiaLfc.Restore(rec),
                "rtss-cap" => Rtss.Restore(rec),
                "drs-global" or "drs-app" => NvidiaManager.Restore(rec),
                _ => null
            };
            if (err == null) UndoJournal.Remove(rec.Key); else errors.Add(rec.Description + ": " + err);
        }
        return errors.Count == 0 ? null : string.Join("\n", errors);
    }

    public static string UndoOne(ChangeRecord rec)
    {
        string err = rec.Kind switch
        {
            "refresh" => DisplayManager.Restore(rec),
            "registry" => WindowsVrr.Restore(rec),
            "registry-mpo" => WindowsMpo.Restore(rec),
            "registry-lfc" => NvidiaLfc.Restore(rec),
            "rtss-cap" => Rtss.Restore(rec),
            _ => NvidiaManager.Restore(rec)
        };
        if (err == null) UndoJournal.Remove(rec.Key);
        return err;
    }
}
