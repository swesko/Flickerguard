using Microsoft.Win32;

namespace FlickerGuard;

/// <summary>
/// Multi-Plane Overlay (MPO) switch. NVIDIA's own support article for desktop/Chromium-app flicker suggests turning MPO off.
/// HKLM\SOFTWARE\Microsoft\Windows\Dwm  OverlayTestMode = 5 (DWORD). Needs a restart. Reports say Windows 11 24H2+ may ignore it.
/// </summary>
public static class WindowsMpo
{
    const string KeyPath = @"SOFTWARE\Microsoft\Windows\Dwm";
    const string ValueName = "OverlayTestMode";

    public static bool IsDisabled()
    {
        using var k = Registry.LocalMachine.OpenSubKey(KeyPath);
        return k?.GetValue(ValueName) is int v && v == 5;
    }

    public static string SetDisabled(bool disabled)
    {
        try
        {
            using var k = Registry.LocalMachine.CreateSubKey(KeyPath);
            var old = k.GetValue(ValueName);
            UndoJournal.Record("registry-mpo", "registry-mpo", "Windows MPO (DWM OverlayTestMode)", disabled ? "MPO off (5)" : "MPO on (default)",
                () => new Dictionary<string, string> { ["existed"] = (old != null).ToString(), ["value"] = old?.ToString() ?? "" });
            if (disabled) k.SetValue(ValueName, 5, RegistryValueKind.DWord); else k.DeleteValue(ValueName, false);
            AppPaths.Log($"MPO OverlayTestMode: {old} -> {(disabled ? "5" : "deleted")}");
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    public static string Restore(ChangeRecord rec)
    {
        try
        {
            using var k = Registry.LocalMachine.CreateSubKey(KeyPath);
            if (rec.Original.GetValueOrDefault("existed") == "True" && int.TryParse(rec.Original.GetValueOrDefault("value"), out var v))
                k.SetValue(ValueName, v, RegistryValueKind.DWord);
            else k.DeleteValue(ValueName, false);
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }
}
