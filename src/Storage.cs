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
        lock (LogGate)
        {
            // an error that repeats every half second must not fill the disk
            if (msg == _lastMsg) { _repeats++; return; }
            string again = _repeats > 0 ? $"(the line above repeated {_repeats} more times){Environment.NewLine}" : "";
            _lastMsg = msg; _repeats = 0;
            try
            {
                if (new FileInfo(AppLog) is { Exists: true, Length: > MaxLog }) File.Move(AppLog, AppLog + ".old", true);
                File.AppendAllText(AppLog, $"{again}{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}{Environment.NewLine}");
            }
            catch { }
        }
    }

    const long MaxLog = 1_000_000;
    static readonly object LogGate = new();
    static string _lastMsg; static int _repeats;
}

/// <summary>
/// Loads and saves the app's JSON files so that a crash or power cut can't destroy them: a new version is written next to
/// the old one and then swapped in, and a file that can't be read is kept as "name.unreadable" instead of being overwritten.
/// </summary>
public static class JsonFile
{
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static T Load<T>(string file) where T : class, new()
    {
        try { if (File.Exists(file)) return JsonSerializer.Deserialize<T>(File.ReadAllText(file)) ?? new(); }
        catch (Exception ex)
        {
            AppPaths.Log($"{Path.GetFileName(file)} unreadable, kept as .unreadable: {ex.Message}");
            try { File.Copy(file, file + ".unreadable", true); } catch { }
        }
        return new();
    }

    public static void Save<T>(string file, T value)
    {
        string temp = file + ".new";
        using (var s = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            JsonSerializer.Serialize(s, value, Indented);
            s.Flush(true);   // really on the disk before the old file is replaced
        }
        File.Move(temp, file, true);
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
    private static readonly List<ChangeRecord> _items = JsonFile.Load<List<ChangeRecord>>(AppPaths.UndoFile);

    // An error here is passed on to the caller on purpose: without a saved original, the change must not be made.
    private static void Save() => JsonFile.Save(AppPaths.UndoFile, _items);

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
    public uint? LfcRunning { get; set; }                // the LFC value the driver still runs with while a change is pending (null = driver default)
    public int DarkLumaMax { get; set; } = 60;           // 0-255: pixels between 4 and this count as "dark gray"
    public List<string> SmartCapApps { get; set; } = new();   // games the smart cap may control (replace the list, never edit it in place)
    public List<string> SmartCapNever { get; set; } = new();  // the player's own "never" list, on top of the built-in one
    public bool BrightnessOn { get; set; }               // read the brightness of the app in front
    public int SdrWhiteNits { get; set; } = 200;         // how bright the monitor shows white in SDR (its OSD brightness decides; Windows can't tell)
    public List<AppProfile> Profiles { get; set; } = new();  // replace the list, never edit it in place: the measuring loop reads it

    static readonly object Gate = new();   // the measuring loop and the window can save at the same moment

    public static AppSettings Load() => JsonFile.Load<AppSettings>(AppPaths.SettingsFile);

    public void Save()
    {
        lock (Gate)
        {
            try { JsonFile.Save(AppPaths.SettingsFile, this); }
            catch (Exception ex) { AppPaths.Log("Settings not saved: " + ex.Message); }
        }
    }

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
