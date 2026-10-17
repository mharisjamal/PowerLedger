using PowerLedger.Core;
using Shouldly;

namespace PowerLedger.Core.Tests;

/// <summary>Plan AG: a time away as the service gathers it, for the "While you were away" card.</summary>
public class AwayStretchTests
{
    private static readonly DateTimeOffset Nine = new(2026, 10, 18, 9, 0, 0, TimeSpan.Zero);

    private static readonly AppTotals Teams = new("pkg:msteams_8wekyb3d8bbwe", null, user: 7);
    private static readonly AppTotals Chrome = new(@"c:\program files\google\chrome\application\chrome.exe", @"C:\Program Files\Google\Chrome\Application\chrome.exe", user: 7);
    private static readonly AppTotals Windows = new(AppKeys.Windows, null);

    private static string Named(AppTotals app) => $"name of {app.Key}";

    /// <summary>Ticks of <paramref name="seconds"/> each from <paramref name="from"/>, every one with nobody there.</summary>
    private static DateTimeOffset Away(AwayStretch stretch, DateTimeOffset from, int ticks, double seconds = 5)
    {
        var at = from;
        for (var i = 0; i < ticks; i++) stretch.Away(at = at.AddSeconds(seconds), seconds);
        return at;
    }

    [Fact]
    public void A_time_away_runs_from_its_first_tick_to_its_last_and_lists_the_apps_given_most_first()
    {
        var stretch = new AwayStretch();
        stretch.IsOpen.ShouldBeFalse();
        var to = Away(stretch, Nine, 180);                          // fifteen minutes
        stretch.IsOpen.ShouldBeTrue();
        stretch.Give(Chrome, wh: 2, seconds: 600);
        stretch.Give(Teams, wh: 10, seconds: 900);
        stretch.Give(Windows, wh: 3, seconds: 900);
        stretch.Give(Chrome, wh: 0.5, seconds: 300);

        var away = stretch.Close(Named).ShouldNotBeNull();
        (away.From, away.To).ShouldBe((Nine, to));
        to.ShouldBe(Nine.AddMinutes(15));
        away.Apps.Select(app => (app.Key, app.Name, app.Wh)).ShouldBe(
        [
            (Teams.Key, $"name of {Teams.Key}", 10.0),
            (Windows.Key, "Windows", 3.0),
            (Chrome.Key, $"name of {Chrome.Key}", 2.5),
        ]);
        (away.Apps[0].User, away.Apps[2].Path).ShouldBe((7, Chrome.Path));
        stretch.IsOpen.ShouldBeFalse();
    }

    /// <summary>An app keeps the PC busy for the time of each look it drew at least a watt above rest in: a look it idled
    /// through adds its energy but none of its time.</summary>
    [Fact]
    public void An_app_keeps_the_pc_busy_for_the_looks_it_drew_at_least_a_watt_in()
    {
        var stretch = new AwayStretch();
        Away(stretch, Nine, 180);
        stretch.Give(Teams, wh: 40.0 / 3600 * 600, seconds: 600);   // 40 W over ten minutes
        stretch.Give(Teams, wh: 0.9 / 3600 * 300, seconds: 300);    // 0.9 W over five
        stretch.Give(Teams, wh: 1.0 / 3600 * 5, seconds: 5);        // a watt exactly over one look
        var teams = stretch.Close(Named).ShouldNotBeNull().Apps.ShouldHaveSingleItem();
        teams.BusySeconds.ShouldBe(605);
        teams.Wh.ShouldBe((40.0 * 600 + 0.9 * 300 + 5) / 3600, 1e-12);
    }

    [Fact]
    public void A_time_away_under_ten_minutes_is_none_and_the_next_starts_afresh()
    {
        var stretch = new AwayStretch();
        Away(stretch, Nine, 119);                                   // nine minutes and fifty-five seconds
        stretch.Give(Teams, wh: 5, seconds: 595);
        stretch.Close(Named).ShouldBeNull();
        stretch.IsOpen.ShouldBeFalse();

        var from = Nine.AddHours(1);
        Away(stretch, from, 120);
        stretch.Give(Chrome, wh: 1, seconds: 600);
        var away = stretch.Close(Named).ShouldNotBeNull();
        away.From.ShouldBe(from);
        away.Apps.Select(app => app.Key).ShouldBe([Chrome.Key]);   // nothing of the short time before
    }

    [Fact]
    public void A_time_away_keeps_its_ten_apps_given_most_and_none_that_was_given_nothing()
    {
        var stretch = new AwayStretch();
        Away(stretch, Nine, 180);
        for (var i = 0; i < 12; i++) stretch.Give(new AppTotals($@"c:\apps\app{i:D2}.exe", null), wh: i, seconds: 900);
        stretch.Close(Named).ShouldNotBeNull().Apps.Select(app => app.Key)
            .ShouldBe(Enumerable.Range(2, 10).Reverse().Select(i => $@"c:\apps\app{i:D2}.exe"));
    }

    [Fact]
    public void Nothing_is_given_or_kept_while_no_time_away_is_under_way()
    {
        var stretch = new AwayStretch();
        stretch.Give(Teams, wh: 5, seconds: 900);
        stretch.Close(Named).ShouldBeNull();
        Away(stretch, Nine, 180);
        stretch.Close(Named).ShouldNotBeNull().Apps.ShouldBeEmpty();
    }
}
