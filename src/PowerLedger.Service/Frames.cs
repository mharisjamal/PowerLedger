using PowerLedger.Contracts;
using PowerLedger.Core;
using PowerLedger.Sensors;

namespace PowerLedger.Service;

/// <summary>Core and Sensors types turned into the Contracts shapes that travel on the pipe.</summary>
internal static class Frames
{
    /// <summary>The reading, plus which parts the tick's sample measured rather than modelled (Plan B's provenance gap), where
    /// its total came from, and what a measured GPU figure covered; and the busiest apps of a look taken since the frame
    /// before, when there was one (Plan AG).</summary>
    public static ReadingFrame From(Reading r, Sample s, IReadOnlyList<LiveApp>? apps = null) => new(
        r.Timestamp, r.DeltaSeconds, r.TotalW, r.Quality,
        new ComponentWatts(
            r.Components.Cpu, r.Components.Gpu, r.Components.Display, r.Components.Ram, r.Components.Storage,
            r.Components.Board, r.Components.Extras, r.Components.Monitors, r.Components.PsuLoss, r.Components.Unattributed),
        CpuMeasured: s.CpuPackageW is { } cpu && double.IsFinite(cpu),
        GpuMeasured: s.DGpuW is { } gpu && double.IsFinite(gpu),
        r.OnBattery, r.DisplayOn, r.UserIdle, r.SessionLocked, r.CpuLoad, r.GpuLoad, r.Brightness, r.Suspect,
        GpuScope: r.GpuScope, Total: r.TotalSource, Apps: apps);

    /// <summary>What the sample measured of a reading whose total came from <paramref name="total"/>, as the frame says it:
    /// the processor from its energy meter, the graphics cards when every one had its watts reported, by its maker's library
    /// or, for one Windows has switched off, as nought, and the total from a device rather than the model.</summary>
    public static MeasuredParts Measured(Sample s, TotalSource total) =>
        (s.CpuPackageW is { } cpu && double.IsFinite(cpu) ? MeasuredParts.Cpu : MeasuredParts.None)
        | (s.DGpuW is { } gpu && double.IsFinite(gpu) ? MeasuredParts.Gpu : MeasuredParts.None)
        | (total != TotalSource.Model ? MeasuredParts.Total : MeasuredParts.None);

    /// <summary>The UPS, the power supply and the smart plug the sample read, for the status screen: each that gave a name or
    /// watts, with the watts and how they were found, or no watts and nothing said of them when it gave none that could be
    /// used.</summary>
    public static IReadOnlyList<PowerDeviceStatus> PowerDevices(Sample s)
    {
        var devices = new List<PowerDeviceStatus>(2);
        if (!string.IsNullOrWhiteSpace(s.UpsName) || Watts(s.UpsOutputW) is not null)
        {
            var how = s.UpsSource switch
            {
                UpsPowerSource.ActivePower => "real output power",
                UpsPowerSource.LoadOfRatedWatts => "load of its rated watts",
                UpsPowerSource.LoadOfRatedVoltAmps => "load of its rated VA, estimated",
                UpsPowerSource.ApparentPower => "apparent power with its power factor",
                UpsPowerSource.ApparentPowerAssumedFactor => "apparent power at an assumed factor, estimated",
                UpsPowerSource.InputPower => "real input power, its own use included",
                _ => "",
            };
            devices.Add(Device(PowerDeviceKind.Ups, s.UpsName, s.UpsOutputW, how));
        }
        if (!string.IsNullOrWhiteSpace(s.PsuName) || Watts(s.PsuOutputW) is not null || Watts(s.PsuWallW) is not null)
        {
            // A supply reports what it draws from the wall or what its rails put out, never both, and the screen has to
            // say which: one is the machine's whole draw and the other is that draw before the supply's own losses.
            var (watts, how) = Watts(s.PsuWallW) is { } wall
                ? (wall, "wall power, as the supply reports it")
                : (s.PsuOutputW, "DC output, all rails");
            devices.Add(Device(PowerDeviceKind.PowerSupply, s.PsuName, watts, how));
        }
        if (!string.IsNullOrWhiteSpace(s.PlugName) || Watts(s.PlugW) is not null)
        {
            // A smart plug the PC is plugged into (Plan AG): what it measures at the wall, and whether that holds the monitors.
            var how = s.PlugLoad == PlugLoad.ThisPcAndMonitors ? "at the wall, the monitors included" : "at the wall";
            devices.Add(Device(PowerDeviceKind.Plug, s.PlugName, s.PlugW, how));
        }
        return devices;
    }

    public static SourceStatus From(SourceHealth health)
        => new(health.Name, health.Supported, health.Unavailable, health.Failures, health.LastError);

    private static PowerDeviceStatus Device(PowerDeviceKind kind, string? name, double? watts, string how)
        => Watts(watts) is { } read ? new(kind, name?.Trim() ?? "", read, how) : new(kind, name?.Trim() ?? "", null, "");

    /// <summary>Watts that can be shown: finite and not below zero. A number that isn't finite couldn't travel on the pipe.</summary>
    private static double? Watts(double? watts) => watts is { } w && double.IsFinite(w) && w >= 0 ? w : null;
}
