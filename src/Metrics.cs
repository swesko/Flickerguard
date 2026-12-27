using System.Collections.Concurrent;
using System.Diagnostics;

namespace FlickerGuard;

/// <summary>One row of measurements, taken twice per second.</summary>
public class Tick
{
    public DateTime Time;
    public double T;                // seconds since app start
    public string App = "";         // foreground program
    public string Source = "";      // PresentMon / DWM counter
    public double Fps;
    public double FrameMs;          // average frame time
    public double FrameP99Ms;       // worst 1% frame time
    public double JitterPct;        // frame time variation (coefficient of variation, %)
    public double PanelHzEst;       // estimated real panel refresh (VRR follows fps; LFC doubles it at low fps)
    public int LfcMultiplier;       // 1 = no frame doubling, 2 = doubled, ...
    public string LfcMode = "";     // NVIDIA frame-doubling mode the driver uses: default / lowest / 0x... (empty = not NVIDIA)
    public double WindowsHz;        // refresh rate set in Windows (max for VRR)
    public double MeanLuma;
    public double DarkGrayPct;
    public double StaticDarkPct;    // % of screen that is dark gray and has not changed since the last sample
    public double StaticDarkSec;    // how long a big static dark-gray area has been on screen
    public bool Fullscreen;
    public bool VrrLikely;
    public double Risk;             // 0..100 flicker risk
    public uint? GsyncMode;         // driver global G-SYNC mode at that moment
    public uint? AppMode;           // per-app "G-SYNC Application Mode" from the driver profile (0 off, 1 fullscreen, 2 fs+windowed)
    public uint? AppOverride;       // per-app "G-SYNC Application State" (1 force off, 2 disallow, 4 fixed refresh)
    public string PresentMode = ""; // from PresentMon, e.g. "Hardware: Independent Flip" (= treated as fullscreen by G-SYNC)
    public string VrrState = "";    // plain-language VRR verdict
    public double VrrFactor;        // 0..1 used in the score
    public double SpikeRatio;       // worst 1% frame time / average
    public string RiskWhy = "";
    public double[] RecentFrameMs = Array.Empty<double>();
    public int Pid;                 // process in front
    public (double Ms, double GpuMs)[] NewFrames = Array.Empty<(double, double)>(); // the app's own frames since the last tick (for the smart cap)
    public bool GeneratedFrames;    // DLSS / FSR / XeSS Frame Generation seen
    public double GpuMs = double.NaN;   // average GPU time per frame (NaN = PresentMon doesn't report it)
    public int SmartCap;            // cap set by the smart cap (0 = not active)
    public string SmartCapState = "";
    public LightReading Light;      // brightness of the app in front (null = not read)
}

/// <summary>
/// Turns raw frames + screen brightness into a "flicker risk" score.
///
/// Why: OLED panels change their gamma slightly with refresh rate. With VRR the refresh rate follows the game's FPS,
/// so when FPS jumps around (loading screens, menus, the desktop going from idle to moving), the brightness of dark-gray
/// pixels changes and you see flicker. It is worst when:
///   1) VRR (G-SYNC) is active for that app,
///   2) the frame rate is low and/or unstable (or flips in and out of NVIDIA's LFC frame-doubling, ~58-65 fps),
///   3) the picture has lots of near-black gray.
/// Score = 100 x VRR x (0.2 + 0.8 x Dark) x (0.3 x LowFps + 0.7 x Instability)     each factor 0..1
/// </summary>
public sealed class MetricsEngine
{
    readonly StaticDarkTracker _staticDark = new();
    double _lastTickT;
    readonly ConcurrentQueue<FrameSample> _incoming = new();
    readonly List<FrameSample> _frames = new();
    public readonly List<Tick> History = new();
    public readonly object HistoryLock = new();
    public readonly Stopwatch Clock = Stopwatch.StartNew();
    public readonly DwmSampler Dwm = new();

    public void AddFrame(FrameSample f) => _incoming.Enqueue(f);

    // VRR settings read from the driver (refreshed by the UI every few seconds)
    public uint? GlobalCap;                              // NVIDIA global Max Frame Rate (null = off/unknown)
    public bool NvidiaKnown;                             // driver settings could be read
    /// <summary>The value the running driver actually uses (a pending change only counts after a driver restart).</summary>
    public uint ActiveLfcSplit => (LfcSplitPending ? LfcRunning : LfcSplit) ?? LfcModel.NvidiaDefault;
    public uint? LfcRunning;                             // value the driver started with, while a change is pending
    public uint? LfcSplit;                               // NVIDIA vrrFrameSplitBehavior (null = driver default)
    public bool LfcSplitPending;                         // value changed but the driver has not been restarted yet
    public uint? GsyncMode;                              // 0 off, 1 fullscreen only, 2 fullscreen + windowed, null unknown
    public Func<string, (uint? mode, uint? state)> AppVrr = _ => (null, null);

    static readonly HashSet<string> DesktopApps = new(StringComparer.OrdinalIgnoreCase)
        { "explorer.exe", "dwm.exe", "searchhost.exe", "startmenuexperiencehost.exe", "shellexperiencehost.exe", "idle", "flickerguard.exe" };

    public static bool IsDesktop(string exe) => DesktopApps.Contains(exe ?? "");

    public Tick Compute(ScreenStats screen, DisplayInfo display, AppSettings cfg)
    {
        double now = Clock.Elapsed.TotalSeconds, before = _lastTickT;
        _lastTickT = now;
        Dwm.Sample(now);
        while (_incoming.TryDequeue(out var f)) _frames.Add(f);
        _frames.RemoveAll(f => f.T < now - 3);

        // what is in front?
        var hwnd = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        string exe = ForegroundApp.Name(hwnd, pid) ?? "idle";
        bool fullscreen = false;
        if (display != null && !Native.IsZoomed(hwnd) && Native.GetWindowRect(hwnd, out var r) && !IsDesktop(exe)) // maximized windows are not fullscreen
            fullscreen = r.Left <= display.Bounds.Left && r.Top <= display.Bounds.Top && r.Right >= display.Bounds.Right && r.Bottom >= display.Bounds.Bottom;

        // Frames of the app in front. Slow apps (a desktop app redrawing a few times a second) get a 3 s window,
        // otherwise they would fall back to the desktop's numbers and look calm.
        List<FrameSample> AppFrames(Func<FrameSample, bool> who)
        {
            var w = _frames.Where(f => f.T >= now - 1.0 && who(f)).ToList();
            if (w.Count < 4) w = _frames.Where(f => f.T >= now - 3.0 && who(f)).ToList();
            // an app can have several swap chains (browser video, overlays): use the busiest one
            return w.Count == 0 ? w : w.GroupBy(f => f.SwapChain).OrderByDescending(g => g.Count()).First().ToList();
        }
        bool desktop = IsDesktop(exe);
        var win = desktop ? new List<FrameSample>() : AppFrames(f => f.Pid == pid);
        string source = "PresentMon";
        if (win.Count < 2)
        {
            win = AppFrames(f => f.App.Equals("dwm.exe", StringComparison.OrdinalIgnoreCase));
            source = desktop ? "PresentMon (desktop/DWM)" : "PresentMon (desktop/DWM, app sent no frames)";
        }

        var t = new Tick { Time = DateTime.Now, T = now, App = exe, Fullscreen = fullscreen, WindowsHz = display?.RefreshHz ?? Dwm.NominalHz, Pid = (int)pid };
        if (win.Count >= 2)
        {
            // what the panel follows under VRR is when frames are SHOWN; use display-change times when PresentMon gives them
            var shown = win.Select(f => f.DisplayMs).Where(v => !double.IsNaN(v) && v > 0).ToArray();
            var ms = shown.Length >= Math.Max(2, win.Count / 2) ? shown : win.Select(f => f.FrameMs).ToArray();
            // the desktop compositor's own present mode says nothing about the app, so only keep it for real app frames
            t.PresentMode = source == "PresentMon" ? (win[^1].PresentMode ?? "") : "Composed (desktop)";
            var (mean, p99, cv) = RiskModel.FrameStats(ms);
            t.Fps = 1000.0 / mean;
            t.FrameMs = mean;
            t.FrameP99Ms = p99;
            t.JitterPct = cv;
            t.RecentFrameMs = ms;
            t.Source = source;
            if (source == "PresentMon")
            {
                var fresh = win.Where(f => f.T > before).ToList();
                t.NewFrames = fresh.Where(f => !f.Generated).Select(f => (f.FrameMs, f.GpuMs)).ToArray();
                t.GeneratedFrames = win.Count(f => f.Generated) * 10 > win.Count;
                var gpu = win.Where(f => !double.IsNaN(f.GpuMs) && f.GpuMs > 0).Select(f => f.GpuMs).ToList();
                if (gpu.Count > 0) t.GpuMs = gpu.Average();
            }
        }
        else
        {
            t.Fps = Dwm.Fps; t.FrameMs = Dwm.Fps > 0 ? 1000 / Dwm.Fps : 0; t.FrameP99Ms = t.FrameMs;
            t.Source = "DWM counter (install PresentMon for per-game frame times)";
            // no per-frame data: estimate instability from how much the desktop rate moved since last tick
            lock (HistoryLock)
            {
                var prev = History.LastOrDefault();
                t.JitterPct = prev != null && prev.Fps > 0 ? Math.Min(100, 100 * Math.Abs(t.Fps - prev.Fps) / Math.Max(prev.Fps, t.Fps)) : 0;
            }
        }

        // Is VRR active for what's on screen? Driver settings + how the app presents (PresentMon) decide.
        var (appMode, appState) = desktop ? ((uint?)null, (uint?)null) : AppVrr(exe);
        var verdict = RiskModel.DecideVrr(NvidiaKnown, GsyncMode, appMode, appState,
            desktop && t.PresentMode == "" ? "Composed (desktop)" : t.PresentMode, fullscreen);
        bool vrr = verdict.Likely;
        string state = verdict.State; double vrrF = verdict.Factor;
        t.VrrLikely = vrr; t.VrrState = state; t.VrrFactor = vrrF;
        t.GsyncMode = GsyncMode; t.AppMode = appMode; t.AppOverride = appState;

        // Estimated real panel refresh with VRR + LFC
        t.LfcMode = !NvidiaKnown ? "" : LfcModel.IsLowest(ActiveLfcSplit) ? "lowest" : ActiveLfcSplit == LfcModel.NvidiaDefault ? "default" : $"0x{ActiveLfcSplit:X8}";
        double maxHz = Math.Max(60, t.WindowsHz);
        if (vrr && t.Fps > 1)
        {
            int prev; lock (HistoryLock) prev = History.Count > 0 ? Math.Max(1, History[^1].LfcMultiplier) : 1;
            // NVIDIA: model the driver's real choice (with hysteresis); other GPUs: simple threshold from Settings
            int m = NvidiaKnown
                ? LfcModel.ChooseMultiplier(t.Fps, cfg.VrrMinHz, maxHz, ActiveLfcSplit, prev)
                : RiskModel.LfcMultiplier(t.Fps, cfg.LfcThresholdHz, maxHz);
            t.LfcMultiplier = m;
            t.PanelHzEst = Math.Min(maxHz, t.Fps * m);
        }
        else { t.LfcMultiplier = 1; t.PanelHzEst = maxHz; }

        // ---- risk score ----
        t.MeanLuma = screen.MeanLuma; t.DarkGrayPct = screen.DarkGrayPct;
        t.StaticDarkPct = screen.Ok ? screen.StaticDarkPct : 0;
        t.StaticDarkSec = _staticDark.Update(t.Time, t.StaticDarkPct, screen.Ok);
        int flips;
        lock (HistoryLock)
            flips = RiskModel.CountLfcCrossings(History.Skip(Math.Max(0, History.Count - 10)).Select(h => h.LfcMultiplier).Append(t.LfcMultiplier));
        t.SpikeRatio = t.FrameMs > 0 ? t.FrameP99Ms / t.FrameMs : 0;
        var b = RiskModel.Score(vrrF, screen.DarkGrayPct, t.Fps, t.JitterPct, t.SpikeRatio, flips);
        t.Risk = b.Risk;
        double dark = b.Dark, low = b.Low, jitter = b.Jitter, spikes = b.Spikes, lfc = b.Lfc;

        var why = new List<string>();
        why.Add("VRR " + state);
        if (dark > 0.4) why.Add($"{screen.DarkGrayPct:0}% of screen is dark gray");
        if (jitter > 0.4) why.Add($"frame times vary {t.JitterPct:0}%");
        if (spikes > 0.4) why.Add($"frame-time spikes ({t.SpikeRatio:0.0}x the average)");
        if (lfc > 0.3) why.Add("FPS crossing NVIDIA's frame-doubling (LFC) point");
        if (low > 0.5 && t.Fps > 0) why.Add($"low FPS ({t.Fps:0})");
        t.RiskWhy = why.Count == 0 ? "Nothing risky right now" : string.Join(", ", why);

        lock (HistoryLock)
        {
            History.Add(t);
            if (History.Count > 3600) History.RemoveRange(0, History.Count - 3600); // keep 30 min
            // single frame times are only shown for the last minute; dropping older ones saves many MB in a long session
            for (int i = History.Count - 130; i >= 0 && History[i].RecentFrameMs.Length + History[i].NewFrames.Length > 0; i--)
            {
                History[i].RecentFrameMs = Array.Empty<double>(); History[i].NewFrames = Array.Empty<(double, double)>();
            }
        }
        return t;
    }

    public List<Tick> Last(double seconds)
    {
        lock (HistoryLock)
        {
            if (History.Count == 0) return new();
            double from = History[^1].T - seconds;
            int i = History.Count;
            while (i > 0 && History[i - 1].T >= from) i--;
            return History.GetRange(i, History.Count - i);
        }
    }
}

/// <summary>Name of the program in front. Remembered while the same window stays in front, instead of asking Windows twice a second.</summary>
static class ForegroundApp
{
    static readonly object Gate = new();
    static IntPtr _hwnd; static uint _pid; static string _name;

    /// <summary>For example "game.exe", or null when it can't be found.</summary>
    public static string Name(IntPtr hwnd, uint pid)
    {
        if (pid == 0) return null;
        lock (Gate)
        {
            if (hwnd == _hwnd && pid == _pid) return _name;
            try { using var p = Process.GetProcessById((int)pid); _name = p.ProcessName + ".exe"; _hwnd = hwnd; _pid = pid; return _name; }
            catch { _pid = 0; return null; }
        }
    }
}

/// <summary>Writes every tick to a CSV file you can open in Excel / Power BI / Python.</summary>
public sealed class CsvLogger : IDisposable
{
    readonly object _gate = new();
    StreamWriter _w;
    public string FilePath { get; private set; }

    /// <summary>A full disk or a locked folder must not stop the measuring, so errors only go to app.log.</summary>
    public void Write(Tick t)
    {
        try { WriteRow(t); } catch (Exception ex) { AppPaths.Log("CSV not written: " + ex.Message); }
    }

    void WriteRow(Tick t)
    {
        lock (_gate)
        {
            if (_w == null)
            {
                FilePath = Path.Combine(AppPaths.Logs, $"session_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
                _w = new StreamWriter(FilePath) { AutoFlush = true };
                _w.WriteLine("time,app,source,fps,frame_ms,frame_p99_ms,jitter_pct,windows_hz,panel_hz_est,lfc_multiplier,fullscreen,vrr_likely,mean_luma,dark_gray_pct,risk,risk_reason,gsync_mode,app_gsync_mode,app_vrr_override,present_mode,vrr_state,vrr_factor,spike_ratio,static_dark_pct,static_dark_s,lfc_mode,gpu_ms,smart_cap,smart_cap_state,hdr_on,peak_nits,avg_nits,peak_pct_of_sdr_white");
            }
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            _w.WriteLine(string.Join(",",
                t.Time.ToString("yyyy-MM-dd HH:mm:ss.f", ci), Q(t.App), Q(t.Source),
                t.Fps.ToString("0.0", ci), t.FrameMs.ToString("0.00", ci), t.FrameP99Ms.ToString("0.00", ci), t.JitterPct.ToString("0.0", ci),
                t.WindowsHz.ToString("0", ci), t.PanelHzEst.ToString("0", ci), t.LfcMultiplier, t.Fullscreen ? 1 : 0, t.VrrLikely ? 1 : 0,
                t.MeanLuma.ToString("0.0", ci), t.DarkGrayPct.ToString("0.0", ci), t.Risk.ToString("0.0", ci), Q(t.RiskWhy),
                t.GsyncMode?.ToString() ?? "", t.AppMode?.ToString() ?? "", t.AppOverride?.ToString() ?? "", Q(t.PresentMode), Q(t.VrrState),
                t.VrrFactor.ToString("0.00", ci), t.SpikeRatio.ToString("0.0", ci),
                t.StaticDarkPct.ToString("0.0", ci), t.StaticDarkSec.ToString("0", ci),
                Q(t.LfcMode), double.IsNaN(t.GpuMs) ? "" : t.GpuMs.ToString("0.00", ci), t.SmartCap, Q(t.SmartCapState),
                t.Light == null ? "" : t.Light.Hdr ? "1" : "0",
                t.Light is { Hdr: true } ? t.Light.Peak.ToString("0.0", ci) : "", t.Light is { Hdr: true } ? t.Light.Average.ToString("0.0", ci) : "",
                t.Light is { Hdr: false } ? (100 * t.Light.Peak).ToString("0.0", ci) : ""));
        }
    }

    static string Q(string s) => "\"" + (s ?? "").Replace("\"", "'") + "\"";

    public void Stop() { lock (_gate) { try { _w?.Dispose(); } catch { } _w = null; } }
    public void Dispose() => Stop();
}
