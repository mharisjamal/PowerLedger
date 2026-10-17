using PowerLedger.Contracts;
using PowerLedger.Core;
using Shouldly;

namespace PowerLedger.Core.Tests;

/// <summary>
/// Plan AG, research 10: Windows' own power model tables, used only where they were made for this PC. The generic sets are
/// Windows' own: the figures its setup writes (the Microsoft-Windows-Power-EnergyEstimationEngine component, read from
/// its manifest) and the ones E3 falls back to (eeprov.dll's table), which the owner's Inspiron 3501 holds.
/// </summary>
public class WindowsPowerModelTests
{
    /// <summary>The owner's Inspiron 3501, as its registry holds the panel's figures (build 26300).</summary>
    private static readonly WindowsDisplayModel Inspiron = WindowsDisplayModel.Read(400, 50, 1, 5, 85, 10, 1, 10, null);

    [Fact]
    public void Windows_own_panel_figures_are_generic_and_any_other_figure_or_a_measured_curve_is_this_pcs()
    {
        Inspiron.IsGeneric.ShouldBeTrue();                                   // E3's own fallback set
        WindowsDisplayModel.Shipped.IsGeneric.ShouldBeTrue();
        WindowsDisplayModel.Read(null, null, null, null, null, null, null, null, null).IsGeneric.ShouldBeTrue();   // nothing kept: the fallback

        (Inspiron with { BacklightGradient = 12 }).IsGeneric.ShouldBeFalse();
        WindowsDisplayModel.Read(50, 50, 1, 1, 25, 4, 1, 50, null).IsGeneric.ShouldBeFalse();
        WindowsDisplayModel.Read(400, 50, 1, 5, 85, 10, 1, 10, [new(0, 120), new(100, 2600)]).IsGeneric.ShouldBeFalse();
    }

    [Fact]
    public void Figures_are_kept_to_the_ranges_E3_keeps_them_to_and_a_curve_E3_refuses_is_left_out()
    {
        var read = WindowsDisplayModel.Read(5000, 1, 9, 99, 999, 99, 500, 0, null);
        (read.PanelFloorMw, read.VsyncDeltaMw, read.DpiFactor, read.AreaFactor, read.BacklightFloorMw, read.BacklightGradient, read.QNumerator, read.QDenominator)
            .ShouldBe((1250, 25, 5, 10, 250, 25, 100, 1));

        BacklightPoint[][] refused =
        [
            [new(0, 100)],                                                   // one point
            [new(10, 100), new(100, 900)],                                    // not from 0
            [new(0, 100), new(90, 900)],                                      // not to 100
            [new(0, 100), new(60, 900), new(50, 950), new(100, 1000)],        // brightness going back
            [new(0, 900), new(100, 100)],                                     // the draw falling
            [new(0, 100), new(100, 60_000)],                                  // over 50 W
        ];
        foreach (var curve in refused) WindowsDisplayModel.Read(400, 50, 1, 5, 85, 10, 1, 10, curve).Curve.ShouldBeEmpty();
    }

    /// <summary>E3's formula, read from eeprov.dll: the floor, the DPI factor times the DPI, the area factor times width
    /// times height in whole inches, and the backlight's floor, gradient and square.</summary>
    [Fact]
    public void A_panel_draws_what_E3s_formula_says()
    {
        // 15.6 inches at 16:9 is 13 by 7 whole inches: 400 + 120 + 5 x 91 + (85 + 10 x 50 + 50 x 50 / 10) = 1810 mW.
        Inspiron.Watts(0.5, 15.6).ShouldBe(1.810, 1e-9);
        // The backlight's square in whole milliwatts, as E3 divides: 33 x 33 / 10 = 108.
        Inspiron.Watts(0.33, 15.6).ShouldBe((400 + 120 + 455 + 85 + 330 + 108) / 1000.0, 1e-9);
        Inspiron.Watts(double.NaN, 0).ShouldBe(Inspiron.Watts(0.5, WindowsDisplayModel.AssumedDiagonalInches), 1e-9);
    }

    [Fact]
    public void A_measured_backlight_curve_is_followed_point_to_point()
    {
        var panel = WindowsDisplayModel.Read(300, 50, 0, 0, 85, 10, 1, 10, [new(0, 100), new(50, 1100), new(100, 3100)]);

        panel.Watts(0.75, 14).ShouldBe((300 + 2100) / 1000.0, 1e-9);
        panel.Watts(0.5, 14).ShouldBe((300 + 1100) / 1000.0, 1e-9);
        panel.Watts(0, 14).ShouldBe((300 + 100) / 1000.0, 1e-9);
        panel.Watts(1, 14).ShouldBe((300 + 3100) / 1000.0, 1e-9);
    }

    [Fact]
    public void Windows_own_drive_figures_are_generic_and_a_drives_own_scale_it_by_its_draw()
    {
        foreach (var drive in WindowsDriveModel.Shipped.Values) drive.IsGeneric.ShouldBeTrue();

        var nvme = WindowsDriveModel.Shipped["NVME"] with { OperationsMw = [3000, 3000, 3000, 3000, 3000, 3000, 3000, 3000, 3000] };
        nvme.IsGeneric.ShouldBeFalse();
        nvme.ScaleToShipped()!.Value.ShouldBe(27000 / 18500.0, 1e-9);

        var idle = WindowsDriveModel.Shipped["SSD"] with { Idle = [new(500, 2000, 0, 0), new(60, 5000, 6, 9000), new(0, -1, 100, 80000)] };
        idle.IsGeneric.ShouldBeFalse();
        idle.ScaleToShipped()!.Value.ShouldBe((17422 + 500) / (17422.0 + 300), 1e-9);
        (WindowsDriveModel.Shipped["SD"] with { OperationsMw = [1, 1, 1, 1, 1, 1, 1, 1, 1] }).ScaleToShipped()!.Value.ShouldBe(0.25);
        new WindowsDriveModel("Tape", [1], []).ScaleToShipped().ShouldBeNull();
    }

    [Fact]
    public void A_pcs_own_panel_model_draws_while_PowerLedgers_says_the_panel_shows_and_otherwise_PowerLedgers_own()
    {
        var device = WindowsDisplayModel.Read(300, 50, 0, 0, 85, 10, 1, 10, [new(0, 100), new(100, 3100)]);
        var windows = new WindowsDefaults(device, null, null);
        var laptop = MachineProfile.DefaultLaptop;

        WindowsDefaults.PanelWatts(windows, laptop, TestData.Laptop(brightness: 0.5)).ShouldBe(device.Watts(0.5, laptop.DisplayDiagonalInches), 1e-9);
        WindowsDefaults.PanelWatts(windows, laptop, TestData.Laptop(brightness: 0.5, displayOn: false)).ShouldBe(0);
        WindowsDefaults.PanelWatts(windows, MachineProfile.DefaultDesktop, TestData.Laptop(brightness: 0.5)).ShouldBe(0);
        WindowsDefaults.PanelWatts(null, laptop, TestData.Laptop(brightness: 0.5)).ShouldBe(DisplayModel.PanelWatts(laptop, TestData.Laptop(brightness: 0.5)));
    }

    [Fact]
    public void The_model_takes_this_pcs_panel_and_drive_figures_where_it_has_no_measurement()
    {
        var device = WindowsDisplayModel.Read(300, 50, 0, 0, 85, 10, 1, 10, [new(0, 100), new(100, 3100)]);
        var options = new PowerModelOptions(Windows: new WindowsDefaults(device, SsdScale: 1.5, HddScale: 0.5));
        var desktop = MachineProfile.DefaultDesktop with { SsdCount = 2, HddCount = 1 };

        var laptop = new PowerModel(MachineProfile.DefaultLaptop, HardwareFacts.LaptopDefaults, options, new FixedBaseline(null)).Evaluate(TestData.Laptop(brightness: 0.6));
        laptop.Components.Display.ShouldBe(device.Watts(0.6, MachineProfile.DefaultLaptop.DisplayDiagonalInches), 1e-9);

        var pc = new PowerModel(desktop, HardwareFacts.DesktopDefaults, options, new FixedBaseline(null)).Evaluate(TestData.Laptop());
        pc.Components.Storage.ShouldBe((2 * PowerModel.SsdW * 1.5) + (PowerModel.HddW * 0.5), 1e-9);
        new PowerModel(desktop, HardwareFacts.DesktopDefaults, new PowerModelOptions(), new FixedBaseline(null)).Evaluate(TestData.Laptop())
            .Components.Storage.ShouldBe((2 * PowerModel.SsdW) + PowerModel.HddW, 1e-9);
    }
}
