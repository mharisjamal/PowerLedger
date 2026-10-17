using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using PowerLedger.Contracts;
using PowerLedger.Core;
using Shouldly;

namespace PowerLedger.App.Tests;

/// <summary>Plan AG: the live apps the App keeps from each look, this person's own and the machine's.</summary>
public class LiveAppsTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 18, 9, 0, 0, TimeSpan.Zero);
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private const int Me = 7;

    private readonly FakeLink _link = new();

    private NowViewModel Model() => new(_link, new FakeHistory(), UiThreads.Inline, new FakeTimeProvider(Now), TimeZoneInfo.Utc, English, 0.38, () => { }, viewer: Me);

    internal static LiveApp Teams(double watts = 15, bool front = false, int user = Me)
        => new("pkg:MSTeams_8wekyb3d8bbwe", "Microsoft Teams", null, watts, front, user);

    internal static LiveApp Chrome(double watts = 20, bool front = true, int user = Me)
        => new(@"c:\program files\google\chrome\application\chrome.exe", "Google Chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe", watts, front, user);

    [Fact]
    public void A_looks_apps_are_this_persons_own_and_the_machines_most_watts_first()
    {
        var model = Model();
        var looks = new List<(DateTimeOffset At, IReadOnlyList<LiveApp> Apps)>();
        model.LookArrived += (at, apps) => looks.Add((at, apps));
        var defender = new LiveApp(@"c:\program files\scanner\scan.exe", "Scanner", null, 3, false, AppUsers.Machine);
        var alices = new LiveApp(@"c:\users\alice\game.exe", "Alice's game", null, 30, false, 8);

        _link.Push(Frames.At(Now) with { Apps = [alices, Chrome(), Teams(), defender] });

        model.LiveApps.ShouldBe([Chrome(), Teams(), defender]);
        looks.ShouldHaveSingleItem().At.ShouldBe(Now);
        looks[0].Apps.ShouldBe(model.LiveApps);

        _link.Push(Frames.At(Now.AddSeconds(1)));                   // no look this tick: the last one stands
        model.LiveApps.Count.ShouldBe(3);
        looks.Count.ShouldBe(1);
    }

    [Fact]
    public void A_look_half_a_minute_old_or_a_lost_service_leaves_none()
    {
        var model = Model();
        _link.Push(Frames.At(Now) with { Apps = [Teams()] });
        _link.Push(Frames.At(Now.AddSeconds(30)));
        model.LiveApps.Count.ShouldBe(1);
        _link.Push(Frames.At(Now.AddSeconds(31)));
        model.LiveApps.ShouldBeEmpty();

        _link.Push(Frames.At(Now.AddSeconds(35)) with { Apps = [Teams()] });
        model.LiveApps.Count.ShouldBe(1);
        _link.Connect(false);
        model.LiveApps.ShouldBeEmpty();
    }
}

/// <summary>Plan AG: the alert when an app keeps over 10 W of working power out of the front for 10 minutes, off by
/// default, once per app per day, never again for an app the user said not to.</summary>
public class BackgroundAlertsTests
{
    private static readonly DateTimeOffset Nine = new(2026, 10, 18, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeUiSettings _ui = new() { Current = UiPreferences.Default with { BackgroundAlerts = true } };
    private readonly List<BackgroundAlert> _told = [];

    private BackgroundAlerts Alerts() => new(_ui, TimeZoneInfo.Utc, _told.Add);

    /// <summary>A look every five seconds from <paramref name="from"/> for <paramref name="seconds"/>, each with
    /// <paramref name="apps"/>; the last look's time.</summary>
    private static DateTimeOffset Looks(BackgroundAlerts alerts, DateTimeOffset from, int seconds, params LiveApp[] apps)
    {
        var at = from;
        for (var s = 0; s <= seconds; s += 5) alerts.Look(at = from.AddSeconds(s), apps);
        return at;
    }

    [Fact]
    public void An_app_over_ten_watts_out_of_front_for_ten_minutes_is_told_of_once_a_day()
    {
        var alerts = Alerts();
        Looks(alerts, Nine, 595, LiveAppsTests.Teams(), LiveAppsTests.Chrome(watts: 30, front: true));
        _told.ShouldBeEmpty();                                      // nine minutes and fifty-five seconds
        alerts.Look(Nine.AddSeconds(600), [LiveAppsTests.Teams()]);
        var told = _told.ShouldHaveSingleItem();
        (told.Key, told.Name, told.Watts).ShouldBe((LiveAppsTests.Teams().Key, "Microsoft Teams", 15.0));
        _ui.Changes.ShouldContain($"alert shown {new DateOnly(2026, 10, 18)} {told.Key}");

        Looks(alerts, Nine.AddSeconds(605), 3600, LiveAppsTests.Teams());
        _told.Count.ShouldBe(1);                                    // once a day

        Looks(alerts, Nine.AddDays(1), 600, LiveAppsTests.Teams());
        _told.Count.ShouldBe(2);                                    // and again the next
    }

    [Theory]
    [InlineData(true, 15)]                                          // brought to the front
    [InlineData(false, 10)]                                         // down to ten watts
    public void In_front_or_at_ten_watts_or_less_the_ten_minutes_start_over(bool front, double watts)
    {
        var alerts = Alerts();
        Looks(alerts, Nine, 300, LiveAppsTests.Teams());
        alerts.Look(Nine.AddSeconds(305), [LiveAppsTests.Teams(watts, front)]);
        Looks(alerts, Nine.AddSeconds(310), 595, LiveAppsTests.Teams());
        _told.ShouldBeEmpty();
        alerts.Look(Nine.AddSeconds(910), [LiveAppsTests.Teams()]);
        _told.Count.ShouldBe(1);
    }

    [Fact]
    public void An_app_missing_from_a_look_or_a_gap_between_looks_starts_the_ten_minutes_over()
    {
        var alerts = Alerts();
        Looks(alerts, Nine, 300, LiveAppsTests.Teams());
        alerts.Look(Nine.AddSeconds(305), [LiveAppsTests.Chrome()]);
        Looks(alerts, Nine.AddSeconds(310), 595, LiveAppsTests.Teams());
        _told.ShouldBeEmpty();

        var alerts2 = Alerts();
        Looks(alerts2, Nine, 300, LiveAppsTests.Teams());
        Looks(alerts2, Nine.AddSeconds(340), 595, LiveAppsTests.Teams());   // 35 s without a look
        _told.ShouldBeEmpty();
        alerts2.Look(Nine.AddSeconds(940), [LiveAppsTests.Teams()]);
        _told.Count.ShouldBe(1);
    }

    [Fact]
    public void Off_by_default_nothing_is_told_and_switched_on_the_ten_minutes_start_then()
    {
        _ui.Current = UiPreferences.Default;
        UiPreferences.Default.BackgroundAlerts.ShouldBeFalse();
        var alerts = Alerts();
        Looks(alerts, Nine, 1200, LiveAppsTests.Teams());
        _told.ShouldBeEmpty();

        _ui.Current = _ui.Current with { BackgroundAlerts = true };
        Looks(alerts, Nine.AddSeconds(1205), 595, LiveAppsTests.Teams());
        _told.ShouldBeEmpty();
        alerts.Look(Nine.AddSeconds(1805), [LiveAppsTests.Teams()]);
        _told.Count.ShouldBe(1);
    }

    [Fact]
    public void An_app_the_user_said_not_to_tell_of_is_never_told_of()
    {
        _ui.QuietApp(LiveAppsTests.Teams().Key, "Microsoft Teams");
        var alerts = Alerts();
        Looks(alerts, Nine, 3600, LiveAppsTests.Teams(), LiveAppsTests.Chrome(watts: 25, front: false));
        _told.ShouldHaveSingleItem().Name.ShouldBe("Google Chrome");
    }

    /// <summary>A notification's title holds 63 characters and its text 255: a name too long for the title goes in the text.</summary>
    [Theory]
    [InlineData("Microsoft Teams", "Microsoft Teams is using power in the background", "It has drawn over 10 W for 10 minutes while other apps were in front.")]
    [InlineData("A program with a description far too long to fit in a title", "An app is using power in the background",
        "A program with a description far too long to fit in a title has drawn over 10 W for 10 minutes while other apps were in front.")]
    public void The_notification_names_the_app_in_its_title_when_it_fits(string name, string title, string text)
    {
        var alert = new BackgroundAlert("k", name, null, 12);
        alert.Title.ShouldBe(title);
        alert.Text.ShouldStartWith(text);
        alert.Text.ShouldEndWith(" Select this to see your apps or to stop these alerts for it.");
        alert.Title.Length.ShouldBeLessThanOrEqualTo(63);
        new BackgroundAlert("k", new string('x', 128), null, 12).Text.Length.ShouldBeLessThanOrEqualTo(255);
    }
}
