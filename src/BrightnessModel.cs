namespace FlickerGuard;

/// <summary>
/// One brightness reading of the app in front.
/// HDR on: values are nits. HDR off: values are relative light, 1.0 = the monitor's own white,
/// because Windows doesn't know how bright that white is (it depends on the monitor's brightness setting).
/// </summary>
public record LightReading(string App, bool Hdr, double Peak, double Average, double SdrWhiteNits, bool Fresh = true);

/// <summary>What the monitor reports to Windows about itself (nits, 0 = not reported).</summary>
public record PanelInfo(bool Hdr, double PeakNits, double FullScreenNits);

/// <summary>Pixel value to light conversion, as fast lookup tables where possible.</summary>
public static class LightMath
{
    public const double ScRgbWhiteNits = 80;   // in Windows' HDR desktop format, 1.0 means 80 nits
    static readonly float[] Pq10 = Enumerable.Range(0, 1024).Select(i => (float)PqToNits(i / 1023.0)).ToArray();
    static readonly float[] Sdr8 = Enumerable.Range(0, 256).Select(i => (float)Math.Pow(i / 255.0, 2.2)).ToArray();
    static readonly float[] Sdr10 = Enumerable.Range(0, 1024).Select(i => (float)Math.Pow(i / 1023.0, 2.2)).ToArray();

    /// <summary>HDR10 (SMPTE ST 2084, "PQ") signal 0..1 to nits.</summary>
    public static double PqToNits(double v)
    {
        const double m1 = 2610.0 / 16384, m2 = 2523.0 / 32, c1 = 3424.0 / 4096, c2 = 2413.0 / 128, c3 = 2392.0 / 128;
        double p = Math.Pow(Math.Clamp(v, 0, 1), 1 / m2);
        return 10000 * Math.Pow(Math.Max(p - c1, 0) / (c2 - c3 * p), 1 / m1);
    }

    /// <summary>8-bit SDR pixel: relative light of its brightest channel (1.0 = white).</summary>
    public static float Sdr(byte r, byte g, byte b) => Sdr8[Math.Max(r, Math.Max(g, b))];

    /// <summary>10-bit pixel (R in the low bits). HDR10 gives nits, SDR gives relative light.</summary>
    public static float TenBit(uint px, bool pq)
    {
        uint r = px & 1023, g = (px >> 10) & 1023, b = (px >> 20) & 1023;
        return (pq ? Pq10 : Sdr10)[Math.Max(r, Math.Max(g, b))];
    }

    /// <summary>
    /// Windows HDR desktop pixel (scRGB) to nits. Brightest channel after converting to the wide BT.2020 colors,
    /// which is how HDR's "content light level" (MaxCLL) is defined.
    /// </summary>
    public static float ScRgb(float r, float g, float b)
    {
        float r2 = 0.6274f * r + 0.3293f * g + 0.0433f * b;
        float g2 = 0.0691f * r + 0.9195f * g + 0.0114f * b;
        float b2 = 0.0164f * r + 0.0880f * g + 0.8956f * b;
        float v = Math.Max(r2, Math.Max(g2, b2)) * (float)ScRgbWhiteNits;
        return v > 0 ? Math.Min(v, 10000f) : 0f;   // also turns NaN into 0
    }
}

/// <summary>Collects the light of many pixels and gives the average and a peak that ignores stray pixels.</summary>
public sealed class LightHistogram
{
    const int PerOctave = 64, Octaves = 27;             // steps of 0.8 to 1.6%, from 0.0001 up to 10000+
    const int StepShift = 23 - 6;                       // 2^6 = 64 steps per doubling
    const float FloorF = 0.0001f;
    static readonly int FloorBits = BitConverter.SingleToInt32Bits(FloorF);
    readonly long[] _bins = new long[PerOctave * Octaves + 1];
    double _sum, _max;
    public long Count { get; private set; }

    public void Add(float v)
    {
        Count++; _sum += v; if (v > _max) _max = v;
        // A float's own bits count up evenly within each doubling, so they give the step directly. Much faster than a logarithm.
        int i = v <= FloorF ? 0 : 1 + ((BitConverter.SingleToInt32Bits(v) - FloorBits) >> StepShift);
        _bins[Math.Min(i, _bins.Length - 1)]++;
    }

    public double Average => Count == 0 ? 0 : _sum / Count;
    public double Max => _max;

    /// <summary>The level that only 0.01% of the pixels go above, so one hot pixel or the mouse pointer's edge doesn't set the record.</summary>
    public double Peak
    {
        get
        {
            if (Count == 0) return 0;
            long above = (long)(Count * 0.0001), seen = 0;
            for (int i = _bins.Length - 1; i > 0; i--)
            {
                seen += _bins[i];
                if (seen > above) return Math.Min(_max, BitConverter.Int32BitsToSingle(FloorBits + (i << StepShift)));
            }
            return 0;
        }
    }
}

/// <summary>What one game or app showed, kept separately for HDR on and HDR off. Units: see <see cref="LightReading"/>.</summary>
public class AppBrightness
{
    public string App { get; set; } = "";
    public bool Hdr { get; set; }
    public double Peak { get; set; }            // highest peak seen
    public double PeakSum { get; set; }         // for the usual peak
    public double AverageSum { get; set; }      // for the usual whole-picture brightness
    public double MaxAverage { get; set; }      // brightest whole picture seen
    public double SdrWhiteNits { get; set; }    // Windows' SDR white while HDR was on
    public long Samples { get; set; }
    public DateTime LastSeen { get; set; }

    [System.Text.Json.Serialization.JsonIgnore] public double UsualPeak => Samples == 0 ? 0 : PeakSum / Samples;
    [System.Text.Json.Serialization.JsonIgnore] public double Average => Samples == 0 ? 0 : AverageSum / Samples;

    /// <summary>Turns a stored value into nits. HDR values already are; SDR needs the monitor's white.</summary>
    public double Nits(double value, double sdrWhite) => Hdr ? value : value * sdrWhite;
}

/// <summary>The per-game list, saved as brightness.json.</summary>
public sealed class BrightnessLog
{
    readonly object _gate = new();
    readonly string _file;
    readonly List<AppBrightness> _items;
    bool _dirty;

    public BrightnessLog(string file)
    {
        _file = file;
        _items = JsonFile.Load<List<AppBrightness>>(file);
    }

    public void Add(LightReading r, DateTime now)
    {
        lock (_gate)
        {
            var a = _items.FirstOrDefault(x => x.Hdr == r.Hdr && x.App.Equals(r.App, StringComparison.OrdinalIgnoreCase));
            if (a == null) _items.Add(a = new AppBrightness { App = r.App.ToLowerInvariant(), Hdr = r.Hdr });
            a.Peak = Math.Max(a.Peak, r.Peak); a.PeakSum += r.Peak;
            a.AverageSum += r.Average; a.MaxAverage = Math.Max(a.MaxAverage, r.Average);
            if (r.Hdr) a.SdrWhiteNits = r.SdrWhiteNits;
            a.Samples++; a.LastSeen = now; _dirty = true;
        }
    }

    /// <summary>A copy, most recently used first.</summary>
    public List<AppBrightness> Items
    {
        get
        {
            lock (_gate) return _items.OrderByDescending(a => a.LastSeen).Select(a => new AppBrightness
            {
                App = a.App, Hdr = a.Hdr, Peak = a.Peak, PeakSum = a.PeakSum, AverageSum = a.AverageSum, MaxAverage = a.MaxAverage,
                SdrWhiteNits = a.SdrWhiteNits, Samples = a.Samples, LastSeen = a.LastSeen
            }).ToList();
        }
    }

    public void Remove(string app, bool hdr) { lock (_gate) { _items.RemoveAll(a => a.Hdr == hdr && a.App == app); _dirty = true; } Save(); }
    public void Clear() { lock (_gate) { _items.Clear(); _dirty = true; } Save(); }

    public void Save()
    {
        lock (_gate)
        {
            if (!_dirty) return;
            try { JsonFile.Save(_file, _items); _dirty = false; }
            catch (Exception ex) { AppPaths.Log("Brightness list not saved: " + ex.Message); }
        }
    }
}

public static class BrightnessAdvice
{
    public const int EnoughSamples = 60;   // about 30 seconds of changing picture

    /// <summary>True when HDR is on in Windows but nothing went above normal white, so the game probably isn't in HDR.</summary>
    public static bool LooksSdr(AppBrightness a) => a.Hdr && a.SdrWhiteNits > 0 && a.Peak <= a.SdrWhiteNits * 1.05;

    public static string For(AppBrightness a, double panelPeak)
    {
        if (a.Samples < EnoughSamples) return "Still collecting: play a bit longer, ideally with a bright scene";
        if (!a.Hdr) return a.Peak >= 0.98 ? "Reaches full SDR white" : $"Stays below SDR white ({100 * a.Peak:0}% of its light)";
        if (LooksSdr(a)) return "Nothing brighter than normal white: the game probably runs in SDR. Check its HDR setting";
        if (panelPeak <= 0) return "HDR";
        if (a.Peak > panelPeak * 1.1) return $"Sends more than the screen reports ({panelPeak:0} nits): bright details may be lost. Try lowering the game's peak brightness to about {panelPeak:0}";
        if (a.Peak < panelPeak * 0.6) return $"Uses only part of the screen's range ({panelPeak:0} nits). If the game has a peak brightness setting, try raising it";
        return "HDR range fits this screen";
    }
}
