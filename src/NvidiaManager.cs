using NvAPIWrapper;
using NvAPIWrapper.DRS;
using NvAPIWrapper.Native.DRS;

namespace FlickerGuard;

/// <summary>
/// Reads/writes NVIDIA driver settings (the same database "NVIDIA Control Panel > Manage 3D settings" uses).
/// Setting IDs come from NVIDIA's public NvApiDriverSettings.h.
/// Every write is recorded in the undo journal first.
/// </summary>
public static class NvidiaManager
{
    // --- setting ids (NvApiDriverSettings.h) ---
    public const uint FRL_FPS = 0x10835002;          // "Max Frame Rate" (0 = off, 1..1023 fps)
    public const uint VRR_MODE = 0x1194F158;         // "GSYNC - Application Mode": 0 off, 1 fullscreen only, 2 fullscreen+windowed (global default or per app)
    public const uint VRR_REQUEST_STATE = 0x1094F1F7;// "GSYNC - Global Mode" (what NVIDIA Control Panel writes): 0 off, 1 fullscreen only, 2 fullscreen+windowed
    public const uint VRR_APP_OVERRIDE = 0x10A879CF; // per-app G-SYNC: 0 allow, 1 force off, 2 disallow, 3 ULMB, 4 fixed refresh
    public const uint VSYNCMODE = 0x00A879CF;        // vertical sync
    public const uint VSYNC_FORCEON = 0x47814940, VSYNC_PASSIVE = 0x60925292, VSYNC_FORCEOFF = 0x08416747;
    public const uint APPIDLE_FRL_FPS = 0x10835016;  // "Idle Application Max FPS Limit"

    public static readonly Dictionary<uint, string> Names = new()
    {
        [FRL_FPS] = "Max Frame Rate",
        [VRR_MODE] = "G-SYNC application mode",
        [VRR_REQUEST_STATE] = "G-SYNC global mode",
        [VRR_APP_OVERRIDE] = "G-SYNC (per app)",
        [VSYNCMODE] = "Vertical sync",
        [APPIDLE_FRL_FPS] = "Idle app max FPS",
    };

    static readonly object Gate = new(); // one driver session at a time
    static bool? _available;
    public static string Status { get; private set; } = "Not checked";

    public static bool Available
    {
        get
        {
            if (_available.HasValue) return _available.Value;
            try
            {
                NVIDIA.Initialize();
                var gpu = NvAPIWrapper.GPU.PhysicalGPU.GetPhysicalGPUs().FirstOrDefault();
                var v = NVIDIA.DriverVersion;
                Status = $"{gpu?.FullName ?? "NVIDIA GPU"}, driver {v / 100}.{v % 100:00}";
                _available = true;
            }
            catch (Exception ex)
            {
                Status = "NVIDIA driver API not available: " + ex.Message;
                _available = false;
            }
            return _available.Value;
        }
    }

    static (uint? value, bool setHere) Read(DriverSettingsProfile p, uint id)
    {
        try
        {
            var s = p.GetSetting(id);
            if (s == null) return (null, false);
            uint? v = s.CurrentValue is uint u ? u : null;
            return (v, s.SettingLocation == DRSSettingLocation.CurrentProfile);
        }
        catch { return (null, false); } // "setting not found" = driver default
    }

    /// <summary>
    /// G-SYNC mode and FPS cap from the global profile, in one go: opening the driver's settings is the slow part.
    /// NVIDIA Control Panel writes "Global Mode" for G-SYNC; older setups only have "Application Mode".
    /// </summary>
    public static (uint? Gsync, uint? Cap) ReadGlobals()
    { lock (Gate) {
        if (!Available) return (null, null);
        try
        {
            using var s = DriverSettingsSession.CreateAndLoad();
            var p = s.CurrentGlobalProfile;
            return (Read(p, VRR_REQUEST_STATE).value ?? Read(p, VRR_MODE).value, Read(p, FRL_FPS).value);
        }
        catch (Exception ex) { AppPaths.Log("DRS read failed: " + ex.Message); return (null, null); }
    } }

    public static string SetGlobal(uint id, uint value)
    { lock (Gate) {
        if (!Available) return Status;
        try
        {
            using var s = DriverSettingsSession.CreateAndLoad();
            var p = s.CurrentGlobalProfile;
            var (old, here) = Read(p, id);
            UndoJournal.Record($"drs-global:{id:X8}", "drs-global", $"NVIDIA global: {Names.GetValueOrDefault(id, id.ToString("X8"))}", Describe(id, value),
                () => new Dictionary<string, string> { ["id"] = id.ToString(), ["had"] = here.ToString(), ["value"] = old?.ToString() ?? "" });
            p.SetSetting(id, value);
            s.Save();
            AppPaths.Log($"DRS global {id:X8}: {old} -> {value}");
            return null;
        }
        catch (Exception ex) { return "NVIDIA write failed (run as admin?): " + ex.Message; }
    } }

    /// <summary>G-SYNC settings of one game exe (null = not set for that exe).</summary>
    public static (uint? mode, uint? state) ReadAppGsync(string exe)
    { lock (Gate) {
        if (!Available) return (null, null);
        try
        {
            using var s = DriverSettingsSession.CreateAndLoad();
            var p = s.FindApplicationProfile(exe);
            if (p == null) return (null, null);
            var (mode, modeHere) = Read(p, VRR_MODE); var (state, stateHere) = Read(p, VRR_APP_OVERRIDE);
            return (modeHere ? mode : null, stateHere ? state : null);
        }
        catch { return (null, null); }
    } }

    static string ProfileNameFor(string exe) => "FlickerGuard - " + exe;

    public static string SetApp(string exe, uint id, uint value)
    { lock (Gate) {
        if (!Available) return Status;
        exe = exe.Trim().ToLowerInvariant();
        try
        {
            using var s = DriverSettingsSession.CreateAndLoad();
            var p = s.FindApplicationProfile(exe);
            bool created = false;
            if (p == null)
            {
                p = DriverSettingsProfile.CreateProfile(s, ProfileNameFor(exe));
                ProfileApplication.CreateApplication(p, exe);
                created = true;
            }
            var (old, here) = Read(p, id);
            UndoJournal.Record($"drs-app:{exe}:{id:X8}", "drs-app", $"NVIDIA {exe}: {Names.GetValueOrDefault(id, id.ToString("X8"))}", Describe(id, value),
                () => new Dictionary<string, string>
                {
                    ["exe"] = exe, ["id"] = id.ToString(), ["had"] = here.ToString(), ["value"] = old?.ToString() ?? "",
                    ["createdProfile"] = created ? ProfileNameFor(exe) : ""
                });
            p.SetSetting(id, value);
            s.Save();
            AppPaths.Log($"DRS app {exe} {id:X8}: {old} -> {value} (created profile: {created})");
            return null;
        }
        catch (Exception ex) { return "NVIDIA write failed (run as admin?): " + ex.Message; }
    } }

    /// <summary>Remove our per-app value again (goes back to whatever the profile/global says).</summary>
    public static string ClearApp(string exe, uint id)
    {
        var key = $"drs-app:{exe.Trim().ToLowerInvariant()}:{id:X8}";
        var rec = UndoJournal.Items.FirstOrDefault(r => r.Key == key);
        if (rec == null) return null;
        var err = Restore(rec);
        if (err == null) UndoJournal.Remove(key);
        return err;
    }

    public static string Restore(ChangeRecord rec)
    { lock (Gate) {
        if (!Available) return Status;
        try
        {
            using var s = DriverSettingsSession.CreateAndLoad();
            uint id = uint.Parse(rec.Original["id"]);
            bool had = rec.Original.GetValueOrDefault("had") == "True";
            uint.TryParse(rec.Original.GetValueOrDefault("value"), out var val);

            DriverSettingsProfile p;
            if (rec.Kind == "drs-global") p = s.CurrentGlobalProfile;
            else
            {
                var exe = rec.Original["exe"];
                var created = rec.Original.GetValueOrDefault("createdProfile");
                if (!string.IsNullOrEmpty(created))
                {
                    var mine = s.FindProfileByName(created);
                    // Only delete the profile we created if nothing else of ours still uses it
                    bool othersUseIt = UndoJournal.Items.Any(r => r != rec && r.Kind == "drs-app" && r.Original.GetValueOrDefault("exe") == exe);
                    if (mine != null && !othersUseIt) { mine.Delete(); s.Save(); return null; }
                    // another change still lives in that profile: hand over "delete the profile at the end" so it is not left behind
                    var heir = UndoJournal.Items.FirstOrDefault(r => r != rec && r.Kind == "drs-app" && r.Original.GetValueOrDefault("exe") == exe);
                    if (heir != null) UndoJournal.SetOriginal(heir.Key, "createdProfile", created);
                }
                p = s.FindApplicationProfile(exe);
                if (p == null) return null;
            }
            if (had) p.SetSetting(id, val);
            else { try { p.DeleteSetting(id); } catch { /* already default */ } }
            s.Save();
            return null;
        }
        catch (Exception ex) { return "NVIDIA restore failed: " + ex.Message; }
    } }

    /// <summary>Sets both the global mode and the default application mode, so the change sticks whichever one the driver reads.</summary>
    public static string SetGlobalGsyncMode(uint mode) => SetGlobal(VRR_REQUEST_STATE, mode) ?? SetGlobal(VRR_MODE, mode);

    public static string Describe(uint id, uint v) => id switch
    {
        FRL_FPS => v == 0 ? "off" : v + " fps",
        APPIDLE_FRL_FPS => v == 0 ? "off" : v + " fps",
        VRR_MODE or VRR_REQUEST_STATE => v switch { 0 => "G-SYNC off", 1 => "fullscreen only", 2 => "fullscreen + windowed", _ => v.ToString() },
        VRR_APP_OVERRIDE => v switch { 0 => "allow", 1 => "force off", 2 => "disallow", 3 => "ULMB", 4 => "fixed refresh", _ => v.ToString() },
        VSYNCMODE => v switch { VSYNC_FORCEON => "on", VSYNC_FORCEOFF => "off", VSYNC_PASSIVE => "app decides", _ => v.ToString("X8") },
        _ => v.ToString()
    };
}
