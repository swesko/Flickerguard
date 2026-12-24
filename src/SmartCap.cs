namespace FlickerGuard;

/// <summary>Limits the smart cap must respect. Built fresh every step because monitor and driver settings can change.</summary>
public record SmartCapLimits(double MinCap, double MaxCap, double AvoidFrom, double AvoidTo)
{
    /// <summary>
    /// Normal limits for a VRR monitor: stay a little under max refresh, and never park in the band where frame doubling
    /// switches on and off. <paramref name="otherCap"/> is a lower fixed cap set in the NVIDIA driver (0 = none).
    /// </summary>
    public static SmartCapLimits For(int maxHz, int vrrMinHz, uint lfcSplit, double otherCap = 0, double minCap = 40)
    {
        double max = Math.Max(30, maxHz - Math.Max(3, maxHz / 40));
        if (otherCap > 0) max = Math.Min(max, otherCap);
        var (engage, release) = LfcModel.Thresholds(vrrMinHz, maxHz, lfcSplit);
        // more room above than below: a capped game only ever dips downwards, so just above the band a small hitch would cross it
        double from = engage > 0 ? engage - 3 : 0, to = engage > 0 ? release + 9 : 0;
        return new(Math.Min(minCap, max), max, from, to);
    }
}

/// <summary>
/// Smart cap: a frame cap that follows what the game can really hold.
///
/// A capped game that keeps up has an even frame time, so the VRR refresh rate (and OLED brightness) stays put.
/// The controller lowers the cap quickly when the game stops keeping up and raises it slowly, in small steps,
/// once there is GPU headroom. If a raise turns out to be too much, it waits longer before trying again.
/// It cannot create frames: a sudden heavy scene still dips until the next step.
/// No Windows code here, so it can be tested in simulation.
/// </summary>
public sealed class SmartCapController
{
    public const double Margin = 0.97;          // cap a little under what the game can hold, so frames don't queue up
    const double SlowFrame = 1.12;              // a frame this much longer than the cap interval missed the cap
    const double StepUp = 1.02, StepEvery = 0.5, FirstWait = 2, MaxWait = 60;
    const double MinPlayableFps = 20;           // below this it is a loading screen or a stall, not a load to follow

    readonly List<(double T, double Ms, double Gpu)> _w = new();
    double _lastChange, _lastRaise = double.NegativeInfinity, _wait = FirstWait;
    bool _climbing;
    int _slowSteps;

    /// <summary>Current cap in fps. 0 = still learning, nothing should be applied.</summary>
    public int Cap { get; private set; }
    public string State { get; private set; } = "Learning";

    public void Reset() { _w.Clear(); Cap = 0; State = "Learning"; _wait = FirstWait; _climbing = false; _slowSteps = 0; _lastRaise = double.NegativeInfinity; }

    /// <summary>Feed the frames since the last step (about every 0.5 s). GpuMs may be NaN when unknown. Returns the cap.</summary>
    public int Step(double now, IReadOnlyList<(double Ms, double GpuMs)> frames, SmartCapLimits lim)
    {
        foreach (var f in frames) if (f.Ms > 0) _w.Add((now, f.Ms, f.GpuMs));
        _w.RemoveAll(f => f.T < now - 1.9);
        if (Cap > lim.MaxCap) Set(now, lim.MaxCap, lim, up: false); // a lower fixed cap or refresh rate was chosen meanwhile

        var recent = _w.Where(f => f.T > now - 0.9).ToList();
        double sum = recent.Sum(f => f.Ms);
        if (recent.Count < 4 || 1000.0 * recent.Count / sum < MinPlayableFps)
        {
            _slowSteps = 0; _climbing = false; _w.Clear(); _lastChange = now;
            State = "Waiting (loading or no frames)";
            return Cap;
        }

        double hold = 1000.0 / Percentile(recent.Select(f => f.Ms), 0.80);
        if (Cap == 0)
        {
            if (_w[0].T > now - 1.4) { State = "Learning"; return 0; }
            hold = 1000.0 / Percentile(_w.Select(f => f.Ms), 0.80);
            Set(now, hold * Margin, lim, up: false);
            State = "Holding";
            return Cap;
        }

        double interval = 1000.0 / Cap;
        // share of TIME (not frames) spent in frames that missed the cap; one hitch is not a trend
        double slow = recent.Where(f => f.Ms > interval * SlowFrame).Sum(f => f.Ms) / sum;
        double typical = Percentile(recent.Select(f => f.Ms), 0.5);
        _slowSteps = slow > 0.25 && typical > interval * 1.03 ? _slowSteps + 1 : 0;
        if (_slowSteps >= 2 || (_slowSteps == 1 && slow > 0.7))
        {
            // the last raise was too much -> be more patient; otherwise the scene got heavier -> normal patience
            _wait = now - _lastRaise < 4 ? Math.Min(MaxWait, _wait * 2) : FirstWait;
            Set(now, Math.Min(Cap - 1, hold * Margin), lim, up: false);
            _climbing = false; _slowSteps = 0;
            State = Cap <= lim.MinCap ? "At the lowest cap" : "Lowered (game can't hold it)";
            return Cap;
        }

        if (Cap >= Math.Floor(lim.MaxCap)) { State = "At the top"; return Cap; }
        var gpu = recent.Where(f => !double.IsNaN(f.Gpu) && f.Gpu > 0).Select(f => f.Gpu).ToList();
        double ceiling = gpu.Count >= recent.Count / 2 && gpu.Count > 0 ? 1000.0 / Percentile(gpu, 0.90) * 0.95 : double.PositiveInfinity;
        bool steady = slow < 0.08 && _slowSteps == 0;
        // small steps near the ceiling, up to 5% per step when the GPU is clearly idle; an unknown ceiling is probed gently
        double next = Math.Max(Cap + 1, double.IsInfinity(ceiling) ? Cap * StepUp : Math.Min(Cap * 1.05, Cap + (ceiling - Cap) / 6));
        if (steady && next <= ceiling && now - _lastChange >= (_climbing ? StepEvery - 0.05 : _wait))
        {
            int before = Cap;
            Set(now, next, lim, up: true, ceiling);
            if (Cap > before) { _climbing = true; _lastRaise = now; State = "Raising (headroom)"; return Cap; }
        }
        if (next > ceiling || !steady) _climbing = false;
        State = _climbing ? "Raising (headroom)" : "Holding";
        return Cap;
    }

    void Set(double now, double cap, SmartCapLimits lim, bool up, double ceiling = double.PositiveInfinity)
    {
        cap = Math.Clamp(cap, lim.MinCap, lim.MaxCap);
        if (lim.AvoidTo > lim.AvoidFrom && cap > lim.AvoidFrom && cap < lim.AvoidTo)
        {
            // cross the frame-doubling band in one jump, and only upwards when there is clearly room above it
            bool roomAbove = lim.AvoidTo <= lim.MaxCap && ceiling >= lim.AvoidTo * 1.05;
            cap = up && roomAbove ? Math.Ceiling(lim.AvoidTo) : lim.AvoidFrom >= lim.MinCap ? lim.AvoidFrom : cap;
        }
        int c = (int)Math.Max(1, Math.Floor(cap));
        if (c == Cap) return;
        Cap = c; _lastChange = now;
    }

    static double Percentile(IEnumerable<double> v, double p)
    {
        var a = v.OrderBy(x => x).ToArray();
        return a[Math.Clamp((int)Math.Ceiling(p * a.Length) - 1, 0, a.Length - 1)];
    }
}
