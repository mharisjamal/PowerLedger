using PowerLedger.Contracts;
using PowerLedger.Core;
using PowerLedger.Storage;
using Shouldly;

namespace PowerLedger.Service.Tests;

public class CalibrationKeeperTests
{
    private static readonly CalibrationOptions Quick = new(MinBucketSeconds: 1, MinTotalSeconds: 2);
    private static readonly DateTimeOffset Now = Samples.T0;

    [Fact]
    public void Using_a_hash_loads_what_was_learned_for_it()
    {
        using var t = new TestDatabase();
        var repository = new CalibrationRepository(t.Db);
        var trained = new CalibrationLearner(Quick);
        Feed(trained, 3);
        repository.Save("abc", trained.Export(), Now);

        var keeper = new CalibrationKeeper(repository, Quick, TimeSpan.FromMinutes(10));
        keeper.Use("abc", Now);
        keeper.Hash.ShouldBe("abc");
        keeper.Learner.TotalSeconds.ShouldBe(3);
    }

    [Fact]
    public void Switching_machines_saves_the_old_learner_first()
    {
        using var t = new TestDatabase();
        var repository = new CalibrationRepository(t.Db);
        var keeper = new CalibrationKeeper(repository, Quick, TimeSpan.FromMinutes(10));
        keeper.Use("old", Now);
        Feed(keeper.Learner, 3);
        keeper.Use("new", Now);
        keeper.Learner.TotalSeconds.ShouldBe(0);
        Loaded(repository, "old").TotalSeconds.ShouldBe(3);
    }

    [Fact]
    public void Saves_happen_on_the_timer_not_on_every_tick()
    {
        using var t = new TestDatabase();
        var repository = new CalibrationRepository(t.Db);
        var keeper = new CalibrationKeeper(repository, Quick, TimeSpan.FromMinutes(10));
        keeper.Use("abc", Now);
        Feed(keeper.Learner, 2);
        keeper.SaveIfDue(Now.AddMinutes(9));
        repository.Load("abc").Buckets.ShouldBeEmpty();
        keeper.SaveIfDue(Now.AddMinutes(10));
        repository.Load("abc").Buckets.ShouldNotBeEmpty();
    }

    [Fact]
    public void Reset_forgets_in_memory_and_in_storage()
    {
        using var t = new TestDatabase();
        var repository = new CalibrationRepository(t.Db);
        var keeper = new CalibrationKeeper(repository, Quick, TimeSpan.FromMinutes(10));
        keeper.Use("abc", Now);
        Feed(keeper.Learner, 3);
        keeper.Save(Now);
        keeper.Reset(Now);
        keeper.Learner.TotalSeconds.ShouldBe(0);
        repository.Load("abc").Buckets.ShouldBeEmpty();
    }

    [Fact]
    public void Status_counts_seconds_on_battery_and_trusted_buckets()
    {
        using var t = new TestDatabase();
        var keeper = new CalibrationKeeper(new CalibrationRepository(t.Db), Quick, TimeSpan.FromMinutes(10));
        keeper.Use("abc", Now);
        Feed(keeper.Learner, 3);   // every tick at 50 % brightness: one bucket
        keeper.Status().ShouldBe(new PowerLedger.Contracts.CalibrationStatus(3, 2, 1, CalibrationBuckets.Count));
    }

    [Fact]
    public void Status_gives_the_share_of_each_cpu_watt_once_the_cpu_has_moved_on_battery()
    {
        using var t = new TestDatabase();
        var keeper = new CalibrationKeeper(new CalibrationRepository(t.Db), Quick, TimeSpan.FromMinutes(10));
        keeper.Use("abc", Now);
        for (var i = 0; i < 240; i++)
        {
            var cpu = i / 60 % 2 == 0 ? 4.0 : 12.0;   // a minute at 4 W, a minute at 12 W, the rest 1 W plus 0.6 of each
            keeper.Learner.Observe(Samples.At(Now.AddSeconds(i), batteryW: 3 + 1 + 1.6 * cpu), cpuW: cpu, gpuW: 0, displayW: 3);
        }
        keeper.Status().RestPerCpuWatt.ShouldNotBeNull().ShouldBe(0.6, 0.1);
    }

    [Fact]
    public void A_desktop_learns_its_draw_at_the_wall_from_a_measured_total_only()
    {
        using var t = new TestDatabase();
        var keeper = new CalibrationKeeper(new CalibrationRepository(t.Db), Quick, TimeSpan.FromMinutes(10));
        keeper.Use("abc", Now);

        Wall(keeper, ChassisKind.Desktop, TotalSource.Plug, Quality.Measured, second: 0);
        Wall(keeper, ChassisKind.Desktop, TotalSource.Ups, Quality.Measured, second: 1);
        Wall(keeper, ChassisKind.Desktop, TotalSource.PowerMeter, Quality.Measured, second: 2);
        Wall(keeper, ChassisKind.Desktop, TotalSource.Ups, Quality.Estimated, second: 3);       // a UPS's load of its VA: no
        Wall(keeper, ChassisKind.Desktop, TotalSource.Model, Quality.Estimated, second: 4);     // the model itself: no
        Wall(keeper, ChassisKind.Laptop, TotalSource.Plug, Quality.Measured, second: 5);       // a laptop learns on battery: no

        keeper.Wall.TotalSeconds.ShouldBe(3);
        keeper.Learner.TotalSeconds.ShouldBe(0);
    }

    [Fact]
    public void The_wall_learner_is_kept_apart_from_the_battery_one_and_reset_with_it()
    {
        using var t = new TestDatabase();
        var repository = new CalibrationRepository(t.Db);
        var keeper = new CalibrationKeeper(repository, Quick, TimeSpan.FromMinutes(10));
        keeper.Use("abc", Now);
        for (var second = 0; second < 4; second++) Wall(keeper, ChassisKind.Desktop, TotalSource.Plug, Quality.Measured, second);
        keeper.Save(Now);

        repository.Load("abc").Buckets.ShouldBeEmpty();
        repository.Load("abc" + CalibrationKeeper.WallSuffix).Buckets.ShouldNotBeEmpty();
        var again = new CalibrationKeeper(repository, Quick, TimeSpan.FromMinutes(10));
        again.Use("abc", Now);
        again.Wall.TotalSeconds.ShouldBe(4);

        again.Reset(Now);
        again.Wall.TotalSeconds.ShouldBe(0);
        repository.Load("abc" + CalibrationKeeper.WallSuffix).Buckets.ShouldBeEmpty();
    }

    [Fact]
    public void Status_says_how_far_a_desktop_has_learned_at_the_wall_once_anything_was_measured()
    {
        using var t = new TestDatabase();
        var keeper = new CalibrationKeeper(new CalibrationRepository(t.Db), Quick, TimeSpan.FromMinutes(10));
        keeper.Use("abc", Now);
        keeper.Status().Wall.ShouldBeNull();

        for (var second = 0; second < 3; second++) Wall(keeper, ChassisKind.Desktop, TotalSource.Plug, Quality.Measured, second);

        keeper.Status().Wall.ShouldBe(new WallCalibrationStatus(3, 2, 1, CalibrationBuckets.Count));
    }

    /// <summary>One tick of a reading whose total came from <paramref name="source"/>: 230 W at the wall, the model having
    /// counted 200.</summary>
    private static void Wall(CalibrationKeeper keeper, ChassisKind chassis, TotalSource source, Quality quality, int second)
    {
        var sample = Samples.At(Now.AddSeconds(second));
        var reading = Readings.At(Now.AddSeconds(second), watts: 230) with { TotalSource = source, Quality = quality };
        keeper.ObserveWall(chassis, reading, sample, modelledW: 200, ownPlugW: 0);
    }

    private static void Feed(CalibrationLearner learner, int ticks)
    {
        for (var i = 0; i < ticks; i++) learner.Observe(Samples.At(Now.AddSeconds(i), batteryW: 20), cpuW: 8, gpuW: 0, displayW: 3);
    }

    private static CalibrationLearner Loaded(CalibrationRepository repository, string hash)
    {
        var learner = new CalibrationLearner(Quick);
        learner.Import(repository.Load(hash));
        return learner;
    }
}
