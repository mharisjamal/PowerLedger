namespace PowerLedger.Sensors;

/// <summary>
/// The processor's load, 0 to 1, for the power model's load fallback, its idle test and the Apps page's quiet test. Where
/// Windows keeps <see cref="ProcessorUtility">% Processor Utility</see> the load is that: busy time weighted by the clock the
/// processor ran at, so a processor busy at a low clock counts for the little it draws (research 7). Where Windows does not,
/// and on any tick it gives nothing for, the load is the busy share of time from the system time counters, which every
/// machine has, including those where the energy meter reports nothing; that is what makes the load fallback in the power
/// model possible. Each figure covers the one tick it is for.
/// </summary>
public sealed class CpuLoadSource : ISensorSource
{
    private readonly Func<Win32.SystemTimes?> _read;
    private readonly IUtilityCounter? _utility;
    private Win32.SystemTimes? _previous;
    private AverageCount? _previousUtility;

    public CpuLoadSource() : this(Win32.ReadSystemTimes, ProcessorUtility.Open()) { }

    /// <summary>Test seam: any source of system times, and any utility counter or none.</summary>
    internal CpuLoadSource(Func<Win32.SystemTimes?> read, IUtilityCounter? utility = null)
    {
        _read = read;
        _utility = utility;
        Supported = true;
    }

    public string Name => "cpu-load";

    public bool Supported { get; }

    public string? Unavailable => null;

    public void Contribute(SampleDraft draft)
    {
        var byTime = TimeLoad();
        if ((UtilityLoad() ?? byTime) is { } load) draft.CpuLoad = load;
    }

    public void Dispose() => _utility?.Dispose();

    /// <summary>The busy share of time since the last tick; null on the first, which has no delta to work with.</summary>
    private double? TimeLoad()
    {
        if (_read() is not { } now) return null;
        var before = _previous;
        _previous = now;
        if (before is not { } then) return null;

        // Kernel time already includes idle time, so busy plus idle is kernel plus user.
        var total = now.Kernel - then.Kernel + (now.User - then.User);
        var idle = now.Idle - then.Idle;
        return total == 0 ? 0 : Math.Clamp(1.0 - (double)idle / total, 0, 1);
    }

    /// <summary>The utility since the last tick; null where there is no counter, on a tick it gave nothing for, and on the
    /// tick after, which starts its interval again. A counter that throws costs this figure and nothing else.</summary>
    private double? UtilityLoad()
    {
        if (_utility is null) return null;
        AverageCount? now;
        try
        {
            now = _utility.Read();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            now = null;
        }

        var before = _previousUtility;
        _previousUtility = now;
        return before is { } then && now is { } current ? ProcessorUtility.Load(then, current) : null;
    }
}
