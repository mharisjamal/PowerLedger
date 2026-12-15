using PowerLedger.Contracts;
using PowerLedger.Core;
using Shouldly;

namespace PowerLedger.Core.Tests;

/// <summary>Plan AG: a smart plug the PC is plugged into is a wall meter, first of the measured totals on mains.</summary>
public class PowerModelPlugTests
{
    [Fact]
    public void A_plug_is_the_measured_total_and_the_rest_is_what_it_leaves_of_the_parts()
    {
        var model = Desktop().Evaluate(DesktopTick());
        var r = Desktop().Evaluate(DesktopTick() with { PlugW = 230, PlugName = "Shelly Plus Plug S" });

        (r.TotalSource, r.Quality).ShouldBe((TotalSource.Plug, Quality.Measured));
        r.TotalW.ShouldBe(230, 1e-9);
        r.Components.PsuLoss.ShouldBe(model.Components.PsuLoss, 1e-9);      // the supply's loss as modelled, as for a UPS
        r.Components.Unattributed.ShouldBe(230 - 192 - model.Components.PsuLoss, 1e-9);
        r.Components.Sum.ShouldBe(r.TotalW, 1e-9);
    }

    [Fact]
    public void A_monitor_with_a_plug_of_its_own_is_added_unless_the_plug_powers_the_monitors_too()
    {
        var withMonitor = Desktop(monitors: new FixedDraw(new(OwnPlug: 25, FromPc: 0)));

        withMonitor.Evaluate(DesktopTick() with { PlugW = 230 }).TotalW.ShouldBe(255, 1e-9);
        var both = withMonitor.Evaluate(DesktopTick() with { PlugW = 230, PlugLoad = PlugLoad.ThisPcAndMonitors });
        both.TotalW.ShouldBe(230, 1e-9);
        both.Components.Monitors.ShouldBe(25, 1e-9);
        both.Components.Sum.ShouldBe(both.TotalW, 1e-9);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(-3.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(1e-7)]                       // far under what the parts measured: a misread unit, no reading of the PC
    public void A_plug_that_gives_no_believable_watts_leaves_the_total_to_the_next_source(double? watts)
    {
        var model = Desktop().Evaluate(DesktopTick());
        var r = Desktop().Evaluate(DesktopTick() with { PlugW = watts });

        (r.TotalSource, r.Quality).ShouldBe((TotalSource.Model, Quality.Estimated));
        r.TotalW.ShouldBe(model.TotalW, 1e-9);
    }

    [Fact]
    public void A_laptop_on_its_battery_never_takes_the_plug_that_feeds_its_adapter()
    {
        var r = Laptop().Evaluate(TestData.Laptop(battery: 34.2, onBattery: true) with { PlugW = 0.4 });

        r.TotalSource.ShouldBe(TotalSource.Battery);
        r.TotalW.ShouldBe(34.2, 1e-9);
    }

    [Fact]
    public void A_laptop_charging_on_its_plug_has_the_charge_taken_off_at_the_wall()
    {
        var dc = 14.6 + 4.1 + 4.2 + PowerModel.LaptopBaselineW + (PowerModel.LaptopRestPerCpuWatt * 14.6);
        var chargeAtWall = AdapterEfficiency.Wall(dc + 25) - AdapterEfficiency.Wall(dc);

        var r = Laptop().Evaluate(TestData.Laptop() with { BatteryChargeW = 25, PlugW = 70 });

        (r.TotalSource, r.Quality).ShouldBe((TotalSource.Plug, Quality.Measured));
        r.TotalW.ShouldBe(70 - chargeAtWall, 1e-9);
        r.Components.Sum.ShouldBe(r.TotalW, 1e-9);
    }

    /// <summary>The plug comes first of everything on mains, a UPS the user said powers this PC included: it is the one meter
    /// the owner put on this PC alone. Each source is taken away in turn to show the next one wins.</summary>
    [Fact]
    public void The_plug_comes_before_a_ups_the_machine_s_own_meters_a_power_supply_and_the_model()
    {
        var all = TestData.Laptop() with
        {
            PlugW = 52, UpsOutputW = 50, UpsSource = UpsPowerSource.ActivePower, SystemMeterW = 40, SystemMeter = SystemMeterKind.PowerMeter,
            PlatformW = 27, PsuWallW = 45, PsuOutputW = 38, PsuName = "Corsair HX1000i",
        };
        var ownUps = Laptop(MachineProfile.DefaultLaptop with { UpsLoad = UpsLoad.ThisPc });

        ownUps.Evaluate(all).TotalSource.ShouldBe(TotalSource.Plug);
        ownUps.Evaluate(all with { PlugW = null }).TotalSource.ShouldBe(TotalSource.Ups);
    }

    [Fact]
    public void Nothing_is_left_of_the_plug_in_a_tick_without_one()
    {
        var r = Desktop().Evaluate(DesktopTick());

        r.TotalSource.ShouldBe(TotalSource.Model);
    }

    /// <summary>A desktop tick where 192 W go through its Bronze supply, as in <see cref="PowerModelTests"/>.</summary>
    private static Sample DesktopTick() => TestData.Laptop(cpu: 50, gpu: 120, brightness: null);

    private static PowerModel Desktop(MachineProfile? profile = null, IMonitorDraw? monitors = null)
        => new(profile ?? MachineProfile.DefaultDesktop, HardwareFacts.DesktopDefaults, new PowerModelOptions(), new FixedBaseline(null), monitors);

    private static PowerModel Laptop(MachineProfile? profile = null)
        => new(profile ?? MachineProfile.DefaultLaptop, HardwareFacts.LaptopDefaults, new PowerModelOptions(), new FixedBaseline(null));

    private sealed class FixedDraw(MonitorWatts on) : IMonitorDraw
    {
        public MonitorWatts Watts(bool displayOn) => on;
    }
}
