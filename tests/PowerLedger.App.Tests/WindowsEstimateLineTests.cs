using System.Globalization;
using PowerLedger.Contracts;
using PowerLedger.Storage;
using Shouldly;

namespace PowerLedger.App.Tests;

/// <summary>
/// Plan AG: an opened app on the Apps page shows Windows' own estimate of its energy, and the status screen names the
/// service's lines on Windows' estimates and power model.
/// </summary>
public class WindowsEstimateLineTests
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private const string Chrome = @"c:\program files\google\chrome\application\chrome.exe";
    private const string Terminal = "pkg:microsoft.windowsterminal_8wekyb3d8bbwe";

    [Fact]
    public void An_app_with_an_estimate_for_all_its_hours_shows_it_plainly()
    {
        // Chrome's figure for the day is 320 Wh; Windows covered every hour of it.
        var rows = AppLedger.Rows(AppLedgerTests.Day(), English, estimates: new Dictionary<string, WindowsShare> { [Chrome] = new(310, 320) });

        var chrome = rows[0];
        chrome.WindowsEstimate.ShouldBe("Windows' own estimate: 0.310 kWh");
        chrome.Detail.ShouldEndWith(" Windows' own estimate 0.310 kWh.");
        rows.Where(r => r.Key != Chrome).ShouldAllBe(r => r.WindowsEstimate == null);
    }

    /// <summary>Windows reports an hour or so late: an estimate that covers only part of the app's hours says against what
    /// of PowerLedger's, so the two are never read for different hours.</summary>
    [Fact]
    public void An_estimate_for_some_of_the_apps_hours_says_what_PowerLedger_counts_in_them()
    {
        var rows = AppLedger.Rows(AppLedgerTests.Day(), English, estimates: new Dictionary<string, WindowsShare> { [Terminal] = new(25, 30) });

        var terminal = rows.Single(r => r.Key == Terminal);
        terminal.WindowsEstimate.ShouldBe("Windows' own estimate: 0.025 kWh, where PowerLedger counts 0.030 kWh");
        terminal.Detail.ShouldContain("Windows' own estimate 0.025 kWh, where PowerLedger counts 0.030 kWh.");
    }

    [Fact]
    public void Lines_that_are_no_app_never_show_an_estimate()
    {
        var rows = AppLedger.Rows(AppLedgerTests.Day(), English, estimates: new Dictionary<string, WindowsShare>
        {
            [AppQueries.WindowsKey] = new(100, 120), [AppQueries.ClosedKey] = new(5, 12), [AppQueries.OtherKey] = new(1, 1),
        });

        rows.ShouldAllBe(r => r.WindowsEstimate == null);
    }

    [Fact]
    public void The_apps_page_reads_windows_estimates_for_the_hours_it_read()
    {
        var history = new FakeAppHistory();
        AppsRange? asked = null;
        history.Estimates = range =>
        {
            asked = range;
            return new Dictionary<string, WindowsShare> { [AppsFixturesChrome] = new(300, 344) };
        };
        var screen = AppsFixtures.Screen(history: history);

        screen.Show();

        asked.ShouldNotBeNull().Apps.Count.ShouldBeGreaterThan(0);
        screen.Rows.Single(r => r.Key == AppsFixturesChrome).WindowsEstimate.ShouldBe("Windows' own estimate: 0.300 kWh");
        screen.Hide();
    }

    [Fact]
    public void An_estimate_that_cannot_be_read_leaves_the_apps_as_they_are()
    {
        var history = new FakeAppHistory { Estimates = _ => throw new Microsoft.Data.Sqlite.SqliteException("locked", 5) };
        var screen = AppsFixtures.Screen(history: history);

        screen.Show();

        screen.Rows.ShouldNotBeEmpty();
        screen.Rows.ShouldAllBe(r => r.WindowsEstimate == null);
        screen.Hide();
    }

    [Theory]
    [InlineData("windows-estimates", "Windows' own estimates")]
    [InlineData("windows-model", "Windows' power model")]
    public void The_status_screen_names_the_lines_on_windows_estimates_and_model(string source, string name)
    {
        var line = SettingsViewModel.Line(new SourceStatus(source, true, "Within 3% of PowerLedger's.", 0, null));
        line.ShouldBe(new SourceLine(name, "note", "Within 3% of PowerLedger's."));
        SettingsViewModel.Line(new SourceStatus(source, false, "Not on this PC.", 0, null)).ShouldBe(new SourceLine(name, "not on this machine", "Not on this PC."));
    }

    private static string AppsFixturesChrome => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Chrome", "Application", "chrome.exe").ToLowerInvariant();
}
