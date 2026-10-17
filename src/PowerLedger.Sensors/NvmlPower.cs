namespace PowerLedger.Sensors;

/// <summary>The NVML calls PowerLedger makes of one open GPU, so a test can stand in for the driver. Each answers NVML's
/// own result code.</summary>
internal interface INvmlDevice
{
    /// <summary>nvmlDeviceGetTotalEnergyConsumption: millijoules since the driver loaded, Volta and newer. May throw
    /// <see cref="EntryPointNotFoundException"/> on a driver too old to have it.</summary>
    int TotalEnergy(out ulong millijoules);

    /// <summary>nvmlDeviceGetPowerUsage: milliwatts, on Ampere and newer an average over the last second.</summary>
    int PowerUsage(out uint milliwatts);

    /// <summary>nvmlDeviceGetUtilizationRates: the GPU's busy percent.</summary>
    int Utilisation(out uint gpuPercent);

    /// <summary>nvmlDeviceGetEnforcedPowerLimit: milliwatts, the least of every limit the driver holds the card to. May throw
    /// <see cref="EntryPointNotFoundException"/> on a driver too old to have it.</summary>
    int EnforcedPowerLimit(out uint milliwatts);
}

/// <summary>
/// One NVIDIA GPU's watts and load. On Volta and newer the card keeps a monotonic energy counter
/// (<c>nvmlDeviceGetTotalEnergyConsumption</c>, millijoules since the driver loaded), and the watts are the energy it gained
/// since the previous read over the time between the reads, so every figure is exact over its tick, as the CPU's energy meter
/// is, rather than NVML's own one-second average of its choosing. The power figure (<c>nvmlDeviceGetPowerUsage</c>) is kept
/// for every read the counter can't answer: the first, which has no interval yet; one after the counter went backwards,
/// which a driver restart or a wrap does and which starts the next interval; one after a gap longer than
/// <see cref="LongestInterval"/>, as while Windows had the card switched off and it was not asked; one too soon after the
/// last for the counter to have moved; one the counter declined; and every read of a card older than Volta, whose counter
/// is not supported and is not asked again.
/// The card's enforced power limit (<c>nvmlDeviceGetEnforcedPowerLimit</c>, research 8) bounds both: a figure more than
/// <see cref="CeilingMargin"/> times over it is no reading of the card, as an RTX 5000 Ada laptop GPU reading 588 W while
/// suspended is not, so a counter's figure over it gives way to the power figure and a power figure over it to the card's
/// load. A limit is asked for on every read, since a laptop's card is held to less on battery and an owner may lower it; one
/// the driver declines once leaves the last standing, and a card with none to give is not asked again. Only a limit a
/// discrete card could have counts (<see cref="LowestLimitW"/> to <see cref="HighestLimitW"/>): the development laptop's
/// MX330, which has no power management, answers 5001 W. Each card has its own; single-threaded, as the sampling loop owns it.
/// </summary>
internal sealed class NvmlPower
{
    private const int Success = 0;
    private const int Uninitialized = 1;
    private const int NotSupported = 3;
    private const int DriverNotLoaded = 9;
    private const int GpuIsLost = 15;

    /// <summary>Past this, the energy since the previous read is spread over more than one tick, so the interval restarts.</summary>
    public static readonly TimeSpan LongestInterval = TimeSpan.FromSeconds(10);

    /// <summary>Below this the counter, which the driver updates a few times a second, may not have moved yet.</summary>
    public static readonly TimeSpan ShortestInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>How far over its limit a card's figure may be and still be believed. The driver holds the card to its limit
    /// over time, not within every interval a figure covers, and a counter read over a short interval can catch more than
    /// that interval's share of the driver's updates.</summary>
    public const double CeilingMargin = 1.25;

    /// <summary>No discrete card runs on less, so a smaller limit is not one.</summary>
    public const double LowestLimitW = 5;

    /// <summary>The most any card may read (the validator's <see cref="ValidatorOptions.GpuMaxW"/>), so a larger limit is
    /// not one either.</summary>
    public const double HighestLimitW = 700;

    private readonly INvmlDevice _device;
    private readonly Func<TimeSpan> _clock;
    private bool _counter = true;
    private bool _askLimit = true;
    private double? _limit;
    private (ulong Millijoules, TimeSpan At)? _previous;

    public NvmlPower(INvmlDevice device, Func<TimeSpan> clock)
    {
        _device = device;
        _clock = clock;
    }

    /// <summary>The card's watts, load and enforced limit; each is null when the card won't say, and the watts when they are
    /// past the limit. Throws when the GPU or its driver has gone.</summary>
    public GpuReading Read()
    {
        var limit = Limit();
        var ceiling = limit * CeilingMargin;
        var watts = Within(CounterWatts(), ceiling);
        var exact = watts is not null;
        if (watts is null)
        {
            var powerResult = _device.PowerUsage(out var milliwatts);
            ThrowIfBroken(powerResult);
            watts = Within(powerResult == Success ? milliwatts / 1000.0 : null, ceiling);
        }

        var loadResult = _device.Utilisation(out var busy);
        ThrowIfBroken(loadResult);
        return new GpuReading(true, watts, loadResult == Success ? busy / 100.0 : null, exact, limit);
    }

    /// <summary>The figure, or null when it is past the card's ceiling; any figure where the card has no limit.</summary>
    private static double? Within(double? watts, double? ceiling) => watts > ceiling ? null : watts;

    /// <summary>The card's enforced limit in watts, or null where it has none a discrete card could have.</summary>
    private double? Limit()
    {
        if (!_askLimit) return null;

        int result;
        uint milliwatts;
        try
        {
            result = _device.EnforcedPowerLimit(out milliwatts);
        }
        catch (EntryPointNotFoundException)
        {
            _askLimit = false;
            return _limit = null;
        }
        ThrowIfBroken(result);
        if (result == NotSupported)
        {
            _askLimit = false;
            return _limit = null;
        }
        if (result != Success) return _limit;

        var watts = milliwatts / 1000.0;
        return _limit = watts is >= LowestLimitW and <= HighestLimitW ? watts : null;
    }

    /// <summary>The energy counter's watts since the previous read, or null when it can't give them this time.</summary>
    private double? CounterWatts()
    {
        if (!_counter) return null;

        int result;
        ulong millijoules;
        try
        {
            result = _device.TotalEnergy(out millijoules);
        }
        catch (EntryPointNotFoundException)
        {
            _counter = false;
            return null;
        }
        ThrowIfBroken(result);
        if (result == NotSupported)
        {
            _counter = false;
            return null;
        }
        if (result != Success)
        {
            _previous = null;
            return null;
        }

        var now = _clock();
        if (_previous is not { } before || millijoules < before.Millijoules || now - before.At > LongestInterval || now <= before.At)
        {
            _previous = (millijoules, now);
            return null;
        }
        if (now - before.At < ShortestInterval) return null;

        _previous = (millijoules, now);
        return (millijoules - before.Millijoules) / 1000.0 / (now - before.At).TotalSeconds;
    }

    /// <summary>A lost GPU, an unloaded driver or a torn-down library is a broken source, not a missing reading:
    /// throwing lets the sampler back off and show it in status instead of charging a phantom load forever.</summary>
    private static void ThrowIfBroken(int result)
    {
        if (result is Uninitialized or DriverNotLoaded or GpuIsLost)
        {
            throw new InvalidOperationException($"NVML error {result}: the GPU or its driver is no longer available");
        }
    }
}
