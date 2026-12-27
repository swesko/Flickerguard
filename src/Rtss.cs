using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FlickerGuard;

/// <summary>
/// Talks to RivaTuner Statistics Server (RTSS, free, installed by the user) through its own RTSSHooks64.dll.
/// RTSS is used because its limiter takes a new cap while the game runs.
/// Only the frame limit of one game's RTSS profile is changed; the original goes into the undo journal first.
/// </summary>
public static class Rtss
{
    public const string DownloadUrl = "https://www.guru3d.com/download/rtss-rivatuner-statistics-server-download";
    const string Limit = "FramerateLimit", Denominator = "FramerateLimitDenominator";

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] delegate void ProfileFn(string profile);
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] delegate int PropertyFn(string name, IntPtr data, uint size);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void UpdateFn();

    static readonly object Gate = new();
    static ProfileFn _load, _save, _delete;
    static PropertyFn _get, _set;
    static UpdateFn _update;

    public static string FindDir()
    {
        foreach (var key in new[] { @"SOFTWARE\WOW6432Node\Unwinder\RTSS", @"SOFTWARE\Unwinder\RTSS" })
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(key);
                foreach (var name in new[] { "InstallDir", "InstallPath" })
                    if (k?.GetValue(name) is string v && v != "")
                    {
                        var dir = v.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(v) : v;
                        if (File.Exists(Path.Combine(dir, "RTSSHooks64.dll"))) return dir;
                    }
            }
            catch (Exception ex) { AppPaths.Log("RTSS lookup: " + ex.Message); }
        }
        var def = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "RivaTuner Statistics Server");
        return File.Exists(Path.Combine(def, "RTSSHooks64.dll")) ? def : null;
    }

    public static bool IsRunning()
    {
        var ps = Process.GetProcessesByName("RTSS");
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    public static string Start()
    {
        var dir = FindDir();
        if (dir == null) return "RTSS is not installed.";
        try { Process.Start(new ProcessStartInfo(Path.Combine(dir, "RTSS.exe")) { UseShellExecute = true, WorkingDirectory = dir }); return null; }
        catch (Exception ex) { return "Could not start RTSS: " + ex.Message; }
    }

    /// <summary>Close RTSS. Only called when FlickerGuard itself started it.</summary>
    public static string Close()
    {
        string err = null;
        foreach (var name in new[] { "RTSS", "RTSSHooksLoader64" }) // the loader is RTSS's own helper
            foreach (var p in Process.GetProcessesByName(name))
                using (p)
                    try { if (!(p.CloseMainWindow() && p.WaitForExit(1500))) { p.Kill(); p.WaitForExit(1500); } }
                    catch (Exception ex) { if (Alive(p)) err = "Could not close RTSS: " + ex.Message; }
        return err;
    }

    static bool Alive(Process p) { try { return !p.HasExited; } catch { return false; } }

    static string Load()
    {
        if (_update != null) return null;
        var dir = FindDir();
        if (dir == null) return "RTSS is not installed.";
        try
        {
            var h = NativeLibrary.Load(Path.Combine(dir, "RTSSHooks64.dll"));
            T Fn<T>(string n) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(h, n));
            _load = Fn<ProfileFn>("LoadProfile"); _save = Fn<ProfileFn>("SaveProfile");
            _get = Fn<PropertyFn>("GetProfileProperty"); _set = Fn<PropertyFn>("SetProfileProperty");
            if (NativeLibrary.TryGetExport(h, "DeleteProfile", out var d)) _delete = Marshal.GetDelegateForFunctionPointer<ProfileFn>(d);
            _update = Fn<UpdateFn>("UpdateProfiles");
            return null;
        }
        catch (Exception ex) { return "Could not use RTSS: " + ex.Message; }
    }

    static bool Get(string name, out int value)
    {
        var p = Marshal.AllocHGlobal(4);
        try { Marshal.WriteInt32(p, 0); bool ok = _get(name, p, 4) != 0; value = Marshal.ReadInt32(p); return ok; }
        finally { Marshal.FreeHGlobal(p); }
    }

    static bool Set(string name, int value)
    {
        var p = Marshal.AllocHGlobal(4);
        try { Marshal.WriteInt32(p, value); return _set(name, p, 4) != 0; }
        finally { Marshal.FreeHGlobal(p); }
    }

    static bool ProfileExists(string exe) => FindDir() is string d && File.Exists(Path.Combine(d, "Profiles", exe + ".cfg"));

    /// <summary>The limit that applies to this game now (its own RTSS profile, or the global one), in fps. 0 = none.</summary>
    public static double ReadCap(string exe)
    {
        lock (Gate)
        {
            if (Load() != null) return 0;
            _load(ProfileExists(exe) ? exe : "");
            if (!Get(Limit, out int v) || v <= 0) return 0;
            return Get(Denominator, out int d) && d > 1 ? (double)v / d : v;
        }
    }

    /// <summary>Set the cap for one game. The first call records the original for undo. Returns an error or null.</summary>
    public static string SetCap(string exe, int fps)
    {
        lock (Gate)
        {
            var err = Load();
            if (err != null) return err;
            try
            {
                string key = "rtss:" + exe;
                bool existed = ProfileExists(exe);
                _load(exe);
                if (!Get(Limit, out int oldLimit)) return "RTSS did not return its frame limit (is it version 7.3.7 or newer?).";
                Get(Denominator, out int oldDen);
                if (!UndoJournal.Has(key))
                    UndoJournal.Record(key, "rtss-cap", $"Smart cap for {exe} (RTSS)", "Changes while you play",
                        () => new() { ["exe"] = exe, ["existed"] = existed.ToString(), ["limit"] = oldLimit.ToString(), ["den"] = oldDen.ToString() });
                Set(Denominator, 1);
                if (!Set(Limit, fps)) return "RTSS refused the new frame limit.";
                _save(exe); _update();
                return null;
            }
            catch (Exception ex) { return "RTSS: " + ex.Message; }
        }
    }

    public static string Restore(ChangeRecord rec)
    {
        lock (Gate)
        {
            if (FindDir() == null) return null; // RTSS was uninstalled: nothing left to restore
            var err = Load();
            if (err != null) return err;
            try
            {
                var exe = rec.Original.GetValueOrDefault("exe");
                if (string.IsNullOrEmpty(exe)) return null;
                if (rec.Original.GetValueOrDefault("existed") != "True" && _delete != null) _delete(exe);
                else
                {
                    int.TryParse(rec.Original.GetValueOrDefault("limit"), out int limit);
                    int.TryParse(rec.Original.GetValueOrDefault("den"), out int den);
                    _load(exe);
                    if (den > 0) Set(Denominator, den);
                    if (!Set(Limit, limit)) return "RTSS refused the original frame limit.";
                    _save(exe);
                }
                _update();
                return null;
            }
            catch (Exception ex) { return "RTSS: " + ex.Message; }
        }
    }
}

/// <summary>Runs the smart cap for the chosen game in front, and puts RTSS back when the game closes or the cap is switched off.</summary>
public sealed class SmartCapRunner
{
    readonly object _gate = new();
    readonly SmartCapController _c = new();
    string _exe, _error;
    int _pid, _applied;
    bool _enabled = true, _startedRtss;
    double _nextGuard, _nextStart;
    string _protected, _refused;
    readonly Dictionary<string, string> _scanned = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Set while a protected game runs and RTSS, which FlickerGuard didn't start, is still open.</summary>
    public string Warning { get; private set; }
    double _ownCap, _retryAt;
    public string Status { get; private set; } = "No game chosen yet";

    public void Update(Tick t, AppSettings cfg, MetricsEngine m, int maxHz)
    {
        lock (_gate)
        {
            if (!_enabled) return;
            if (cfg.SmartCapApps.Count == 0 && _exe == null && !_startedRtss)
            {
                // nobody uses the smart cap: don't go through all running programs every 1.5 s
                _protected = _refused = Warning = null; Status = "No game chosen yet";
                return;
            }
            if (t.T >= _nextGuard) { _nextGuard = t.T + 1.5; Guard(cfg, t.T); }
            if (_protected != null)
            {
                Status = $"Off: {_protected} is running." + (Warning != null ? " " + Warning : " RTSS is closed.");
                t.SmartCapState = Status;
                return;
            }
            bool front = cfg.SmartCapApps.Any(a => a.Equals(t.App, StringComparison.OrdinalIgnoreCase));
            if (_exe != null && (!cfg.SmartCapApps.Any(a => a.Equals(_exe, StringComparison.OrdinalIgnoreCase)) || !Alive(_pid) || (front && t.Pid != _pid)))
                End();
            if (!front)
            {
                Status = _exe != null ? $"{_exe} is in the background: cap kept at {_applied} fps" : cfg.SmartCapApps.Count == 0 ? "No game chosen yet" : "Waiting for a chosen game";
                return;
            }
            if (_refused != null) { t.SmartCapState = Status = _refused; return; }
            if (t.T < _retryAt) { t.SmartCapState = Status = _error; return; }
            string blocked = Rtss.FindDir() == null ? "RTSS is not installed"
                : !Rtss.IsRunning() ? "RTSS is not running"
                : t.Source != "PresentMon" ? "No frame data for this game (PresentMon needed)"
                : t.GeneratedFrames ? "Off while Frame Generation is on"
                : t.VrrFactor < 0.4 ? "Off: G-SYNC is not active for this game" : null;
            if (blocked != null)
            {
                // a short gap in frame data is normal in loading screens; keep the cap then
                if (t.Source == "PresentMon") End();
                t.SmartCap = _applied; t.SmartCapState = Status = blocked;
                return;
            }
            if (_exe == null)
            {
                _exe = t.App.ToLowerInvariant(); _pid = t.Pid; _applied = 0; _c.Reset();
                _ownCap = Rtss.ReadCap(_exe);
            }
            int profile = cfg.Profiles.FirstOrDefault(p => p.Exe.Equals(_exe, StringComparison.OrdinalIgnoreCase))?.FpsCap ?? 0;
            double other = new[] { profile > 0 ? profile : (double)(m.GlobalCap ?? 0), _ownCap }.Where(v => v > 0).DefaultIfEmpty(0).Min();
            var lim = SmartCapLimits.For(maxHz, cfg.VrrMinHz, m.ActiveLfcSplit, other);
            int cap = _c.Step(t.T, t.NewFrames, lim);
            if (cap > 0 && cap != _applied)
            {
                var err = Rtss.SetCap(_exe, cap);
                if (err != null) { _error = err; _retryAt = t.T + 30; AppPaths.Log("Smart cap: " + err); t.SmartCapState = Status = err; return; }
                _applied = cap;
            }
            t.SmartCap = _applied; t.SmartCapState = _c.State;
            Status = _applied > 0 ? $"{_exe}: {_applied} fps. {_c.State}" : $"{_exe}: learning what the game can hold";
        }
    }

    /// <summary>
    /// Anti-cheat safeguard. Looks at every running program, not just the one in front:
    /// a protected game switches everything off, and RTSS only runs while an allowed, chosen game runs.
    /// </summary>
    void Guard(AppSettings cfg, double now)
    {
        var names = new List<string>();
        foreach (var p in Process.GetProcesses()) using (p) { try { names.Add(p.ProcessName); } catch { } }

        string found = AntiCheat.FindRunning(names, cfg.SmartCapNever);
        string chosen = cfg.SmartCapApps.FirstOrDefault(a => names.Any(n => a.Equals(n + ".exe", StringComparison.OrdinalIgnoreCase)));
        _refused = null;
        if (found == null && chosen != null && CheckFolder(chosen) is string ac)
            _refused = $"Off for {chosen}: it uses {ac}";

        if (found != null && _protected == null) AppPaths.Log("Smart cap safeguard: " + found);
        _protected = found;
        if (found != null || _refused != null || chosen == null)
        {
            if (found != null || _refused != null) End();
            if (_startedRtss)
            {
                End();
                var err = Rtss.Close();
                if (err == null) _startedRtss = false; else AppPaths.Log(err);
            }
            Warning = (found != null || _refused != null) && names.Contains("RTSS", StringComparer.OrdinalIgnoreCase) && Rtss.IsRunning()
                ? "RTSS is still open. Close it before you play." : null;
            if (_refused != null && Warning != null) _refused += ". " + Warning;
            return;
        }
        Warning = null;
        if (now >= _nextStart && !names.Contains("RTSS", StringComparer.OrdinalIgnoreCase) && Rtss.FindDir() != null)
        {
            _nextStart = now + 20; // if RTSS fails to stay open, don't keep launching it
            if (Rtss.Start() is string err) AppPaths.Log(err); else _startedRtss = true;
        }
    }

    /// <summary>Anti-cheat shipped with a running game, or null. Can't be checked = treated as protected.</summary>
    string CheckFolder(string exe)
    {
        if (_scanned.TryGetValue(exe, out var known)) return known;
        string result = "a protection that stops FlickerGuard from checking it", path = null;
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            using (p) try { path ??= p.MainModule?.FileName; } catch { }
        if (path != null) result = AntiCheat.ScanGameFolder(path);
        else return result; // may just be starting up: ask again next time
        return _scanned[exe] = result;
    }

    /// <summary>Why this game can't be chosen, or null. Used when the player turns the smart cap on.</summary>
    public string WhyNot(string exe, AppSettings cfg)
    {
        if (AntiCheat.KnownGame(exe, cfg.SmartCapNever) is string g) return g;
        var ps = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
        foreach (var p in ps) p.Dispose();
        if (ps.Length == 0) return null; // not running: checked before RTSS is started for it
        lock (_gate) return CheckFolder(exe);
    }

    /// <summary>Restore RTSS for the current game.</summary>
    public void Stop() { lock (_gate) End(); }

    /// <summary>False while monitoring is paused or the app closes: a measurement still in flight must not set a cap again.</summary>
    public void SetEnabled(bool on) { lock (_gate) { _enabled = on; if (on) return; End(); if (_startedRtss && Rtss.Close() == null) _startedRtss = false; } }

    void End()
    {
        if (_exe == null) return;
        RestoreLeftovers();
        _exe = null; _applied = 0; _c.Reset();
    }

    /// <summary>Also called at startup, in case FlickerGuard was killed while a game was capped.</summary>
    public static void RestoreLeftovers()
    {
        foreach (var rec in UndoJournal.Items.Where(i => i.Kind == "rtss-cap"))
        {
            var err = Rtss.Restore(rec);
            if (err == null) UndoJournal.Remove(rec.Key); else AppPaths.Log("Smart cap restore: " + err);
        }
    }

    static bool Alive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; } catch { return false; }
    }
}
