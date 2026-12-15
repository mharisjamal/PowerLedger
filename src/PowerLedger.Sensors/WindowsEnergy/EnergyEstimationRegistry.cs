using Microsoft.Win32;
using PowerLedger.Core;

namespace PowerLedger.Sensors;

/// <summary>
/// What Windows' own power model holds on this PC (Plan AG, research 10): the built-in panel's model, each kind of drive's
/// and how many kinds of core the processor's curves are for, as its Energy Estimation Engine keeps them in the registry.
/// </summary>
/// <param name="Display">The panel's model; null when Windows keeps none.</param>
/// <param name="Drives">Each kind of drive's model by its key's name (SD, SSD, HDD, NVME).</param>
/// <param name="CoreKinds">The processor's efficiency classes with a curve.</param>
public sealed record WindowsModelTables(WindowsDisplayModel? Display, IReadOnlyDictionary<string, WindowsDriveModel> Drives, int CoreKinds)
{
    private static readonly (string Kind, string Name)[] DriveNames = [("NVME", "NVMe drives"), ("SSD", "SATA SSDs"), ("HDD", "hard disks"), ("SD", "SD cards")];

    /// <summary>What PowerLedger takes from them: only what was made for this PC, never Windows' generic figures. Solid-state
    /// drives go by an NVMe's figures where those were made for this PC, else by a SATA SSD's.</summary>
    public WindowsDefaults Defaults()
        => new(Display is { IsGeneric: false } display ? display : null, Specific("NVME")?.ScaleToShipped() ?? Specific("SSD")?.ScaleToShipped(),
            Specific("HDD")?.ScaleToShipped());

    /// <summary>The status line: whether the figures were made for this PC or are Windows' generic ones, and what is used.</summary>
    public string Describe()
    {
        List<string> made = [];
        var generic = new List<string>();
        if (Display is { } display)
        {
            if (display.IsGeneric) generic.Add("the screen");
            else made.Add(display.Curve.Count > 0 ? "the screen, with a measured backlight curve" : "the screen");
        }
        var drives = DriveNames.Where(d => Drives.ContainsKey(d.Kind)).ToList();
        var madeDrives = drives.Where(d => !Drives[d.Kind].IsGeneric).Select(d => d.Name).ToList();
        made.AddRange(madeDrives);
        if (drives.Count > 0 && madeDrives.Count == 0) generic.Add("drives");
        else if (drives.Count > madeDrives.Count) generic.Add("other drives");

        var text = made.Count == 0
            ? generic.Count == 0 ? "Windows keeps no figures for the screen or drives." : $"Windows' generic figures for {Join(generic)}, so PowerLedger keeps its own."
            : $"Made for this PC: {Join(made)}, used where PowerLedger measures nothing." + (generic.Count > 0 ? $" Windows' generic figures for {Join(generic)}." : "");
        return CoreKinds > 0 ? $"{text} Processor curves for {CoreKinds} kind{(CoreKinds == 1 ? "" : "s")} of core." : text;
    }

    private WindowsDriveModel? Specific(string kind) => Drives.TryGetValue(kind, out var drive) && !drive.IsGeneric ? drive : null;

    private static string Join(List<string> parts) => parts.Count switch
    {
        1 => parts[0],
        2 => $"{parts[0]} and {parts[1]}",
        _ => string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1],
    };
}

/// <summary>A registry tree to read keys' DWORD values and child keys from, by path below one root.</summary>
public interface IRegistryTree
{
    /// <summary>The DWORD values of the key at <paramref name="path"/> by name; null when there is no such key.</summary>
    IReadOnlyDictionary<string, int>? Values(string path);

    /// <summary>The names of the child keys of the key at <paramref name="path"/>; none when there is no such key.</summary>
    IReadOnlyList<string> Children(string path);
}

/// <summary>
/// Reads Windows' own power model from HKLM\SYSTEM\CurrentControlSet\Control\Power\EnergyEstimation (Plan AG, research 10):
/// Display's eight formula values and its BacklightPowerCurve (PointCount, then each point's BrightnessPercent and
/// BacklightPower), as E3 reads them; Storage's kinds with their operations and IdleState points; and the CPU's efficiency
/// classes. Any account may read the key; nothing is written.
/// </summary>
public static class EnergyEstimationRegistry
{
    /// <summary>The key under HKEY_LOCAL_MACHINE.</summary>
    public const string Key = @"SYSTEM\CurrentControlSet\Control\Power\EnergyEstimation";

    /// <summary>This PC's tables; null when Windows keeps none.</summary>
    public static WindowsModelTables? Read() => Read(new LocalMachine(Key));

    public static WindowsModelTables? Read(IRegistryTree tree)
    {
        if (tree.Values("") is null) return null;
        return new WindowsModelTables(Display(tree), Drives(tree), tree.Children(@"CPU\EfficiencyClass").Count(c => tree.Values($@"CPU\EfficiencyClass\{c}\PowerCurve") is not null));
    }

    private static WindowsDisplayModel? Display(IRegistryTree tree)
    {
        if (tree.Values("Display") is not { } v) return null;
        List<BacklightPoint>? curve = null;
        var points = tree.Values(@"Display\BacklightPowerCurve")?.GetValueOrDefault("PointCount") ?? 0;
        if (points > 0)
        {
            curve = [];
            for (var i = 0; i < Math.Min(points, 16); i++)
            {
                if (tree.Values($@"Display\BacklightPowerCurve\{i}") is not { } point) break;
                curve.Add(new BacklightPoint(point.GetValueOrDefault("BrightnessPercent", -1), point.GetValueOrDefault("BacklightPower", -1)));
            }
        }
        return WindowsDisplayModel.Read(
            Get(v, "DisplayPanelPowerFloor"), Get(v, "DisplayPanelPowerVsyncDelta"), Get(v, "DisplayPanelPowerDpiFactor"), Get(v, "DisplayPanelPowerAreaFactor"),
            Get(v, "DisplayBacklightPowerFloor"), Get(v, "DisplayBacklightPowerGradient"), Get(v, "DisplayBacklightPowerQNumerator"),
            Get(v, "DisplayBacklightPowerQDenominator"), curve);
    }

    private static Dictionary<string, WindowsDriveModel> Drives(IRegistryTree tree)
    {
        var drives = new Dictionary<string, WindowsDriveModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var kind in tree.Children("Storage"))
        {
            if (tree.Values($@"Storage\{kind}") is not { } v) continue;
            var operations = WindowsDriveModel.Operations.Select(name => v.GetValueOrDefault(name, -1)).ToList();
            List<DriveIdleState> idle = [];
            for (var i = 1; i <= Math.Min(v.GetValueOrDefault("IdleStatesNumber"), 16); i++)
            {
                if (tree.Values($@"Storage\{kind}\IdleState\{i}") is not { } s) break;
                idle.Add(new DriveIdleState(s.GetValueOrDefault("IdlePowerMw", -1), s.GetValueOrDefault("IdleTimeLengthMs", -1),
                    s.GetValueOrDefault("IdleExitLatencyMs", -1), s.GetValueOrDefault("IdleExitEnergyMicroJoules", -1)));
            }
            drives[kind] = new WindowsDriveModel(kind.ToUpperInvariant(), operations, idle);
        }
        return drives;
    }

    private static int? Get(IReadOnlyDictionary<string, int> values, string name) => values.TryGetValue(name, out var value) ? value : null;

    /// <summary>The registry below a key of HKEY_LOCAL_MACHINE, read-only.</summary>
    private sealed class LocalMachine(string root) : IRegistryTree
    {
        public IReadOnlyDictionary<string, int>? Values(string path)
        {
            using var key = Open(path);
            if (key is null) return null;
            var values = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in key.GetValueNames())
            {
                if (key.GetValueKind(name) == RegistryValueKind.DWord && key.GetValue(name) is int value) values[name] = value;
            }
            return values;
        }

        public IReadOnlyList<string> Children(string path)
        {
            using var key = Open(path);
            return key?.GetSubKeyNames() ?? Array.Empty<string>();
        }

        private RegistryKey? Open(string path)
        {
            try
            {
                return Registry.LocalMachine.OpenSubKey(path.Length == 0 ? root : $@"{root}\{path}", writable: false);
            }
            catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return null;
            }
        }
    }
}
