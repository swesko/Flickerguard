using System.Text.Json;

namespace FlickerGuard;

/// <summary>Where the app keeps its files: %LOCALAPPDATA%\FlickerGuard</summary>
public static class AppPaths
{
    public static string Root
    {
        get
        {
            var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlickerGuard");
            Directory.CreateDirectory(p);
            return p;
        }
    }
    public static string Logs { get { var p = Path.Combine(Root, "logs"); Directory.CreateDirectory(p); return p; } }
    public static string UndoFile => Path.Combine(Root, "undo-journal.json");
    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string BrightnessFile => Path.Combine(Root, "brightness.json");
    public static string AppLog => Path.Combine(Root, "app.log");

    public static void Log(string msg)
    {
        try { File.AppendAllText(AppLog, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}{Environment.NewLine}"); } catch { }
    }
}

/// <summary>
/// One reversible change. "Original" holds what was there BEFORE FlickerGuard touched it,
/// so Undo can put it back exactly. Only the first change to a target is recorded
/// (later changes to the same target keep the very first original value).
/// </summary>
public class ChangeRecord
{
    public string Key { get; set; } = "";          // e.g. "refresh:\\.\DISPLAY1", "drs:global:0x1194F158"
    public string Kind { get; set; } = "";         // refresh | drs-global | drs-app | registry
    public string Description { get; set; } = "";  // human readable
    public DateTime FirstChanged { get; set; }
    public DateTime LastChanged { get; set; }
    public string Current { get; set; } = "";      // what we set it to last (for display)
    public Dictionary<string, string> Original { get; set; } = new();
}

public static class UndoJournal
{
    private static readonly object Gate = new();
    private static List<ChangeRecord> _items = Load();

    private static List<ChangeRecord> Load()
    {
        try
        {
            if (File.Exists(AppPaths.UndoFile))
                return JsonSerializer.Deserialize<List<ChangeRecord>>(File.ReadAllText(AppPaths.UndoFile)) ?? new();
        }
        catch (Exception ex) { AppPaths.Log("Undo journal unreadable: " + ex.Message); }
        return new();
    }

    private static void Save()
    {
        File.WriteAllText(AppPaths.UndoFile, JsonSerializer.Serialize(_items, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static IReadOnlyList<ChangeRecord> Items { get { lock (Gate) return _items.ToList(); } }

    public static bool Has(string key) { lock (Gate) return _items.Any(i => i.Key == key); }

    /// <summary>Call BEFORE making a change. originalFactory is only called the first time.</summary>
    public static void Record(string key, string kind, string description, string current, Func<Dictionary<string, string>> originalFactory)
    {
        lock (Gate)
        {
            var existing = _items.FirstOrDefault(i => i.Key == key);
            if (existing == null)
            {
                _items.Add(new ChangeRecord
                {
                    Key = key, Kind = kind, Description = description, Current = current,
                    FirstChanged = DateTime.Now, LastChanged = DateTime.Now, Original = originalFactory()
                });
            }
            else
            {
                existing.Current = current; existing.Description = description; existing.LastChanged = DateTime.Now;
            }
            Save();
        }
    }

    /// <summary>Change one saved original value (used when another record takes over a duty, like deleting a profile).</summary>
    public static void SetOriginal(string key, string field, string value)
    {
        lock (Gate)
        {
            var r = _items.FirstOrDefault(i => i.Key == key);
            if (r == null) return;
            r.Original[field] = value; Save();
        }
    }

    public static void Remove(string key)
    {
        lock (Gate) { _items.RemoveAll(i => i.Key == key); Save(); }
    }
}

/// <summary>A per-game rule. 0 / "Default" means "don't touch".</summary>
public class AppProfile
{
    public string Exe { get; set; } = "";          // e.g. "eldenring.exe"
    public int RefreshHz { get; set; }             // switch to this refresh rate while the game is in front
    public int FpsCap { get; set; }                // NVIDIA driver frame cap for this exe
    public string Vrr { get; set; } = "Default";   // Default | Off | FixedRefresh
}

public class AppSettings
{
    public string PresentMonPath { get; set; } = "";
    public string PresentMonArgs { get; set; } = "--output_stdout --stop_existing_session --session_name FlickerGuard";
    public string MonitorDevice { get; set; } = "";      // \\.\DISPLAY1 ; empty = primary
    public int DesktopRefreshHz { get; set; }            // refresh rate to go back to when no profile is active (0 = what it was at start)
    public bool AutoProfiles { get; set; } = true;
    public bool CsvLogging { get; set; } = true;
    public int VrrMinHz { get; set; } = 48;              // bottom of the monitor's VRR range
    public int LfcThresholdHz { get; set; } = 62;        // NVIDIA often starts frame doubling ~58-65 fps
    public string LfcPendingBoot { get; set; } = ""; // boot time when the LFC value was changed but the driver not yet restarted
    public int DarkLumaMax { get; set; } = 60;           // 0-255: pixels between 4 and this count as "dark gray"
    public List<string> SmartCapApps { get; set; } = new();   // games the smart cap may control (replace the list, never edit it in place)
    public List<string> SmartCapNever { get; set; } = new();  // the player's own "never" list, on top of the built-in one
    public bool BrightnessOn { get; set; }               // read the brightness of the app in front
    public int SdrWhiteNits { get; set; } = 200;         // how bright the monitor shows white in SDR (its OSD brightness decides; Windows can't tell)
    public List<AppProfile> Profiles { get; set; } = new();

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile)) ?? new();
        }
        catch (Exception ex) { AppPaths.Log("Settings unreadable: " + ex.Message); }
        return new();
    }

    public void Save() =>
        File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));

    /// <summary>
    /// Keeps Game profiles in sync when a single per-app NVIDIA setting is undone on the Changes / Undo tab.
    /// Returns true if a profile row was updated.
    /// </summary>
    public bool SyncAfterUndo(ChangeRecord rec)
    {
        if (rec == null || rec.Kind != "drs-app") return false;
        var exe = rec.Original.GetValueOrDefault("exe");
        if (string.IsNullOrWhiteSpace(exe)) return false;
        var p = Profiles.FirstOrDefault(x => x.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase));
        if (p == null || !uint.TryParse(rec.Original.GetValueOrDefault("id"), out var id)) return false;

        bool had = rec.Original.GetValueOrDefault("had") == "True";
        uint.TryParse(rec.Original.GetValueOrDefault("value"), out var val);

        const uint FrlFps = 0x10835002;
        const uint VrrMode = 0x1194F158;
        const uint VrrAppOverride = 0x10A879CF;

        if (id == FrlFps) { p.FpsCap = had ? (int)Math.Clamp(val, 0, 1000) : 0; return true; }
        if (id == VrrMode) { p.Vrr = had && val == 0 ? "Off" : "Default"; return true; }
        if (id == VrrAppOverride) { p.Vrr = had && val == 4 ? "FixedRefresh" : "Default"; return true; }
        return false;
    }
}
