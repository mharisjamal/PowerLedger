using PowerLedger.Contracts;
using PowerLedger.Core;
using Shouldly;

namespace PowerLedger.Core.Tests;

/// <summary>Plan AG: a desktop whose draw at the wall was learned from a smart plug, a UPS or a power meter reads calibrated
/// from it once the meter has gone.</summary>
public class PowerModelWallCalibrationTests
{
    /// <summary>192 W of parts through the profile's Bronze supply, as in <see cref="PowerModelTests"/>.</summary>
    private static readonly double Modelled = 192 / PsuEfficiency.At(PsuTier.Bronze, 192 / PsuEfficiency.DefaultRatedW);

    [Fact]
    public void A_desktop_reads_its_learned_draw_at_the_wall_and_its_parts_still_add_up()
    {
        var r = Desktop(new WallFit(10, 1.1)).Evaluate(DesktopTick(), out _, out var modelled);

        modelled.ShouldBe(Modelled, 1e-9);
        (r.TotalSource, r.Quality).ShouldBe((TotalSource.Model, Quality.Calibrated));
        r.TotalW.ShouldBe(10 + (1.1 * Modelled), 1e-9);
        r.Components.Cpu.ShouldBe(50);
        r.Components.Gpu.ShouldBe(120);
        r.Components.Sum.ShouldBe(r.TotalW, 1e-9);
    }

    [Fact]
    public void A_measured_total_wins_over_what_was_learned_and_the_uncalibrated_figure_still_comes_out()
    {
        var r = Desktop(new WallFit(10, 1.1)).Evaluate(DesktopTick() with { PlugW = 230 }, out _, out var modelled);

        (r.TotalSource, r.Quality).ShouldBe((TotalSource.Plug, Quality.Measured));
        modelled.ShouldBe(Modelled, 1e-9);
    }

    [Fact]
    public void A_monitor_with_a_plug_of_its_own_is_added_after_the_learned_draw()
    {
        var r = Desktop(new WallFit(10, 1.1), new FixedDraw(new(OwnPlug: 25, FromPc: 0))).Evaluate(DesktopTick(), out _, out var modelled);

        modelled.ShouldBe(Modelled, 1e-9);
        r.TotalW.ShouldBe(10 + (1.1 * Modelled) + 25, 1e-9);
        r.Components.Sum.ShouldBe(r.TotalW, 1e-9);
    }

    [Fact]
    public void A_learned_draw_never_reads_under_the_parts_inside_the_pc()
    {
        var r = Desktop(new WallFit(-500, 0.7)).Evaluate(DesktopTick());

        r.TotalW.ShouldBe(50 + 120, 1e-9);
        r.Quality.ShouldBe(Quality.Calibrated);
    }

    [Fact]
    public void Without_a_learned_draw_for_the_bucket_a_desktop_stays_estimated()
    {
        var r = Desktop(null).Evaluate(DesktopTick());

        (r.TotalSource, r.Quality).ShouldBe((TotalSource.Model, Quality.Estimated));
        r.TotalW.ShouldBe(Modelled, 1e-9);
    }

    [Fact]
    public void A_laptop_never_reads_from_a_learned_wall_draw()
    {
        var laptop = new PowerModel(MachineProfile.DefaultLaptop, HardwareFacts.LaptopDefaults, new PowerModelOptions(), new FixedBaseline(null),
            wall: new FixedWall(new WallFit(10, 1.1)));

        laptop.Evaluate(TestData.Laptop()).Quality.ShouldBe(Quality.Estimated);
    }

    private static Sample DesktopTick() => TestData.Laptop(cpu: 50, gpu: 120, brightness: null);

    private static PowerModel Desktop(WallFit? fit, IMonitorDraw? monitors = null)
        => new(MachineProfile.DefaultDesktop, HardwareFacts.DesktopDefaults, new PowerModelOptions(), new FixedBaseline(null), monitors, new FixedWall(fit));

    private sealed class FixedWall(WallFit? fit) : IWallCalibration
    {
        public WallFit? GetWall(int bucket) => fit;
    }

    private sealed class FixedDraw(MonitorWatts on) : IMonitorDraw
    {
        public MonitorWatts Watts(bool displayOn) => on;
    }
}
