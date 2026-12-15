using PowerLedger.Core;
using Shouldly;

namespace PowerLedger.Core.Tests;

public class WindowsEstimateSplitTests
{
    private static readonly DateTimeOffset Nine = new(2026, 10, 17, 9, 0, 0, TimeSpan.Zero);
    private const string Chrome = @"c:\program files\google\chrome\application\chrome.exe";
    private const int Me = 42;

    private static LedgerHour Row(int hour, string key, double wh, double runSeconds = 3600, int user = Me)
        => new(Nine.AddHours(hour), user, key, wh, runSeconds);

    private static WindowsEstimate Estimate(DateTimeOffset from, DateTimeOffset to, double wh, string key = Chrome, int user = Me)
        => new(user, [key], wh, from, to);

    [Fact]
    public void An_estimate_inside_one_hour_goes_whole_to_that_apps_row()
    {
        var split = WindowsEstimateSplit.Of([Estimate(Nine.AddMinutes(10), Nine.AddMinutes(40), 2.5)], [Row(0, Chrome, 3), Row(1, Chrome, 3)]);

        split.ShouldBe(new Dictionary<HourKey, double> { [new HourKey(Nine, Me, Chrome)] = 2.5 });
    }

    /// <summary>Windows hands its estimates over by the stretch it gathered them in, about an hour that does not start on
    /// the hour: each hour gets its share by what PowerLedger saw the app use in the part of it the stretch covers.</summary>
    [Fact]
    public void An_estimate_across_two_hours_is_shared_by_the_apps_own_use_in_the_part_of_each_it_covers()
    {
        // 9:15 to 10:15: three quarters of nine o'clock, where the app used 4 Wh all hour, and a quarter of ten, where it
        // used 8 Wh: 3 against 2.
        var split = WindowsEstimateSplit.Of([Estimate(Nine.AddMinutes(15), Nine.AddMinutes(75), 10)], [Row(0, Chrome, 4), Row(1, Chrome, 8)]);

        split[new HourKey(Nine, Me, Chrome)].ShouldBe(6, 1e-9);
        split[new HourKey(Nine.AddHours(1), Me, Chrome)].ShouldBe(4, 1e-9);
    }

    /// <summary>The first estimate after a sleep spans the sleep: it goes to the hours the app was awake and working in.</summary>
    [Fact]
    public void An_estimate_that_spans_a_sleep_goes_to_the_hours_the_app_worked_in()
    {
        var split = WindowsEstimateSplit.Of([Estimate(Nine, Nine.AddHours(13), 9)], [Row(0, Chrome, 1), Row(12, Chrome, 2)]);

        split.Values.Sum().ShouldBe(9, 1e-9);
        split[new HourKey(Nine, Me, Chrome)].ShouldBe(3, 1e-9);
        split[new HourKey(Nine.AddHours(12), Me, Chrome)].ShouldBe(6, 1e-9);
    }

    [Fact]
    public void Hours_where_the_app_used_nothing_share_by_how_long_it_ran_then_evenly()
    {
        var byRun = WindowsEstimateSplit.Of([Estimate(Nine, Nine.AddHours(2), 3)], [Row(0, Chrome, 0, runSeconds: 600), Row(1, Chrome, 0, runSeconds: 1200)]);
        byRun[new HourKey(Nine, Me, Chrome)].ShouldBe(1, 1e-9);
        byRun[new HourKey(Nine.AddHours(1), Me, Chrome)].ShouldBe(2, 1e-9);

        var evenly = WindowsEstimateSplit.Of([Estimate(Nine, Nine.AddHours(2), 3)], [Row(0, Chrome, 0, 0), Row(1, Chrome, 0, 0)]);
        evenly.Values.ShouldAllBe(wh => Math.Abs(wh - 1.5) < 1e-9);
    }

    [Fact]
    public void An_estimate_is_matched_by_person_and_key_and_one_with_no_row_is_left_out()
    {
        const string Other = @"c:\tools\other.exe";
        var split = WindowsEstimateSplit.Of(
            [Estimate(Nine, Nine.AddHours(1), 1), Estimate(Nine, Nine.AddHours(1), 5, user: 7), Estimate(Nine, Nine.AddHours(1), 2, Other)],
            [Row(0, Chrome, 1), Row(0, Chrome, 1, user: 7)]);

        split.ShouldBe(new Dictionary<HourKey, double> { [new HourKey(Nine, Me, Chrome)] = 1, [new HourKey(Nine, 7, Chrome)] = 5 });
    }

    /// <summary>A program inside a Store package that Windows names by its file can be the package's in PowerLedger: the
    /// keys are tried in order and the first the person has a row for wins.</summary>
    [Fact]
    public void The_first_key_with_a_row_wins_and_keys_match_whatever_their_case()
    {
        const string File = @"c:\program files\windowsapps\contoso.app_1.2.3.0_x64__abc\app.exe";
        var estimate = new WindowsEstimate(Me, [File, "pkg:Contoso.App_abc"], 2, Nine, Nine.AddHours(1));

        WindowsEstimateSplit.Of([estimate], [Row(0, "pkg:contoso.app_ABC", 1)])
            .ShouldBe(new Dictionary<HourKey, double> { [new HourKey(Nine, Me, "pkg:contoso.app_ABC")] = 2 });
        WindowsEstimateSplit.Of([estimate], [Row(0, "pkg:contoso.app_ABC", 1), Row(0, File, 1)]).Keys.Single().Key.ShouldBe(File);
    }

    /// <summary>Windows also gathers while PowerLedger is not watching, as before it was first installed: an estimate whose
    /// stretch PowerLedger missed more than five minutes of is left out, and the app's hours it covers get no estimate at
    /// all, so Windows' figure is never told against a PowerLedger figure for less of the time.</summary>
    [Fact]
    public void An_estimate_reaching_into_time_PowerLedger_missed_is_left_out_with_the_apps_hours_it_covers()
    {
        // PowerLedger began at 9:50: of nine o'clock it saw a sixth; ten o'clock it saw whole.
        var watched = new Dictionary<DateTimeOffset, double> { [Nine] = 1 / 6.0, [Nine.AddHours(1)] = 1 };
        var split = WindowsEstimateSplit.Of(
            [Estimate(Nine.AddMinutes(-45), Nine.AddMinutes(15), 5), Estimate(Nine.AddMinutes(15), Nine.AddMinutes(75), 2),
             Estimate(Nine.AddMinutes(75), Nine.AddMinutes(120), 1)],
            [Row(0, Chrome, 0.2), Row(1, Chrome, 3)], watched);

        // The first two reach into what PowerLedger missed, so nine o'clock and ten o'clock get none; the third, all seen, is
        // laid down, but ten o'clock is out already.
        split.ShouldBeEmpty();

        var later = WindowsEstimateSplit.Of([Estimate(Nine.AddMinutes(75), Nine.AddMinutes(120), 1)], [Row(1, Chrome, 3)], watched);
        later.ShouldBe(new Dictionary<HourKey, double> { [new HourKey(Nine.AddHours(1), Me, Chrome)] = 1 });
    }

    [Fact]
    public void Time_PowerLedger_saw_asleep_or_missed_by_under_five_minutes_still_counts_as_watched()
    {
        // Asleep from nine to noon, which PowerLedger counts as watched; at one o'clock it missed four minutes.
        var watched = new Dictionary<DateTimeOffset, double>
        {
            [Nine] = 1, [Nine.AddHours(1)] = 1, [Nine.AddHours(2)] = 1, [Nine.AddHours(3)] = 1, [Nine.AddHours(4)] = 56 / 60.0,
        };
        var split = WindowsEstimateSplit.Of([Estimate(Nine, Nine.AddHours(5), 6)], [Row(0, Chrome, 1), Row(4, Chrome, 2)], watched);

        split[new HourKey(Nine, Me, Chrome)].ShouldBe(2, 1e-9);
        split[new HourKey(Nine.AddHours(4), Me, Chrome)].ShouldBe(4, 1e-9);
    }

    [Fact]
    public void Estimates_add_up_and_nothing_that_is_no_number_or_nothing_at_all_is_laid_down()
    {
        var split = WindowsEstimateSplit.Of(
            [Estimate(Nine, Nine.AddHours(1), 1), Estimate(Nine.AddMinutes(30), Nine.AddMinutes(45), 0.5),
             Estimate(Nine, Nine.AddHours(1), double.NaN), Estimate(Nine, Nine.AddHours(1), 0), Estimate(Nine, Nine.AddHours(1), -3)],
            [Row(0, Chrome, 1)]);

        split.ShouldBe(new Dictionary<HourKey, double> { [new HourKey(Nine, Me, Chrome)] = 1.5 });
    }
}
