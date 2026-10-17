using PowerLedger.Core;
using Shouldly;

namespace PowerLedger.Storage.Tests;

public class AppHoursRepositoryTests
{
    private static readonly DateTimeOffset Hour = new(2026, 10, 16, 9, 0, 0, TimeSpan.Zero);

    private static readonly AppHourRow Chrome = new(@"c:\program files\google\chrome\application\chrome.exe", "Google Chrome",
        @"C:\Program Files\Google\Chrome\Application\chrome.exe", CpuWh: 1.25, GpuWh: 0.5, RunSeconds: 3600, FrontSeconds: 1200.5);

    private static readonly AppHourRow Windows = new(AppKeys.Windows, "Windows", null, 0.75, 0, 3600, 0);

    [Fact]
    public void An_hour_round_trips_and_a_later_write_replaces_every_row_of_that_hour_only()
    {
        using var t = new TestDatabase();
        var repo = new AppHoursRepository(t.Db);
        repo.ReadHour(Hour).ShouldBeEmpty();

        repo.ReplaceHour(Hour, [Chrome, Windows]);
        repo.ReplaceHour(Hour.AddHours(1), [Windows]);
        repo.ReadHour(Hour).OrderBy(r => r.Key, StringComparer.Ordinal).ShouldBe([Windows, Chrome]);

        // The hour's busiest can change as it goes on: an app that dropped out of them must not stay behind.
        var later = Windows with { CpuWh = 2 };
        repo.ReplaceHour(Hour, [later]);
        repo.ReadHour(Hour).ShouldBe([later]);
        repo.ReadHour(Hour.AddHours(1)).ShouldBe([Windows]);
    }

    /// <summary>Review item 2: an app's key, name and path are kept once, the hours naming it by number, and a name read
    /// later is every hour's name.</summary>
    [Fact]
    public void An_app_is_kept_once_and_its_newest_name_is_every_hours()
    {
        using var t = new TestDatabase();
        var repo = new AppHoursRepository(t.Db);
        repo.ReplaceHour(Hour, [Chrome with { Name = "chrome" }]);
        repo.ReplaceHour(Hour.AddHours(1), [Chrome]);

        repo.ReadHour(Hour).Single().Name.ShouldBe("Google Chrome");
        repo.ReplaceHour(Hour, [Chrome, Chrome with { User = 42, CpuWh = 9 }]);              // review item 10: by who ran it
        repo.ReadHour(Hour).Select(row => (row.User, row.CpuWh)).ShouldBe([(0, 1.25), (42, 9.0)], ignoreOrder: true);
        using var c = t.Db.Open();
        using var count = c.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM apps";
        count.ExecuteScalar().ShouldBe(1L);
    }

    [Fact]
    public void A_row_with_a_figure_that_is_no_number_is_refused_and_the_hour_is_left_as_it_was()
    {
        using var t = new TestDatabase();
        var repo = new AppHoursRepository(t.Db);
        repo.ReplaceHour(Hour, [Chrome]);
        Should.Throw<ArgumentException>(() => repo.ReplaceHour(Hour, [Windows, Chrome with { GpuWh = double.NaN }]))
            .Message.ShouldNotContain("chrome", Case.Insensitive);         // review item 14: a key is a path, and logs go with feedback
        repo.ReadHour(Hour).ShouldBe([Chrome]);
        Should.Throw<ArgumentException>(() => repo.ReplaceHour(Hour, [Chrome with { AwayWh = double.PositiveInfinity }]));
        repo.ReadHour(Hour).ShouldBe([Chrome]);
    }

    /// <summary>Plan AG (V7): what an app was given while nobody was at the PC round-trips with its row, and a row from
    /// before V7 reads as none.</summary>
    [Fact]
    public void An_apps_away_energy_round_trips_and_a_row_from_before_reads_none()
    {
        using var t = new TestDatabase();
        var repo = new AppHoursRepository(t.Db);
        var away = Chrome with { AwayWh = 0.4 };
        repo.ReplaceHour(Hour, [away, Windows]);
        repo.ReadHour(Hour).OrderBy(r => r.Key, StringComparer.Ordinal).ShouldBe([Windows, away]);

        using (var c = t.Db.Open())
        {
            using var older = c.CreateCommand();
            older.CommandText = "INSERT INTO app_hours (start_ms, user_id, app_id, cpu_wh, gpu_wh, run_s, front_s) " +
                                "SELECT start_ms + 3600000, user_id, app_id, cpu_wh, gpu_wh, run_s, front_s FROM app_hours WHERE start_ms = $start";
            older.Parameters.AddWithValue("$start", Hour.ToUnixTimeMilliseconds());
            older.ExecuteNonQuery();
        }
        repo.ReadHour(Hour.AddHours(1)).Select(r => r.AwayWh).ShouldBe([0.0, 0.0]);
    }

    /// <summary>Plan AG: the last time away is kept whole, and a later one takes its place.</summary>
    [Fact]
    public void The_last_time_away_round_trips_and_a_later_one_takes_its_place()
    {
        using var t = new TestDatabase();
        var repo = new AppHoursRepository(t.Db);
        repo.ReadAway().ShouldBeNull();
        var first = new AwayTime(Hour, Hour.AddMinutes(45), [new AwayApp(Chrome.Key, "Google Chrome", Chrome.Path, 2.5, 1800, User: 7), new AwayApp(AppKeys.Windows, "Windows", null, 1, 60)]);
        repo.SaveAway(first);
        var back = repo.ReadAway().ShouldNotBeNull();
        (back.From, back.To).ShouldBe((first.From, first.To));
        back.Apps.ShouldBe(first.Apps);

        var later = new AwayTime(Hour.AddHours(5), Hour.AddHours(6), []);
        repo.SaveAway(later);
        var again = repo.ReadAway().ShouldNotBeNull();
        (again.From, again.Apps.Count).ShouldBe((later.From, 0));
    }

    [Fact]
    public void Retention_purges_hours_older_than_400_days_and_keeps_the_rest()
    {
        using var t = new TestDatabase();
        var repo = new AppHoursRepository(t.Db);
        var now = Hour.AddDays(500);
        repo.ReplaceHour(now.AddDays(-401), [Chrome, Windows]);
        repo.ReplaceHour(now.AddDays(-399), [Chrome]);

        var result = new RetentionJob(t.Db).Run(now, new RetentionOptions());
        result.AppHoursDeleted.ShouldBe(2);
        repo.ReadHour(now.AddDays(-401)).ShouldBeEmpty();
        repo.ReadHour(now.AddDays(-399)).ShouldBe([Chrome]);
    }
}
