using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace FlickerGuard;

/// <summary>
/// FlickerGuard's own version of the "lowest LFC multiplier" fix.
///
/// NVIDIA's driver reads a hidden adapter value, <c>vrrFrameSplitBehavior</c> (REG_DWORD), when the display driver starts.
/// The default (0x80000055) picks the frame-doubling multiplier closest to the middle of the monitor's VRR range, so on a
/// 240 Hz / 48 Hz OLED it starts doubling at ~58 fps and stops at ~62 fps: a game near 60 fps flips the panel between
/// ~60 and ~120 Hz, which OLEDs show as gamma flicker. Setting bit 16 (0x80010055) makes the driver use the lowest
/// multiplier that fits, so doubling only starts below the monitor's VRR minimum (48 Hz).
///
/// Research credit: NVIDIA G-SYNC Tweaks by Orbmu2k (docs/DRIVER-ANALYSIS.md, driver 621.12). The value is undocumented by
/// NVIDIA, applies to every monitor on the GPU, needs a display-driver restart (or reboot), and may change in future drivers.
///
/// Where: HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\000N of each NVIDIA adapter.
/// We map each adapter to its 000N key and its device instance id with SetupAPI (SPDRP_DRIVER), so we never guess 0000.
/// </summary>
public static class NvidiaLfc
{
    public const string ValueName = "vrrFrameSplitBehavior";
    const string ClassGuid = "{4d36e968-e325-11ce-bfc1-08002be10318}";
    const string ClassRoot = @"SYSTEM\CurrentControlSet\Control\Class\" + ClassGuid;

    public record Adapter(string Name, string DriverKey, string InstanceId);

    /// <summary>NVIDIA display adapters with their driver registry key (relative to HKLM) and device instance id.</summary>
    public static List<Adapter> Adapters()
    {
        var list = new List<Adapter>();
        try
        {
            foreach (var (instanceId, driver, desc) in SetupApi.DisplayDevices())
            {
                // driver is like "{4d36e968-...}\0001"
                var sub = driver.Split('\\').LastOrDefault();
                if (string.IsNullOrEmpty(sub)) continue;
                string key = ClassRoot + "\\" + sub;
                using var k = Registry.LocalMachine.OpenSubKey(key);
                var provider = k?.GetValue("ProviderName") as string ?? "";
                if (provider.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
                    list.Add(new Adapter(desc, key, instanceId));
            }
        }
        catch (Exception ex) { AppPaths.Log("LFC adapter scan failed: " + ex.Message); }
        return list;
    }

    /// <summary>Current value on the first NVIDIA adapter (null = not set, driver default).</summary>
    public static uint? Get(out string adapterName)
    {
        adapterName = null;
        var a = Adapters().FirstOrDefault();
        if (a == null) return null;
        adapterName = a.Name;
        using var k = Registry.LocalMachine.OpenSubKey(a.DriverKey);
        return k?.GetValue(ValueName) is int v ? unchecked((uint)v) : null;
    }

    /// <summary>Write the value (null = delete, back to NVIDIA default) on every NVIDIA adapter. Returns an error or null.</summary>
    public static string Set(uint? value)
    {
        var adapters = Adapters();
        if (adapters.Count == 0) return "No NVIDIA display adapter found.";
        try
        {
            foreach (var a in adapters)
            {
                using var k = Registry.LocalMachine.OpenSubKey(a.DriverKey, writable: true);
                if (k == null) return "Could not open the driver key (run FlickerGuard as administrator).";
                var old = k.GetValue(ValueName);
                UndoJournal.Record("lfc:" + a.DriverKey, "registry-lfc", $"NVIDIA frame doubling (LFC) on {a.Name}",
                    LfcModel.Describe(value),
                    () => new Dictionary<string, string>
                    {
                        ["key"] = a.DriverKey,
                        ["instance"] = a.InstanceId,
                        ["existed"] = (old is int).ToString(),
                        ["value"] = old is int o ? unchecked((uint)o).ToString() : ""
                    });
                if (value is uint v) k.SetValue(ValueName, unchecked((int)v), RegistryValueKind.DWord);
                else k.DeleteValue(ValueName, false);
                AppPaths.Log($"LFC {ValueName} on {a.Name}: {(old is int ov ? $"0x{unchecked((uint)ov):X8}" : "unset")} -> {(value is uint nv ? $"0x{nv:X8}" : "deleted")}");
            }
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    static DateTime BootTimeUtc() => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>
    /// Makes a change (set or undo) and remembers which value the driver is still running with, because a new one only takes
    /// effect after a driver restart or reboot. Setting the value that is already running is not a pending change.
    /// </summary>
    public static string Change(AppSettings cfg, Func<string> change)
    {
        uint? running = IsPending(cfg) ? cfg.LfcRunning : Get(out _);
        var err = change();
        if (LfcModel.NeedsRestart(running, Get(out _)))
        {
            cfg.LfcRunning = running; cfg.LfcPendingBoot = BootTimeUtc().ToString("o"); cfg.Save();
        }
        else ClearPending(cfg);
        return err;
    }

    /// <summary>The driver has (re)started, so it runs with the saved value.</summary>
    public static void ClearPending(AppSettings cfg)
    {
        if (cfg.LfcPendingBoot == "" && cfg.LfcRunning == null) return;
        cfg.LfcPendingBoot = ""; cfg.LfcRunning = null; cfg.Save();
    }

    /// <summary>True when the value was changed since the driver last started (same Windows session, no driver restart yet).</summary>
    public static bool IsPending(AppSettings cfg)
    {
        if (string.IsNullOrEmpty(cfg.LfcPendingBoot)) return false;
        if (DateTime.TryParse(cfg.LfcPendingBoot, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)
            && Math.Abs((t.ToUniversalTime() - BootTimeUtc()).TotalMinutes) < 3) return true;
        ClearPending(cfg); // Windows restarted since: the driver has read the new value
        return false;
    }

    public static string Restore(ChangeRecord rec)
    {
        try
        {
            var key = rec.Original.GetValueOrDefault("key");
            if (string.IsNullOrEmpty(key)) return null;
            using var k = Registry.LocalMachine.OpenSubKey(key, writable: true);
            if (k == null) return null; // adapter gone (driver reinstalled): nothing to restore
            if (rec.Original.GetValueOrDefault("existed") == "True" && uint.TryParse(rec.Original.GetValueOrDefault("value"), out var v))
                k.SetValue(ValueName, unchecked((int)v), RegistryValueKind.DWord);
            else k.DeleteValue(ValueName, false);
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>
    /// Restart the NVIDIA display driver(s) so the new value is read. Screens go black for a few seconds.
    /// Uses Windows' own pnputil (Windows 10 2004+ / Windows 11). Returns an error or null.
    /// </summary>
    public static string RestartDriver()
    {
        var adapters = Adapters();
        if (adapters.Count == 0) return "No NVIDIA display adapter found.";
        foreach (var a in adapters)
        {
            try
            {
                var psi = new ProcessStartInfo("pnputil.exe", $"/restart-device \"{a.InstanceId}\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using var p = Process.Start(psi);
                var error = p.StandardError.ReadToEndAsync(); // both at once: reading one after the other can hang
                string output = p.StandardOutput.ReadToEnd() + error.Result;
                if (!p.WaitForExit(60_000)) return "Driver restart is taking too long. Restart Windows instead to apply.";
                AppPaths.Log($"pnputil restart {a.InstanceId}: exit {p.ExitCode} {output.Trim()}");
                if (p.ExitCode != 0)
                    return $"Driver restart failed (pnputil exit {p.ExitCode}). Restart Windows instead to apply.";
            }
            catch (Exception ex) { return "Driver restart failed: " + ex.Message + ". Restart Windows instead to apply."; }
        }
        return null;
    }

    static class SetupApi
    {
        const int DIGCF_PRESENT = 0x2;
        const int SPDRP_DEVICEDESC = 0x0, SPDRP_DRIVER = 0x9, SPDRP_FRIENDLYNAME = 0xC;
        static readonly Guid DisplayClass = new("4d36e968-e325-11ce-bfc1-08002be10318");

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, int prop, out int regType, byte[] buf, int size, out int required);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, out int required);
        [DllImport("setupapi.dll")]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        static string Prop(IntPtr set, ref SP_DEVINFO_DATA d, int prop)
        {
            var buf = new byte[1024];
            if (!SetupDiGetDeviceRegistryPropertyW(set, ref d, prop, out _, buf, buf.Length, out int req)) return "";
            return Encoding.Unicode.GetString(buf, 0, Math.Max(0, req - 2)).TrimEnd('\0');
        }

        public static IEnumerable<(string InstanceId, string Driver, string Desc)> DisplayDevices()
        {
            var g = DisplayClass;
            IntPtr set = SetupDiGetClassDevsW(ref g, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT);
            if (set == new IntPtr(-1)) yield break;
            try
            {
                for (int i = 0; ; i++)
                {
                    var d = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    if (!SetupDiEnumDeviceInfo(set, i, ref d)) break;
                    var sb = new StringBuilder(512);
                    if (!SetupDiGetDeviceInstanceIdW(set, ref d, sb, sb.Capacity, out _)) continue;
                    string desc = Prop(set, ref d, SPDRP_FRIENDLYNAME);
                    if (desc == "") desc = Prop(set, ref d, SPDRP_DEVICEDESC);
                    yield return (sb.ToString(), Prop(set, ref d, SPDRP_DRIVER), desc);
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }
    }
}
