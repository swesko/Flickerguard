using FlickerGuard;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// Simulated game (NOT real measurements): render time follows changing scenes + noise + rare hitches.
/// The limiter makes each frame last at least 1000/cap ms.
/// </summary>
public class SmartCapTests
{
    readonly ITestOutputHelper _out;
    public SmartCapTests(ITestOutputHelper o) => _out = o;

    record Result(double AvgFps, double Swing, int Flips, List<int> Caps);

    static readonly SmartCapLimits Lim240 = SmartCapLimits.For(240, 48, LfcModel.NvidiaDefault);

    /// <summary>Swing = average change of panel refresh between neighbouring 100 ms slices, in %.</summary>
    static Result Run(Func<double, double> loadMs, double seconds, int fixedCap, bool smart, SmartCapLimits lim = null, int seed = 1,
        double noise = 0.06, double hitch = 0.0008, uint split = LfcModel.NvidiaDefault, bool gpuKnown = true)
    {
        lim ??= Lim240;
        var rnd = new Random(seed);
        double Gauss() => Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
        var c = new SmartCapController();
        var batch = new List<(double, double)>(); var caps = new List<int>();
        double t = 0, nextStep = 0.5, cap = fixedCap; int frames = 0;
        var slices = new List<double>(); double sliceStart = 0; int sliceFrames = 0;
        while (t < seconds)
        {
            double work = loadMs(t) * Math.Exp(noise * Gauss()) + (rnd.NextDouble() < hitch ? 35 : 0);
            double ms = Math.Max(work, cap > 0 ? 1000 / cap : 1000.0 / 240);
            t += ms / 1000; frames++; sliceFrames++; batch.Add((ms, gpuKnown ? work : double.NaN));
            if (t - sliceStart >= 0.1) { slices.Add(sliceFrames / (t - sliceStart)); sliceStart = t; sliceFrames = 0; }
            if (smart && t >= nextStep) { nextStep += 0.5; int k = c.Step(t, batch, lim); batch.Clear(); if (k > 0) cap = k; caps.Add(k); }
        }
        int m = 1, flips = 0; var hz = new List<double>();
        foreach (var f in slices)
        {
            int n = LfcModel.ChooseMultiplier(f, 48, 240, split, m);
            if ((n > 1) != (m > 1)) flips++;
            m = n; hz.Add(f * n);
        }
        double swing = hz.Zip(hz.Skip(1), (a, b) => 100 * Math.Abs(b - a) / a).Average();
        return new(frames / t, swing, flips, caps);
    }

    static double Scenes(double t) // a new scene every 12 s, breathing inside each scene
    {
        double[] ms = { 7.5, 9.5, 6.5, 12, 8.5, 15.5, 10, 7 };
        return ms[(int)(t / 12) % ms.Length] * (1 + 0.05 * Math.Sin(t * 1.7));
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public void Smart_cap_steadies_refresh_for_a_modest_fps_cost(int seed)
    {
        var none = Run(Scenes, 192, 0, false, seed: seed);
        var fixed55 = Run(Scenes, 192, 55, false, seed: seed);
        var smart = Run(Scenes, 192, 0, true, seed: seed);
        foreach (var (n, r) in new[] { ("no cap", none), ("fixed 55", fixed55), ("smart", smart) })
            _out.WriteLine($"SIMULATED seed {seed} {n}: {r.AvgFps:0} fps, swing {r.Swing:0.0}%, doubling flips {r.Flips}");
        Assert.True(smart.Swing < none.Swing * 0.5, $"{smart.Swing} vs {none.Swing}");
        Assert.True(smart.AvgFps > none.AvgFps * 0.8, $"{smart.AvgFps} vs {none.AvgFps}");
        Assert.True(smart.AvgFps > fixed55.AvgFps * 1.5);
        // Hitches cross the doubling band with or without a cap, so count crossings without them:
        // each of the two ~64 fps scenes may cost one crossing in (parked below the band) and one out.
        Assert.True(Run(Scenes, 192, 0, true, seed: seed, hitch: 0).Flips <= 4);
    }

    [Fact]
    public void Near_60_fps_it_stays_out_of_the_frame_doubling_band()
    {
        Func<double, double> load = t => 16.4 * (1 + 0.06 * Math.Sin(t));
        var none = Run(load, 120, 0, false); var smart = Run(load, 120, 0, true);
        _out.WriteLine($"SIMULATED ~60fps none: {none.AvgFps:0} fps swing {none.Swing:0.0}% flips {none.Flips}; smart: {smart.AvgFps:0} fps swing {smart.Swing:0.0}% flips {smart.Flips}");
        Assert.All(smart.Caps.Where(k => k > 0), k => Assert.False(k > Lim240.AvoidFrom && k < Lim240.AvoidTo, $"cap {k}"));
        Assert.True(smart.Flips * 4 < none.Flips, $"{smart.Flips} vs {none.Flips}");
    }

    [Fact]
    public void One_hitch_does_not_lower_the_cap()
    {
        var c = new SmartCapController(); double t = 0;
        void Feed(double ms, int n, double extra = 0) { t += 0.5; var l = Enumerable.Repeat((ms, 5.0), n).ToList(); if (extra > 0) l.Add((extra, 5.0)); c.Step(t, l, Lim240); }
        for (int i = 0; i < 6; i++) Feed(10, 50);
        int before = c.Cap; Assert.True(before > 0);
        Feed(1000.0 / before, 45, 80); Feed(1000.0 / before, 48); Feed(1000.0 / before, 48);
        Assert.True(c.Cap >= before);
    }

    [Fact]
    public void Drops_fast_then_recovers_slowly()
    {
        var r = Run(t => t < 20 ? 7 : t < 30 ? 14 : 7, 70, 0, true, hitch: 0);
        int before = r.Caps[38], during = r.Caps[45], justAfter = r.Caps[62], late = r.Caps[^1];
        Assert.True(during < 75, $"during {during}");          // within 2.5 s of the heavy scene
        Assert.True(justAfter < before * 0.75, $"after {justAfter}"); // no jump back
        Assert.True(late > before * 0.9, $"late {late} before {before}");
    }

    [Fact]
    public void Cpu_bound_game_probes_less_and_less_often()
    {
        // GPU time unknown: the controller can only try a raise and see. Failed raises must become rare.
        var r = Run(_ => 10, 240, 0, true, hitch: 0, noise: 0.03, gpuKnown: false);
        int Changes(int a, int b) => Enumerable.Range(a + 1, b - a - 1).Count(i => r.Caps[i] != r.Caps[i - 1]);
        int n = r.Caps.Count;
        _out.WriteLine($"changes first min {Changes(0, 120)}, last min {Changes(n - 120, n)}");
        Assert.True(Changes(n - 120, n) <= Changes(0, 120));
        Assert.True(Changes(n - 120, n) <= 20);
    }

    [Fact]
    public void Loading_screen_or_no_frames_keeps_the_cap()
    {
        var c = new SmartCapController(); double t = 0;
        for (int i = 0; i < 6; i++) { t += 0.5; c.Step(t, Enumerable.Repeat((10.0, 9.0), 50).ToList(), Lim240); }
        int before = c.Cap;
        for (int i = 0; i < 10; i++) { t += 0.5; c.Step(t, Array.Empty<(double, double)>(), Lim240); }
        for (int i = 0; i < 10; i++) { t += 0.5; c.Step(t, new[] { (250.0, 5.0), (250.0, 5.0) }, Lim240); }
        Assert.Equal(before, c.Cap);
        Assert.Contains("Waiting", c.State);
    }

    [Fact]
    public void Respects_limits()
    {
        var l = SmartCapLimits.For(240, 48, LfcModel.NvidiaDefault, otherCap: 120);
        Assert.Equal(120, l.MaxCap);
        Assert.All(Run(_ => 3, 60, 0, true, l).Caps, k => Assert.InRange(k, 0, 120));
        Assert.Equal(234, Lim240.MaxCap);
        Assert.InRange(Lim240.AvoidFrom, 55, 56); Assert.InRange(Lim240.AvoidTo, 70, 71.5);
        // with the lowest-multiplier fix only the monitor's own minimum is avoided
        var low = SmartCapLimits.For(240, 48, LfcModel.LowestMultiplier);
        Assert.True(low.AvoidTo < 58);
        // a 60 Hz mode has no doubling band
        Assert.Equal(0, SmartCapLimits.For(60, 48, LfcModel.NvidiaDefault).AvoidTo);
        Assert.All(Run(_ => 40, 30, 0, true).Caps.Where(k => k > 0), k => Assert.Equal(40, k));
    }
}
