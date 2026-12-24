using FlickerGuard;
using Xunit;

public class AntiCheatTests
{
    [Fact]
    public void Known_online_games_and_the_players_own_list_are_refused()
    {
        Assert.NotNull(AntiCheat.KnownGame("valorant-win64-shipping.exe"));
        Assert.NotNull(AntiCheat.KnownGame("CS2.exe"));
        Assert.Null(AntiCheat.KnownGame("cyberpunk2077.exe"));
        Assert.NotNull(AntiCheat.KnownGame("mygame.exe", new[] { "MyGame.exe" }));
    }

    [Fact]
    public void Finds_a_protected_game_running_in_the_background()
    {
        Assert.Null(AntiCheat.FindRunning(new[] { "explorer", "steam", "cyberpunk2077", "vgc", "vgtray" })); // Vanguard's service always runs
        Assert.Contains("Easy Anti-Cheat", AntiCheat.FindRunning(new[] { "explorer", "EasyAntiCheat_EOS" }));
        Assert.Contains("GameGuard", AntiCheat.FindRunning(new[] { "GameMon.des" }));
        Assert.Contains("Valorant", AntiCheat.FindRunning(new[] { "VALORANT-Win64-Shipping" }));
        Assert.Equal("mygame.exe", AntiCheat.FindRunning(new[] { "mygame" }, new[] { "mygame.exe" }));
    }

    [Fact]
    public void Scans_the_games_own_folders_but_not_its_neighbours()
    {
        var root = Path.Combine(Path.GetTempPath(), "fg-" + Guid.NewGuid().ToString("N"));
        try
        {
            string Dir(params string[] p) => Directory.CreateDirectory(Path.Combine(p.Prepend(root).ToArray())).FullName;
            Dir("common", "Online", "EasyAntiCheat");
            var online = Path.Combine(Dir("common", "Online", "Game", "Binaries", "Win64"), "online.exe");
            var solo = Path.Combine(Dir("common", "Solo", "bin"), "solo.exe");
            Dir("common", "BattlEye"); // a neighbour in the library folder
            Assert.Equal("Easy Anti-Cheat", AntiCheat.ScanGameFolder(online));
            Assert.Null(AntiCheat.ScanGameFolder(solo));
            Assert.NotNull(AntiCheat.ScanGameFolder(Path.Combine(root, "missing", "x.exe"))); // can't check = refuse
        }
        finally { Directory.Delete(root, true); }
    }
}
