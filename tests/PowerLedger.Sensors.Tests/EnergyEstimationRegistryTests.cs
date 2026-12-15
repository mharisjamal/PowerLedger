using PowerLedger.Core;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

/// <summary>
/// Plan AG, research 10: Windows' own power model tables, read from the registry and told apart: Windows' generic figures,
/// which PowerLedger leaves alone, from figures made for this PC, which it uses where it measures nothing. The tree here is
/// the owner's Inspiron 3501 as its registry holds it (Windows 11 build 26300).
/// </summary>
public class EnergyEstimationRegistryTests
{
    private sealed class Tree : IRegistryTree
    {
        public Dictionary<string, Dictionary<string, int>> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyDictionary<string, int>? Values(string path) => Keys.TryGetValue(path, out var values) ? values : null;

        public IReadOnlyList<string> Children(string path)
        {
            var prefix = path.Length == 0 ? "" : path + "\\";
            return [.. Keys.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && k.Length > prefix.Length)
                .Select(k => k[prefix.Length..].Split('\\')[0]).Distinct(StringComparer.OrdinalIgnoreCase)];
        }

        public Tree Add(string path, params (string Name, int Value)[] values)
        {
            Keys[path] = values.ToDictionary(v => v.Name, v => v.Value, StringComparer.OrdinalIgnoreCase);
            return this;
        }
    }

    /// <summary>The Inspiron's tables: Display as E3's fallback set, every drive kind as Windows ships it, two CPU classes.</summary>
    private static Tree Inspiron()
    {
        var tree = new Tree().Add("")
            .Add("Display", ("DisplayBacklightPowerFloor", 85), ("DisplayBacklightPowerGradient", 10), ("DisplayBacklightPowerQDenominator", 10),
                ("DisplayBacklightPowerQNumerator", 1), ("DisplayPanelPowerAreaFactor", 5), ("DisplayPanelPowerDpiFactor", 1), ("DisplayPanelPowerFloor", 400),
                ("DisplayPanelPowerVsyncDelta", 50))
            .Add("Storage")
            .Add(@"CPU\EfficiencyClass\0", ("PowerEnvelope", 4000)).Add(@"CPU\EfficiencyClass\0\PowerCurve", ("PointCount", 6))
            .Add(@"CPU\EfficiencyClass\1", ("PowerEnvelope", 2200)).Add(@"CPU\EfficiencyClass\1\PowerCurve", ("PointCount", 6));
        foreach (var drive in WindowsDriveModel.Shipped.Values) AddDrive(tree, drive);
        return tree;
    }

    private static void AddDrive(Tree tree, WindowsDriveModel drive)
    {
        tree.Add($@"Storage\{drive.Kind}", [.. WindowsDriveModel.Operations.Zip(drive.OperationsMw), ("IdleStatesNumber", drive.Idle.Count)]);
        for (var i = 0; i < drive.Idle.Count; i++)
        {
            var s = drive.Idle[i];
            tree.Add($@"Storage\{drive.Kind}\IdleState\{i + 1}", ("IdlePowerMw", s.PowerMw), ("IdleTimeLengthMs", s.TimeLengthMs),
                ("IdleExitLatencyMs", s.ExitLatencyMs), ("IdleExitEnergyMicroJoules", s.ExitEnergyMicrojoules));
        }
    }

    [Fact]
    public void The_inspirons_tables_are_windows_generic_ones_so_nothing_is_used()
    {
        var tables = EnergyEstimationRegistry.Read(Inspiron()).ShouldNotBeNull();

        tables.Display.ShouldNotBeNull().IsGeneric.ShouldBeTrue();
        tables.Drives.Keys.ShouldBe(["SD", "SSD", "HDD", "NVME"], ignoreOrder: true);
        tables.Drives.Values.ShouldAllBe(d => d.IsGeneric);
        tables.CoreKinds.ShouldBe(2);
        tables.Defaults().ShouldBe(new WindowsDefaults(null, null, null));
        tables.Describe().ShouldBe("Windows' generic figures for the screen and drives, so PowerLedger keeps its own. Processor curves for 2 kinds of core.");
    }

    [Fact]
    public void A_makers_backlight_curve_and_drive_figures_are_used_and_said_to_be_made_for_this_pc()
    {
        var tree = Inspiron()
            .Add(@"Display\BacklightPowerCurve", ("PointCount", 3))
            .Add(@"Display\BacklightPowerCurve\0", ("BrightnessPercent", 0), ("BacklightPower", 150))
            .Add(@"Display\BacklightPowerCurve\1", ("BrightnessPercent", 50), ("BacklightPower", 900))
            .Add(@"Display\BacklightPowerCurve\2", ("BrightnessPercent", 100), ("BacklightPower", 2400));
        AddDrive(tree, WindowsDriveModel.Shipped["NVME"] with { OperationsMw = [3000, 3000, 3000, 3000, 3000, 3000, 3000, 3000, 3000] });

        var tables = EnergyEstimationRegistry.Read(tree).ShouldNotBeNull();

        tables.Display!.Curve.ShouldBe([new BacklightPoint(0, 150), new BacklightPoint(50, 900), new BacklightPoint(100, 2400)]);
        var defaults = tables.Defaults();
        defaults.Display.ShouldBeSameAs(tables.Display);
        defaults.SsdScale.ShouldNotBeNull().ShouldBe(27000 / 18500.0, 1e-9);
        defaults.HddScale.ShouldBeNull();
        tables.Describe().ShouldBe("Made for this PC: the screen, with a measured backlight curve and NVMe drives, used where PowerLedger measures nothing. "
                                   + "Windows' generic figures for other drives. Processor curves for 2 kinds of core.");
    }

    [Fact]
    public void A_sata_ssds_figures_stand_in_for_solid_state_drives_when_no_nvme_figures_are_this_pcs()
    {
        var tree = Inspiron();
        AddDrive(tree, WindowsDriveModel.Shipped["SSD"] with { OperationsMw = [870, 870, 870, 870, 870, 870, 870, 870, 870] });
        AddDrive(tree, WindowsDriveModel.Shipped["HDD"] with { Idle = [new(2520, 285, 0, 0), new(720, 8000, 33, 54375), new(0, -1, 325, 553500)] });

        var defaults = EnergyEstimationRegistry.Read(tree)!.Defaults();

        defaults.Display.ShouldBeNull();
        defaults.SsdScale.ShouldNotBeNull().ShouldBe((7830 + 300) / (17422.0 + 300), 1e-9);
        defaults.HddScale.ShouldNotBeNull().ShouldBe((16965 + 2520) / (16965.0 + 1260), 1e-9);
    }

    [Fact]
    public void A_pc_without_the_key_has_no_tables_and_one_without_parts_says_so()
    {
        EnergyEstimationRegistry.Read(new Tree()).ShouldBeNull();
        var empty = EnergyEstimationRegistry.Read(new Tree().Add("")).ShouldNotBeNull();
        (empty.Display, empty.Drives.Count, empty.CoreKinds).ShouldBe((null, 0, 0));
        empty.Describe().ShouldBe("Windows keeps no figures for the screen or drives.");
    }

    /// <summary>This PC's own registry: its tables are Windows' generic ones (the figures Windows' setup writes for the
    /// drives, E3's fallback set for the screen), so PowerLedger's readings here do not change.</summary>
    [Fact]
    [Trait("Category", "Hardware")]
    public void This_pcs_tables_are_read_and_told_apart()
    {
        var tables = EnergyEstimationRegistry.Read().ShouldNotBeNull();

        tables.Display.ShouldNotBeNull();
        tables.Drives.ShouldNotBeEmpty();
        tables.Describe().ShouldNotBeNullOrWhiteSpace();
        tables.Defaults().ShouldBe(new WindowsDefaults(null, null, null));
    }
}
