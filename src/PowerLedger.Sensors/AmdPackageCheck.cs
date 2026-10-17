using System.Globalization;
using System.Security;
using Microsoft.Win32;

namespace PowerLedger.Sensors;

/// <summary>
/// On an AMD processor, the energy meter's package rail checked against what AMD's own driver gives for the processor's
/// graphics (research 13): ADLX's figure for them, else ADL's "apuPower", else ADL's chip figure. On the graphics inside an
/// AMD processor that figure is the whole processor's, or at the least the graphics', and the package holds either, so a
/// rail that reads much less than it is wrong, as Raven Ridge's power registers were found reading half the processor's draw.
/// Whole minutes in which both were read are summed, and once <see cref="MinutesNeeded"/> of the last
/// <see cref="MinutesKept"/> are in, a rail under <see cref="LowestRatio"/> of the driver's figure is set aside: the processor
/// is then worked out from its load, as on a machine without the rail, and one line goes to the log, as the platform rail's
/// check against the battery does. A rail that reads more is left alone, since the driver's figure may be the graphics' alone.
/// A minute in which the driver's figure averages under <see cref="FewestWatts"/> is left out, since ADL gives whole watts and
/// its rounding alone could put a good rail well under it. Until the driver has had its say the rail is trusted.
/// One check lasts as long as the service, since a sensor set is built afresh after every resume. Thread-safe: an abandoned
/// sensor set may still be reading while its replacement does, and the status screen asks from another thread.
/// </summary>
public sealed class AmdPackageCheck
{
    public const double LowestRatio = 0.8;
    public const int MinutesNeeded = 5;
    public const int MinutesKept = 10;
    public const double FewestWatts = 5;

    /// <summary>A tick longer than this is a gap (a sleep, a hang), not time the two figures were read side by side.</summary>
    public const double LongestTickSeconds = 30;

    /// <summary>The most a processor reads (the validator's <see cref="ValidatorOptions.CpuMaxW"/>); past it a figure is
    /// misread, not measured.</summary>
    public const double HighestWatts = 400;

    private const double MinuteSeconds = 60;

    private readonly Lock _gate = new();
    private readonly Queue<(double Package, double Amd)> _minutes = new();
    private double _packageJoules;
    private double _amdJoules;
    private double _seconds;
    private bool? _agrees;
    private double _ratio;

    /// <summary>The check for this machine, for as long as the service runs.</summary>
    public static AmdPackageCheck Machine { get; } = new();

    /// <summary>True until AMD's driver has shown the rail to read well under its figure.</summary>
    public bool Trusted
    {
        get
        {
            lock (_gate) return _agrees != false;
        }
    }

    /// <summary>Why the rail is set aside, for the status screen; null while it is trusted.</summary>
    public string? Status
    {
        get
        {
            lock (_gate)
            {
                return _agrees == false
                    ? Invariant($"the processor package rail read {_ratio:0.00} times what AMD's driver gives for the processor, so the processor is worked out from its load")
                    : null;
            }
        }
    }

    /// <summary>Learns from one tick: the rail's figure, the driver's, and the seconds since the tick before.</summary>
    /// <returns>The line to log when the verdict changed; null otherwise.</returns>
    public string? Observe(double? packageW, double? amdW, double seconds)
    {
        lock (_gate)
        {
            if (!double.IsFinite(seconds) || seconds <= 0) return null;
            if (seconds > LongestTickSeconds)
            {
                // A gap: what was gathered either side of it is not one stretch read side by side.
                StartMinute();
                return null;
            }
            if (Usable(packageW) is not { } package || Usable(amdW) is not { } amd) return null;

            _packageJoules += package * seconds;
            _amdJoules += amd * seconds;
            _seconds += seconds;
            if (_seconds < MinuteSeconds) return null;

            if (_amdJoules / _seconds >= FewestWatts)
            {
                _minutes.Enqueue((_packageJoules, _amdJoules));
                while (_minutes.Count > MinutesKept) _minutes.Dequeue();
            }
            StartMinute();
            return Verdict();
        }
    }

    /// <summary>The verdict over the minutes kept, and the line to log when it changed.</summary>
    private string? Verdict()
    {
        if (_minutes.Count < MinutesNeeded) return null;
        var amd = _minutes.Sum(minute => minute.Amd);
        if (!(amd > 0)) return null;
        _ratio = _minutes.Sum(minute => minute.Package) / amd;
        var agrees = _ratio >= LowestRatio;
        if (agrees == _agrees) return null;
        _agrees = agrees;
        return agrees
            ? Invariant($"The processor package rail read {_ratio:0.00} times what AMD's driver gives for the processor over {_minutes.Count} minutes, at least {LowestRatio}, so it is read as the processor's watts")
            : Invariant($"The processor package rail read {_ratio:0.00} times what AMD's driver gives for the processor over {_minutes.Count} minutes, under {LowestRatio}, so the processor is worked out from its load until they agree again");
    }

    /// <summary>A figure a processor could read, or null.</summary>
    private static double? Usable(double? watts) => watts is { } w && double.IsFinite(w) && w is >= 0 and <= HighestWatts ? w : null;

    private void StartMinute()
    {
        _packageJoules = 0;
        _amdJoules = 0;
        _seconds = 0;
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The energy meter on an AMD processor, its package rail checked against what AMD's driver gives for the processor's own
/// graphics (<see cref="AmdPackageCheck"/>). While the check trusts the rail the meter's figures pass through as they are;
/// while it does not, the processor's figures from the meter, its package and its graphics, are left out, so the model works
/// the processor out from its load, and status says why. To the sampler it is the meter, under the meter's name: a meter that
/// fails fails as itself, while AMD's library, read only on the ticks the meter gives a package figure to check, costs no more
/// than the check when it misbehaves. The library is opened with the meter, as the set is built, as the discrete card's is,
/// where building has the longer allowance; not at all where there is no meter to check. Single-threaded: the sampling loop
/// owns it.
/// </summary>
public sealed class AmdCheckedMeter : ISensorSource
{
    private readonly ISensorSource _meter;
    private readonly AmdPackageCheck _check;
    private readonly Func<AmdOpening> _open;
    private readonly Func<TimeSpan> _clock;
    private readonly Action<string>? _note;
    private AmdConnection? _graphics;
    private TimeSpan? _last;

    /// <summary>Test seam: any meter, check, way of opening AMD's library on the processor's graphics, and clock.</summary>
    internal AmdCheckedMeter(ISensorSource meter, AmdPackageCheck check, Func<AmdOpening> open, Func<TimeSpan> clock, Action<string>? note)
    {
        _meter = meter;
        _check = check;
        _open = open;
        _clock = clock;
        _note = note;
        if (AmdConnection.Safely(() => meter.Supported, false)) _graphics = new AmdConnection(open, clock);
    }

    public string Name => _meter.Name;

    public bool Supported => _meter.Supported;

    /// <summary>The meter's own reason first; then, while the rail is set aside, why.</summary>
    public string? Unavailable => _meter.Unavailable ?? _check.Status;

    /// <summary>The meter, checked against AMD's driver on an AMD processor, and as it is on any other.</summary>
    /// <param name="note">Told one line whenever the check's verdict changes.</param>
    public static ISensorSource Around(ISensorSource meter, Action<string>? note) => Around(meter, note, IsAmdProcessor);

    /// <summary>Test seam: any way of telling an AMD processor.</summary>
    internal static ISensorSource Around(ISensorSource meter, Action<string>? note, Func<bool> amdProcessor)
        => amdProcessor()
            ? new AmdCheckedMeter(meter, AmdPackageCheck.Machine, static () => AmdSource.OpenEither(AmdGraphics.Processor), AmdSource.Elapsed(), note)
            : meter;

    public void Contribute(SampleDraft draft)
    {
        _meter.Contribute(draft);

        var now = _clock();
        var seconds = _last is { } last ? (now - last).TotalSeconds : 0;
        _last = now;

        if (draft.CpuPackageW is not null && _check.Observe(draft.CpuPackageW, Graphics(), seconds) is { } said) _note?.Invoke(said);
        if (_check.Trusted) return;
        draft.CpuPackageW = null;
        draft.IGpuW = null;
    }

    public void Dispose()
    {
        try
        {
            _meter.Dispose();
        }
        finally
        {
            _graphics?.Dispose();
        }
    }

    /// <summary>What AMD's driver gives for the processor's graphics now; null while its library has nothing to give. Opened
    /// here only for a meter that came to be supported after the set was built.</summary>
    private double? Graphics()
    {
        _graphics ??= new AmdConnection(_open, _clock);
        if (_graphics.Gpu is null) return null;
        var reading = _graphics.Read();
        return reading.Lost ? null : reading.Watts;
    }

    /// <summary>True on an AMD processor, as Windows records the first processor's maker.</summary>
    private static bool IsAmdProcessor()
    {
        try
        {
            using var processor = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return processor?.GetValue("VendorIdentifier") is string vendor && vendor.Equals("AuthenticAMD", StringComparison.Ordinal);
        }
        catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}
