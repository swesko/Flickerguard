using FlickerGuard;
using Xunit;

public class VrrVerdictTests
{
    [Fact] public void Unknown_when_driver_unreadable() =>
        Assert.Equal(0.7, RiskModel.DecideVrr(false, null, null, null, "", false).Factor);

    [Fact] public void Windowed_gsync_means_on_for_any_window() =>
        Assert.True(RiskModel.DecideVrr(true, 2, null, null, "Composed: Flip", false).Factor == 1);

    [Fact] public void Fullscreen_only_and_composed_window_is_off()
    {
        var v = RiskModel.DecideVrr(true, 1, null, null, "Composed: Flip", false);
        Assert.False(v.Likely);
    }

    [Theory]
    [InlineData("Hardware: Independent Flip")]
    [InlineData("Hardware Composed: Independent Flip")]
    [InlineData("Hardware: Legacy Flip")] // exclusive fullscreen game
    public void Fullscreen_only_and_fullscreen_path_is_on(string mode) =>
        Assert.Equal(1, RiskModel.DecideVrr(true, 1, null, null, mode, false).Factor);

    [Fact] public void Per_app_mode_off_beats_global_windowed() =>
        Assert.False(RiskModel.DecideVrr(true, 2, 0, null, "Hardware: Independent Flip", true).Likely);

    [Fact] public void Per_app_mode_windowed_beats_global_fullscreen_only() =>
        Assert.True(RiskModel.DecideVrr(true, 1, 2, null, "Composed: Flip", false).Likely);

    [Theory]
    [InlineData(1u)] [InlineData(3u)] [InlineData(4u)]
    public void App_state_force_off_ulmb_fixed_is_off(uint state) =>
        Assert.False(RiskModel.DecideVrr(true, 2, null, state, "Composed: Flip", false).Likely);

    [Fact] public void Disallow_caps_the_factor_but_does_not_trust_it_fully()
    {
        var v = RiskModel.DecideVrr(true, 2, null, 2, "Composed: Flip", false);
        Assert.Equal(0.6, v.Factor);
        Assert.Contains("disallow", v.State);
    }

    [Fact] public void Missing_global_mode_defaults_to_fullscreen_only() =>
        Assert.False(RiskModel.DecideVrr(true, null, null, null, "Composed: Flip", false).Likely);
}

public class LfcTests
{
    [Theory]
    [InlineData(240, 62, 1)] [InlineData(62, 62, 1)] [InlineData(61, 62, 2)] [InlineData(30, 62, 3)] [InlineData(2, 62, 31)] [InlineData(0, 62, 1)]
    public void Multiplier(double fps, int threshold, int expected) => Assert.Equal(expected, RiskModel.LfcMultiplier(fps, threshold));

    [Fact] public void Idle_multiplier_changes_are_not_crossings() =>
        Assert.Equal(0, RiskModel.CountLfcCrossings(new[] { 31, 32, 30, 31, 29 }));

    [Fact] public void On_off_on_is_two_crossings() =>
        Assert.Equal(2, RiskModel.CountLfcCrossings(new[] { 1, 1, 2, 2, 1, 1 }));

    [Fact] public void Crossings_counted_exactly() =>
        Assert.Equal(3, RiskModel.CountLfcCrossings(new[] { 1, 2, 1, 3 }));
}

public class ScoreTests
{
    [Fact] public void Steady_high_fps_scores_low() =>
        Assert.True(RiskModel.Score(1, 90, 237, 3, 1.1, 0).Risk < 10);

    [Fact] public void Vrr_off_caps_risk_at_a_quarter() =>
        Assert.True(RiskModel.Score(0.25, 100, 5, 200, 10, 5).Risk <= 25);

    [Fact] public void Irregular_slow_app_on_dark_screen_with_vrr_is_severe()
    {
        // Claude desktop app from an earlier tester log: ~5 fps, variation 120%, spikes 2.7x, 97% dark gray
        var b = RiskModel.Score(1, 97, 5.1, 121.8, 2.7, 0);
        Assert.True(b.Risk >= 75, $"risk {b.Risk}");
    }

    [Fact] public void Spikes_alone_raise_instability()
    {
        var calm = RiskModel.Score(1, 50, 100, 5, 1.2, 0);
        var spiky = RiskModel.Score(1, 50, 100, 5, 5.0, 0);
        Assert.True(spiky.Risk > calm.Risk * 2);
        Assert.Equal(1, spiky.Spikes);
    }

    [Fact] public void Nothing_drawn_is_not_low_fps() => Assert.Equal(0, RiskModel.Score(1, 50, 0, 0, 0, 0).Low);

    [Fact] public void Pure_black_is_not_dark_gray() => Assert.Equal(0, RiskModel.Score(1, 0, 60, 50, 3, 0).Dark);

    [Fact] public void Score_never_exceeds_100() => Assert.True(RiskModel.Score(5, 500, 1, 1000, 100, 50).Risk <= 100);

    [Fact] public void NaN_inputs_do_not_poison_the_score() => Assert.False(double.IsNaN(RiskModel.Score(1, double.NaN, double.NaN, double.NaN, double.NaN, 0).Risk));

    [Fact] public void Frame_stats()
    {
        var (mean, p99, cv) = RiskModel.FrameStats(new double[] { 10, 10, 10, 10, 60 });
        Assert.Equal(20, mean, 3);
        Assert.Equal(60, p99, 3);
        Assert.Equal(100, cv, 3); // sd 20 / mean 20
        Assert.Equal((0d, 0d, 0d), RiskModel.FrameStats(Array.Empty<double>()));
    }
}

public class PresentMonCsvTests
{
    const string V2Header = "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,FrameType,CPUStartTime,CPUBusy,CPUWait,GPULatency,GPUTime,GPUBusy,VideoBusy,GPUWait,DisplayLatency,DisplayedTime,AnimationError";
    const string V1Header = "Application,ProcessID,SwapChainAddress,Runtime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,MsBetweenPresents,MsBetweenDisplayChange";

    [Fact] public void Ignores_lines_before_header()
    {
        var c = new PresentMonCsv();
        Assert.False(c.TryHeader("PresentMon 2.6 starting..."));
        Assert.Null(c.Parse("claude.exe,1234,0x1,DXGI,1,0,0,Composed: Flip,4.0,6.0", 0));
    }

    [Fact] public void V1_columns()
    {
        var c = new PresentMonCsv();
        Assert.True(c.TryHeader(V1Header));
        var f = c.Parse("claude.exe,1234,0x00000AB,DXGI,1,0,0,Hardware: Independent Flip,195.8,201.0", 1.5);
        Assert.Equal("claude.exe", f.App); Assert.Equal(1234, f.Pid); Assert.Equal(195.8, f.FrameMs, 3);
        Assert.Equal(201.0, f.DisplayMs, 3); Assert.Equal("Hardware: Independent Flip", f.PresentMode); Assert.Equal("0x00000AB", f.SwapChain);
    }

    [Fact] public void V2_frame_time_from_cpu_busy_plus_wait()
    {
        var c = new PresentMonCsv();
        c.TryHeader(V2Header);
        var f = c.Parse("firefox.exe,42,0x2,DXGI,1,0,0,Composed: Flip,Application,123.4,3.0,1.2,0,0,0,0,0,0,4.2,0", 0);
        Assert.Equal(4.2, f.FrameMs, 3);
        Assert.Equal(4.2, f.DisplayMs, 3);
    }

    [Fact] public void NA_display_time_is_nan_not_zero()
    {
        var c = new PresentMonCsv();
        c.TryHeader(V1Header);
        var f = c.Parse("x.exe,1,0x1,DXGI,1,0,0,Composed: Flip,16.6,NA", 0);
        Assert.True(double.IsNaN(f.DisplayMs));
    }

    [Fact] public void Short_or_bad_lines_are_skipped()
    {
        var c = new PresentMonCsv();
        c.TryHeader(V1Header);
        Assert.Null(c.Parse("x.exe,1,0x1", 0));
        Assert.Null(c.Parse("x.exe,1,0x1,DXGI,1,0,0,Composed: Flip,NA,NA", 0));
        Assert.Null(c.Parse("x.exe,1,0x1,DXGI,1,0,0,Composed: Flip,-3,1", 0));
    }

    [Fact] public void Header_only_read_once()
    {
        var c = new PresentMonCsv();
        Assert.True(c.TryHeader(V1Header));
        Assert.False(c.TryHeader(V1Header));
    }

    [Fact] public void Numbers_parse_with_any_windows_locale()
    {
        var old = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("fr-FR"); // decimal comma
            var c = new PresentMonCsv(); c.TryHeader(V1Header);
            Assert.Equal(16.6, c.Parse("x.exe,1,0x1,DXGI,1,0,0,Composed: Flip,16.6,16.7", 0).FrameMs, 3);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = old; }
    }
}

[Collection("disk")]
public class UndoJournalTests
{
    [Fact] public void First_original_is_kept_on_later_changes()
    {
        var key = "test:" + Guid.NewGuid();
        UndoJournal.Record(key, "refresh", "test", "120 Hz", () => new() { ["hz"] = "240" });
        UndoJournal.Record(key, "refresh", "test", "60 Hz", () => new() { ["hz"] = "120" });
        var r = UndoJournal.Items.Single(i => i.Key == key);
        Assert.Equal("240", r.Original["hz"]);
        Assert.Equal("60 Hz", r.Current);
        UndoJournal.SetOriginal(key, "hz", "144");
        Assert.Equal("144", UndoJournal.Items.Single(i => i.Key == key).Original["hz"]);
        UndoJournal.Remove(key);
        Assert.False(UndoJournal.Has(key));
    }

    [Fact] public void Settings_round_trip()
    {
        var s = new AppSettings { LfcThresholdHz = 50 };
        s.Profiles.Add(new AppProfile { Exe = "claude.exe", Vrr = "Off" });
        s.Save();
        var back = AppSettings.Load();
        Assert.Equal(50, back.LfcThresholdHz);
        Assert.Equal("Off", back.Profiles.Single().Vrr);
    }

    [Fact] public void Undo_selected_syncs_per_app_profile_fields()
    {
        var s = new AppSettings();
        s.Profiles.Add(new AppProfile { Exe = "claude.exe", FpsCap = 120, Vrr = "Off" });

        var vrrRec = new ChangeRecord
        {
            Key = "drs-app:claude.exe:1194F158",
            Kind = "drs-app",
            Original = new() { ["exe"] = "claude.exe", ["id"] = 0x1194F158u.ToString(), ["had"] = "False", ["value"] = "" }
        };
        Assert.True(s.SyncAfterUndo(vrrRec));
        Assert.Equal("Default", s.Profiles.Single().Vrr);
        Assert.Equal(120, s.Profiles.Single().FpsCap);

        var capRec = new ChangeRecord
        {
            Key = "drs-app:claude.exe:10835002",
            Kind = "drs-app",
            Original = new() { ["exe"] = "claude.exe", ["id"] = 0x10835002u.ToString(), ["had"] = "True", ["value"] = "90" }
        };
        Assert.True(s.SyncAfterUndo(capRec));
        Assert.Equal(90, s.Profiles.Single().FpsCap);
    }
}

public class DarkGrayAndCapTests
{
    [Fact] public void Neutral_and_slate_dark_grays_count_as_dark_gray()
    {
        Assert.True(RiskModel.IsDarkGrayPixel(24, 24, 24, 60));
        Assert.True(RiskModel.IsDarkGrayPixel(22, 26, 34, 60)); // typical dark UI slate
    }

    [Fact] public void Saturated_blue_red_and_pure_black_are_not_dark_gray()
    {
        Assert.False(RiskModel.IsDarkGrayPixel(0, 0, 255, 60)); // bright pure blue (luma 18.4)
        Assert.False(RiskModel.IsDarkGrayPixel(255, 0, 0, 60)); // bright pure red (luma 54.2)
        Assert.False(RiskModel.IsDarkGrayPixel(0, 0, 0, 60));   // pure black (pixels off)
    }

    [Fact] public void Lfc_does_not_double_above_display_max_hz()
    {
        Assert.Equal(1, RiskModel.LfcMultiplier(59.8, 62, maxHz: 60));  // 60 Hz mode has no room for LFC doubling
        Assert.Equal(1, RiskModel.LfcMultiplier(61.0, 62, maxHz: 120)); // 61 * 2 = 122 > 120 Hz
        Assert.Equal(2, RiskModel.LfcMultiplier(55.0, 62, maxHz: 120)); // 55 * 2 = 110 <= 120 Hz
    }

    [Fact] public void Steady_fps_cap_matches_what_game_and_monitor_can_hold()
    {
        // High-FPS game on 240 Hz -> cap near p10 above LFC
        Assert.Equal(95, RiskModel.SuggestSteadyFpsCap(medFps: 120, p10Fps: 98, maxHz: 240));
        // Game sitting inside the 52..70 LFC flip zone on 240 Hz -> yields to the dedicated 50 fps LFC card
        Assert.Null(RiskModel.SuggestSteadyFpsCap(medFps: 58, p10Fps: 44, maxHz: 240));
        // Heavy 45 fps game on 240 Hz -> realistic holdable cap (35), never 70 fps
        Assert.Equal(35, RiskModel.SuggestSteadyFpsCap(medFps: 45, p10Fps: 38, maxHz: 240));
        // 60 Hz display mode -> stays below 60 Hz (maxSafeCap = 57)
        Assert.Equal(55, RiskModel.SuggestSteadyFpsCap(medFps: 60, p10Fps: 56, maxHz: 60));
    }
}

public class StaticDarkTests
{
    static (byte[], bool[]) Grid(int n, byte luma, bool dark) =>
        (Enumerable.Repeat(luma, n).ToArray(), Enumerable.Repeat(dark, n).ToArray());

    [Fact]
    public void Unchanged_dark_gray_is_fully_static()
    {
        var (l, d) = Grid(100, 20, true);
        Assert.Equal(100, RiskModel.StaticDarkPct(l, d, l, d));
    }

    [Fact]
    public void Small_brightness_wobble_still_counts_but_real_change_does_not()
    {
        var (pl, pd) = Grid(100, 20, true);
        var (cl, cd) = Grid(100, 22, true);
        Assert.Equal(100, RiskModel.StaticDarkPct(pl, pd, cl, cd));
        var (ml, md) = Grid(100, 30, true);
        Assert.Equal(0, RiskModel.StaticDarkPct(pl, pd, ml, md));
    }

    [Fact]
    public void Bright_or_missing_or_resized_grids_are_not_static()
    {
        var (bl, bd) = Grid(100, 200, false);
        Assert.Equal(0, RiskModel.StaticDarkPct(bl, bd, bl, bd));
        var (l, d) = Grid(100, 20, true);
        Assert.Equal(0, RiskModel.StaticDarkPct(null, null, l, d));
        var (sl, sd) = Grid(50, 20, true);
        Assert.Equal(0, RiskModel.StaticDarkPct(sl, sd, l, d));
    }

    [Fact]
    public void Tracker_counts_seconds_and_survives_short_dips()
    {
        var tr = new StaticDarkTracker();
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        double s = 0;
        for (int i = 0; i <= 120; i++) s = tr.Update(t0.AddSeconds(i * 0.5), 60); // 60 s static
        Assert.Equal(60, s, 1);
        s = tr.Update(t0.AddSeconds(60.5), 5);   // one 0.5 s dip (mouse twitch)
        s = tr.Update(t0.AddSeconds(61), 60);
        Assert.Equal(61, s, 1);
    }

    [Fact]
    public void Tracker_resets_after_real_change()
    {
        var tr = new StaticDarkTracker();
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        for (int i = 0; i <= 60; i++) tr.Update(t0.AddSeconds(i * 0.5), 60);
        tr.Update(t0.AddSeconds(31), 0);
        tr.Update(t0.AddSeconds(32), 0);
        Assert.Equal(0, tr.Update(t0.AddSeconds(33), 0));
        Assert.Equal(0, tr.Update(t0.AddSeconds(33.5), 60));
    }

    [Fact]
    public void Tracker_does_not_count_paused_gaps_or_failed_captures()
    {
        var tr = new StaticDarkTracker();
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        for (int i = 0; i <= 10; i++) tr.Update(t0.AddSeconds(i * 0.5), 60); // 5 s static
        // Pause monitoring for 60 s, then resume on a dark-gray screen: must start fresh at 0 s, not jump to 65 s
        Assert.Equal(0, tr.Update(t0.AddSeconds(65), 60), 1);

        // Failed CopyFromScreen ticks (sampleOk = false) must not advance the timer and must reset after GraceSeconds
        Assert.Equal(0.5, tr.Update(t0.AddSeconds(65.5), 60, sampleOk: true), 1);
        tr.Update(t0.AddSeconds(66.0), 60, sampleOk: false);
        tr.Update(t0.AddSeconds(67.5), 60, sampleOk: false);
        Assert.Equal(0, tr.Update(t0.AddSeconds(68.0), 60, sampleOk: true), 1);
    }

    [Fact]
    public void V2_dlss_frame_generation_rows_use_displayed_time()
    {
        const string V2Header = "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,FrameType,CPUStartTime,CPUBusy,CPUWait,GPULatency,GPUTime,GPUBusy,VideoBusy,GPUWait,DisplayLatency,DisplayedTime,AnimationError";
        var c = new PresentMonCsv();
        Assert.True(c.TryHeader(V2Header));
        // Generated frame: CPUBusy=NA, CPUWait=NA, DisplayedTime=4.2
        var fg = c.Parse("cyberpunk2077.exe,99,0x5,DXGI,0,0,1,Hardware: Independent Flip,NVIDIA_DLSS-FG,NA,NA,NA,0,0,0,0,0,4.2,4.2,NA", 2.0);
        Assert.NotNull(fg);
        Assert.Equal(4.2, fg.FrameMs, 3);
        Assert.Equal(4.2, fg.DisplayMs, 3);
        // Unshown generated frame (DisplayedTime=0 or NA) is still skipped
        Assert.Null(c.Parse("cyberpunk2077.exe,99,0x5,DXGI,0,0,1,Hardware: Independent Flip,NVIDIA_DLSS-FG,NA,NA,NA,0,0,0,0,0,0,0,NA", 2.1));
    }

    [Fact]
    public void Newest_tick_frames_takes_tail_instead_of_stale_head()
    {
        var window = new double[] { 100.0, 90.0, 16.5, 16.7 }; // oldest .. newest
        Assert.Equal(new double[] { 16.5, 16.7 }, RiskModel.NewestTickFrames(window, fps: 4.0).ToArray());
        // Slow 1 fps app (3 s window = 3 frames): takes the single newest frame, not index 0
        Assert.Equal(new double[] { 16.7 }, RiskModel.NewestTickFrames(new double[] { 200.0, 180.0, 16.7 }, fps: 1.0).ToArray());
    }
}

public class LfcModelTests
{
    // Reference engage/release points published in NVIDIA G-SYNC Tweaks' DRIVER-ANALYSIS.md for the default value
    [Theory]
    [InlineData(120, 50.0, 52.8)]
    [InlineData(144, 52.5, 55.5)]
    [InlineData(240, 58.4, 61.6)]
    [InlineData(360, 61.8, 65.2)]
    public void Default_driver_thresholds_match_published_numbers(int maxHz, double engage, double release)
    {
        var (e, r) = LfcModel.Thresholds(48, maxHz, LfcModel.NvidiaDefault);
        Assert.InRange(e, engage - 0.3, engage + 0.3);
        Assert.InRange(r, release - 0.3, release + 0.3);
    }

    [Fact]
    public void Lowest_multiplier_only_doubles_below_the_vrr_minimum()
    {
        Assert.Equal(1, LfcModel.ChooseMultiplier(55, 48, 240, LfcModel.LowestMultiplier, 2));
        Assert.Equal(1, LfcModel.ChooseMultiplier(49, 48, 240, LfcModel.LowestMultiplier));
        Assert.Equal(2, LfcModel.ChooseMultiplier(40, 48, 240, LfcModel.LowestMultiplier));
        var (e, r) = LfcModel.Thresholds(48, 240, LfcModel.LowestMultiplier);
        Assert.InRange(e, 47.5, 48.0);
        Assert.InRange(r, 47.5, 48.1);
    }

    [Fact]
    public void Default_at_55_fps_on_240hz_doubles_which_is_the_flicker_case()
    {
        Assert.Equal(2, LfcModel.ChooseMultiplier(55, 48, 240, LfcModel.NvidiaDefault, 1));
        Assert.Equal(1, LfcModel.ChooseMultiplier(65, 48, 240, LfcModel.NvidiaDefault, 2));
        // inside the hysteresis band the current multiplier is kept
        Assert.Equal(1, LfcModel.ChooseMultiplier(60, 48, 240, LfcModel.NvidiaDefault, 1));
        Assert.Equal(2, LfcModel.ChooseMultiplier(60, 48, 240, LfcModel.NvidiaDefault, 2));
    }

    [Fact]
    public void No_doubling_room_at_60hz()
    {
        Assert.Equal((0.0, 0.0), LfcModel.Thresholds(48, 60, LfcModel.NvidiaDefault));
    }

    [Fact]
    public void Describe_values()
    {
        Assert.Contains("default", LfcModel.Describe(null));
        Assert.Contains("Lowest", LfcModel.Describe(LfcModel.LowestMultiplier));
        Assert.Contains("stickiness 50%", LfcModel.Describe(0x80000032));
    }
}

public class PresentMonGpuTests
{
    [Fact]
    public void Reads_gpu_time_and_marks_generated_frames()
    {
        var csv = new PresentMonCsv();
        csv.TryHeader("Application,ProcessID,SwapChainAddress,PresentMode,CPUBusy,CPUWait,GPUBusy,DisplayedTime");
        var real = csv.Parse("game.exe,7,0x1,Hardware: Independent Flip,4,6,8.5,10", 1);
        Assert.Equal(8.5, real.GpuMs); Assert.False(real.Generated);
        Assert.True(csv.Parse("game.exe,7,0x1,Hardware: Independent Flip,NA,NA,NA,5", 1).Generated);
    }

    [Fact]
    public void Frame_type_column_wins_and_missing_gpu_is_nan()
    {
        var csv = new PresentMonCsv();
        csv.TryHeader("Application,ProcessID,FrameType,MsBetweenPresents");
        Assert.False(csv.Parse("game.exe,7,Application,8", 1).Generated);
        Assert.True(csv.Parse("game.exe,7,NVIDIA DLSS-G,8", 1).Generated);
        Assert.True(double.IsNaN(csv.Parse("game.exe,7,Application,8", 1).GpuMs));
    }
}
