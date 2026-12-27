namespace FlickerGuard;

/// <summary>One frame reported by PresentMon.</summary>
public record FrameSample(double T, string App, int Pid, double FrameMs, double DisplayMs, string PresentMode, string SwapChain,
    double GpuMs = double.NaN, bool Generated = false);

/// <summary>
/// The flicker-risk math, kept free of any Windows code so it can be unit tested on any OS.
///
/// Why flicker happens: OLED panels change their gamma slightly with refresh rate. With VRR the refresh rate follows
/// the app's frame rate, so when frames arrive unevenly (menus, loading screens, desktop apps that redraw now and then)
/// dark-gray pixels change brightness and you see flicker. Worst when:
///   1) VRR (G-SYNC) is active for that app,
///   2) frames are slow and/or uneven (or flip in and out of NVIDIA's LFC frame doubling, ~58-65 fps),
///   3) the picture has lots of near-black gray.
/// Score = 100 x VRR x (0.2 + 0.8 x Dark) x (0.3 x LowFps + 0.7 x Instability)     each factor 0..1
/// Instability = max(frame-time variation, frame-time spikes, LFC crossings).
/// </summary>
public static class RiskModel
{
    public readonly record struct VrrVerdict(string State, double Factor)
    {
        public bool Likely => Factor >= 0.6;
    }

    /// <summary>
    /// Decide whether VRR is active, from the NVIDIA settings and PresentMon's present mode.
    /// globalMode / appMode: 0 off, 1 fullscreen only, 2 fullscreen + windowed ("GSYNC - Global Mode" 0x1094F1F7 / "Application Mode" 0x1194F158).
    /// appState: "GSYNC - Application State" 0x10A879CF: 1 force off, 2 disallow, 3 ULMB, 4 fixed refresh.
    /// nvidiaKnown: false when the driver settings could not be read at all.
    /// </summary>
    public static VrrVerdict DecideVrr(bool nvidiaKnown, uint? globalMode, uint? appMode, uint? appState, string presentMode, bool fullscreenWindow)
    {
        presentMode ??= "";
        if (!nvidiaKnown) return new("unknown (NVIDIA settings not readable)", 0.7);
        // a game in exclusive fullscreen shows "Legacy Flip"; borderless/maximized windows promoted by Windows show "Independent Flip"
        bool fullscreenPath = presentMode.Contains("Independent Flip", StringComparison.OrdinalIgnoreCase)
                           || presentMode.Contains("Legacy Flip", StringComparison.OrdinalIgnoreCase);
        uint mode = appMode ?? globalMode ?? 1; // driver default is "fullscreen only"

        VrrVerdict v;
        if (appState is 1 or 3 or 4 || mode == 0) v = new("off (driver setting)", 0.25);
        else if (mode == 2) v = new("on (G-SYNC for windowed apps)", 1);
        else if (fullscreenPath) v = new("on (fullscreen path: " + presentMode + ")", 1);
        else if (fullscreenWindow) v = new("likely on (fullscreen window)", 0.85);
        else if (presentMode == "") v = new("probably off (windowed, no PresentMon data)", 0.45);
        else v = new("off (window composed by Windows)", 0.25);

        if (appState == 2 && v.Factor > 0.6) v = new(v.State + "; driver profile says 'disallow'", 0.6);
        return v;
    }

    /// <summary>NVIDIA LFC: below the threshold each frame is shown 2x, 3x... so the panel stays in range (when maxHz has room to double).</summary>
    public static int LfcMultiplier(double fps, int thresholdHz, double maxHz = 240)
    {
        if (fps <= 0 || fps >= thresholdHz || maxHz < thresholdHz * 1.5 || fps * 2 > maxHz) return 1;
        int m = (int)Math.Ceiling(thresholdHz / fps);
        int maxM = Math.Max(1, (int)Math.Floor(maxHz / fps));
        return Math.Clamp(m, 1, maxM);
    }

    /// <summary>Rec.709 perceived brightness (0..255).</summary>
    public static double PixelLuma(byte r, byte g, byte b) => 0.2126 * r + 0.7152 * g + 0.0722 * b;

    /// <summary>
    /// True when a pixel is near-black neutral/low-saturation gray (where OLED VRR flicker is visible),
    /// rejecting pure black (pixels off) and bright saturated colors like pure blue (#0000FF) or red (#FF0000).
    /// </summary>
    public static bool IsDarkGrayPixel(byte r, byte g, byte b, int darkMax, int maxChroma = 28)
    {
        double l = PixelLuma(r, g, b);
        if (l < 4 || l > darkMax) return false;
        int max = Math.Max(r, Math.Max(g, b));
        int min = Math.Min(r, Math.Min(g, b));
        return (max - min) <= maxChroma;
    }

    /// <summary>
    /// Picks a steady per-game FPS cap that the game can actually hold without colliding with the LFC flip zone
    /// or exceeding the display's current maximum refresh rate. Returns null when the LFC flip-zone rule applies instead.
    /// </summary>
    public static int? SuggestSteadyFpsCap(double medFps, double p10Fps, int maxHz, int lfcThresholdHz = 62)
    {
        if (medFps < 32 || maxHz < 50) return null;
        int maxSafeCap = Math.Max(45, maxHz - Math.Max(3, maxHz / 40));
        bool hasLfc = maxHz >= lfcThresholdHz * 1.5;
        int minAboveLfc = lfcThresholdHz + 8; // e.g. 70 fps when LFC starts around 62 Hz

        if (hasLfc)
        {
            // Sitting inside the 52..70 fps flip zone is handled by the dedicated LFC flip-zone recommendation (cap at 50).
            if (medFps > 52 && medFps < minAboveLfc) return null;
            if (medFps >= minAboveLfc && maxSafeCap >= minAboveLfc)
            {
                int raw = (int)(Math.Floor(p10Fps / 5.0) * 5);
                return Math.Clamp(raw, minAboveLfc, Math.Min(maxSafeCap, (int)Math.Ceiling(medFps)));
            }
        }

        // Low-FPS game (below the flip zone) or a 60 Hz mode without LFC: pick a cap the game can genuinely hold.
        int lowRaw = (int)(Math.Floor(p10Fps / 5.0) * 5);
        int ceiling = Math.Min(maxSafeCap, Math.Max(30, (int)Math.Floor(medFps)));
        return Math.Clamp(lowRaw, 30, ceiling);
    }

    /// <summary>
    /// Share (0..100 %) of sampled points that are dark gray now AND were dark gray with almost the same
    /// brightness in the previous sample: a static dark-gray area (e.g. a game menu nobody touches).
    /// Grids of different size (resolution change) count as "nothing static".
    /// </summary>
    public static double StaticDarkPct(byte[] prevLuma, bool[] prevDark, byte[] curLuma, bool[] curDark, int tolerance = 2)
    {
        if (prevLuma == null || prevDark == null || curLuma == null || curDark == null) return 0;
        int n = curLuma.Length;
        if (n == 0 || prevLuma.Length != n || prevDark.Length != n || curDark.Length != n) return 0;
        int still = 0;
        for (int i = 0; i < n; i++)
            if (curDark[i] && prevDark[i] && Math.Abs(curLuma[i] - prevLuma[i]) <= tolerance) still++;
        return 100.0 * still / n;
    }

    /// <summary>Counts real crossings of the doubling point (doubling on <-> off), not 31x -> 32x changes at idle.</summary>
    public static int CountLfcCrossings(IEnumerable<int> multipliers)
    {
        int n = 0; bool? prev = null;
        foreach (var m in multipliers) { bool on = m > 1; if (prev.HasValue && prev.Value != on) n++; prev = on; }
        return n;
    }

    public readonly record struct Breakdown(double Dark, double Low, double Jitter, double Spikes, double Lfc, double Instability, double Risk);

    public static Breakdown Score(double vrrFactor, double darkGrayPct, double fps, double jitterPct, double spikeRatio, int lfcCrossings)
    {
        double dark = Clamp((darkGrayPct - 5) / 35.0);              // 5% -> 0, 40%+ -> 1
        double low = fps < 0.5 ? 0 : Clamp((150 - fps) / 90.0);     // 150+ fps -> 0, 60 fps or less -> 1 (0 = nothing drawn)
        double jitter = Clamp(jitterPct / 30.0);                    // 30%+ frame time variation -> 1
        double spikes = Clamp((spikeRatio - 1.5) / 2.5);            // worst 1% at 4x the average -> 1
        double lfc = Clamp(lfcCrossings / 3.0);
        double instab = Math.Max(jitter, Math.Max(spikes, lfc));
        double risk = Math.Round(100 * Clamp(vrrFactor) * (0.2 + 0.8 * dark) * (0.3 * low + 0.7 * instab), 1);
        return new(dark, low, jitter, spikes, lfc, instab, risk);
    }

    /// <summary>Average, worst-1% and variation (%) of a set of frame times.</summary>
    public static (double mean, double p99, double cvPct) FrameStats(IReadOnlyList<double> ms)
    {
        if (ms.Count == 0) return (0, 0, 0);
        double mean = ms.Average();
        double sd = Math.Sqrt(ms.Select(x => (x - mean) * (x - mean)).Average());
        var sorted = ms.OrderBy(x => x).ToArray();
        double p99 = sorted[(int)Math.Min(sorted.Length - 1, Math.Floor(sorted.Length * 0.99))];
        return (mean, p99, mean > 0 ? 100 * sd / mean : 0);
    }

    /// <summary>Newest ~0.5 s slice of a tick's frame-time window so consecutive 0.5 s ticks don't repeat old frames.</summary>
    public static IEnumerable<double> NewestTickFrames(double[] recentFrameMs, double fps)
    {
        if (recentFrameMs == null || recentFrameMs.Length == 0) return Array.Empty<double>();
        int take = Math.Clamp((int)Math.Round(Math.Max(1, fps) * 0.5), 1, recentFrameMs.Length);
        return recentFrameMs.Skip(recentFrameMs.Length - take);
    }

    static double Clamp(double v) => double.IsNaN(v) ? 0 : Math.Max(0, Math.Min(1, v));
}

/// <summary>Reads PresentMon's CSV. Column names differ between PresentMon 1.x and 2.x, so several are tried.</summary>
public sealed class PresentMonCsv
{
    int _app = -1, _pid = -1, _ms = -1, _busy = -1, _wait = -1, _disp = -1, _mode = -1, _swap = -1, _gpu = -1, _type = -1, _cols;
    public bool HasHeader { get; private set; }
    public int Columns => _cols;

    /// <summary>Returns true if the line was the header.</summary>
    public bool TryHeader(string line)
    {
        if (HasHeader || line == null || !line.StartsWith("Application", StringComparison.OrdinalIgnoreCase)) return false;
        var h = line.Split(',').Select(x => x.Trim()).ToArray();
        int Find(params string[] names) { foreach (var n in names) { int i = Array.FindIndex(h, x => x.Equals(n, StringComparison.OrdinalIgnoreCase)); if (i >= 0) return i; } return -1; }
        _app = Find("Application"); _pid = Find("ProcessID");
        _ms = Find("MsBetweenPresents", "FrameTime", "MsBetweenAppStart");
        _busy = Find("CPUBusy"); _wait = Find("CPUWait");
        _disp = Find("MsBetweenDisplayChange", "DisplayedTime");
        _mode = Find("PresentMode"); _swap = Find("SwapChainAddress");
        _gpu = Find("GPUBusy", "MsGPUBusy", "msGPUActive", "GPUTime", "MsGPUTime"); _type = Find("FrameType");
        _cols = h.Length; HasHeader = true;
        return true;
    }

    public FrameSample Parse(string line, double t)
    {
        if (!HasHeader || line == null) return null;
        var c = line.Split(',');
        if (c.Length < _cols) return null;
        double disp = Num(c, _disp);
        double ms = Num(c, _ms);
        if (double.IsNaN(ms) && _busy >= 0 && _wait >= 0) ms = Num(c, _busy) + Num(c, _wait);
        // In PresentMon 2.x (_ms < 0), DLSS/FSR/XeSS generated frames report NA or 0 for CPUBusy/CPUWait
        // while DisplayedTime (> 0) holds the real interval shown on the VRR panel.
        bool generated = _type >= 0 && c[_type].Trim() is var ft && ft != "" && ft != "NA"
            && !ft.Equals("Application", StringComparison.OrdinalIgnoreCase) && !ft.Equals("Repeated", StringComparison.OrdinalIgnoreCase);
        if (_ms < 0 && (double.IsNaN(ms) || ms == 0) && !double.IsNaN(disp) && disp > 0) { ms = disp; generated = true; }
        if (double.IsNaN(ms) || ms <= 0) return null;
        int.TryParse(_pid >= 0 ? c[_pid] : "0", out var pid);
        return new FrameSample(t, _app >= 0 ? c[_app] : "?", pid, ms, disp, _mode >= 0 ? c[_mode] : "", _swap >= 0 ? c[_swap] : "", Num(c, _gpu), generated);
    }

    static double Num(string[] c, int i) =>
        i >= 0 && i < c.Length && double.TryParse(c[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : double.NaN;
}

/// <summary>
/// Counts how long (seconds) a large static dark-gray area has stayed on screen without a break.
/// OLED panels dim static content over 30-90 s (anti burn-in), which can crush near-black grays into a
/// growing dark patch. Short dips below the threshold (under <see cref="GraceSeconds"/>) don't reset the timer.
/// </summary>
public sealed class StaticDarkTracker
{
    public double ThresholdPct { get; init; } = 25;
    public double GraceSeconds { get; init; } = 1.5;
    public double MaxSampleGapSeconds { get; init; } = 5.0;
    DateTime? _start, _lastAbove, _lastSample;

    public double Update(DateTime t, double staticDarkPct, bool sampleOk = true)
    {
        // A long gap between samples (monitoring was paused or the PC slept) starts a fresh count.
        if (_lastSample is DateTime prev && (t - prev).TotalSeconds > MaxSampleGapSeconds)
        {
            _start = null; _lastAbove = null;
        }
        _lastSample = t;

        if (sampleOk && staticDarkPct >= ThresholdPct)
        {
            _start ??= t;
            _lastAbove = t;
        }
        else if (_lastAbove is DateTime la && (t - la).TotalSeconds > GraceSeconds)
        {
            _start = null; _lastAbove = null;
        }
        return _start is DateTime s0 && _lastAbove is DateTime l ? (l - s0).TotalSeconds : 0;
    }
}

/// <summary>
/// Model of how NVIDIA's driver picks the LFC (frame doubling) multiplier for a frame time, based on the
/// reverse-engineering notes of NVIDIA G-SYNC Tweaks (docs/DRIVER-ANALYSIS.md, driver 621.12) for the hidden
/// adapter value <c>vrrFrameSplitBehavior</c> (REG_DWORD, default 0x80000055):
/// <list type="bullet">
/// <item>bits 0-7: "stickiness" in % applied to the multiplier in use (85 = 15% bonus, 100 = neutral, 0 = never switch while it fits)</item>
/// <item>bit 16 (0x10000): use the lowest multiplier that fits (doubling only below the monitor's VRR minimum)</item>
/// <item>bit 17 (0x20000): no stickiness</item>
/// </list>
/// Default mode picks the multiplier whose frame time is closest to the middle of the monitor's VRR range.
/// On a 240 Hz / 48 Hz panel that is ~60 fps, which is why games near 60 fps flip between ~60 and ~120 Hz.
/// </summary>
public static class LfcModel
{
    public const uint NvidiaDefault = 0x80000055;
    public const uint LowestMultiplier = 0x80010055;
    const uint LowestBit = 0x10000, NoStickyBit = 0x20000;

    public static bool IsLowest(uint split) => (split & LowestBit) != 0;

    /// <summary>Does the driver need a restart? Only if the saved value differs from the one it is running with (null = NVIDIA default).</summary>
    public static bool NeedsRestart(uint? running, uint? saved) => (running ?? NvidiaDefault) != (saved ?? NvidiaDefault);

    public static string Describe(uint? split) => split switch
    {
        null => "NVIDIA default (not set)",
        NvidiaDefault => "NVIDIA default",
        uint s when IsLowest(s) => "Lowest multiplier (doubling only below the monitor's VRR minimum)",
        uint s when (s & NoStickyBit) != 0 => $"Custom 0x{s:X8} (no stickiness)",
        uint s => $"Custom 0x{s:X8} (stickiness {s & 0xFF}%)"
    };

    /// <summary>Multiplier the driver would use for <paramref name="fps"/>, given the multiplier currently in use.</summary>
    public static int ChooseMultiplier(double fps, double minHz, double maxHz, uint split, int current = 1)
    {
        if (fps <= 0 || minHz <= 0 || maxHz <= minHz) return 1;
        double t = 1000.0 / fps, tMin = 1000.0 / maxHz, tMax = 1000.0 / minHz;
        if (t <= tMax) { if (IsLowest(split)) return 1; }
        // valid multipliers: shown frame time t/n inside [tMin, tMax]
        int first = Math.Max(1, (int)Math.Ceiling(t / tMax - 1e-9));
        int last = Math.Max(first, (int)Math.Floor(t / tMin + 1e-9));
        if (IsLowest(split)) return first;

        double mid = (tMin + tMax) / 2;
        bool sticky = (split & NoStickyBit) == 0;
        double stick = (split & 0xFF) / 100.0;
        int best = first; double bestCost = double.MaxValue;
        for (int n = first; n <= last; n++)
        {
            double cost = Math.Abs(t / n - mid);
            if (sticky && n == current) cost *= stick;
            if (cost < bestCost - 1e-12) { bestCost = cost; best = n; }
        }
        return best;
    }

    /// <summary>
    /// FPS where frame doubling switches on when FPS falls (engage) and off again when it rises (release),
    /// found by simulating the driver. With the lowest-multiplier mode both are the monitor's VRR minimum.
    /// </summary>
    public static (double EngageFps, double ReleaseFps) Thresholds(double minHz, double maxHz, uint split)
    {
        if (maxHz < minHz * 1.5) return (0, 0); // no room for doubling (e.g. 60 Hz mode)
        int m = 1; double engage = 0, release = 0;
        for (double f = maxHz; f >= minHz * 0.5; f -= 0.05)
        {
            int n = ChooseMultiplier(f, minHz, maxHz, split, m);
            if (m == 1 && n >= 2) { engage = f; m = n; break; }
            m = n;
        }
        for (double f = engage; f <= maxHz; f += 0.05)
        {
            int n = ChooseMultiplier(f, minHz, maxHz, split, m);
            if (n == 1) { release = f; break; }
            m = n;
        }
        return (Math.Round(engage, 1), Math.Round(release, 1));
    }
}
