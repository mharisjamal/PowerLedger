using PowerLedger.Core;
using Shouldly;

namespace PowerLedger.Core.Tests;

public class AppHourTests
{
    private static readonly DateTimeOffset Nine = new(2026, 10, 16, 9, 0, 0, TimeSpan.Zero);

    private static string App(int i) => $@"c:\apps\app{i:D3}.exe";

    private static string Named(AppTotals app) => $"name of {app.Key}";

    [Fact]
    public void An_app_keeps_its_totals_and_a_tick_counts_once_however_many_processes_it_has()
    {
        var hour = new AppHour(Nine);
        var chrome = hour.For(App(1), @"C:\Apps\App001.exe");
        hour.For(App(1), null).ShouldBeSameAs(chrome);
        chrome.Path.ShouldBe(@"C:\Apps\App001.exe");

        chrome.Run(tick: 1, seconds: 1);
        chrome.Run(tick: 1, seconds: 1);                            // a second process in the same tick
        chrome.Front(tick: 1, seconds: 1);
        chrome.Run(tick: 2, seconds: 5);
        (chrome.RunSeconds, chrome.FrontSeconds).ShouldBe((6, 1));
    }

    [Fact]
    public void Past_500_apps_in_an_hour_the_rest_go_to_other_apps_and_the_special_keys_always_have_their_own()
    {
        var hour = new AppHour(Nine);
        for (var i = 0; i < AppHour.MostApps; i++) hour.For(App(i), null).CpuWh += 1;
        var late = hour.For(@"c:\late.exe", null);
        late.Key.ShouldBe(AppKeys.Other);
        hour.For(App(7), null).Key.ShouldBe(App(7));                // one it has still has its own
        hour.For(AppKeys.Windows, null).Key.ShouldBe(AppKeys.Windows);
        hour.For(AppKeys.Idle, null).Key.ShouldBe(AppKeys.Idle);
    }

    [Fact]
    public void Rows_keep_the_busiest_25_and_the_special_keys_and_put_the_rest_with_other_apps()
    {
        var hour = new AppHour(Nine);
        for (var i = 0; i < 30; i++)
        {
            var app = hour.For(App(i), App(i).ToUpperInvariant());
            app.CpuWh = i + 1;
            app.GpuWh = i == 0 ? 100 : 0;                           // the least on the processor, the most on the card
            app.Run(1, 60 * (i + 1));
            app.Front(1, i < 3 ? 10 : 0);
        }
        hour.For(App(99), null).Run(1, 3600);                       // ran all hour, used nothing: no row
        var other = hour.For(AppKeys.Other, null);
        other.CpuWh = 0.5;
        other.Run(1, 7000);
        hour.For(AppKeys.Idle, null).CpuWh = 2;
        hour.For(AppKeys.Closed, null);                             // nothing at all: no row

        var rows = hour.Rows(Named);
        rows.Count.ShouldBe(27);
        rows.Where(r => !AppKeys.IsSpecial(r.Key)).Select(r => r.Key)
            .ShouldBe([App(0), .. Enumerable.Range(6, 24).Reverse().Select(App)]);
        rows.Single(r => r.Key == App(0)).ShouldBe(new AppHourRow(App(0), $"name of {App(0)}", App(0).ToUpperInvariant(), 1, 100, 60, 10));
        // Apps 1 to 5 merge into Other apps: energy and time in front add up; it ran as long as the longest of them.
        rows.Single(r => r.Key == AppKeys.Other).ShouldBe(new AppHourRow(AppKeys.Other, "Other apps", null, 0.5 + 2 + 3 + 4 + 5 + 6, 0, 7000, 20));
        rows.Single(r => r.Key == AppKeys.Idle).ShouldBe(new AppHourRow(AppKeys.Idle, "Idle", null, 2, 0, 0, 0));
        rows.Sum(r => r.CpuWh).ShouldBe(Enumerable.Range(1, 30).Sum() + 0.5 + 2, 1e-9);
    }

    /// <summary>Review item 10: each person's apps are kept and ranked apart, tagged with who ran them, so the App can show a
    /// person their own and pool the others'; the special keys are the machine's.</summary>
    [Fact]
    public void Each_persons_apps_are_kept_and_ranked_apart_and_the_special_keys_are_the_machines()
    {
        var hour = new AppHour(Nine);
        hour.For(1, App(1), null).CpuWh = 5;
        hour.For(2, App(1), null).CpuWh = 3;                        // the same app, another person
        hour.For(2, AppKeys.Idle, null).CpuWh = 1;                  // whoever asks, a special key is the machine's
        for (var i = 0; i < 30; i++) hour.For(2, App(100 + i), null).CpuWh = 0.1 * (i + 1);

        var rows = hour.Rows(Named);
        rows.Where(r => r.Key == App(1)).Select(r => (r.User, r.CpuWh)).ShouldBe([(1, 5.0), (2, 3.0)], ignoreOrder: true);
        rows.Single(r => r.Key == AppKeys.Idle).User.ShouldBe(AppUsers.Machine);
        rows.Count(r => r.User == 2 && !AppKeys.IsSpecial(r.Key)).ShouldBe(AppHour.Busiest);
        rows.Single(r => r.Key == AppKeys.Other).User.ShouldBe(2);   // person 2's apps past their busiest 25
        new AppHour(Nine, rows).Rows(Named).ShouldBe(rows, ignoreOrder: true);
    }

    [Fact]
    public void A_persons_account_is_a_steady_number_and_the_machines_own_accounts_are_nought()
    {
        var alice = AppUsers.Of("S-1-5-21-3623811015-3361044348-30300820-1013");
        alice.ShouldBeGreaterThan(0);
        AppUsers.Of("S-1-5-21-3623811015-3361044348-30300820-1013").ShouldBe(alice);
        AppUsers.Of("S-1-5-21-3623811015-3361044348-30300820-1014").ShouldNotBe(alice);
        AppUsers.Of("S-1-12-1-1234567890-1234567890-1234567890-1234567890").ShouldBeGreaterThan(0);   // an Entra ID account
        foreach (var account in new[] { "S-1-5-18", "S-1-5-19", "S-1-5-20", "S-1-5-90-0-1", "S-1-5-96-0-1", "S-1-5-80-1-2-3-4-5", "", null })
            AppUsers.Of(account).ShouldBe(AppUsers.Machine);
    }

    [Fact]
    public void An_hour_already_stored_carries_on_from_its_rows()
    {
        AppHourRow[] stored =
        [
            new(App(1), "First", @"C:\Apps\App001.exe", 1, 0.5, 600, 60),
            new(AppKeys.Other, "Other apps", null, 0.25, 0, 300, 0),
        ];
        var hour = new AppHour(Nine, stored);
        var first = hour.For(App(1), null);
        first.CpuWh += 1;
        first.Run(1, 5);
        hour.For(AppKeys.Other, null).GpuWh += 0.75;

        hour.Rows(_ => throw new InvalidOperationException("a stored app keeps its name")).ShouldBe(
        [
            new AppHourRow(App(1), "First", @"C:\Apps\App001.exe", 2, 0.5, 605, 60),
            new AppHourRow(AppKeys.Other, "Other apps", null, 0.25, 0.75, 300, 0),
        ], ignoreOrder: true);
    }

    /// <summary>Plan AG: what an app was given while nobody was at the PC goes with its row, adds up in Other apps with the
    /// rest of their figures, and a stored hour carries on from it.</summary>
    [Fact]
    public void Away_energy_goes_with_each_row_adds_up_in_other_apps_and_carries_on_from_a_stored_hour()
    {
        var hour = new AppHour(Nine);
        for (var i = 0; i < AppHour.Busiest + 2; i++)
        {
            var app = hour.For(App(i), null);
            app.CpuWh = 100 - i;
            app.AwayWh = 0.5 * i;
        }
        var windows = hour.For(AppKeys.Windows, null);
        windows.CpuWh = 3;
        windows.AwayWh = 1;

        var rows = hour.Rows(Named);
        rows.Single(r => r.Key == App(3)).AwayWh.ShouldBe(1.5);
        rows.Single(r => r.Key == AppKeys.Other).AwayWh.ShouldBe(0.5 * AppHour.Busiest + 0.5 * (AppHour.Busiest + 1));
        rows.Single(r => r.Key == AppKeys.Windows).AwayWh.ShouldBe(1);

        var again = new AppHour(Nine, rows);
        again.For(App(3), null).AwayWh += 0.25;
        again.Rows(Named).Single(r => r.Key == App(3)).ShouldBe(new AppHourRow(App(3), $"name of {App(3)}", null, 97, 0, 0, 0, AwayWh: 1.75));
    }
}
