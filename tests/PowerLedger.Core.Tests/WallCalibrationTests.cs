using PowerLedger.Contracts;
using PowerLedger.Core;
using Shouldly;

namespace PowerLedger.Core.Tests;

/// <summary>Plan AG: a desktop learns from any measured total (a smart plug, a UPS, a power meter), as a laptop learns from
/// its battery: what the PC draws at the wall as a level per bucket plus a share of each watt the model counts, so its
/// readings stay calibrated once the meter goes.</summary>
public class WallCalibrationTests
{
    private static readonly CalibrationOptions Fast = new(MinBucketSeconds: 5, MinTotalSeconds: 5);

    private static readonly int On = CalibrationBuckets.For(null, true);

    /// <summary>Feeds whole minutes of one-second ticks, in turn at each modelled level, the meter reading
    /// <paramref name="levelW"/> plus <paramref name="perModelWatt"/> of each watt the model counts.</summary>
    private static DateTimeOffset Minutes(
        CalibrationLearner learner, DateTimeOffset start, int minutes, double[] modelled, double levelW, double perModelWatt, bool displayOn = true)
    {
        var at = start;
        for (var m = 0; m < minutes; m++)
        {
            var x = modelled[m % modelled.Length];
            for (var i = 0; i < 60; i++, at = at.AddSeconds(1))
            {
                learner.ObserveTotal(Tick(at, displayOn), x, levelW + (perModelWatt * x));
            }
        }
        return at;
    }

    private static Sample Tick(DateTimeOffset at, bool displayOn = true, bool suspect = false)
        => TestData.Laptop(cpu: 50, gpu: 120, brightness: null, displayOn: displayOn, ts: at, suspect: suspect);

    [Fact]
    public void Nothing_is_trusted_before_the_minimum_seconds_measured()
    {
        var learner = CalibrationLearner.ForWall(new CalibrationOptions(MinBucketSeconds: 300, MinTotalSeconds: 1800));

        Minutes(learner, TestData.T0, 29, [100], 20, 1);

        learner.GetWall(On).ShouldBeNull();
        learner.TotalSeconds.ShouldBe(29 * 60);
        Minutes(learner, TestData.T0.AddMinutes(29), 1, [100], 20, 1);
        learner.GetWall(On).ShouldNotBeNull();
    }

    [Fact]
    public void The_level_and_the_share_of_each_modelled_watt_are_learned_from_minutes_at_different_loads()
    {
        var learner = CalibrationLearner.ForWall(Fast);

        Minutes(learner, TestData.T0, 120, [60, 150, 320], levelW: 18, perModelWatt: 1.12);

        var fit = learner.GetWall(On).ShouldNotBeNull();
        fit.PerModelWatt.ShouldBe(1.12, 0.005);
        fit.LevelW.ShouldBe(18, 1);
        fit.At(200).ShouldBe(18 + (1.12 * 200), 1);
        learner.LearnedSlope.ShouldNotBeNull().ShouldBe(1.12, 0.005);
    }

    [Fact]
    public void Without_the_load_moving_the_share_stays_one_and_the_level_takes_the_difference()
    {
        var learner = CalibrationLearner.ForWall(Fast);

        Minutes(learner, TestData.T0, 60, [80], levelW: -10, perModelWatt: 1);

        var fit = learner.GetWall(On).ShouldNotBeNull();
        fit.PerModelWatt.ShouldBe(1, 1e-9);
        fit.LevelW.ShouldBe(-10, 1e-6);
        learner.LearnedSlope.ShouldBeNull();
    }

    [Theory]
    [InlineData(3.0, CalibrationLearner.WallMostSlope)]
    [InlineData(0.2, CalibrationLearner.WallLeastSlope)]
    public void The_share_of_each_modelled_watt_stays_within_what_a_supply_and_a_board_can_be_out_by(double slope, double held)
    {
        var learner = CalibrationLearner.ForWall(Fast);

        Minutes(learner, TestData.T0, 600, [60, 300], levelW: 0, perModelWatt: slope);

        learner.GetWall(On).ShouldNotBeNull().PerModelWatt.ShouldBe(held, 1e-9);
    }

    [Fact]
    public void A_suspect_tick_or_one_with_no_reading_is_not_learned_from()
    {
        var learner = CalibrationLearner.ForWall(Fast);

        learner.ObserveTotal(Tick(TestData.T0, suspect: true), 100, 120);
        learner.ObserveTotal(Tick(TestData.T0.AddSeconds(1)), double.NaN, 120);
        learner.ObserveTotal(Tick(TestData.T0.AddSeconds(2)), 100, 0);
        learner.ObserveTotal(Tick(TestData.T0.AddSeconds(3)), 100, double.PositiveInfinity);

        learner.TotalSeconds.ShouldBe(0);
    }

    [Fact]
    public void The_display_off_bucket_is_learned_apart()
    {
        var learner = CalibrationLearner.ForWall(Fast);

        var at = Minutes(learner, TestData.T0, 30, [100], levelW: 30, perModelWatt: 1);
        Minutes(learner, at, 30, [100], levelW: 10, perModelWatt: 1, displayOn: false);

        learner.GetWall(CalibrationBuckets.DisplayOff).ShouldNotBeNull().At(100).ShouldBeLessThan(learner.GetWall(On).ShouldNotBeNull().At(100));
    }

    [Fact]
    public void What_was_learned_survives_a_save_and_a_load()
    {
        var learner = CalibrationLearner.ForWall(Fast);
        Minutes(learner, TestData.T0, 90, [60, 150, 320], levelW: 18, perModelWatt: 1.12);
        var before = learner.GetWall(On).ShouldNotBeNull();

        var loaded = CalibrationLearner.ForWall(Fast);
        loaded.Import(learner.Export());

        var after = loaded.GetWall(On).ShouldNotBeNull();
        after.LevelW.ShouldBe(before.LevelW, 1e-9);
        after.PerModelWatt.ShouldBe(before.PerModelWatt, 1e-9);
    }

    [Fact]
    public void A_wall_learner_takes_no_battery_minutes_and_a_battery_learner_no_wall_ones()
    {
        var wall = CalibrationLearner.ForWall(Fast);
        var battery = new CalibrationLearner(Fast);

        for (var i = 0; i < 120; i++)
        {
            var at = TestData.T0.AddSeconds(i);
            wall.Observe(TestData.Laptop(cpu: 10, battery: 30, onBattery: true, ts: at), 10, 4.1, 4);
            battery.ObserveTotal(Tick(at), 100, 120);
        }

        (wall.TotalSeconds, battery.TotalSeconds).ShouldBe((0, 0));
    }
}
