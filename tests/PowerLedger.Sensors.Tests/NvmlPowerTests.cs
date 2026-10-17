using PowerLedger.Sensors;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

public class NvmlPowerTests
{
    private static (FakeNvmlDevice Device, FakeClock Clock, NvmlPower Power) Card(ulong energy = 5_000_000, uint milliwatts = 140_000)
    {
        var device = new FakeNvmlDevice { EnergyMillijoules = energy, PowerMilliwatts = milliwatts };
        var clock = new FakeClock();
        return (device, clock, new NvmlPower(device, clock.Read));
    }

    [Fact]
    public void The_energy_counter_gives_the_exact_average_between_two_reads()
    {
        var (device, clock, power) = Card();

        // The first read has no interval yet, so it takes the power figure.
        power.Read().PowerWatts.ShouldBe(140.0);

        // 150 J over one second is 150 W, whatever the power figure's own one-second average says.
        clock.Advance(1);
        device.EnergyMillijoules += 150_000;
        var reading = power.Read();
        reading.PowerWatts.ShouldNotBeNull().ShouldBe(150.0, 1e-9);
        reading.LoadFraction.ShouldBe(0.4);
        reading.Present.ShouldBeTrue();

        clock.Advance(2);
        device.EnergyMillijoules += 90_000;
        power.Read().PowerWatts.ShouldNotBeNull().ShouldBe(45.0, 1e-9);
    }

    [Fact]
    public void A_reading_says_whether_its_watts_are_the_energy_counters_exact_figure()
    {
        var (device, clock, power) = Card();
        power.Read().Exact.ShouldBeFalse();                                  // the power figure: no interval yet

        clock.Advance(1);
        device.EnergyMillijoules += 150_000;
        power.Read().Exact.ShouldBeTrue();

        clock.Advance(1);
        device.EnergyResult = FakeNvmlDevice.NotSupported;
        power.Read().Exact.ShouldBeFalse();
    }

    [Fact]
    public void A_card_before_volta_has_no_counter_and_keeps_the_power_figure_without_being_asked_again()
    {
        var (device, clock, power) = Card();
        device.EnergyResult = FakeNvmlDevice.NotSupported;

        power.Read().PowerWatts.ShouldBe(140.0);
        clock.Advance(1);
        device.PowerMilliwatts = 95_500;
        power.Read().PowerWatts.ShouldBe(95.5);
        device.EnergyCalls.ShouldBe(1);
    }

    [Fact]
    public void A_driver_too_old_for_the_call_keeps_the_power_figure()
    {
        var (device, clock, power) = Card();
        device.EnergyThrows = new EntryPointNotFoundException("nvmlDeviceGetTotalEnergyConsumption");

        power.Read().PowerWatts.ShouldBe(140.0);
        clock.Advance(1);
        power.Read().PowerWatts.ShouldBe(140.0);
        device.EnergyCalls.ShouldBe(1);
    }

    [Fact]
    public void A_counter_that_went_backwards_was_reset_and_starts_the_next_interval()
    {
        // The counter runs from the driver's load, so a driver restart or a wrap brings it back down.
        var (device, clock, power) = Card(energy: 9_000_000);
        power.Read();

        clock.Advance(1);
        device.EnergyMillijoules = 20_000;
        power.Read().PowerWatts.ShouldBe(140.0);

        clock.Advance(1);
        device.EnergyMillijoules = 20_000 + 60_000;
        power.Read().PowerWatts.ShouldNotBeNull().ShouldBe(60.0, 1e-9);
    }

    [Fact]
    public void A_counter_that_declined_once_takes_the_power_figure_and_starts_again()
    {
        var (device, clock, power) = Card();
        power.Read();

        clock.Advance(1);
        device.EnergyMillijoules += 150_000;
        device.EnergyResult = FakeNvmlDevice.Timeout;
        power.Read().PowerWatts.ShouldBe(140.0);

        // The interval restarts, so the energy across the declined read is never spread over the wrong time.
        device.EnergyResult = FakeNvmlDevice.Success;
        clock.Advance(1);
        device.EnergyMillijoules += 100_000;
        power.Read().PowerWatts.ShouldBe(140.0);

        clock.Advance(1);
        device.EnergyMillijoules += 100_000;
        power.Read().PowerWatts.ShouldNotBeNull().ShouldBe(100.0, 1e-9);
        device.EnergyCalls.ShouldBe(4);
    }

    [Fact]
    public void A_long_gap_as_while_windows_had_the_card_off_starts_the_next_interval()
    {
        // Averaged over a gap of many ticks, the energy would be charged to one tick at the gap's average.
        var (device, clock, power) = Card();
        power.Read();

        clock.Advance(NvmlPower.LongestInterval.TotalSeconds + 1);
        device.EnergyMillijoules += 400_000;
        power.Read().PowerWatts.ShouldBe(140.0);

        clock.Advance(1);
        device.EnergyMillijoules += 70_000;
        power.Read().PowerWatts.ShouldNotBeNull().ShouldBe(70.0, 1e-9);
    }

    [Fact]
    public void A_read_too_soon_after_the_last_keeps_the_interval_open_rather_than_dividing_by_almost_nothing()
    {
        var (device, clock, power) = Card();
        power.Read();

        clock.Advance(0.01);
        device.EnergyMillijoules += 3_000;
        power.Read().PowerWatts.ShouldBe(140.0);

        clock.Advance(0.99);
        device.EnergyMillijoules += 147_000;
        power.Read().PowerWatts.ShouldNotBeNull().ShouldBe(150.0, 1e-9);
    }

    [Fact]
    public void A_lost_gpu_or_an_unloaded_driver_is_a_broken_source_not_a_missing_reading()
    {
        var (device, _, power) = Card();
        device.EnergyResult = FakeNvmlDevice.GpuIsLost;
        Should.Throw<InvalidOperationException>(() => power.Read());

        var (other, _, second) = Card();
        other.EnergyResult = FakeNvmlDevice.NotSupported;
        other.PowerResult = FakeNvmlDevice.Uninitialized;
        Should.Throw<InvalidOperationException>(() => second.Read());
    }

    [Fact]
    public void A_card_that_measures_nothing_gives_no_watts_and_still_its_load()
    {
        var (device, _, power) = Card();
        device.EnergyResult = FakeNvmlDevice.NotSupported;
        device.PowerResult = FakeNvmlDevice.NotSupported;

        var reading = power.Read();
        reading.PowerWatts.ShouldBeNull();
        reading.LoadFraction.ShouldBe(0.4);

        device.LoadResult = FakeNvmlDevice.NotSupported;
        power.Read().LoadFraction.ShouldBeNull();
    }

    [Fact]
    public void Each_card_of_several_keeps_its_own_interval()
    {
        var clock = new FakeClock();
        var first = new FakeNvmlDevice { EnergyMillijoules = 1_000_000, PowerMilliwatts = 200_000 };
        var second = new FakeNvmlDevice { EnergyMillijoules = 50_000, PowerMilliwatts = 30_000 };
        var one = new NvmlPower(first, clock.Read);
        var two = new NvmlPower(second, clock.Read);
        one.Read();
        two.Read();

        clock.Advance(1);
        first.EnergyMillijoules += 250_000;
        second.EnergyMillijoules = 10;           // the second card's driver instance was reset; the first's is untouched
        one.Read().PowerWatts.ShouldNotBeNull().ShouldBe(250.0, 1e-9);
        two.Read().PowerWatts.ShouldBe(30.0);

        clock.Advance(1);
        first.EnergyMillijoules += 240_000;
        second.EnergyMillijoules += 25_000;
        one.Read().PowerWatts.ShouldNotBeNull().ShouldBe(240.0, 1e-9);
        two.Read().PowerWatts.ShouldNotBeNull().ShouldBe(25.0, 1e-9);
    }

    [Fact]
    public void Two_cards_read_from_their_counters_are_both_added_to_the_draft()
    {
        var clock = new FakeClock();
        var first = new FakeNvmlDevice { EnergyMillijoules = 1_000_000, PowerMilliwatts = 200_000 };
        var second = new FakeNvmlDevice { EnergyMillijoules = 50_000, PowerMilliwatts = 30_000 };
        var one = new NvmlPower(first, clock.Read);
        var two = new NvmlPower(second, clock.Read);
        var source = new NvidiaSource([
            new NvidiaCard("NVIDIA GeForce RTX 4090", 0x2684, null, one.Read, static () => false),
            new NvidiaCard("NVIDIA GeForce RTX 4070", 0x2786, null, two.Read, static () => false),
        ], present: true, unavailable: null, loadsEveryCard: true);
        source.Contribute(new SampleDraft());

        clock.Advance(1);
        first.EnergyMillijoules += 300_000;
        second.EnergyMillijoules += 120_000;
        var draft = new SampleDraft();
        source.Contribute(draft);

        draft.Gpus.Count.ShouldBe(2);
        draft.Gpus[0].Watts.ShouldNotBeNull().ShouldBe(300.0, 1e-9);
        draft.Gpus[1].Watts.ShouldNotBeNull().ShouldBe(120.0, 1e-9);
        draft.DGpuW.ShouldNotBeNull().ShouldBe(420.0, 1e-9);
    }

    /// <summary>A card NVML gives an enforced power limit for, 175 W unless the test says otherwise.</summary>
    private static (FakeNvmlDevice Device, FakeClock Clock, NvmlPower Power) Limited(uint limitMilliwatts = 175_000)
    {
        var (device, clock, power) = Card();
        device.LimitResult = FakeNvmlDevice.Success;
        device.LimitMilliwatts = limitMilliwatts;
        return (device, clock, power);
    }

    [Fact]
    public void A_cards_enforced_power_limit_comes_with_its_reading()
    {
        var (_, _, power) = Limited(limitMilliwatts: 165_000);
        power.Read().LimitWatts.ShouldBe(165.0);
    }

    [Fact]
    public void A_reading_far_over_the_cards_own_limit_is_no_reading_and_its_load_still_counts()
    {
        // A 2026 report has an RTX 5000 Ada laptop GPU reading 588 to 593 W while suspended: under the 700 W any card may
        // read, and three times its own limit.
        var (device, _, power) = Limited();
        device.EnergyResult = FakeNvmlDevice.NotSupported;
        device.PowerMilliwatts = 590_000;

        var reading = power.Read();
        reading.PowerWatts.ShouldBeNull();
        reading.Exact.ShouldBeFalse();
        reading.LoadFraction.ShouldBe(0.4);
        reading.LimitWatts.ShouldBe(175.0);
    }

    [Fact]
    public void A_reading_a_little_over_the_limit_is_overshoot_the_driver_allows_and_is_kept()
    {
        // The driver holds the card to its limit over time, not within every interval a reading covers.
        var (device, _, power) = Limited();
        device.EnergyResult = FakeNvmlDevice.NotSupported;

        device.PowerMilliwatts = (uint)(175_000 * NvmlPower.CeilingMargin);
        power.Read().PowerWatts.ShouldBe(175 * NvmlPower.CeilingMargin);

        device.PowerMilliwatts += 1000;
        power.Read().PowerWatts.ShouldBeNull();
    }

    [Fact]
    public void An_energy_counter_figure_over_the_ceiling_gives_way_to_the_power_figure_and_the_next_interval_is_exact_again()
    {
        var (device, clock, power) = Limited();
        power.Read();

        clock.Advance(1);
        device.EnergyMillijoules += 600_000;
        var reading = power.Read();
        reading.PowerWatts.ShouldBe(140.0);
        reading.Exact.ShouldBeFalse();

        clock.Advance(1);
        device.EnergyMillijoules += 150_000;
        reading = power.Read();
        reading.PowerWatts.ShouldNotBeNull().ShouldBe(150.0, 1e-9);
        reading.Exact.ShouldBeTrue();
    }

    [Fact]
    public void Both_figures_over_the_ceiling_leave_the_card_to_its_load()
    {
        var (device, clock, power) = Limited();
        device.PowerMilliwatts = 590_000;
        power.Read();

        clock.Advance(1);
        device.EnergyMillijoules += 600_000;
        power.Read().PowerWatts.ShouldBeNull();
    }

    [Theory]
    [InlineData(5_001_000u)]            // the development laptop's MX330 answers 5001 W, which is no limit at all
    [InlineData(4_000u)]                // no discrete card runs on 4 W
    [InlineData(0u)]
    public void A_limit_no_card_could_have_is_no_limit_and_bounds_nothing(uint milliwatts)
    {
        var (device, _, power) = Limited(limitMilliwatts: milliwatts);
        device.EnergyResult = FakeNvmlDevice.NotSupported;
        device.PowerMilliwatts = 300_000;

        var reading = power.Read();
        reading.LimitWatts.ShouldBeNull();
        reading.PowerWatts.ShouldBe(300.0);
    }

    [Fact]
    public void A_card_that_has_no_limit_to_give_is_not_asked_again()
    {
        var (device, clock, power) = Card();
        power.Read().LimitWatts.ShouldBeNull();
        clock.Advance(1);
        power.Read();
        device.LimitCalls.ShouldBe(1);

        var (old, oldClock, oldPower) = Card();
        old.LimitThrows = new EntryPointNotFoundException("nvmlDeviceGetEnforcedPowerLimit");
        oldPower.Read().LimitWatts.ShouldBeNull();
        oldClock.Advance(1);
        oldPower.Read();
        old.LimitCalls.ShouldBe(1);
    }

    [Fact]
    public void A_limit_the_driver_declined_once_leaves_the_last_one_standing_and_is_asked_again()
    {
        var (device, clock, power) = Limited();
        power.Read().LimitWatts.ShouldBe(175.0);

        device.LimitResult = FakeNvmlDevice.Timeout;
        device.EnergyResult = FakeNvmlDevice.NotSupported;
        device.PowerMilliwatts = 590_000;
        clock.Advance(1);
        var reading = power.Read();
        reading.LimitWatts.ShouldBe(175.0);
        reading.PowerWatts.ShouldBeNull();
        device.LimitCalls.ShouldBe(2);
    }

    [Fact]
    public void A_limit_that_changes_is_followed()
    {
        // On battery a laptop's card is held to less, and its owner may lower the limit.
        var (device, _, power) = Limited();
        power.Read().LimitWatts.ShouldBe(175.0);

        device.LimitMilliwatts = 60_000;
        power.Read().LimitWatts.ShouldBe(60.0);
    }

    [Fact]
    public void A_lost_gpu_while_its_limit_is_asked_is_a_broken_source()
    {
        var (device, _, power) = Limited();
        device.LimitResult = FakeNvmlDevice.GpuIsLost;
        Should.Throw<InvalidOperationException>(() => power.Read());
    }
}
