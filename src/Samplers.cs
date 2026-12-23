using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace FlickerGuard;


/// <summary>
/// Runs Intel PresentMon (free, open source) and reads its live CSV output.
/// PresentMon gives real per-frame timings for every game/app, using Windows' own event tracing.
/// Column names changed between PresentMon 1.x and 2.x, so we look several up.
/// </summary>
public sealed class PresentMonReader : IDisposable
{
    readonly Action<FrameSample> _onFrame;
    Process _proc;
    readonly Stopwatch _clock;
    public string Status { get; private set; } = "Not started";
    public bool Running => _proc is { HasExited: false };
    /// <summary>While paused, frames are dropped instead of piling up in memory.</summary>
    public volatile bool Paused;

    public PresentMonReader(Stopwatch clock, Action<FrameSample> onFrame) { _clock = clock; _onFrame = onFrame; }

    public static string FindExe(string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        var dirs = new[]
        {
            AppContext.BaseDirectory,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\Intel\PresentMon\PresentMonCli",
        };
        foreach (var d in dirs.Where(Directory.Exists))
        {
            var hit = Directory.GetFiles(d, "PresentMon*.exe").Where(f => !f.Contains("Capture", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
            if (hit != null) return hit;
        }
        return null;
    }

    public void Start(string exe, string args)
    {
        Stop();
        if (exe == null) { Status = "PresentMon not found (see Setup tab)"; return; }
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };
            _proc = Process.Start(psi);
            var t = new Thread(ReadLoop) { IsBackground = true, Name = "PresentMon reader" };
            t.Start(_proc);
            _proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) AppPaths.Log("PresentMon: " + e.Data); };
            _proc.BeginErrorReadLine();
            Status = "Running: " + Path.GetFileName(exe);
        }
        catch (Exception ex) { Status = "PresentMon failed to start: " + ex.Message; }
    }

    void ReadLoop(object o)
    {
        var p = (Process)o;
        try
        {
            var csv = new PresentMonCsv();
            string line;
            while ((line = p.StandardOutput.ReadLine()) != null)
            {
                if (csv.TryHeader(line)) { Status = $"Running ({csv.Columns} columns)"; continue; }
                var f = csv.Parse(line, _clock.Elapsed.TotalSeconds);
                if (f != null && !Paused) _onFrame(f);
            }
            Status = "PresentMon stopped (exit code " + (p.HasExited ? p.ExitCode.ToString() : "?") + "). Is the app running as admin?";
        }
        catch (Exception ex) { Status = "PresentMon read error: " + ex.Message; }
    }


    public void Stop()
    {
        try { if (_proc is { HasExited: false }) _proc.Kill(true); } catch { }
        _proc = null;
    }

    public void Dispose() => Stop();
}

/// <summary>Desktop compositor (DWM) frame counter: works without PresentMon, shows how often the desktop redraws.</summary>
public sealed class DwmSampler
{
    ulong _lastFrame; double _lastT = -1;
    public double Fps { get; private set; }
    public double NominalHz { get; private set; }

    public void Sample(double t)
    {
        var info = new Native.DWM_TIMING_INFO { cbSize = Marshal.SizeOf<Native.DWM_TIMING_INFO>() };
        if (Native.DwmGetCompositionTimingInfo(IntPtr.Zero, ref info) != 0) return;
        if (info.rateRefresh.uiDenominator != 0) NominalHz = (double)info.rateRefresh.uiNumerator / info.rateRefresh.uiDenominator;
        if (_lastT >= 0 && t > _lastT && info.cFrame >= _lastFrame)
            Fps = (info.cFrame - _lastFrame) / (t - _lastT);
        _lastFrame = info.cFrame; _lastT = t;
    }
}

public record ScreenStats(double MeanLuma, double DarkGrayPct, double BlackPct, double BrightPct, bool Ok, double StaticDarkPct = 0);

/// <summary>
/// Takes a small screenshot of the monitor and measures how much of it is dark gray.
/// Near-black grays are where OLED VRR flicker is most visible; pure black (pixels off) does not flicker.
/// Nothing is saved: only the numbers are kept.
/// </summary>
public sealed class ScreenSampler : IDisposable
{
    readonly object _gate = new();
    Bitmap _bmp;
    bool _disposed;
    byte[] _prevLuma; bool[] _prevDark;   // previous coarse grid, to find static dark-gray areas
    public ScreenStats Last { get; private set; } = new(0, 0, 0, 0, false);

    public ScreenStats Sample(Rectangle bounds, int darkMax, Rectangle? ignoreScreenRect = null)
    {
        lock (_gate)
        {
            if (_disposed) return Last;
            try
            {
                if (_bmp == null || _bmp.Width != bounds.Width || _bmp.Height != bounds.Height)
                {
                    _bmp?.Dispose();
                    _bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
                }
                using (var g = Graphics.FromImage(_bmp))
                    g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);

                Rectangle? localIgnore = ignoreScreenRect is Rectangle ir
                    ? new Rectangle(ir.X - bounds.X, ir.Y - bounds.Y, ir.Width, ir.Height)
                    : null;

                var data = _bmp.LockBits(new Rectangle(0, 0, _bmp.Width, _bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                long n = 0, dark = 0, black = 0, bright = 0; double sum = 0;
                const int step = 6;
                int gw = (data.Width + step - 1) / step, gh = (data.Height + step - 1) / step;
                var curLuma = new byte[gw * gh]; var curDark = new bool[gw * gh];
                unsafe
                {
                    for (int y = 0; y < data.Height; y += step)
                    {
                        byte* row = (byte*)data.Scan0 + (long)y * data.Stride;
                        for (int x = 0; x < data.Width; x += step)
                        {
                            if (localIgnore is Rectangle skip && skip.Contains(x, y)) continue;
                            int gi = (y / step) * gw + (x / step);
                            byte* px = row + x * 4;
                            byte b = px[0], gr = px[1], r = px[2];
                            double l = RiskModel.PixelLuma(r, gr, b);
                            sum += l; n++;
                            curLuma[gi] = (byte)Math.Min(255, l + 0.5);
                            if (l < 4) black++;
                            else if (RiskModel.IsDarkGrayPixel(r, gr, b, darkMax)) { dark++; curDark[gi] = true; }
                            else if (l > 180) bright++;
                        }
                    }
                }
                _bmp.UnlockBits(data);
                // static share is measured over the sampled points only (FlickerGuard's own window excluded)
                if (n > 0)
                {
                    double staticPct = RiskModel.StaticDarkPct(_prevLuma, _prevDark, curLuma, curDark) * curLuma.Length / n;
                    _prevLuma = curLuma; _prevDark = curDark;
                    Last = new ScreenStats(sum / n, 100.0 * dark / n, 100.0 * black / n, 100.0 * bright / n, true, Math.Min(100, staticPct));
                }
                else
                {
                    // FlickerGuard covers the whole screen: nothing else is visible, so nothing is "static".
                    // Keep the previous grid (comparison resumes when the window moves away).
                    Last = Last with { StaticDarkPct = 0 };
                }
            }
            catch { Last = Last with { Ok = false, StaticDarkPct = 0 }; }
            return Last;
        }
    }

    public void Dispose()
    {
        lock (_gate) { _disposed = true; _bmp?.Dispose(); _bmp = null; }
    }
}
