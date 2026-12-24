namespace FlickerGuard;

/// <summary>
/// Decides whether the smart cap must stay away from a game. RTSS hooks into games, and some anti-cheats block that,
/// so anything that looks protected is refused, also when the player only wants its offline mode.
/// Marker names follow SteamDB's FileDetectionRuleSets. Pure logic, no Windows calls.
/// </summary>
public static class AntiCheat
{
    /// <summary>Online games known by their .exe, for when nothing else gives them away. Not complete: see the other checks.</summary>
    static readonly Dictionary<string, string> Games = new(StringComparer.OrdinalIgnoreCase)
    {
        ["VALORANT.exe"] = "Valorant (Vanguard)", ["VALORANT-Win64-Shipping.exe"] = "Valorant (Vanguard)",
        ["League of Legends.exe"] = "League of Legends (Vanguard)", ["LeagueClient.exe"] = "League of Legends (Vanguard)", ["LeagueClientUx.exe"] = "League of Legends (Vanguard)",
        ["cs2.exe"] = "Counter-Strike 2", ["csgo.exe"] = "Counter-Strike", ["dota2.exe"] = "Dota 2", ["deadlock.exe"] = "Deadlock",
        ["FortniteLauncher.exe"] = "Fortnite", ["FortniteClient-Win64-Shipping.exe"] = "Fortnite",
        ["r5apex.exe"] = "Apex Legends", ["r5apex_dx12.exe"] = "Apex Legends",
        ["cod.exe"] = "Call of Duty (Ricochet)", ["cod24-cod.exe"] = "Call of Duty (Ricochet)", ["cod25-cod.exe"] = "Call of Duty (Ricochet)",
        ["ModernWarfare.exe"] = "Call of Duty (Ricochet)", ["BlackOpsColdWar.exe"] = "Call of Duty (Ricochet)", ["Vanguard.exe"] = "Call of Duty (Ricochet)",
        ["bf6.exe"] = "Battlefield 6", ["BF2042.exe"] = "Battlefield 2042", ["bfv.exe"] = "Battlefield V", ["bf1.exe"] = "Battlefield 1",
        ["FC24.exe"] = "EA Sports FC", ["FC25.exe"] = "EA Sports FC", ["FC26.exe"] = "EA Sports FC",
        ["TslGame.exe"] = "PUBG", ["RainbowSix.exe"] = "Rainbow Six Siege", ["RainbowSix_DX11.exe"] = "Rainbow Six Siege", ["RainbowSix_Vulkan.exe"] = "Rainbow Six Siege",
        ["Overwatch.exe"] = "Overwatch 2", ["Marvel-Win64-Shipping.exe"] = "Marvel Rivals", ["Discovery.exe"] = "The Finals", ["PioneerGame.exe"] = "Arc Raiders",
        ["RustClient.exe"] = "Rust", ["EscapeFromTarkov.exe"] = "Escape from Tarkov", ["EscapeFromTarkovArena.exe"] = "Tarkov Arena",
        ["DeltaForceClient-Win64-Shipping.exe"] = "Delta Force", ["destiny2.exe"] = "Destiny 2", ["RocketLeague.exe"] = "Rocket League",
        ["DayZ_x64.exe"] = "DayZ", ["arma3_x64.exe"] = "Arma 3", ["HuntGame.exe"] = "Hunt: Showdown", ["DeadByDaylight-Win64-Shipping.exe"] = "Dead by Daylight",
        ["helldivers2.exe"] = "Helldivers 2", ["GenshinImpact.exe"] = "Genshin Impact", ["RobloxPlayerBeta.exe"] = "Roblox", ["GTA5.exe"] = "GTA V / Online", ["GTA5_Enhanced.exe"] = "GTA V / Online",
    };

    /// <summary>Anti-cheat programs that run only while a protected game starts or runs. (Vanguard's always run, so they say nothing.)</summary>
    static readonly Dictionary<string, string> Guards = new(StringComparer.OrdinalIgnoreCase)
    {
        ["EasyAntiCheat.exe"] = "Easy Anti-Cheat", ["EasyAntiCheat_EOS.exe"] = "Easy Anti-Cheat", ["start_protected_game.exe"] = "Easy Anti-Cheat",
        ["BEService.exe"] = "BattlEye", ["BEService_x64.exe"] = "BattlEye", ["EAAntiCheat.GameService.exe"] = "EA AntiCheat",
        ["EAAntiCheat.GameServiceLauncher.exe"] = "EA AntiCheat", ["GameMon.des"] = "GameGuard", ["GameMon64.des"] = "GameGuard", ["faceitclient.exe"] = "FACEIT",
    };

    /// <summary>File or folder names (start of the name) next to a game that show it ships with an anti-cheat.</summary>
    static readonly (string Start, string Name)[] Markers =
    {
        ("EasyAntiCheat", "Easy Anti-Cheat"), ("eac_server64", "Easy Anti-Cheat"), ("start_protected_game", "Easy Anti-Cheat"),
        ("BattlEye", "BattlEye"), ("BEService", "BattlEye"), ("BEClient", "BattlEye"), ("EAAntiCheat", "EA AntiCheat"),
        ("Randgrid.sys", "Ricochet"), ("equ8_conf", "EQU8"), ("gameguard", "GameGuard"), ("AntiCheatExpert", "Anti-Cheat Expert"),
        ("NeacSafe", "NetEase anti-cheat"), ("Punkbuster", "PunkBuster"), ("pbsv", "PunkBuster"), ("BlackCipher", "BlackCipher"), ("HShield", "HackShield"),
    };

    static string Exe(string name) => name.Contains('.') ? name : name + ".exe";

    /// <summary>Is this .exe a known online game, or on the player's own "never" list? Returns the reason or null.</summary>
    public static string KnownGame(string exe, IEnumerable<string> never = null)
    {
        if (string.IsNullOrWhiteSpace(exe)) return null;
        if (never != null && never.Any(n => n.Equals(exe, StringComparison.OrdinalIgnoreCase))) return "on your never list";
        return Games.TryGetValue(exe, out var g) ? g : null;
    }

    /// <summary>First sign of a protected game among all running programs (names with or without .exe), or null.</summary>
    public static string FindRunning(IEnumerable<string> processNames, IEnumerable<string> never = null)
    {
        foreach (var raw in processNames)
        {
            var n = Exe(raw);
            if (KnownGame(n, never) is string g) return never != null && g.StartsWith("on your") ? n : g;
            if (Guards.TryGetValue(n, out var a) || Guards.TryGetValue(raw, out a)) return "a game with " + a;
        }
        return null;
    }

    /// <summary>Anti-cheat named by these file and folder names, or null.</summary>
    public static string FromFileNames(IEnumerable<string> names)
    {
        foreach (var n in names)
            foreach (var (start, name) in Markers)
                if (n.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return name;
        return null;
    }

    /// <summary>
    /// Looks next to the game's .exe and in up to four parent folders (Unreal games keep the .exe deep inside).
    /// Stops at the store's library folder so another game's files are never read as this one's.
    /// A folder that can't be read counts as protected.
    /// </summary>
    public static string ScanGameFolder(string exePath)
    {
        try
        {
            var dir = Directory.GetParent(exePath);
            for (int up = 0; dir?.Parent != null && up <= 4; up++, dir = dir.Parent)
            {
                if (IsLibraryRoot(dir.Name)) break;
                var hit = FromFileNames(dir.EnumerateFileSystemInfos().Select(f => f.Name));
                if (hit != null) return hit;
            }
            return null;
        }
        catch (Exception) { return "unknown (its folder can't be read)"; }
    }

    static bool IsLibraryRoot(string name) => new[] { "common", "Epic Games", "GOG Games", "GOG Galaxy", "XboxGames", "EA Games", "Program Files", "Program Files (x86)", "Games", "Users", "WindowsApps" }
        .Contains(name, StringComparer.OrdinalIgnoreCase);
}
