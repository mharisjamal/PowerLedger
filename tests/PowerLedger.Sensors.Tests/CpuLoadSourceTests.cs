using PowerLedger.Sensors;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

/// <summary>
/// The processor load the model uses: Windows' % Processor Utility, busy time weighted by the clock the processor actually
/// ran at, where Windows keeps it, and the busy share of time where it does not (research 7).
/// </summary>
public class CpuLoadSourceTests
{
    [Fact]
    public void The_load_is_the_processor_utility_where_windows_keeps_it()
    {
        // Three quarters busy by time, at a clock so low that the work done comes to a fifth of the nominal clock's.
        using var utility = new FakeUtility((1_000_000, 50_000), (1_000_000 + 1_250_000, 50_000 + 62_500));
        var source = Source(ticks: 2, utility);

        var first = new SampleDraft();
        source.Contribute(first);
        first.CpuLoad.ShouldBe(0);                                      // the first tick only primes the counters

        var second = new SampleDraft();
        source.Contribute(second);
        second.CpuLoad.ShouldBe(0.20, 1e-9);                            // 1,250,000 over 62,500 is 20 %
    }

    [Fact]
    public void A_processor_above_its_nominal_clock_counts_as_fully_loaded_and_never_more()
    {
        // Busy all the time at one and a half times the nominal clock is 150 %, which Task Manager shows as 100 % too.
        using var utility = new FakeUtility((0, 0), (150 * 1000, 1000));
        var source = Source(ticks: 2, utility);
        source.Contribute(new SampleDraft());

        var draft = new SampleDraft();
        source.Contribute(draft);
        draft.CpuLoad.ShouldBe(1);
    }

    [Fact]
    public void Without_the_utility_counter_the_load_is_the_busy_share_of_time()
    {
        var source = Source(ticks: 2, utility: null);
        source.Contribute(new SampleDraft());

        var draft = new SampleDraft();
        source.Contribute(draft);
        draft.CpuLoad.ShouldBe(0.75, 1e-9);
    }

    [Fact]
    public void A_tick_the_utility_counter_misses_takes_the_time_load_and_the_next_tick_its_own_interval_again()
    {
        // Each figure covers the one tick it is for: a missed read starts the utility's interval again rather than
        // spreading the next figure over two ticks.
        using var utility = new FakeUtility((0, 0), (2000, 100), null, (5000, 200), (9000, 300));
        var source = Source(ticks: 5, utility);
        source.Contribute(new SampleDraft());

        var loads = Loads(source, ticks: 4);

        loads[0].ShouldBe(0.20, 1e-9);
        loads[1].ShouldBe(0.75, 1e-9);                                   // missed: the busy share of time
        loads[2].ShouldBe(0.75, 1e-9);                                   // primed again, so no interval of its own yet
        loads[3].ShouldBe(0.40, 1e-9);
    }

    [Fact]
    public void A_utility_counter_that_went_backwards_or_stood_still_gives_the_time_load_for_that_tick()
    {
        using var utility = new FakeUtility((5000, 100), (1000, 200), (1000, 200), (4000, 300));
        var source = Source(ticks: 4, utility);
        source.Contribute(new SampleDraft());

        var loads = Loads(source, ticks: 3);

        loads[0].ShouldBe(0.75, 1e-9);                                   // went backwards: counted again from here
        loads[1].ShouldBe(0.75, 1e-9);                                   // no time passed by its base
        loads[2].ShouldBe(0.30, 1e-9);
    }

    [Fact]
    public void A_base_that_wrapped_past_32_bits_still_gives_the_load()
    {
        // Windows keeps the utility's base in 32 bits, and at the rate the development laptop's grows it wraps about every
        // two hours.
        using var utility = new FakeUtility((10_000_000, (1L << 32) - 300), (10_000_000 + 50_000, 700));
        var source = Source(ticks: 2, utility);
        source.Contribute(new SampleDraft());

        var draft = new SampleDraft();
        source.Contribute(draft);
        draft.CpuLoad.ShouldBe(0.50, 1e-9);                              // 50,000 over 1,000 is 50 %
    }

    [Fact]
    public void The_wrap_the_development_laptop_logged_gives_the_load_of_that_second()
    {
        // Logged one second apart through PDH at 02:34:29 and 02:34:30 on 2026-10-18: the base went from 4,294,858,440 past
        // 2^32 to 524,553, a gain of 633,409, which is the 630,000 or so it gains every second. Taken as it stands the gain
        // is negative and the load nonsense.
        var load = ProcessorUtility.Load(new AverageCount(2_155_396_603_315, 4_294_858_440), new AverageCount(2_155_417_726_785, 524_553));
        load.ShouldNotBeNull().ShouldBe(21_123_470.0 / 633_409 / 100, 1e-12);
    }

    [Fact]
    public void A_utility_counter_that_throws_costs_only_its_own_figure()
    {
        using var utility = new FakeUtility((0, 0), (2000, 100)) { Throws = true };
        var source = Source(ticks: 2, utility);
        source.Contribute(new SampleDraft());

        var draft = new SampleDraft();
        source.Contribute(draft);
        draft.CpuLoad.ShouldBe(0.75, 1e-9);
    }

    [Fact]
    public void The_utility_counter_is_let_go_with_the_source()
    {
        var utility = new FakeUtility();
        new CpuLoadSource(() => null, utility).Dispose();
        utility.Disposed.ShouldBeTrue();
    }

    [Theory]
    [InlineData(0L, 0L, 1000L, 100L, 0.10)]
    [InlineData(0L, 0L, 0L, 100L, 0.0)]
    [InlineData(0L, 4_294_967_000L, 6000L, 4L, 0.20)]                   // the base wrapped: 296 and 4 more is 300
    public void The_utility_is_the_counts_gain_over_the_bases_gain_in_percent(long value0, long base0, long value1, long base1, double load)
        => ProcessorUtility.Load(new AverageCount(value0, base0), new AverageCount(value1, base1)).ShouldNotBeNull().ShouldBe(load, 1e-9);

    [Theory]
    [InlineData(100L, 50L, 100L, 50L)]                                  // no time passed by the base
    [InlineData(100L, 50L, 50L, 60L)]                                   // the count went backwards
    [InlineData(100L, 5_000_000_000L, 200L, 4_000_000_000L)]            // a base past 32 bits that went backwards
    public void A_utility_with_no_interval_to_divide_by_is_none(long value0, long base0, long value1, long base1)
        => ProcessorUtility.Load(new AverageCount(value0, base0), new AverageCount(value1, base1)).ShouldBeNull();

    /// <summary>A source over a utility counter, with time three quarters busy on every tick: busy 300 of every 400 units.</summary>
    private static CpuLoadSource Source(int ticks, IUtilityCounter? utility)
    {
        var times = new Queue<Win32.SystemTimes?>();
        for (ulong tick = 0; tick < (ulong)ticks; tick++) times.Enqueue(new Win32.SystemTimes(Idle: 1000 + (tick * 100), Kernel: 2000 + (tick * 400), User: 0));
        return new CpuLoadSource(() => times.Dequeue(), utility);
    }

    private static List<double> Loads(CpuLoadSource source, int ticks)
    {
        var loads = new List<double>();
        for (var tick = 0; tick < ticks; tick++)
        {
            var draft = new SampleDraft();
            source.Contribute(draft);
            loads.Add(draft.CpuLoad);
        }
        return loads;
    }

    /// <summary>A utility counter the test drives: each read gives the next running count and base, or nothing.</summary>
    private sealed class FakeUtility(params (long Value, long Base)?[] reads) : IUtilityCounter
    {
        private readonly Queue<(long Value, long Base)?> _reads = new(reads);

        public bool Throws { get; init; }

        public bool Disposed { get; private set; }

        public AverageCount? Read()
        {
            if (Throws) throw new InvalidOperationException("PDH would not answer");
            return _reads.TryDequeue(out var read) && read is { } pair ? new AverageCount(pair.Value, pair.Base) : null;
        }

        public void Dispose() => Disposed = true;
    }
}
