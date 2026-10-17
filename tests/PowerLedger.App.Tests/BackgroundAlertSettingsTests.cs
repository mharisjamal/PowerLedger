using System.Globalization;
using System.IO;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace PowerLedger.App.Tests;

/// <summary>Plan AG: the background alerts' switch, the apps not to be told of again and the apps told of today, as ui.json
/// keeps them, Settings shows them and the alert's own window answers.</summary>
public sealed class BackgroundAlertSettingsTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 10, 18);
    private const string Teams = "pkg:MSTeams_8wekyb3d8bbwe";
    private const string Steam = @"c:\program files (x86)\steam\steam.exe";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"powerledger-alerts-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private UiPreferencesStore Store => new(Path.Combine(_folder, "ui.json"));

    private AppPreferences Preferences(UiPreferences? initial = null)
        => new(Store, initial ?? UiPreferences.Default, _ => { }, _ => { }, new StartWithWindows(@"C:\PowerLedger.exe", $@"Software\PowerLedger.Tests.{Guid.NewGuid():N}"));

    [Fact]
    public void Alerts_are_off_until_switched_on_and_each_choice_is_kept()
    {
        UiPreferences.Default.BackgroundAlerts.ShouldBeFalse();
        var preferences = Preferences();
        preferences.SetBackgroundAlerts(true).ShouldBeNull();
        preferences.QuietApp(Teams, "Microsoft Teams").ShouldBeNull();
        preferences.QuietApp(Teams, "Microsoft Teams").ShouldBeNull();   // once
        preferences.QuietApp(Steam, "Steam").ShouldBeNull();
        preferences.AlertShown(Today, Steam).ShouldBeNull();

        var stored = Store.Load();
        stored.BackgroundAlerts.ShouldBeTrue();
        stored.QuietApps.ShouldBe([new QuietApp(Teams, "Microsoft Teams"), new QuietApp(Steam, "Steam")]);
        stored.AlertsShown.ShouldNotBeNull().Day.ShouldBe(Today);
        stored.AlertsShown.Keys.ShouldBe([Steam]);

        preferences.HearAllApps().ShouldBeNull();
        Store.Load().QuietApps.ShouldBeEmpty();
    }

    [Fact]
    public void The_apps_told_of_are_kept_for_their_day_only()
    {
        var preferences = Preferences();
        preferences.AlertShown(Today, Teams);
        preferences.AlertShown(Today, Steam);
        preferences.Current.AlertsShown.ShouldNotBeNull().Keys.ShouldBe([Teams, Steam]);
        preferences.AlertShown(Today.AddDays(1), Steam);
        var shown = preferences.Current.AlertsShown.ShouldNotBeNull();
        (shown.Day, shown.Keys.Count).ShouldBe((Today.AddDays(1), 1));
    }

    /// <summary>A file from before the alerts, or with anything odd in their fields, loads whole with the alerts off.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"BackgroundAlerts": "yes", "QuietApps": null, "AlertsShown": null}""")]
    [InlineData("""{"QuietApps": [{"Key": "", "Name": "x"}, {"Key": "a", "Name": null}], "Theme": "Dark"}""")]
    public void An_older_or_odd_file_loads_whole_with_the_alerts_off(string json)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "ui.json"), json);
        var loaded = Store.Load();
        loaded.BackgroundAlerts.ShouldBeFalse();
        loaded.QuietApps.ShouldBeEmpty();
        loaded.AlertsShown.ShouldBeNull();
    }

    [Fact]
    public void Settings_switches_the_alerts_and_lists_the_apps_not_to_tell_of_with_a_way_back()
    {
        var ui = new FakeUiSettings();
        var settings = new SettingsViewModel(new FakeLink(), new FakeMachineHistory(), ui, UiThreads.Inline, new FakeTimeProvider(DateTimeOffset.UnixEpoch),
            TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("en-US"), "USD");
        settings.BackgroundAlerts.ShouldBeFalse();
        settings.QuietAppsNote.ShouldBeNull();
        settings.BackgroundAlerts = true;
        ui.Current.BackgroundAlerts.ShouldBeTrue();

        ui.QuietApp(Teams, "Microsoft Teams");
        ui.QuietApp(Steam, "Steam");
        settings.Show();
        settings.QuietAppsNote.ShouldBe("Not for Microsoft Teams and Steam");
        settings.HearAllApps.Execute(null);
        ui.Current.QuietApps.ShouldBeEmpty();
        settings.QuietAppsNote.ShouldBeNull();
    }

    [Fact]
    public void The_alerts_window_stops_them_for_its_app_or_opens_the_apps()
    {
        var ui = new FakeUiSettings();
        var opened = 0;
        var alert = new BackgroundAlert(Teams, "Microsoft Teams", null, 15);
        var model = new BackgroundAlertViewModel(alert, ui, () => opened++);
        var closed = 0;
        model.Closed += () => closed++;
        model.Heading.ShouldBe("Microsoft Teams is using power in the background");
        model.Text.ShouldBe("It has drawn over 10 W for 10 minutes while other apps were in front. Choose Not for this app to stop these alerts for it, or turn them all off in Settings.");

        model.SeeApps.Execute(null);
        (opened, closed).ShouldBe((1, 1));
        ui.Current.QuietApps.ShouldBeEmpty();

        model.NotForThisApp.Execute(null);
        ui.Current.QuietApps.ShouldBe([new QuietApp(Teams, "Microsoft Teams")]);
        closed.ShouldBe(2);
    }
}
