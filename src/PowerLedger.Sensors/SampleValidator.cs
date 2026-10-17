using PowerLedger.Core;

namespace PowerLedger.Sensors;

/// <summary>
/// Spec §4: sits between the sampler and the model and marks rather than throws. Out-of-range values are dropped,
/// a single-tick spike is replaced with the last good reading, and a second high reading in a row is accepted as a
/// real change of level rather than rejected forever. The seconds after an AC change are flagged so the calibration
/// learner skips them while the quality label switches at once.
/// CPU watts come from the energy meter as averages of real energy over the tick, so they are range-checked but never
/// spike-filtered: a jump from idle to turbo is a fact, not a glitch. So are a graphics card's watts read from its own
/// energy counter (<see cref="GpuCard.Exact"/>). The watts a UPS or a power supply reports are
/// treated the same way, and are the readings a ceiling matters most for, since the model takes one of them as the whole
/// machine's total. The spike test's window is a span of time, not a count of readings, so it means the same whether the
/// loop reads every second or every five (perf review §4), and readings from before a sleep drop out of it on their own.
/// Single-threaded: the sampling loop owns it.
/// </summary>
public sealed class SampleValidator
{
    private readonly ValidatorOptions _options;
    private readonly Channel _cpu;
    private readonly Channel _gpu;
    private readonly Dictionary<string, Channel> _cards = new(StringComparer.Ordinal);
    private readonly Channel _battery;

    private bool? _lastOnBattery;
    private DateTimeOffset _transitionAt = DateTimeOffset.MinValue;

    /// <summary>The fewest readings the spike test compares against: a median of one or two says nothing.</summary>
    private const int FewestToCompare = 3;

    private readonly TimeSpan _window;

    public SampleValidator(ValidatorOptions? options = null)
    {
        _options = options ?? new ValidatorOptions();
        _window = TimeSpan.FromSeconds(_options.MedianWindow);
        _cpu = new Channel(_window);
        _gpu = new Channel(_window);
        _battery = new Channel(_window);
    }

    /// <summary>How many ticks have been marked suspect since the service started (spec §4, shown in status).</summary>
    public int SuspectCount { get; private set; }

    public Sample Validate(Sample raw)
    {
        var suspect = false;

        if (_lastOnBattery is { } previous && previous != raw.OnBattery)
        {
            _transitionAt = raw.Timestamp;
            _battery.Reset();          // a discharge rate from before the last time on mains says nothing about now
        }
        _lastOnBattery = raw.OnBattery;
        var transition = (raw.Timestamp - _transitionAt).TotalSeconds < _options.TransitionSeconds;
        if (transition) suspect = true;

        var now = raw.Timestamp;
        var cpu = Check(raw.CpuPackageW, _options.CpuMaxW, _cpu, spikeFilter: false, now, ref suspect);
        var cards = raw.Gpus is { Count: > 0 } listed ? Cards(listed, now, ref suspect) : null;
        var gpu = cards is null ? Check(raw.DGpuW, _options.GpuMaxW, _gpu, spikeFilter: true, now, ref suspect) : null;
        var battery = Check(raw.BatteryRateW, _options.BatteryMaxW, _battery, spikeFilter: true, now, ref suspect);
        var igpu = InRange(raw.IGpuW, _options.CpuMaxW, ref suspect);

        // A UPS or a power supply gives the whole machine's draw, and the model takes it as the total, so a misread unit
        // exponent that turns 250 W into 25 kW would bank 6.94 Wh in one second as a measured, unsuspected reading. They
        // are range-checked like the rest and, like the CPU's, never spike-filtered: a jump from idle to load is a fact.
        var ups = InRange(raw.UpsOutputW, _options.UpsMaxW, ref suspect);
        var psu = InRange(raw.PsuOutputW, _options.PsuMaxW, ref suspect);
        var wall = InRange(raw.PsuWallW, _options.PsuMaxW, ref suspect);
        // A whole-platform rail is energy over the tick, exact like the CPU's, and becomes the total like a UPS's.
        var platform = InRange(raw.PlatformW, _options.PlatformMaxW, ref suspect);
        var meter = InRange(raw.SystemMeterW, _options.UpsMaxW, ref suspect);     // a machine's own meter, under a UPS's ceiling
        var plug = InRange(raw.PlugW, _options.UpsMaxW, ref suspect);             // a smart plug at the wall, likewise (Plan AG)

        var brightness = Fraction(raw.Brightness, ref suspect);
        var load = Fraction(raw.CpuLoad, ref suspect) ?? 0;
        var gpuLoad = cards is null ? Fraction(raw.DGpuLoad, ref suspect) : null;
        var gpuBusy = Fraction(raw.DGpuBusyLoad, ref suspect);

        if (suspect) SuspectCount++;
        var checkedSample = raw with
        {
            CpuPackageW = cpu,
            IGpuW = igpu,
            DGpuW = gpu,
            BatteryRateW = battery,
            Brightness = brightness,
            CpuLoad = load,
            DGpuLoad = gpuLoad,
            DGpuBusyLoad = gpuBusy,
            UpsOutputW = ups,
            PsuOutputW = psu,
            PsuWallW = wall,
            PlatformW = platform,
            SystemMeterW = meter,
            PlugW = plug,
            Suspect = suspect,
            AcTransition = transition,
        };
        if (cards is null) return checkedSample;

        // Each card is checked on its own, and the single figures are the checked cards' together again.
        var totals = GpuCard.Totals(cards);
        return checkedSample with
        {
            Gpus = cards, DGpuW = totals.Watts, DGpuLoad = totals.Load, DGpuPresent = totals.Present, DGpuScope = totals.Scope,
        };
    }

    /// <summary>Each card's watts range-checked and spike-filtered in a window of its own, and its load kept to 0..1. A card
    /// is followed by its place in the list and its name, which stay put from tick to tick.</summary>
    private List<GpuCard> Cards(IReadOnlyList<GpuCard> cards, DateTimeOffset now, ref bool suspect)
    {
        var checkedCards = new List<GpuCard>(cards.Count);
        for (var index = 0; index < cards.Count; index++)
        {
            var card = cards[index];
            var key = FormattableString.Invariant($"{index}:{card.Name}");
            if (!_cards.TryGetValue(key, out var channel))
            {
                channel = new Channel(_window);
                _cards[key] = channel;
            }
            checkedCards.Add(card with
            {
                Watts = Check(card.Watts, _options.GpuMaxW, channel, spikeFilter: !card.Exact, now, ref suspect),
                Load = Fraction(card.Load, ref suspect),
            });
        }
        return checkedCards;
    }

    private double? Check(double? value, double max, Channel channel, bool spikeFilter, DateTimeOffset now, ref bool suspect)
    {
        if (InRange(value, max, ref suspect) is not { } reading) return null;

        // The spike test engages only once the window has a whole span of readings behind it.
        channel.Age(now);
        var isSpike = spikeFilter
            && channel.Spans(now, FewestToCompare)
            && channel.Median is { } median && median > 0
            && reading >= median * _options.OutlierFactor;

        if (isSpike && channel.ConsecutiveSpikes == 0)
        {
            // One high reading is a spike: replace it, and keep it out of the window so the median stays honest.
            channel.ConsecutiveSpikes = 1;
            suspect = true;
            return channel.Last;
        }

        // A second high reading in a row is a real change of level, so the old median no longer applies.
        if (isSpike) channel.ClearWindow();

        channel.ConsecutiveSpikes = 0;
        channel.Add(now, reading);
        channel.Last = reading;
        return reading;
    }

    /// <summary>A watts reading: dropped when it is not a number, negative, or above the plausible ceiling.</summary>
    private static double? InRange(double? value, double max, ref bool suspect)
    {
        if (value is not { } reading) return null;
        if (double.IsFinite(reading) && reading >= 0 && reading <= max) return reading;
        suspect = true;
        return null;
    }

    /// <summary>A 0..1 reading: clamped when it is merely out of range, dropped when it is not a number.</summary>
    private static double? Fraction(double? value, ref bool suspect)
    {
        if (value is not { } reading) return null;
        if (!double.IsFinite(reading))
        {
            suspect = true;
            return null;
        }
        if (reading is < 0 or > 1)
        {
            suspect = true;
            return Math.Clamp(reading, 0, 1);
        }
        return reading;
    }

    /// <summary>One reading's recent values, over a span of time: the readings no older than the window, and when the run
    /// they belong to began. A run breaks when no reading came for a whole window, as across a sleep.</summary>
    private sealed class Channel(TimeSpan window)
    {
        private readonly Queue<(DateTimeOffset At, double Value)> _values = new();
        private double[] _scratch = new double[32];
        private DateTimeOffset? _since;
        private DateTimeOffset _newest;

        public double? Last { get; set; }

        public int ConsecutiveSpikes { get; set; }

        /// <summary>The median of the window's readings, or null while it has none.</summary>
        public double? Median
        {
            get
            {
                if (_values.Count == 0) return null;
                if (_scratch.Length < _values.Count) _scratch = new double[_values.Count * 2];
                var count = 0;
                foreach (var (_, value) in _values) _scratch[count++] = value;
                var span = _scratch.AsSpan(0, count);
                span.Sort();
                var middle = count / 2;
                return count % 2 == 1 ? span[middle] : (span[middle - 1] + span[middle]) / 2;
            }
        }

        /// <summary>Drops the readings older than the window before <paramref name="now"/>, and the whole run when even the
        /// newest is.</summary>
        public void Age(DateTimeOffset now)
        {
            if (_values.Count > 0 && now - _newest > window) ClearWindow();
            while (_values.TryPeek(out var oldest) && oldest.At < now - window) _values.Dequeue();
        }

        /// <summary>True once the run has gone on for the whole window and the window holds at least <paramref name="fewest"/>.</summary>
        public bool Spans(DateTimeOffset now, int fewest) => _since is { } since && now - since >= window && _values.Count >= fewest;

        public void Add(DateTimeOffset at, double value)
        {
            _since ??= at;
            _newest = at;
            _values.Enqueue((at, value));
        }

        /// <summary>Forgets the window and starts a new run; the last good reading stands.</summary>
        public void ClearWindow()
        {
            _values.Clear();
            _since = null;
        }

        public void Reset()
        {
            ClearWindow();
            Last = null;
            ConsecutiveSpikes = 0;
        }
    }
}
