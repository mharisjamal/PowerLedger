using Microsoft.Data.Sqlite;
using PowerLedger.Core;
using Shouldly;

namespace PowerLedger.Storage.Tests;

/// <summary>
/// Plan AG: Windows' own estimate of each app's energy, kept beside PowerLedger's in app_hours.windows_wh (Schema.V7): the
/// service lays it over its rows and rewrites it, and the App reads it next to its own figures for the same hours.
/// </summary>
public class WindowsEstimateRepositoryTests
{
    private static readonly DateTimeOffset H0 = new(2026, 10, 17, 9, 0, 0, TimeSpan.Zero);
    private const string Chrome = @"c:\program files\google\chrome\application\chrome.exe";
    private const string Code = @"c:\users\me\appdata\local\programs\microsoft vs code\code.exe";
    private const int Me = 42;

    private static void Hour(TestDatabase t, DateTimeOffset hour, params AppHourRow[] rows) => new AppHoursRepository(t.Db).ReplaceHour(hour, rows);

    private static AppHourRow Row(string key, double cpu, double gpu = 0, int user = Me, double run = 3600)
        => new(key, key, null, cpu, gpu, run, 0, AppKeys.IsSpecial(key) ? AppUsers.Machine : user);

    [Fact]
    public void The_rows_to_lay_estimates_over_are_every_apps_but_the_special_keys()
    {
        using var t = new TestDatabase();
        Hour(t, H0, Row(Chrome, 3, 1), Row(AppKeys.Windows, 5), Row(AppKeys.Other, 1), Row(Code, 2, run: 600));
        Hour(t, H0.AddHours(2), Row(Chrome, 7));

        var rows = new WindowsEstimateRepository(t.Db).ReadRows(H0, H0.AddHours(2));

        rows.ShouldBe([new LedgerHour(H0, Me, Chrome, 4, 3600), new LedgerHour(H0, Me, Code, 2, 600)], ignoreOrder: true);
    }

    [Fact]
    public void Writing_sets_each_rows_estimate_and_clears_the_rest_of_the_hours_written_only()
    {
        using var t = new TestDatabase();
        Hour(t, H0, Row(Chrome, 3), Row(Code, 2));
        Hour(t, H0.AddHours(1), Row(Chrome, 3), Row(Code, 2));
        var repo = new WindowsEstimateRepository(t.Db);
        repo.Write(H0, H0.AddHours(2), new Dictionary<HourKey, double> { [new(H0, Me, Chrome)] = 1.5, [new(H0, Me, Code)] = 9, [new(H0.AddHours(1), Me, Code)] = 4 });

        // A later write of the first hour alone: Code's estimate there is gone, the second hour keeps its own.
        var written = repo.Write(H0, H0.AddHours(1), new Dictionary<HourKey, double> { [new(H0, Me, Chrome)] = 2.5, [new(H0.AddHours(1), Me, Chrome)] = 7 });

        written.ShouldBe(1);                                                    // the second hour's figure is outside what was written
        Estimates(t).ShouldBe(new Dictionary<(DateTimeOffset, string), double?>
        {
            [(H0, Chrome)] = 2.5, [(H0, Code)] = null, [(H0.AddHours(1), Chrome)] = null, [(H0.AddHours(1), Code)] = 4,
        });
    }

    [Fact]
    public void A_figure_that_is_no_number_or_below_nothing_is_never_written()
    {
        using var t = new TestDatabase();
        Hour(t, H0, Row(Chrome, 3), Row(Code, 2));

        new WindowsEstimateRepository(t.Db).Write(H0, H0.AddHours(1), new Dictionary<HourKey, double> { [new(H0, Me, Chrome)] = double.NaN, [new(H0, Me, Code)] = -1 });

        Estimates(t).Values.ShouldAllBe(wh => wh == null);
    }

    /// <summary>How far PowerLedger and Windows agree: over the rows Windows gave an estimate for only, so an hour Windows
    /// has not reported yet never reads as Windows seeing less.</summary>
    [Fact]
    public void Agreement_adds_up_the_rows_with_an_estimate_and_counts_their_apps()
    {
        using var t = new TestDatabase();
        Hour(t, H0, Row(Chrome, 3, 1), Row(Code, 2), Row(AppKeys.Windows, 5));
        Hour(t, H0.AddHours(1), Row(Chrome, 6));
        var repo = new WindowsEstimateRepository(t.Db);
        repo.Write(H0, H0.AddHours(2), new Dictionary<HourKey, double> { [new(H0, Me, Chrome)] = 3, [new(H0, Me, Code)] = 1 });

        repo.Agreement(H0, H0.AddHours(2)).ShouldBe(new WindowsAgreement(WindowsWh: 4, LedgerWh: 6, Apps: 2));
        repo.Agreement(H0.AddHours(1), H0.AddHours(2)).ShouldBe(new WindowsAgreement(0, 0, 0));
    }

    [Fact]
    public void The_app_reads_each_apps_estimate_against_its_own_figure_for_the_same_hours()
    {
        using var t = new TestDatabase();
        Hour(t, H0, Row(Chrome, 3, 1), Row(Code, 2), Row(Chrome, 8, user: 7));
        Hour(t, H0.AddHours(1), Row(Chrome, 6), Row(Code, 1));
        new WindowsEstimateRepository(t.Db).Write(H0, H0.AddHours(2), new Dictionary<HourKey, double>
        {
            [new(H0, Me, Chrome)] = 3, [new(H0.AddHours(1), Me, Chrome)] = 5, [new(H0, 7, Chrome)] = 9, [new(H0, Me, Code)] = 1.5,
        });
        using var reader = new SqliteDatabase(t.Path, readOnly: true);

        var mine = new WindowsEstimateQueries(reader, viewer: Me).Read(H0, H0.AddHours(2));

        // Another person's are pooled under Other users, which shows no estimate.
        mine.ShouldBe(new Dictionary<string, WindowsShare> { [Chrome] = new(8, 10), [Code] = new(1.5, 2) });
        new WindowsEstimateQueries(reader, viewer: Me).Read(H0.AddHours(1), H0.AddHours(2)).ShouldBe(new Dictionary<string, WindowsShare> { [Chrome] = new(5, 6) });
    }

    /// <summary>How much of each hour PowerLedger accounted for, to tell what Windows saw that PowerLedger did not: the time
    /// it read the PC, and the time it knows the PC slept, laid back from the wake; the hour under way up to now.</summary>
    [Fact]
    public void Each_hour_is_as_watched_as_PowerLedger_read_the_pc_in_it_or_knew_it_asleep()
    {
        using var t = new TestDatabase();
        var aggregates = new AggregateRepository(t.Db);
        static Aggregate Row(DateTimeOffset start, double on, double gap = 0) => Aggregate.Empty(start) with { OnSeconds = on, GapSeconds = gap, SampleCount = 1 };
        aggregates.UpsertHour(Row(H0, 3600));
        aggregates.UpsertHour(Row(H0.AddHours(1), 600));                         // PowerLedger began at 10:50
        aggregates.UpsertHour(Row(H0.AddHours(2), 1800, gap: 1800));             // asleep until 11:30
        for (var m = 0; m < 10; m++) aggregates.UpsertMinute(Row(H0.AddHours(3).AddMinutes(m), 60));   // read 12:00 to 12:10

        var watched = new WindowsEstimateRepository(t.Db).Watched(H0, H0.AddHours(3).AddMinutes(20));

        watched[H0].ShouldBe(1, 1e-9);
        watched[H0.AddHours(1)].ShouldBe(1 / 6.0, 1e-9);
        watched[H0.AddHours(2)].ShouldBe(1, 1e-9);
        watched[H0.AddHours(3)].ShouldBe(0.5, 1e-9);                              // 10 of the 20 minutes so far
    }

    /// <summary>The App may meet a database the service has not upgraded to version 7 yet.</summary>
    [Fact]
    public void A_database_from_before_version_7_has_no_estimates()
    {
        using var t = new TestDatabase();
        Hour(t, H0, Row(Chrome, 3));
        using (var c = t.Db.Open())
        {
            using var drop = c.CreateCommand();
            drop.CommandText = "ALTER TABLE app_hours DROP COLUMN windows_wh";
            drop.ExecuteNonQuery();
        }
        using var reader = new SqliteDatabase(t.Path, readOnly: true);

        new WindowsEstimateQueries(reader, viewer: Me).Read(H0, H0.AddHours(1)).ShouldBeEmpty();
    }

    private static Dictionary<(DateTimeOffset, string), double?> Estimates(TestDatabase t)
    {
        using var c = t.Db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT h.start_ms, a.key, h.windows_wh FROM app_hours h JOIN apps a ON a.id = h.app_id";
        using var r = cmd.ExecuteReader();
        var all = new Dictionary<(DateTimeOffset, string), double?>();
        while (r.Read()) all[(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)), r.GetString(1))] = r.IsDBNull(2) ? null : r.GetDouble(2);
        return all;
    }
}
