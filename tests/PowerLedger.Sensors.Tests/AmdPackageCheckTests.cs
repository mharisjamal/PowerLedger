using PowerLedger.Sensors;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

/// <summary>
/// On an AMD processor, the energy meter's package rail checked against what AMD's own driver gives for the processor
/// (research 13). The package holds the processor's graphics, so it can never rightly read much less than the driver's figure
/// for them, whether that figure is the whole processor's or the graphics' alone.
/// </summary>
public class AmdPackageCheckTests
{
    private readonly AmdPackageCheck _check = new();
    private readonly List<string> _said = [];

    [Fact]
    public void A_rail_that_reads_what_amds_driver_gives_is_trusted_and_says_so_once()
    {
        Minutes(5, package: 20, amd: 20);

        _check.Trusted.ShouldBeTrue();
        _check.Status.ShouldBeNull();
        _said.ShouldHaveSingleItem().ShouldBe(
            "The processor package rail read 1.00 times what AMD's driver gives for the processor over 5 minutes, at least 0.8, so it is read as the processor's watts");

        Minutes(5, package: 20, amd: 20);
        _said.Count.ShouldBe(1);
    }

    [Fact]
    public void A_rail_that_reads_half_of_what_amds_driver_gives_is_set_aside_with_one_line()
    {
        // Raven Ridge's power registers were found reporting half the processor's draw, 7 W of 14 W.
        Minutes(5, package: 10, amd: 20);

        _check.Trusted.ShouldBeFalse();
        _check.Status.ShouldBe("the processor package rail read 0.50 times what AMD's driver gives for the processor, so the processor is worked out from its load");
        _said.ShouldHaveSingleItem().ShouldBe(
            "The processor package rail read 0.50 times what AMD's driver gives for the processor over 5 minutes, under 0.8, so the processor is worked out from its load until they agree again");
    }

    [Fact]
    public void Until_five_minutes_have_both_figures_the_rail_is_trusted()
    {
        Minutes(4, package: 10, amd: 20);

        _check.Trusted.ShouldBeTrue();
        _said.ShouldBeEmpty();
    }

    [Fact]
    public void A_rail_that_reads_more_than_amds_figure_is_trusted_since_that_figure_may_be_the_graphics_alone()
    {
        Minutes(5, package: 30, amd: 10);

        _check.Trusted.ShouldBeTrue();
        _said.ShouldHaveSingleItem().ShouldContain("3.00 times");
    }

    [Fact]
    public void Minutes_in_which_amds_figure_is_under_five_watts_are_left_out()
    {
        // ADL gives whole watts, so at a few watts its rounding alone could put the rail well under it.
        Minutes(10, package: 1, amd: 3);

        _check.Trusted.ShouldBeTrue();
        _said.ShouldBeEmpty();
    }

    [Fact]
    public void A_rail_set_aside_is_trusted_again_once_it_agrees_and_each_change_is_said()
    {
        Minutes(5, package: 10, amd: 20);
        _check.Trusted.ShouldBeFalse();

        // The last ten minutes are what count, so the disagreeing ones have to be outweighed first.
        Minutes(5, package: 20, amd: 20);
        _check.Trusted.ShouldBeFalse();
        Minutes(5, package: 20, amd: 20);

        _check.Trusted.ShouldBeTrue();
        _check.Status.ShouldBeNull();
        _said.Count.ShouldBe(2);
        _said[1].ShouldContain("at least 0.8, so it is read as the processor's watts");
    }

    [Fact]
    public void A_gap_such_as_a_sleep_starts_the_minute_again()
    {
        Minutes(4, package: 10, amd: 20);
        Seconds(30, package: 10, amd: 20);
        Say(_check.Observe(10, 20, AmdPackageCheck.LongestTickSeconds + 1));
        Seconds(30, package: 10, amd: 20);

        // Two half minutes either side of a gap are not one minute.
        _check.Trusted.ShouldBeTrue();

        Seconds(30, package: 10, amd: 20);
        _check.Trusted.ShouldBeFalse();
    }

    [Theory]
    [InlineData(null, 20.0)]
    [InlineData(10.0, null)]
    [InlineData(double.NaN, 20.0)]
    [InlineData(-1.0, 20.0)]
    [InlineData(10.0, double.PositiveInfinity)]
    [InlineData(10.0, 500.0)]                       // past the most any processor reads
    public void Ticks_without_both_figures_or_with_figures_no_processor_reads_are_left_out(double? package, double? amd)
    {
        Minutes(5, package, amd);

        _check.Trusted.ShouldBeTrue();
        _said.ShouldBeEmpty();
    }

    [Fact]
    public void A_tick_with_no_time_counts_for_nothing()
    {
        for (var tick = 0; tick < 1000; tick++) Say(_check.Observe(10, 20, 0));

        _check.Trusted.ShouldBeTrue();
        _said.ShouldBeEmpty();
    }

    private void Minutes(int minutes, double? package, double? amd) => Seconds(minutes * 60, package, amd);

    private void Seconds(int seconds, double? package, double? amd)
    {
        for (var tick = 0; tick < seconds; tick++) Say(_check.Observe(package, amd, 1));
    }

    private void Say(string? line)
    {
        if (line is not null) _said.Add(line);
    }
}
