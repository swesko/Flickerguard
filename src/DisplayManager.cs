namespace FlickerGuard;

public record DisplayInfo(string DeviceName, string AdapterName, string MonitorName, bool IsPrimary, int Width, int Height, int RefreshHz, Rectangle Bounds)
{
    public override string ToString() => $"{MonitorName} ({DeviceName.Replace("\\\\.\\", "")}) {Width}x{Height} @ {RefreshHz} Hz{(IsPrimary ? "  [primary]" : "")}";
}

/// <summary>Reads and changes the Windows refresh rate (same thing as Settings > Display > Advanced display).</summary>
public static class DisplayManager
{
    public static List<DisplayInfo> GetDisplays()
    {
        var list = new List<DisplayInfo>();
        for (uint i = 0; ; i++)
        {
            var dd = new Native.DISPLAY_DEVICE(); dd.cb = System.Runtime.InteropServices.Marshal.SizeOf(dd);
            if (!Native.EnumDisplayDevices(null, i, ref dd, 0)) break;
            if ((dd.StateFlags & Native.DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0) continue;

            var mon = new Native.DISPLAY_DEVICE(); mon.cb = System.Runtime.InteropServices.Marshal.SizeOf(mon);
            string monName = Native.EnumDisplayDevices(dd.DeviceName, 0, ref mon, 0) ? mon.DeviceString : "Monitor";

            var dm = Native.NewDevMode();
            if (!Native.EnumDisplaySettings(dd.DeviceName, Native.ENUM_CURRENT_SETTINGS, ref dm)) continue;
            var screen = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == dd.DeviceName);
            var bounds = screen?.Bounds ?? new Rectangle(dm.dmPositionX, dm.dmPositionY, dm.dmPelsWidth, dm.dmPelsHeight);
            list.Add(new DisplayInfo(dd.DeviceName, dd.DeviceString, monName,
                (dd.StateFlags & Native.DISPLAY_DEVICE_PRIMARY_DEVICE) != 0,
                dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency, bounds));
        }
        return list;
    }

    public static DisplayInfo Resolve(string device)
    {
        var all = GetDisplays();
        return all.FirstOrDefault(d => d.DeviceName == device)
            ?? all.FirstOrDefault(d => d.IsPrimary)
            ?? all.FirstOrDefault();
    }

    public static int GetCurrentRefresh(string device)
    {
        var dm = Native.NewDevMode();
        return Native.EnumDisplaySettings(device, Native.ENUM_CURRENT_SETTINGS, ref dm) ? dm.dmDisplayFrequency : 0;
    }

    /// <summary>All refresh rates offered at the current resolution and color depth.</summary>
    public static List<int> GetRefreshRates(string device)
    {
        var cur = Native.NewDevMode();
        if (!Native.EnumDisplaySettings(device, Native.ENUM_CURRENT_SETTINGS, ref cur)) return new();
        var rates = new SortedSet<int>();
        for (int i = 0; ; i++)
        {
            var dm = Native.NewDevMode();
            if (!Native.EnumDisplaySettings(device, i, ref dm)) break;
            if (dm.dmPelsWidth == cur.dmPelsWidth && dm.dmPelsHeight == cur.dmPelsHeight && dm.dmBitsPerPel == cur.dmBitsPerPel && dm.dmDisplayFrequency > 1)
                rates.Add(dm.dmDisplayFrequency);
        }
        return rates.ToList();
    }

    /// <summary>Change refresh rate. Remembers the original value the first time so Undo can restore it.</summary>
    public static string SetRefreshRate(string device, int hz, bool journal = true)
    {
        var dm = Native.NewDevMode();
        if (!Native.EnumDisplaySettings(device, Native.ENUM_CURRENT_SETTINGS, ref dm)) return "Could not read the current display mode.";
        if (dm.dmDisplayFrequency == hz) return null;
        int original = dm.dmDisplayFrequency;

        dm.dmDisplayFrequency = hz;
        dm.dmFields = Native.DM_DISPLAYFREQUENCY | Native.DM_PELSWIDTH | Native.DM_PELSHEIGHT;

        int test = Native.ChangeDisplaySettingsEx(device, ref dm, IntPtr.Zero, Native.CDS_TEST, IntPtr.Zero);
        if (test != Native.DISP_CHANGE_SUCCESSFUL) return $"Windows refused {hz} Hz (code {test}).";

        if (journal)
            UndoJournal.Record("refresh:" + device, "refresh", $"Refresh rate of {device}", hz + " Hz",
                () => new Dictionary<string, string> { ["hz"] = original.ToString() });

        int r = Native.ChangeDisplaySettingsEx(device, ref dm, IntPtr.Zero, Native.CDS_UPDATEREGISTRY, IntPtr.Zero);
        AppPaths.Log($"Refresh {device}: {original} -> {hz} Hz, result {r}");
        if (r != Native.DISP_CHANGE_SUCCESSFUL) return $"Changing to {hz} Hz failed (code {r}).";
        // back at the rate it had before FlickerGuard (a game closed): nothing left to undo
        if (journal && UndoJournal.Items.Any(i => i.Key == "refresh:" + device && i.Original.GetValueOrDefault("hz") == hz.ToString()))
            UndoJournal.Remove("refresh:" + device);
        return null;
    }

    public static string Restore(ChangeRecord rec)
    {
        var device = rec.Key.Substring("refresh:".Length);
        if (!int.TryParse(rec.Original.GetValueOrDefault("hz"), out var hz)) return "No original value saved.";
        return SetRefreshRate(device, hz, journal: false);
    }
}
