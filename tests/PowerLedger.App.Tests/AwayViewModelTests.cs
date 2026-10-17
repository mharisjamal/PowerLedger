using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using PowerLedger.Core;
using PowerLedger.Storage;
using Shouldly;

namespace PowerLedger.App.Tests;

/// <summary>The last time away a test hands out (Plan AG), and how often it was asked.</summary>
internal sealed class FakeAwayHistory : IAwayHistory
{
    public AwayTime? Answer { get; set; }

    public int Reads { get; private set; }

    public AwayTime? LastAway()
    {
        Reads++;
        return Answer;
    }
}

/// <summary>Plan AG: the "While you were away" card's words, from the last time away the service kept.</summary>
public class AwayViewModelTests
{
    internal static readonly DateTimeOffset Now = new(2026, 10, 18, 9, 30, 0, TimeSpan.Zero);
    private static readonly CultureInfo British = CultureInfo.GetCultureInfo("en-GB");

    private readonly FakeAwayHistory _history = new();
    private readonly FakeTimeProvider _clock = new(Now);

    private AwayViewModel Model() => new(_history, UiThreads.Inline, _clock, TimeZoneInfo.Utc, British);

    /// <summary>Last night, 23:10 to 07:05: Teams busy most of it, Windows' updates for a while, Chrome a little, an app
    /// that idled through it, and someone else's apps.</summary>
    internal static AwayTime Night() => new(
        new DateTimeOffset(2026, 10, 17, 23, 10, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 18, 7, 5, 0, TimeSpan.Zero),
        [
            new AwayApp("pkg:MSTeams_8wekyb3d8bbwe", "Microsoft Teams", null, 40.2, 7800, User: 7),
            new AwayApp(AppKeys.Windows, "Windows", null, 6, 1200),
            new AwayApp(@"c:\program files\google\chrome\application\chrome.exe", "Google Chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe", 2.5, 290, User: 7),
            new AwayApp(@"c:\program files\idle\idle.exe", "Idles", null, 1.5, 0, User: 7),
            new AwayApp(AppQueries.OtherUsersKey, "Other users", null, 1, 120),
        ]);

    [Fact]
    public void Before_the_first_read_the_card_says_it_is_reading()
    {
        var card = Model().Card;
        (card.When, card.Rows.Count, card.Empty).ShouldBe(("", 0, "Reading the history"));
    }

    [Fact]
    public void The_card_names_the_three_apps_that_kept_the_pc_busy_with_how_long_and_how_much()
    {
        _history.Answer = Night();
        var model = Model();
        model.Show();

        var card = model.Card;
        card.When.ShouldBe("Yesterday, 23:10 to today, 07:05");
        card.Empty.ShouldBeNull();
        card.Rows.Select(row => (row.Name, row.Busy, row.Energy, row.Glyph)).ShouldBe(
        [
            ("Microsoft Teams", "Kept your PC busy for 2 h 10 m", "40 Wh", AppGlyph.Store),
            ("Windows", "Kept your PC busy for 20 m", "6.0 Wh", AppGlyph.System),
            ("Google Chrome", "Kept your PC busy for 5 m", "2.5 Wh", AppGlyph.Program),
        ]);
        card.Rows[2].Path.ShouldBe(@"C:\Program Files\Google\Chrome\Application\chrome.exe");
        card.Rows[0].Spoken.ShouldBe("Microsoft Teams kept your PC busy for 2 hours 10 minutes, 40 watt-hours");
    }

    [Fact]
    public void A_time_away_nothing_kept_busy_says_so_and_none_yet_says_what_will_show()
    {
        _history.Answer = Night() with { Apps = [new AwayApp("a", "A", null, 0.2, 0)] };
        var model = Model();
        model.Show();
        (model.Card.When, model.Card.Rows.Count, model.Card.Empty)
            .ShouldBe(("Yesterday, 23:10 to today, 07:05", 0, "Nothing kept your PC busy while you were away."));

        _history.Answer = null;
        model.Refresh();
        (model.Card.When, model.Card.Rows.Count, model.Card.Empty)
            .ShouldBe(("", 0, "Nothing yet. After a time away, the apps that kept your PC busy show here."));
    }

    [Theory]
    [InlineData("2026-10-18T12:30:00Z", "2026-10-18T13:45:00Z", "Today, 12:30 to 13:45")]
    [InlineData("2026-10-17T12:30:00Z", "2026-10-17T13:45:00Z", "Yesterday, 12:30 to 13:45")]
    [InlineData("2026-10-15T22:00:00Z", "2026-10-16T06:00:00Z", "Thu 15 Oct, 22:00 to Fri 16 Oct, 06:00")]
    public void The_time_away_is_said_by_its_days_and_hours(string from, string to, string said)
    {
        _history.Answer = new AwayTime(DateTimeOffset.Parse(from, CultureInfo.InvariantCulture), DateTimeOffset.Parse(to, CultureInfo.InvariantCulture), []);
        var model = Model();
        model.Show();
        model.Card.When.ShouldBe(said);
    }

    [Theory]
    [InlineData(20, "under a minute")]
    [InlineData(3600, "1 h")]
    [InlineData(5400, "1 h 30 m")]
    [InlineData(45 * 60, "45 m")]
    public void A_time_is_said_in_hours_and_minutes(double seconds, string said) => AwayViewModel.Duration(seconds).ShouldBe(said);

    [Theory]
    [InlineData(0.04, "under 0.1 Wh")]
    [InlineData(2.54, "2.5 Wh")]
    [InlineData(40.2, "40 Wh")]
    [InlineData(1234, "1.23 kWh")]
    public void Energy_is_said_in_watt_hours_until_a_kilowatt_hour(double wh, string said) => AwayViewModel.Energy(wh, British).ShouldBe(said);

    /// <summary>The card is on Aero's Insights, Midnight's Dashboard and Classic's Now: it reads while one of them shows, and
    /// not on another page or with the window in the tray.</summary>
    [Fact]
    public void The_shell_lets_the_card_read_while_a_page_that_holds_it_shows()
    {
        var link = new FakeLink();
        var history = new FakeRangeHistory();
        var households = new FakeHouseholdHistory();
        var ui = new FakeUiSettings();
        var machine = new FakeMachineHistory();
        var away = Model();
        var now = new NowViewModel(new FakeLink(), new FakeHistory(), UiThreads.Inline, _clock, TimeZoneInfo.Utc, British, 0.4, () => { }, away);
        var shell = new ShellViewModel(
            now,
            new BreakdownViewModel(link, history, UiThreads.Inline, _clock, TimeZoneInfo.Utc, British),
            new ReportViewModel(link, history, households, new FakeSleep(), new FakeSaver(), _ => [], UiThreads.Inline, _clock, TimeZoneInfo.Utc, British, 0.4),
            new HouseholdViewModel(link, households, UiThreads.Inline, _clock, TimeZoneInfo.Utc, British, FakeAccount.Model(link)),
            new SettingsViewModel(link, machine, ui, UiThreads.Inline, _clock, TimeZoneInfo.Utc, British, "GBP"),
            new WizardViewModel(link, machine, ui, UiThreads.Inline, _clock, TimeZoneInfo.Utc, British, "GBP"),
            "0.1.0",
            dashboard: new DashboardViewModel(now, history, new FakeHistory(), _clock, TimeZoneInfo.Utc, British, UiThreads.Inline),
            insights: new InsightsViewModel(new FakeInsights(), UiThreads.Inline, _clock, TimeZoneInfo.Utc, British, away));

        foreach (var page in new[] { Page.Insights, Page.Dashboard, Page.Now })
        {
            shell.Page = Page.Report;
            var reads = _history.Reads;
            _clock.Advance(AwayViewModel.RefreshEvery * 2);
            _history.Reads.ShouldBe(reads, $"before {page}");
            shell.Page = page;
            _history.Reads.ShouldBe(reads + 1, page.ToString());
            _clock.Advance(AwayViewModel.RefreshEvery);
            _history.Reads.ShouldBe(reads + 2, page.ToString());
        }
        shell.IsShown = false;
        var hidden = _history.Reads;
        _clock.Advance(AwayViewModel.RefreshEvery * 2);
        _history.Reads.ShouldBe(hidden);
        shell.Dashboard!.Away.ShouldBeSameAs(away);
        shell.Insights!.Away.ShouldBeSameAs(away);
    }

    /// <summary>The card reads as it shows and every five minutes while it does; hidden, it stops.</summary>
    [Fact]
    public void Shown_it_reads_now_and_every_five_minutes_and_hidden_it_stops()
    {
        var model = Model();
        model.Show();
        _history.Reads.ShouldBe(1);
        _clock.Advance(AwayViewModel.RefreshEvery);
        _history.Reads.ShouldBe(2);
        model.Hide();
        _clock.Advance(AwayViewModel.RefreshEvery * 3);
        _history.Reads.ShouldBe(2);
    }
}
