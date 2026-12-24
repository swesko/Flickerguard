using System.Drawing.Imaging;

namespace FlickerGuard;

/// <summary>
/// "FlickerGuard.exe --selftest folder": checks the brightness reader against test pictures of known brightness and saves
/// pictures of every tab filled with made-up data. GitHub runs this on a real Windows machine after every push.
/// Doesn't change any setting.
/// </summary>
static class SelfTest
{
    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new List<string>(); bool ok = true;
        void Say(string s) { log.Add(s); File.WriteAllLines(Path.Combine(folder, "selftest.txt"), log); }
        try
        {
            ok = CheckReader(Say);
            using var main = new MainForm { StartPosition = FormStartPosition.Manual, Location = Point.Empty };
            var layout = main.SavePages(folder);
            foreach (var problem in layout) Say("Layout: " + problem);
            ok &= layout.Count == 0;
            Say("Tabs saved as pictures");
        }
        catch (Exception ex) { Say("FAILED: " + ex); ok = false; }
        Say(ok ? "RESULT: OK" : "RESULT: FAILED");
        return ok ? 0 : 1;
    }

    static bool CheckReader(Action<string> say)
    {
        var display = DisplayManager.Resolve(null);
        if (display == null) { say("No monitor found"); return false; }
        using var reader = new BrightnessReader();
        using var form = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(display.Bounds.Location, new Size(600, 400)), TopMost = true };
        form.Show();
        bool ok = true;
        foreach (int gray in new[] { 255, 188, 60, 0 })
        {
            form.BackColor = Color.FromArgb(gray, gray, gray); form.Refresh();
            LightReading r = null;
            var end = DateTime.Now.AddSeconds(8);
            double want = Math.Pow(gray / 255.0, 2.2);
            bool good = false;
            while (DateTime.Now < end && !good)
            {
                Application.DoEvents(); Thread.Sleep(150);
                r = reader.Read(display.DeviceName, new Rectangle(50, 50, 500, 300), "test") ?? r;
                good = r is { Hdr: false } && Math.Abs(r.Peak - want) < 0.03 && Math.Abs(r.Average - want) < 0.03;
            }
            say($"Gray {gray}: expected {want:0.000}, peak {r?.Peak:0.000}, average {r?.Average:0.000}, HDR {r?.Hdr}, {(good ? "ok" : "WRONG")} ({reader.Status})");
            ok &= good;
        }
        say($"Screen reports: peak {reader.Panel.PeakNits:0} nits, full screen {reader.Panel.FullScreenNits:0} nits, HDR {reader.Panel.Hdr}");
        form.Close();

        // does it find the program in front by itself?
        using var other = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe") { UseShellExecute = true });
        LightReading f = null;
        for (int i = 0; i < 40 && f == null; i++) { Application.DoEvents(); Thread.Sleep(250); f = reader.ReadForeground(display); }
        say(f == null ? $"Program in front: nothing read ({reader.Status})" : $"Program in front: {f.App}, peak {f.Peak:0.000}, average {f.Average:0.000}");
        try { other?.Kill(); } catch { }
        return ok && f != null;
    }
}

public partial class MainForm
{
    /// <summary>For the self test: fills the window with made-up data and saves every tab as a picture.</summary>
    internal List<string> SavePages(string folder)
    {
        var problems = new List<string>();
        _demo = true;
        Show();
        var rnd = new Random(1);
        for (int i = 240; i > 0; i--)
        {
            double fps = 110 + 40 * Math.Sin(i / 20.0) + rnd.Next(8), peak = Math.Clamp(620 + 260 * Math.Sin(i / 15.0) + rnd.Next(60), 80, 1000);
            _metrics.History.Add(new Tick
            {
                Time = DateTime.Now.AddSeconds(-i / 2.0), T = 200 - i / 2.0, App = "examplegame.exe", Source = "PresentMon", Fps = fps, FrameMs = 1000 / fps, FrameP99Ms = 1600 / fps,
                PanelHzEst = fps, WindowsHz = 240, LfcMultiplier = 1, DarkGrayPct = 30 + rnd.Next(5), Risk = 20 + rnd.Next(25), VrrFactor = 1, RiskWhy = "example data", RecentFrameMs = new[] { 1000 / fps },
                Light = new LightReading("examplegame.exe", true, peak, peak / 9, 200)
            });
        }
        _lightDemo = new[]
        {
            ("examplegame.exe", true, 985.0, 700.0, 78.0, 200.0), ("brightgame.exe", true, 1950.0, 1400.0, 160.0, 200.0), ("fakehdrgame.exe", true, 200.0, 190.0, 60.0, 200.0),
            ("oldgame.exe", false, 1.0, 0.9, 0.2, 0.0), ("a-game-with-a-very-long-name-win64-shipping.exe", false, 0.7, 0.5, 0.1, 0.0)
        }.Select(x => new AppBrightness { App = x.Item1, Hdr = x.Item2, Peak = x.Item3, PeakSum = x.Item4 * 500, AverageSum = x.Item5 * 500, MaxAverage = x.Item5 * 2, SdrWhiteNits = x.Item6, Samples = 500, LastSeen = DateTime.Now }).ToList();
        UpdateUi(_metrics.History[^1]);
        foreach (var name in _pages.Keys)
        {
            _tabs.Select(name); if (name == "Dashboard") UpdateCharts();
            for (int i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(60); }
            using var bmp = new Bitmap(Width, Height);
            DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
            bmp.Save(Path.Combine(folder, "tab-" + string.Concat(name.Where(char.IsLetterOrDigit)) + ".png"), ImageFormat.Png);
        }

        // the new tab in the normal and the smallest window: does everything fit?
        _tabs.Select("Brightness");
        foreach (var size in new[] { Size, MinimumSize })
        {
            Size = size;
            for (int i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(60); }
            if (_tabs.ContentRight > _tabs.Width) problems.Add($"window {size.Width}x{size.Height}: tabs need {_tabs.ContentRight} px, there are {_tabs.Width}");
            var page = _pages["Brightness"];
            void Check(Control c)
            {
                foreach (Control k in c.Controls)
                {
                    if (k is ScrollBar || !k.Visible) continue;
                    if (k.Right > c.Width || k.Bottom > c.Height) problems.Add($"window {size.Width}x{size.Height}: {k.GetType().Name} '{k.Text}' {k.Bounds} sticks out of {c.GetType().Name} {c.Size}");
                    if (k is not DataGridView and not NumericUpDown) Check(k);
                }
            }
            Check(page);
            if (_bars.Height < 150 || _lightGrid.Height < 80) problems.Add($"window {size.Width}x{size.Height}: chart {_bars.Height} px or table {_lightGrid.Height} px high is too small");
            using var bmp = new Bitmap(Width, Height);
            DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
            bmp.Save(Path.Combine(folder, $"brightness-{size.Width}x{size.Height}.png"), ImageFormat.Png);
        }
        return problems;
    }
}
