using PowerLedger.Contracts;
using PowerLedger.Sensors;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

/// <summary>
/// The energy meter on an AMD processor, its package rail checked against what AMD's driver gives for the processor's own
/// graphics: the meter's figures pass through while the check trusts them, and are set aside, with the reason in status,
/// while it does not (research 13).
/// </summary>
public class AmdCheckedMeterTests
{
    private TimeSpan _now = TimeSpan.FromSeconds(30);
    private bool _started;

    [Fact]
    public void On_a_processor_other_than_amds_the_meter_is_used_as_it_is()
    {
        var meter = new FakeMeter();

        AmdCheckedMeter.Around(meter, note: null, amdProcessor: static () => false).ShouldBeSameAs(meter);
        AmdCheckedMeter.Around(meter, note: null, amdProcessor: static () => true).ShouldBeOfType<AmdCheckedMeter>();
    }

    [Fact]
    public void While_the_check_trusts_the_rail_the_meters_figures_pass_through()
    {
        var graphics = new FakeGraphics(20);
        using var source = Checked(new FakeMeter { PackageW = 19, GraphicsW = 4 }, graphics);

        var draft = Ticks(source, minutes: 6);

        draft.CpuPackageW.ShouldBe(19);
        draft.IGpuW.ShouldBe(4);
        source.Unavailable.ShouldBeNull();
    }

    [Fact]
    public void A_rail_that_reads_well_under_amds_figure_leaves_the_processor_to_the_model_and_says_why()
    {
        var said = new List<string>();
        var meter = new FakeMeter { PackageW = 10, GraphicsW = 3 };
        using var source = Checked(meter, new FakeGraphics(20), said.Add);

        var draft = Ticks(source, minutes: 5);

        draft.CpuPackageW.ShouldBeNull();
        draft.IGpuW.ShouldBeNull();
        draft.PlatformW.ShouldBe(meter.PlatformW);                  // the platform rail has its own check, against the battery
        source.Unavailable.ShouldBe("the processor package rail read 0.50 times what AMD's driver gives for the processor, so the processor is worked out from its load");
        said.ShouldHaveSingleItem().ShouldStartWith("The processor package rail read 0.50 times");
    }

    [Fact]
    public void The_meters_own_reason_comes_first_in_status()
    {
        using var source = Checked(new FakeMeter { PackageW = 10, Reason = "the platform rail is set aside" }, new FakeGraphics(20));
        Ticks(source, minutes: 5);

        source.Unavailable.ShouldBe("the platform rail is set aside");
    }

    [Fact]
    public void Amds_library_is_opened_with_the_meter_as_the_set_is_built_and_read_only_while_there_is_a_package_figure()
    {
        // Building a set has a longer allowance than a read, so the library is opened then, as the discrete card's is.
        var opened = 0;
        var graphics = new FakeGraphics(20);
        var meter = new FakeMeter { PackageW = null };
        using var source = new AmdCheckedMeter(meter, new AmdPackageCheck(), () =>
        {
            opened++;
            return new AmdOpening(AmdLibrary.Reading, graphics, null);
        }, () => _now, note: null);
        opened.ShouldBe(1);

        Ticks(source, minutes: 1);
        graphics.Reads.ShouldBe(0);

        meter.PackageW = 15;
        Ticks(source, minutes: 1);
        opened.ShouldBe(1);
        graphics.Reads.ShouldBe(60);
    }

    [Fact]
    public void Where_there_is_no_meter_to_check_amds_library_is_never_opened()
    {
        var opened = 0;
        using var source = new AmdCheckedMeter(new FakeMeter { Supported = false }, new AmdPackageCheck(), () =>
        {
            opened++;
            return new AmdOpening(AmdLibrary.Reading, new FakeGraphics(20), null);
        }, () => _now, note: null);

        Ticks(source, minutes: 1);
        opened.ShouldBe(0);
    }

    [Fact]
    public void A_library_that_throws_or_is_lost_costs_the_check_and_nothing_else()
    {
        var graphics = new FakeGraphics(20) { Throws = true };
        using var source = Checked(new FakeMeter { PackageW = 10 }, graphics);

        var draft = Ticks(source, minutes: 6);

        draft.CpuPackageW.ShouldBe(10);
        source.Unavailable.ShouldBeNull();
        graphics.Disposals.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void A_machine_whose_driver_has_no_processor_graphics_keeps_the_rail_and_is_not_asked_again()
    {
        var opened = 0;
        using var source = new AmdCheckedMeter(new FakeMeter { PackageW = 10 }, new AmdPackageCheck(), () =>
        {
            opened++;
            return new AmdOpening(AmdLibrary.NoSuchGpu, null, "no AMD processor graphics");
        }, () => _now, note: null);

        var draft = Ticks(source, minutes: 6);

        draft.CpuPackageW.ShouldBe(10);
        source.Unavailable.ShouldBeNull();
        opened.ShouldBe(1);
    }

    [Fact]
    public void The_name_support_and_disposal_are_the_meters_and_the_library_is_let_go_with_it()
    {
        var meter = new FakeMeter { PackageW = 10, Supported = false };
        var graphics = new FakeGraphics(20);
        var source = Checked(meter, graphics);
        source.Name.ShouldBe("energy-meter");
        source.Supported.ShouldBeFalse();

        meter.Supported = true;
        Ticks(source, minutes: 1);
        source.Dispose();

        meter.Disposed.ShouldBeTrue();
        graphics.Disposals.ShouldBe(1);
    }

    [Fact]
    public void The_meters_own_failure_is_the_meters()
    {
        using var source = Checked(new FakeMeter { Throws = true }, new FakeGraphics(20));
        Should.Throw<InvalidOperationException>(() => source.Contribute(new SampleDraft()));
    }

    [Fact]
    public void Adlx_opened_on_the_processor_graphics_reads_them_and_passes_over_a_card_beside_them()
    {
        using var adlx = new FakeAdlx(
            new FakeAdlxGpu { Type = 2, MeasuresBoard = true, BoardWatts = 210 },
            new FakeAdlxGpu { Type = 1, MeasuresChip = true, ChipWatts = 18.5 });

        var gpu = Adlx.Open(adlx.Library, AmdGraphics.Processor).Gpu.ShouldNotBeNull();
        gpu.Read().Watts.ShouldBe(18.5);
        gpu.Dispose();
        adlx.OutstandingInterfaces.ShouldBe(0);
    }

    [Fact]
    public void Adlx_on_a_machine_without_processor_graphics_says_so_and_holds_nothing()
    {
        using var adlx = new FakeAdlx(new FakeAdlxGpu { Type = 2, MeasuresBoard = true });

        var opening = Adlx.Open(adlx.Library, AmdGraphics.Processor);
        opening.State.ShouldBe(AmdLibrary.NoSuchGpu);
        opening.Reason.ShouldBe("no AMD processor graphics");
        adlx.OutstandingInterfaces.ShouldBe(0);
        adlx.Stops.ShouldBe(1);
    }

    [Fact]
    public void Adl_opened_on_the_processor_graphics_reads_the_processors_own_figure_first()
    {
        // ADL_ASIC_INTEGRATED and ADL_ASIC_FUSION, as an APU's graphics report themselves, beside a discrete card.
        using var adl = new FakeAdl(
            new FakeAdlAdapter { Index = 4, BoardWatts = 150 },
            new FakeAdlAdapter { Index = 7, AsicTypes = (1 << 1) | (1 << 5), ApuWatts = 23, ChipWatts = 9 });

        var opening = Adl.Open(adl.Library, AmdGraphics.Processor);
        using var gpu = opening.Gpu.ShouldNotBeNull();
        var reading = gpu.Read();
        reading.Watts.ShouldBe(23);
        reading.Scope.ShouldBe(GpuPowerScope.Package);
    }

    [Fact]
    public void Adl_takes_the_graphics_chip_figure_where_the_processor_gives_none_of_its_own()
    {
        using var adl = new FakeAdl(new FakeAdlAdapter { AsicTypes = 1 << 1, ChipWatts = 14 });

        using var gpu = Adl.Open(adl.Library, AmdGraphics.Processor).Gpu.ShouldNotBeNull();
        gpu.Read().Watts.ShouldBe(14);
    }

    private AmdCheckedMeter Checked(FakeMeter meter, FakeGraphics graphics, Action<string>? note = null)
        => new(meter, new AmdPackageCheck(), () => new AmdOpening(AmdLibrary.Reading, graphics, null), () => _now, note);

    /// <summary>Whole minutes of one-second ticks after the tick before them; the last tick's draft. A source's first tick
    /// only starts its clock.</summary>
    private SampleDraft Ticks(ISensorSource source, int minutes)
    {
        var draft = new SampleDraft();
        var ticks = minutes * 60 + (_started ? 0 : 1);
        for (var tick = 0; tick < ticks; tick++)
        {
            _now += TimeSpan.FromSeconds(1);
            draft = new SampleDraft();
            if (!source.Supported) continue;
            source.Contribute(draft);
            _started = true;
        }
        return draft;
    }

    /// <summary>An energy meter the test drives.</summary>
    private sealed class FakeMeter : ISensorSource
    {
        public double? PackageW { get; set; }

        public double? GraphicsW { get; set; }

        public double? PlatformW { get; set; } = 31;

        public bool Throws { get; set; }

        public string? Reason { get; set; }

        public bool Disposed { get; private set; }

        public string Name => "energy-meter";

        public bool Supported { get; set; } = true;

        public string? Unavailable => Reason;

        public void Contribute(SampleDraft draft)
        {
            if (Throws) throw new InvalidOperationException("the meter would not answer");
            draft.CpuPackageW = PackageW;
            draft.IGpuW = GraphicsW;
            draft.PlatformW = PlatformW;
        }

        public void Dispose() => Disposed = true;
    }

    /// <summary>The processor's graphics as AMD's library reads them.</summary>
    private sealed class FakeGraphics(double? watts) : IAmdGpu
    {
        public bool Throws { get; set; }

        public int Reads { get; private set; }

        public int Disposals { get; private set; }

        public string? DeviceId => null;

        public AmdReading Read()
        {
            Reads++;
            if (Throws) throw new InvalidOperationException("the library fell over");
            return new AmdReading(watts, GpuPowerScope.Package, Lost: false);
        }

        public void Dispose() => Disposals++;
    }
}
