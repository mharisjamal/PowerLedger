using PowerLedger.Contracts;

namespace PowerLedger.Core;

/// <summary>One point of a backlight curve a maker measured: the backlight's draw at a brightness.</summary>
public readonly record struct BacklightPoint(int Percent, int Milliwatts);

/// <summary>
/// Windows' own power model for the built-in panel (Plan AG, research 10), as its Energy Estimation Engine (E3) keeps it under
/// HKLM\SYSTEM\CurrentControlSet\Control\Power\EnergyEstimation\Display, in milliwatts. E3 works a panel out as eeprov.dll's
/// code does it: the panel's floor, a DPI factor times the DPI, an area factor times its width times its height in whole
/// inches, and the backlight: from the curve a maker measured (BacklightPowerCurve, brightness in percent to milliwatts)
/// where there is one, else the backlight's floor, a gradient times the brightness in percent and the brightness squared
/// times QNumerator over QDenominator. Values are kept to the ranges E3 keeps them to.
/// </summary>
public sealed record WindowsDisplayModel(
    int PanelFloorMw, int VsyncDeltaMw, int DpiFactor, int AreaFactor, int BacklightFloorMw, int BacklightGradient, int QNumerator, int QDenominator,
    IReadOnlyList<BacklightPoint> Curve)
{
    /// <summary>What Windows' own setup writes: component Microsoft-Windows-Power-EnergyEstimationEngine, 10.0.26100.1.</summary>
    public static readonly WindowsDisplayModel Shipped = new(50, 50, 1, 1, 25, 4, 1, 100, []);

    /// <summary>What E3 falls back to for a value it does not find (eeprov.dll's own table), which Windows wrote before and
    /// an upgrade keeps.</summary>
    public static readonly WindowsDisplayModel Fallback = new(400, 50, 1, 5, 85, 10, 1, 10, []);

    /// <summary>The DPI taken for the panel: the service, in session 0, cannot see the scale its user picked; 120 is
    /// Windows' 125%.</summary>
    public const int AssumedDpi = 120;

    /// <summary>The diagonal taken for a panel of unknown size.</summary>
    public const double AssumedDiagonalInches = 15.6;

    /// <summary>A model as E3 reads one: each value kept to E3's range, a missing one E3's own fallback, and a curve that
    /// breaks E3's rules (2 to 16 points, brightness rising from 0 to 100, at most 50 W) left out, as E3 leaves it out.</summary>
    public static WindowsDisplayModel Read(int? panelFloor, int? vsyncDelta, int? dpiFactor, int? areaFactor, int? backlightFloor, int? gradient,
        int? qNumerator, int? qDenominator, IReadOnlyList<BacklightPoint>? curve)
        => new(
            Clamp(panelFloor, Fallback.PanelFloorMw, 0, 1250), Clamp(vsyncDelta, Fallback.VsyncDeltaMw, 25, 250), Clamp(dpiFactor, Fallback.DpiFactor, 0, 5),
            Clamp(areaFactor, Fallback.AreaFactor, 0, 10), Clamp(backlightFloor, Fallback.BacklightFloorMw, 0, 250), Clamp(gradient, Fallback.BacklightGradient, 0, 25),
            Clamp(qNumerator, Fallback.QNumerator, 0, 100), Clamp(qDenominator, Fallback.QDenominator, 1, 100), ValidCurve(curve) ? curve! : []);

    /// <summary>True for Windows' own figures, which say nothing of this PC: a formula Windows ships or falls back to, and no
    /// curve; a maker's measured curve or any other figure is made for this PC.</summary>
    public bool IsGeneric => Curve.Count == 0 && (SameFormula(Shipped) || SameFormula(Fallback));

    /// <summary>The panel's watts at <paramref name="brightness"/> (0 to 1) by E3's formula, for a panel of
    /// <paramref name="diagonalInches"/> (16:9; 0 for unknown), with the screen on.</summary>
    public double Watts(double brightness, double diagonalInches)
    {
        var percent = (int)Math.Round(Math.Clamp(double.IsFinite(brightness) ? brightness : 0.5, 0, 1) * 100);
        var diagonal = double.IsFinite(diagonalInches) && diagonalInches > 0 ? diagonalInches : AssumedDiagonalInches;
        var width = Math.Floor(diagonal * 16 / Math.Sqrt(337));
        var height = Math.Floor(diagonal * 9 / Math.Sqrt(337));
        var milliwatts = PanelFloorMw + ((double)DpiFactor * AssumedDpi) + (AreaFactor * width * height) + Backlight(percent);
        return milliwatts / 1000;
    }

    /// <summary>The backlight's milliwatts at a brightness in percent, as eeprov.dll works it out.</summary>
    private double Backlight(int percent)
    {
        if (Curve.Count == 0) return BacklightFloorMw + ((double)BacklightGradient * percent) + (percent * QNumerator * percent / QDenominator);
        for (var i = 1; i < Curve.Count; i++)
        {
            var (low, high) = (Curve[i - 1], Curve[i]);
            if (percent == high.Percent) return high.Milliwatts;
            if (percent < high.Percent)
                return low.Milliwatts + ((double)(high.Milliwatts - low.Milliwatts) * (percent - low.Percent) / (high.Percent - low.Percent));
        }
        return Curve[^1].Milliwatts;
    }

    private bool SameFormula(WindowsDisplayModel other)
        => (PanelFloorMw, VsyncDeltaMw, DpiFactor, AreaFactor, BacklightFloorMw, BacklightGradient, QNumerator, QDenominator)
           == (other.PanelFloorMw, other.VsyncDeltaMw, other.DpiFactor, other.AreaFactor, other.BacklightFloorMw, other.BacklightGradient, other.QNumerator, other.QDenominator);

    private static bool ValidCurve(IReadOnlyList<BacklightPoint>? curve)
    {
        if (curve is null || curve.Count is < 2 or > 16 || curve[0].Percent != 0 || curve[^1].Percent != 100) return false;
        for (var i = 0; i < curve.Count; i++)
        {
            if (curve[i].Milliwatts is < 0 or > 50_000) return false;
            if (i > 0 && (curve[i].Percent <= curve[i - 1].Percent || curve[i].Milliwatts < curve[i - 1].Milliwatts)) return false;
        }
        return true;
    }

    private static int Clamp(int? value, int fallback, int least, int most) => value is { } v ? Math.Clamp(v, least, most) : fallback;
}

/// <summary>One idle state of a drive in Windows' model: what it draws there, how long until it goes deeper (-1 for never),
/// and what leaving it costs.</summary>
public readonly record struct DriveIdleState(int PowerMw, int TimeLengthMs, int ExitLatencyMs, int ExitEnergyMicrojoules);

/// <summary>
/// Windows' own power model for one kind of drive (Plan AG, research 10), as E3 keeps it under EnergyEstimation\Storage:
/// what the drive draws doing each kind of operation (small and large, random and sequential, reads and writes, and
/// flushes, in that order), in milliwatts, and its idle states.
/// </summary>
public sealed record WindowsDriveModel(string Kind, IReadOnlyList<int> OperationsMw, IReadOnlyList<DriveIdleState> Idle)
{
    /// <summary>The operations' value names, in the order <see cref="OperationsMw"/> keeps them.</summary>
    public static readonly IReadOnlyList<string> Operations =
    [
        "SmallRandomReadPowerMw", "SmallRandomWritePowerMw", "SmallSequentialReadPowerMw", "SmallSequentialWritePowerMw",
        "LargeRandomReadPowerMw", "LargeRandomWritePowerMw", "LargeSequentialReadPowerMw", "LargeSequentialWritePowerMw", "FlushPowerMw",
    ];

    /// <summary>What Windows' own setup writes for each kind (component Microsoft-Windows-Power-EnergyEstimationEngine,
    /// 10.0.26100.1).</summary>
    public static readonly IReadOnlyDictionary<string, WindowsDriveModel> Shipped = new Dictionary<string, WindowsDriveModel>(StringComparer.OrdinalIgnoreCase)
    {
        ["SD"] = new("SD", [100, 130, 110, 200, 130, 145, 135, 205, 145], [new(0, -1, 0, 0)]),
        ["SSD"] = new("SSD", [1915, 1962, 1875, 1815, 1770, 2310, 1755, 1710, 2310], [new(300, 2000, 0, 0), new(60, 5000, 6, 9000), new(0, -1, 100, 80000)]),
        ["HDD"] = new("HDD", [1820, 1720, 1720, 1800, 1935, 2040, 1890, 2000, 2040], [new(1260, 285, 0, 0), new(720, 8000, 33, 54375), new(0, -1, 325, 553500)]),
        ["NVME"] = new("NVME", [1600, 2100, 1700, 1800, 2300, 2100, 2400, 2400, 2100], [new(0, -1, 0, 0)]),
    };

    /// <summary>True for the figures Windows ships for this kind, which say nothing of this PC's drive.</summary>
    public bool IsGeneric => Shipped.TryGetValue(Kind, out var shipped) && Same(shipped);

    /// <summary>How this drive's figures stand to Windows' own for its kind, its operations' draw and its first idle state's
    /// together, kept between a quarter and four times; null for a kind Windows ships nothing for.</summary>
    public double? ScaleToShipped()
    {
        if (!Shipped.TryGetValue(Kind, out var shipped)) return null;
        var own = Draw(this);
        var windows = Draw(shipped);
        return windows > 0 && own > 0 ? Math.Clamp(own / windows, 0.25, 4) : null;

        static double Draw(WindowsDriveModel drive) => drive.OperationsMw.Sum(mw => Math.Max(0, mw)) + (drive.Idle.Count > 0 ? Math.Max(0, drive.Idle[0].PowerMw) : 0);
    }

    private bool Same(WindowsDriveModel other) => OperationsMw.SequenceEqual(other.OperationsMw) && Idle.SequenceEqual(other.Idle);
}

/// <summary>
/// What PowerLedger takes from Windows' own power model where it has no measurement (Plan AG): only figures made for this
/// PC, never Windows' generic ones. The built-in panel by Windows' model of it; a desktop's drives at PowerLedger's own
/// figure scaled as this PC's drives stand to Windows' generic ones.
/// </summary>
/// <param name="Display">The panel's model when made for this PC; null otherwise.</param>
/// <param name="SsdScale">The solid-state drives' scale (an NVMe's figures, else a SATA SSD's), when made for this PC.</param>
/// <param name="HddScale">The spinning drives' scale, when made for this PC.</param>
public sealed record WindowsDefaults(WindowsDisplayModel? Display, double? SsdScale, double? HddScale)
{
    /// <summary>The built-in panel's watts for a tick: by this PC's model where there is one and the panel is showing,
    /// as PowerLedger's own model says it is; otherwise PowerLedger's own figure.</summary>
    public static double PanelWatts(WindowsDefaults? windows, MachineProfile profile, Sample s)
    {
        var own = DisplayModel.PanelWatts(profile, s);
        return own > 0 && windows?.Display is { } display ? display.Watts(s.Brightness ?? 0.5, profile.DisplayDiagonalInches) : own;
    }
}
