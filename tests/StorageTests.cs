using FlickerGuard;
using Xunit;

public class StorageTests
{
    static string Temp() => Path.Combine(Directory.CreateTempSubdirectory("fg-test").FullName, "list.json");

    [Fact]
    public void Saved_list_comes_back_and_leaves_no_temp_file()
    {
        var f = Temp();
        JsonFile.Save(f, new List<ChangeRecord> { new() { Key = "refresh:A", Original = new() { ["hz"] = "240" } } });
        JsonFile.Save(f, new List<ChangeRecord> { new() { Key = "refresh:B", Original = new() { ["hz"] = "120" } } });
        var back = JsonFile.Load<List<ChangeRecord>>(f);
        Assert.Equal("120", Assert.Single(back).Original["hz"]);
        Assert.False(File.Exists(f + ".new"));
    }

    [Fact]
    public void Damaged_file_is_kept_aside_instead_of_being_overwritten()
    {
        var f = Temp();
        File.WriteAllText(f, "[{ \"Key\": \"refresh:A\", ");   // cut off, like after a power cut
        Assert.Empty(JsonFile.Load<List<ChangeRecord>>(f));
        JsonFile.Save(f, new List<ChangeRecord>());
        Assert.Contains("refresh:A", File.ReadAllText(f + ".unreadable"));
    }

    [Fact]
    public void Half_written_new_version_does_not_hurt_the_old_one()
    {
        var f = Temp();
        JsonFile.Save(f, new List<ChangeRecord> { new() { Key = "k" } });
        File.WriteAllText(f + ".new", "[{");
        Assert.Equal("k", Assert.Single(JsonFile.Load<List<ChangeRecord>>(f)).Key);
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(null, LfcModel.NvidiaDefault, false)]                          // "not set" and "default" are the same to the driver
    [InlineData(null, LfcModel.LowestMultiplier, true)]
    [InlineData(LfcModel.LowestMultiplier, LfcModel.LowestMultiplier, false)]  // the fix is already running
    [InlineData(LfcModel.LowestMultiplier, null, true)]
    public void Driver_restart_is_only_needed_when_the_running_value_differs(uint? running, uint? saved, bool needed) =>
        Assert.Equal(needed, LfcModel.NeedsRestart(running, saved));

    [Theory]
    [InlineData(0.0005f)] [InlineData(0.5f)] [InlineData(1f)] [InlineData(203f)] [InlineData(1000f)] [InlineData(9999f)]
    public void Histogram_steps_are_fine_enough(float level)
    {
        var h = new LightHistogram();
        for (int i = 0; i < 100_000; i++) h.Add(level);
        for (int i = 0; i < 5; i++) h.Add(10000f);   // stray pixels, fewer than 0.01%
        Assert.InRange(h.Peak, level * 0.999, level * 1.017);
    }
}
