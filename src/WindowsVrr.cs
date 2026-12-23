using Microsoft.Win32;

namespace FlickerGuard;

/// <summary>
/// Windows 11 "Variable refresh rate" / "Optimizations for windowed games" switches.
/// They live in HKCU\Software\Microsoft\DirectX\UserGpuPreferences, value DirectXUserGlobalSettings,
/// as a string like "VRROptimizeEnable=0;SwapEffectUpgradeEnable=1;".
/// </summary>
public static class WindowsVrr
{
    const string KeyPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
    const string ValueName = "DirectXUserGlobalSettings";

    static string ReadRaw()
    {
        using var k = Registry.CurrentUser.OpenSubKey(KeyPath);
        return k?.GetValue(ValueName) as string;
    }

    static Dictionary<string, string> Parse(string raw)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in (raw ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2) d[kv[0].Trim()] = kv[1].Trim();
        }
        return d;
    }

    /// <summary>null = not set (Windows default), true/false otherwise.</summary>
    public static bool? Get(string flag)
    {
        var d = Parse(ReadRaw());
        return d.TryGetValue(flag, out var v) ? v == "1" : null;
    }

    public static string Set(string flag, bool on)
    {
        try
        {
            var raw = ReadRaw();
            UndoJournal.Record("registry:" + ValueName, "registry", "Windows graphics settings (" + ValueName + ")", $"{flag}={(on ? 1 : 0)}",
                () => new Dictionary<string, string> { ["raw"] = raw ?? "", ["existed"] = (raw != null).ToString() });
            var d = Parse(raw);
            d[flag] = on ? "1" : "0";
            var newRaw = string.Join("", d.Select(kv => $"{kv.Key}={kv.Value};"));
            using var k = Registry.CurrentUser.CreateSubKey(KeyPath);
            k.SetValue(ValueName, newRaw, RegistryValueKind.String);
            AppPaths.Log($"Registry {ValueName}: '{raw}' -> '{newRaw}'");
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    public static string Restore(ChangeRecord rec)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(KeyPath);
            if (rec.Original.GetValueOrDefault("existed") == "True")
                k.SetValue(ValueName, rec.Original.GetValueOrDefault("raw") ?? "", RegistryValueKind.String);
            else
                k.DeleteValue(ValueName, false);
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }
}
