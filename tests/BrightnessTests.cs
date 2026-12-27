using FlickerGuard;
using Xunit;

public class BrightnessTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.508, 100)]      // published ST 2084 reference points
    [InlineData(0.7518, 1000)]
    [InlineData(1, 10000)]
    public void Pq_matches_the_standard(double signal, double nits) => Assert.InRange(LightMath.PqToNits(signal), nits * 0.99, nits * 1.01);

    [Fact]
    public void ScRgb_white_is_80_nits_and_bad_values_are_black()
    {
        Assert.Equal(80, LightMath.ScRgb(1, 1, 1), 1);
        Assert.Equal(1000, LightMath.ScRgb(12.5f, 12.5f, 12.5f), 0);
        Assert.Equal(0, LightMath.ScRgb(float.NaN, 0, 0));
        Assert.Equal(0, LightMath.ScRgb(-1, -1, -1));
        Assert.Equal(10000, LightMath.ScRgb(float.PositiveInfinity, 500, 500));
    }

    [Fact]
    public void Ten_bit_reads_all_three_channels()
    {
        Assert.Equal(10000, LightMath.TenBit(1023u << 20, true), 0);
        Assert.Equal(10000, LightMath.TenBit(1023u << 10, true), 0);
        Assert.Equal(1, LightMath.TenBit(1023u, false), 3);
        Assert.Equal(0, LightMath.TenBit(3u << 30, true), 3);     // the two alpha bits don't count
    }

    [Fact]
    public void Sdr_white_is_one() { Assert.Equal(1, LightMath.Sdr(0, 255, 0), 3); Assert.Equal(0, LightMath.Sdr(0, 0, 0)); }

    [Fact]
    public void Peak_ignores_stray_pixels_but_keeps_small_highlights()
    {
        var h = new LightHistogram();
        for (int i = 0; i < 999_000; i++) h.Add(100);
        for (int i = 0; i < 50; i++) h.Add(5000);
        Assert.InRange(h.Peak, 98, 102);                          // 50 of a million pixels: ignored
        Assert.Equal(5000, h.Max);
        for (int i = 0; i < 500; i++) h.Add(1000);
        Assert.InRange(h.Peak, 985, 1015);                        // 0.05% of the picture: counts
    }

    [Theory]
    [InlineData(0.00005)] [InlineData(0.01)] [InlineData(1)] [InlineData(200)] [InlineData(10000)]
    public void Peak_of_a_flat_picture_is_right(double v)
    {
        var h = new LightHistogram();
        for (int i = 0; i < 1000; i++) h.Add((float)v);
        Assert.InRange(h.Peak, v < 0.0001 ? 0 : v * 0.985, v * 1.001);
        Assert.InRange(h.Average, v * 0.999, v * 1.001);
    }

    [Fact]
    public void Log_keeps_hdr_and_sdr_apart_and_survives_a_restart()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var log = new BrightnessLog(file);
            log.Add(new("Game.exe", true, 900, 50, 200), DateTime.Now);
            log.Add(new("game.exe", true, 500, 30, 200), DateTime.Now);
            log.Add(new("game.exe", false, 1, 0.2, 0), DateTime.Now);
            log.Save();
            var items = new BrightnessLog(file).Items;
            Assert.Equal(2, items.Count);
            var hdr = items.Single(a => a.Hdr);
            Assert.Equal(900, hdr.Peak); Assert.Equal(700, hdr.UsualPeak); Assert.Equal(40, hdr.Average); Assert.Equal(2, hdr.Samples);
            Assert.Equal(250, items.Single(a => !a.Hdr).Nits(1, 250));
            log.Remove("game.exe", true);
            Assert.Single(new BrightnessLog(file).Items);
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData(200, "SDR")]
    [InlineData(1500, "lowering")]
    [InlineData(300, "raising")]
    [InlineData(780, "fits")]
    public void Advice_compares_with_the_screen(double peak, string expected) =>
        Assert.Contains(expected, BrightnessAdvice.For(new AppBrightness { Hdr = true, Peak = peak, SdrWhiteNits = 200, Samples = 100 }, 800));

    [Fact]
    public void No_advice_from_a_few_readings() =>
        Assert.StartsWith("Still collecting", BrightnessAdvice.For(new AppBrightness { Hdr = true, Peak = 1500, Samples = 5 }, 800));
}
