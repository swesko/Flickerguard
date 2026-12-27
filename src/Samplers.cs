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
    volatile Process _proc;
    readonly Stopwatch _clock;
    public string Status { get; private set; } = "Not started";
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
            try
            {
                var hit = Directory.GetFiles(d, "PresentMon*.exe").Where(f => !Path.GetFileName(f).Contains("Capture", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
                if (hit != null) return hit;
            }
            catch (Exception ex) { AppPaths.Log("PresentMon search: " + ex.Message); }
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
            Status = "Starting " + Path.GetFileName(exe);
            _proc = Process.Start(psi);
            var t = new Thread(ReadLoop) { IsBackground = true, Name = "PresentMon reader" };
            t.Start(_proc);
            _proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) AppPaths.Log("PresentMon: " + e.Data); };
            _proc.BeginErrorReadLine();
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
                if (csv.TryHeader(line)) { Say(p, $"Running: {Path.GetFileName(p.StartInfo.FileName)}"); continue; }
                var f = csv.Parse(line, _clock.Elapsed.TotalSeconds);
                if (f != null && !Paused) _onFrame(f);
            }
            Say(p, "PresentMon stopped by itself (exit code " + (p.WaitForExit(1000) ? p.ExitCode.ToString() : "?") + "). Press 'Save & restart capture'. If it stops again, app.log has its message.");
        }
        catch (Exception ex) { Say(p, "PresentMon read error: " + ex.Message); }
        finally { p.Dispose(); }
    }

    /// <summary>Only the current PresentMon may report: after a restart, the old one's "stopped" must not replace "Running".</summary>
    void Say(Process p, string text) { if (ReferenceEquals(p, _proc)) Status = text; }

    public void Stop()
    {
        var p = _proc; _proc = null;   // first: the reader thread checks whether it is still the current one
        try { if (p is { HasExited: false }) p.Kill(true); } catch { }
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
/// Looks at every sixth pixel of the monitor and measures how much of it is dark gray.
/// Near-black grays are where OLED VRR flicker is most visible; pure black (pixels off) does not flicker.
/// Windows shrinks the picture while copying, so only 1/36 of the pixels are ever held in memory. Nothing is saved: only the numbers are kept.
/// </summary>
public sealed class ScreenSampler : IDisposable
{
    const int Step = 6;
    readonly object _gate = new();
    Bitmap _bmp;
    bool _disposed;
    byte[] _prevLuma, _curLuma; bool[] _prevDark, _curDark;   // previous and current coarse grid, to find static dark-gray areas
    public ScreenStats Last { get; private set; } = new(0, 0, 0, 0, false);

    public ScreenStats Sample(Rectangle bounds, int darkMax, Rectangle? ignoreScreenRect = null)
    {
        lock (_gate)
        {
            if (_disposed) return Last;
            try
            {
                int gw = bounds.Width / Step, gh = bounds.Height / Step;
                if (gw == 0 || gh == 0) return Last = Last with { Ok = false, StaticDarkPct = 0 };
                if (_bmp == null || _bmp.Width != gw || _bmp.Height != gh)
                {
                    _bmp?.Dispose();
                    _bmp = new Bitmap(gw, gh, PixelFormat.Format32bppRgb);
                    _prevLuma = null; _prevDark = null; _curLuma = new byte[gw * gh]; _curDark = new bool[gw * gh];
                }
                if (!Shrink(bounds)) return Last = Last with { Ok = false, StaticDarkPct = 0 };

                var data = _bmp.LockBits(new Rectangle(0, 0, gw, gh), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                long n = 0, dark = 0, black = 0, bright = 0; double sum = 0;
                Array.Clear(_curLuma); Array.Clear(_curDark);
                try
                {
                    unsafe
                    {
                        for (int y = 0; y < gh; y++)
                        {
                            byte* row = (byte*)data.Scan0 + (long)y * data.Stride;
                            for (int x = 0; x < gw; x++)
                            {
                                if (ignoreScreenRect is Rectangle skip && skip.Contains(bounds.X + x * Step + Step / 2, bounds.Y + y * Step + Step / 2)) continue;
                                byte* px = row + x * 4;
                                byte b = px[0], gr = px[1], r = px[2];
                                double l = RiskModel.PixelLuma(r, gr, b);
                                sum += l; n++;
                                int gi = y * gw + x;
                                _curLuma[gi] = (byte)Math.Min(255, l + 0.5);
                                if (l < 4) black++;
                                else if (RiskModel.IsDarkGrayPixel(r, gr, b, darkMax)) { dark++; _curDark[gi] = true; }
                                else if (l > 180) bright++;
                            }
                        }
                    }
                }
                finally { _bmp.UnlockBits(data); }
                // static share is measured over the sampled points only (FlickerGuard's own window excluded)
                if (n > 0)
                {
                    double staticPct = RiskModel.StaticDarkPct(_prevLuma, _prevDark, _curLuma, _curDark) * _curLuma.Length / n;
                    // swap the two grids, so nothing new has to be allocated twice a second
                    (_prevLuma, _curLuma) = (_curLuma, _prevLuma ?? new byte[gw * gh]);
                    (_prevDark, _curDark) = (_curDark, _prevDark ?? new bool[gw * gh]);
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

    /// <summary>Copies the monitor's picture into the small bitmap. Windows keeps one of every 6 x 6 pixels and drops the rest.</summary>
    bool Shrink(Rectangle from)
    {
        const int KeepOnePixel = 3 /* COLORONCOLOR */, SrcCopy = 0x00CC0020;
        using var g = Graphics.FromImage(_bmp);
        IntPtr to = g.GetHdc(), screen = GetDC(IntPtr.Zero);
        try
        {
            SetStretchBltMode(to, KeepOnePixel);
            return screen != IntPtr.Zero && StretchBlt(to, 0, 0, _bmp.Width, _bmp.Height, screen, from.X, from.Y, _bmp.Width * Step, _bmp.Height * Step, SrcCopy);
        }
        finally { if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen); g.ReleaseHdc(to); }
    }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int fx, int fy, int fw, int fh, int op);

    public void Dispose()
    {
        lock (_gate) { _disposed = true; _bmp?.Dispose(); _bmp = null; }
    }
}
