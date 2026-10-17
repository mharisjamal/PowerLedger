using PowerLedger.Contracts;
using PowerLedger.Core;
using PowerLedger.Sensors;
using PowerLedger.Storage;
using Shouldly;

namespace PowerLedger.Service.Tests;

public sealed class AppWatchTests : IDisposable
{
    private static readonly DateTimeOffset Nine = new(2026, 10, 16, 9, 0, 0, TimeSpan.Zero);
    private const string ChromePath = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
    private const string CalculatorPath = @"C:\Program Files\WindowsApps\Microsoft.WindowsCalculator_11.2_x64__8wekyb3d8bbwe\CalculatorApp.exe";
    private const string CalculatorFamily = "Microsoft.WindowsCalculator_8wekyb3d8bbwe";
    private static readonly string Chrome = ChromePath.ToLowerInvariant();
    private static readonly string Calculator = AppKeys.Package(CalculatorFamily);

    private readonly TestDatabase _database = new();
    private readonly FakeProcesses _processes = new();
    private readonly List<uint> _front = [];

    public void Dispose() => _database.Dispose();

    /// <summary>A one-second reading at <paramref name="at"/>: at 3600 W a tick is a watt-hour, so shares read as figures.</summary>
    private static Reading Reading(DateTimeOffset at, double cpuW = 3600, double gpuW = 0, double load = 0.5, double delta = 1)
        => new(at, delta, cpuW + gpuW + 5, Quality.Measured, new Components(cpuW, gpuW, 5, 0, 0, 0, 0, 0, 0, 0),
            OnBattery: false, DisplayOn: true, UserIdle: false, SessionLocked: false, CpuLoad: load, GpuLoad: null, Brightness: 0.5, Suspect: false);

    private static Sample Sample(DateTimeOffset at, double load = 0.5, GraphicsWork? graphics = null, double? igpuW = null, double delta = 1)
        => Samples.At(at, delta, cpuLoad: load) with { Graphics = graphics, IGpuW = igpuW };

    /// <summary>A watch that looks every tick, so each tick is split by its own work, its names read as asked.</summary>
    private AppWatch Watch(TimeSpan? lookEvery = null) => new(_processes, new AppHoursRepository(_database.Db), front =>
    {
        front.Clear();
        front.AddRange(_front);
    }, lookEvery ?? TimeSpan.Zero, AppNames.Inline(_processes.DisplayName));

    private void Tick(AppWatch watch, DateTimeOffset at, double cpuW = 3600, double gpuW = 0, GraphicsWork? graphics = null, double? igpuW = null,
        double load = 0.5, double gapSeconds = 60, bool away = false)
        => watch.Observe(Reading(at, cpuW, gpuW, load), Sample(at, load, graphics, igpuW), gapSeconds, away);

    private Dictionary<string, AppHourRow> Stored(DateTimeOffset hour)
        => new AppHoursRepository(_database.Db).ReadHour(hour).ToDictionary(row => row.Key);

    /// <summary>Five-second ticks, the loop's unwatched pace, from <paramref name="from"/> at <paramref name="cpuW"/>; the
    /// last one's end.</summary>
    private static DateTimeOffset Fives(AppWatch watch, DateTimeOffset from, int ticks, double cpuW, bool away, double gapSeconds = 60)
    {
        var at = from;
        for (var i = 0; i < ticks; i++)
        {
            at = at.AddSeconds(5);
            watch.Observe(Reading(at, cpuW, delta: 5), Sample(at, delta: 5), gapSeconds, away);
        }
        return at;
    }

    private const string Me = "S-1-5-21-1-2-3-1001";
    private const string Someone = "S-1-5-21-1-2-3-1002";
    private const string Notepad = @"c:\program files\notepad++\notepad++.exe";

    /// <summary>Windows' own (the kernel, a service under the Windows folder, the registry), two of my apps (one a Store
    /// app), someone else's app and a service of PowerLedger's own, run by SYSTEM: 1000 cycles a read in all.</summary>
    private void AddMachine()
    {
        _processes.Add(new FakeProcesses.Fake(4, "System", session: 0), 50, 50);
        _processes.Add(new FakeProcesses.Fake(100, "svchost.exe", session: 0, path: @"C:\WINDOWS\System32\svchost.exe", sid: "S-1-5-18"), 50, 50);
        _processes.Add(new FakeProcesses.Fake(120, "Registry", session: 0));
        _processes.Add(new FakeProcesses.Fake(200, "chrome.exe", session: 1, path: ChromePath, sid: Me), 600, 600);
        _processes.Add(new FakeProcesses.Fake(300, "CalculatorApp.exe", session: 1, path: CalculatorPath, package: CalculatorFamily, sid: Me), 200, 200);
        _processes.Add(new FakeProcesses.Fake(400, "notepad++.exe", session: 2, path: @"C:\Program Files\Notepad++\notepad++.exe", sid: Someone), 100, 100);
        _processes.Add(new FakeProcesses.Fake(500, "PowerLedger.Service.exe", session: 0, path: @"C:\Program Files\PowerLedger\Service\PowerLedger.Service.exe", sid: "S-1-5-18"));
    }

    [Fact]
    public void Each_app_takes_its_cycles_share_of_the_processor_tagged_with_who_ran_it_and_windows_is_one_row()
    {
        AddMachine();
        using var watch = Watch();
        watch.Start();
        Tick(watch, Nine.AddSeconds(1));
        watch.Write();

        var rows = Stored(Nine);
        rows.Keys.ShouldBe([Chrome, Calculator, AppKeys.Windows, Notepad], ignoreOrder: true);   // PowerLedger used nothing
        (rows[Chrome].User, rows[Calculator].User, rows[Notepad].User, rows[AppKeys.Windows].User)
            .ShouldBe((AppUsers.Of(Me), AppUsers.Of(Me), AppUsers.Of(Someone), AppUsers.Machine));   // review items 8 and 10
        rows[Chrome].CpuWh.ShouldBe(0.6, 1e-12);
        (rows[Chrome].Name, rows[Chrome].Path, rows[Chrome].RunSeconds, rows[Chrome].FrontSeconds).ShouldBe(("Name of chrome", ChromePath, 1.0, 0.0));
        rows[Calculator].CpuWh.ShouldBe(0.2, 1e-12);
        (rows[Calculator].Name, rows[Calculator].Path).ShouldBe(("Name of CalculatorApp", CalculatorPath));
        rows[AppKeys.Windows].CpuWh.ShouldBe(0.1, 1e-12);
        rows[Notepad].CpuWh.ShouldBe(0.1, 1e-12);
        rows.Values.Sum(row => row.CpuWh).ShouldBe(1, 1e-12);
    }

    [Fact]
    public void Busy_time_nobody_running_explains_goes_to_closed_programs_and_the_drivers_time_to_windows()
    {
        var chrome = _processes.Add(new FakeProcesses.Fake(200, "chrome.exe", path: ChromePath), 600, 600);
        _processes.ClosedPerRead = 300;
        _processes.DriversPerRead = 100;
        using var watch = Watch();
        watch.Start();
        Tick(watch, Nine.AddSeconds(1));                            // busy 1000: chrome 600, drivers 100, nobody 300

        chrome.Running = false;                                     // chrome ends and a game starts between two looks
        _processes.Add(new FakeProcesses.Fake(200, "game.exe", path: @"D:\Games\game.exe", created: 2), 400, 400);
        Tick(watch, Nine.AddSeconds(2));                            // busy 800: the game 400 since it started
        watch.Write();

        var rows = Stored(Nine);
        rows[Chrome].CpuWh.ShouldBe(0.6, 1e-12);
        rows[@"d:\games\game.exe"].CpuWh.ShouldBe(0.5, 1e-12);
        rows[AppKeys.Windows].CpuWh.ShouldBe(0.1 + 0.125, 1e-12);
        rows[AppKeys.Closed].CpuWh.ShouldBe(0.3 + 0.375, 1e-12);
        rows.Values.Sum(row => row.CpuWh).ShouldBe(2, 1e-12);
    }

    [Fact]
    public void What_the_processor_draws_at_rest_goes_to_idle_once_learned()
    {
        _processes.Add(new FakeProcesses.Fake(200, "chrome.exe", path: ChromePath), 10, 10);
        using var watch = Watch();
        watch.Start();
        for (var s = 1; s <= 120; s++) Tick(watch, Nine.AddSeconds(s), cpuW: 2, load: 0.01);
        watch.Write();
        var quiet = Stored(Nine);

        Tick(watch, Nine.AddSeconds(121), cpuW: 10, load: 0.6);
        watch.Write();
        var rows = Stored(Nine);
        (rows[AppKeys.Idle].CpuWh - quiet[AppKeys.Idle].CpuWh).ShouldBe(2 / 3600.0, 1e-12);
        (rows[Chrome].CpuWh - quiet[Chrome].CpuWh).ShouldBe(8 / 3600.0, 1e-12);
        rows.Values.Sum(row => row.CpuWh).ShouldBe((120 * 2 + 10) / 3600.0, 1e-12);
    }

    /// <summary>Plan AF: power above rest goes to work above rest. What the processor draws at rest already holds the quiet
    /// work of the apps running then, so a busy loop is given all the power above rest, and the apps doing just what they
    /// do at rest none of it, though their cycles now run at the loop's clock speed.</summary>
    [Fact]
    public void A_busy_loop_is_given_the_power_above_rest_and_apps_doing_their_quiet_work_none_of_it()
    {
        _processes.Add(new FakeProcesses.Fake(200, "chrome.exe", path: ChromePath, sid: Me), 100, 100);
        _processes.Add(new FakeProcesses.Fake(100, "svchost.exe", session: 0, path: @"C:\WINDOWS\System32\svchost.exe", sid: "S-1-5-18"), 50, 50);
        using var watch = Watch();
        watch.Start();
        for (var s = 1; s <= 120; s++) Tick(watch, Nine.AddSeconds(s), cpuW: 2, load: 0.01);
        watch.Write();
        var quiet = Stored(Nine);

        _processes.Add(new FakeProcesses.Fake(300, "spin.exe", path: @"D:\spin.exe", sid: Me), 1000, 1000);
        for (var s = 121; s <= 130; s++) Tick(watch, Nine.AddSeconds(s), cpuW: 12, load: 0.2);
        watch.Write();
        var rows = Stored(Nine);

        rows[@"d:\spin.exe"].CpuWh.ShouldBe(10 * 10 / 3600.0, 1e-12);                   // ten seconds of the 10 W above rest
        (rows[Chrome].CpuWh - quiet[Chrome].CpuWh).ShouldBe(0, 1e-12);
        (rows[AppKeys.Windows].CpuWh - quiet[AppKeys.Windows].CpuWh).ShouldBe(0, 1e-12);
        (rows[AppKeys.Idle].CpuWh - quiet[AppKeys.Idle].CpuWh).ShouldBe(10 * 2 / 3600.0, 1e-12);
        rows.Values.Sum(row => row.CpuWh).ShouldBe(((120 * 2) + (10 * 12)) / 3600.0, 1e-12);
    }

    /// <summary>Plan AF: an app working above its quiet rate is given its share of the power above rest by that excess.</summary>
    [Fact]
    public void An_app_working_above_its_quiet_rate_shares_the_power_above_rest_by_its_excess()
    {
        var chrome = _processes.Add(new FakeProcesses.Fake(200, "chrome.exe", path: ChromePath, sid: Me), 100, 100);
        using var watch = Watch();
        watch.Start();
        for (var s = 1; s <= 120; s++) Tick(watch, Nine.AddSeconds(s), cpuW: 2, load: 0.01);
        watch.Write();
        var quiet = Stored(Nine);

        chrome.CyclesPerRead = 400;                                 // 300 above its quiet 100
        chrome.TimePerRead = 400;
        _processes.Add(new FakeProcesses.Fake(300, "spin.exe", path: @"D:\spin.exe", sid: Me), 900, 900);
        Tick(watch, Nine.AddSeconds(121), cpuW: 14, load: 0.2);
        watch.Write();
        var rows = Stored(Nine);

        (rows[Chrome].CpuWh - quiet[Chrome].CpuWh).ShouldBe(12 * 0.25 / 3600.0, 1e-12);
        rows[@"d:\spin.exe"].CpuWh.ShouldBe(12 * 0.75 / 3600.0, 1e-12);
    }

    [Fact]
    public void A_cards_working_energy_goes_by_time_on_its_engines_or_else_follows_the_processor()
    {
        AddMachine();
        using var watch = Watch();
        watch.Start();
        var graphics = new GraphicsWork(new Dictionary<uint, GraphicsTime>
        {
            [200] = new(CardLoad: 300, CardAny: 300, ProcessorLoad: 0, ProcessorAny: 0),
            [999] = new(CardLoad: 100, CardAny: 100, ProcessorLoad: 0, ProcessorAny: 0),    // a game that has closed since
        });
        Tick(watch, Nine.AddSeconds(1), cpuW: 0, gpuW: 3600, graphics: graphics);
        watch.Write();
        var rows = Stored(Nine);
        rows[Chrome].GpuWh.ShouldBe(0.75, 1e-12);
        rows[AppKeys.Closed].GpuWh.ShouldBe(0.25, 1e-12);

        Tick(watch, Nine.AddSeconds(2), cpuW: 0, gpuW: 3600, graphics: null);   // nothing reads the card's engines
        watch.Write();
        rows = Stored(Nine);
        rows[Chrome].GpuWh.ShouldBe(0.75 + 0.6, 1e-12);
        rows[Calculator].GpuWh.ShouldBe(0.2, 1e-12);
        rows.Values.Sum(row => row.GpuWh).ShouldBe(2, 1e-12);
    }

    [Fact]
    public void The_processors_graphics_on_their_rail_go_by_time_on_their_engines()
    {
        AddMachine();
        using var watch = Watch();
        watch.Start();
        var graphics = new GraphicsWork(new Dictionary<uint, GraphicsTime> { [300] = new(0, 0, ProcessorLoad: 50, ProcessorAny: 80) });
        Tick(watch, Nine.AddSeconds(1), cpuW: 3600, graphics: graphics, igpuW: 900);   // a quarter of the package
        watch.Write();
        var rows = Stored(Nine);
        rows[Calculator].CpuWh.ShouldBe(0.25 + 0.75 * 0.2, 1e-12);
        rows[Chrome].CpuWh.ShouldBe(0.75 * 0.6, 1e-12);
        rows.Values.Sum(row => row.CpuWh).ShouldBe(1, 1e-12);
    }

    [Fact]
    public void The_app_in_front_and_each_app_running_count_their_time_once_a_tick()
    {
        AddMachine();
        _processes.Add(new FakeProcesses.Fake(201, "chrome.exe", path: ChromePath), 0, 0);   // a second chrome process
        using var watch = Watch();
        watch.Start();
        _front.AddRange([200, 400]);                                // my chrome, and someone's notepad++ in their session
        Tick(watch, Nine.AddSeconds(1));
        _front.Clear();
        Tick(watch, Nine.AddSeconds(2));
        watch.Write();
        var rows = Stored(Nine);
        (rows[Chrome].RunSeconds, rows[Chrome].FrontSeconds).ShouldBe((2.0, 1.0));
        (rows[Notepad].RunSeconds, rows[Notepad].FrontSeconds).ShouldBe((2.0, 1.0));
        rows[AppKeys.Windows].RunSeconds.ShouldBe(2);
    }

    [Fact]
    public void A_gap_books_nothing_and_the_next_tick_counts_only_what_ran_since()
    {
        var chrome = _processes.Add(new FakeProcesses.Fake(200, "chrome.exe", path: ChromePath), 600, 600);
        var other = _processes.Add(new FakeProcesses.Fake(300, "game.exe", path: @"D:\Games\game.exe"), 0, 0);
        using var watch = Watch();
        watch.Start();
        Tick(watch, Nine.AddSeconds(1), gapSeconds: 0);             // reaches back across a sleep
        Tick(watch, Nine.AddSeconds(2), gapSeconds: 0.5);           // longer than the gap threshold
        chrome.CyclesPerRead = 0;
        other.CyclesPerRead = 100;
        Tick(watch, Nine.AddSeconds(3));
        watch.Write();
        var rows = Stored(Nine);
        rows.ContainsKey(Chrome).ShouldBeFalse();
        rows[@"d:\games\game.exe"].CpuWh.ShouldBe(1, 1e-12);
        rows[@"d:\games\game.exe"].RunSeconds.ShouldBe(1);
    }

    [Fact]
    public void A_restart_inside_the_hour_carries_on_from_what_the_last_run_wrote()
    {
        AddMachine();
        using (var first = Watch())
        {
            first.Start();
            Tick(first, Nine.AddSeconds(1));
            first.Write();
        }
        using var second = Watch();
        second.Start();
        Tick(second, Nine.AddSeconds(30));
        Tick(second, Nine.AddSeconds(31));
        second.Write();
        var rows = Stored(Nine);
        rows[Chrome].CpuWh.ShouldBe(1.8, 1e-12);
        rows[Chrome].RunSeconds.ShouldBe(3);
        rows.Values.Sum(row => row.CpuWh).ShouldBe(3, 1e-12);
    }

    [Fact]
    public void Each_tick_goes_to_the_hour_of_its_timestamp_and_both_hours_are_written()
    {
        AddMachine();
        using var watch = Watch();
        watch.Start();
        Tick(watch, Nine.AddSeconds(3599));
        Tick(watch, Nine.AddSeconds(3600));
        Tick(watch, Nine.AddSeconds(3601));
        watch.Write();
        Stored(Nine).Values.Sum(row => row.CpuWh).ShouldBe(1, 1e-12);
        Stored(Nine.AddHours(1)).Values.Sum(row => row.CpuWh).ShouldBe(2, 1e-12);
    }

    [Fact]
    public void A_look_windows_will_not_give_books_the_tick_to_idle_at_rest_and_other_apps_beyond()
    {
        AddMachine();
        using var watch = Watch();
        watch.Start();
        _processes.Failing = true;
        Tick(watch, Nine.AddSeconds(1));
        watch.Write();
        var rows = Stored(Nine);
        rows.Keys.ShouldBe([AppKeys.Other]);
        rows[AppKeys.Other].CpuWh.ShouldBe(1, 1e-12);
    }

    [Fact]
    public void At_a_one_second_pace_the_ticks_wait_for_a_look_every_five_seconds_and_a_write_looks_at_once()
    {
        var chrome = _processes.Add(new FakeProcesses.Fake(200, "chrome.exe", path: ChromePath), 600, 600);
        var game = _processes.Add(new FakeProcesses.Fake(300, "game.exe", path: @"D:\Games\game.exe"), 0, 0);
        using var watch = Watch(AppWatch.LookEvery);
        watch.Start();
        for (var s = 1; s <= 4; s++) Tick(watch, Nine.AddSeconds(s));
        watch.Looks.ShouldBe(1);

        chrome.CyclesPerRead = 0;                                   // what ran up to the fifth tick's look: the game alone
        game.CyclesPerRead = 600;
        Tick(watch, Nine.AddSeconds(5));
        watch.Looks.ShouldBe(2);
        Tick(watch, Nine.AddSeconds(6));
        watch.Looks.ShouldBe(2);
        watch.Write();
        watch.Looks.ShouldBe(3);

        var rows = Stored(Nine);
        rows.Keys.ShouldBe([@"d:\games\game.exe"]);
        rows[@"d:\games\game.exe"].CpuWh.ShouldBe(6, 1e-12);       // all six ticks, split by the work of their own time
        rows[@"d:\games\game.exe"].RunSeconds.ShouldBe(6);
    }

    /// <summary>Review item 5: two versions of one app running side by side, as while it updates, are one line; Windows'
    /// own Defender, which lives outside the Windows folder, is Windows'.</summary>
    [Fact]
    public void An_app_is_one_line_across_its_versions_and_defender_is_windows()
    {
        _processes.Add(new FakeProcesses.Fake(200, "Discord.exe", path: @"C:\Users\Ann\AppData\Local\Discord\app-1.0.9001\Discord.exe", sid: Me), 300, 300);
        _processes.Add(new FakeProcesses.Fake(201, "Discord.exe", path: @"C:\Users\Ann\AppData\Local\Discord\app-1.0.9002\Discord.exe", sid: Me), 300, 300);
        _processes.Add(new FakeProcesses.Fake(300, "MsMpEng.exe", session: 0, path: @"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18.24090.11-0\MsMpEng.exe", sid: "S-1-5-18"), 400, 400);
        using var watch = Watch();
        watch.Start();
        Tick(watch, Nine.AddSeconds(1));
        watch.Write();
        var rows = Stored(Nine);
        rows.Keys.ShouldBe([@"c:\users\ann\appdata\local\discord\discord.exe", AppKeys.Windows], ignoreOrder: true);
        rows[@"c:\users\ann\appdata\local\discord\discord.exe"].CpuWh.ShouldBe(0.6, 1e-12);
    }

    /// <summary>Review item 6: an app's WebView2 processes are the app's, through each one's parent up to the app that
    /// started them; a WebView2 whose app has gone, or whose parent's id names a later process, stays WebView2.</summary>
    [Fact]
    public void An_apps_webview2_processes_are_the_apps()
    {
        const string WebView = @"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\130.0.2849.80\msedgewebview2.exe";
        _processes.Add(new FakeProcesses.Fake(700, "ms-teams.exe", path: @"C:\Program Files\WindowsApps\MSTeams_24.1.0.0_x64__8wekyb3d8bbwe\ms-teams.exe",
            package: "MSTeams_8wekyb3d8bbwe", sid: Me, created: 10), 100, 100);
        _processes.Add(new FakeProcesses.Fake(701, "msedgewebview2.exe", path: WebView, sid: Me, created: 11, parent: 700), 200, 200);
        _processes.Add(new FakeProcesses.Fake(702, "msedgewebview2.exe", path: WebView, sid: Me, created: 12, parent: 701), 300, 300);
        _processes.Add(new FakeProcesses.Fake(800, "msedgewebview2.exe", path: WebView, sid: Me, created: 5, parent: 700), 400, 400);   // older than 700
        using var watch = Watch();
        watch.Start();
        Tick(watch, Nine.AddSeconds(1));
        watch.Write();
        var rows = Stored(Nine);
        rows["pkg:MSTeams_8wekyb3d8bbwe"].CpuWh.ShouldBe(0.6, 1e-12);
        rows[@"c:\program files (x86)\microsoft\edgewebview\application\msedgewebview2.exe"].CpuWh.ShouldBe(0.4, 1e-12);
    }

    /// <summary>Plan AG: each look names its busiest apps by their power above rest over the look, most first, with whether
    /// each held the window in front and who ran it; Windows, idle and closed programs are no app here.</summary>
    [Fact]
    public void Each_look_names_its_busiest_apps_by_their_power_above_rest_and_whether_each_was_in_front()
    {
        AddMachine();
        using var watch = Watch();
        watch.Start();
        watch.TakeLive().ShouldBeNull();                            // the first look has no ticks to split
        _front.Add(300);                                            // my calculator
        Tick(watch, Nine.AddSeconds(1));                            // a watt-hour in a second: 3600 W to split

        var live = watch.TakeLive().ShouldNotBeNull();
        live.Select(app => app.Key).ShouldBe([Chrome, Calculator, Notepad]);
        live.Select(app => app.Watts).ShouldBe([2160, 720, 360], 1e-9);
        live.Select(app => app.Front).ShouldBe([false, true, false]);
        live.Select(app => app.User).ShouldBe([AppUsers.Of(Me), AppUsers.Of(Me), AppUsers.Of(Someone)]);
        (live[0].Name, live[0].Path).ShouldBe(("Name of chrome", ChromePath));
        watch.TakeLive().ShouldBeNull();                            // taken: no look since
    }

    [Fact]
    public void A_look_names_at_most_its_five_busiest_apps()
    {
        for (uint i = 0; i < 7; i++) _processes.Add(new FakeProcesses.Fake(600 + i, $"app{i}.exe", path: $@"D:\Apps\app{i}.exe"), 100 * (i + 1), 100 * (i + 1));
        using var watch = Watch();
        watch.Start();
        Tick(watch, Nine.AddSeconds(1));
        watch.TakeLive().ShouldNotBeNull().Select(app => app.Key)
            .ShouldBe([@"d:\apps\app6.exe", @"d:\apps\app5.exe", @"d:\apps\app4.exe", @"d:\apps\app3.exe", @"d:\apps\app2.exe"]);
    }

    /// <summary>At a one-second pace a look comes every fifth tick: its apps' watts are over all five, and an app in front
    /// for any of them was in front in the look. A write's look names the ticks since.</summary>
    [Fact]
    public void At_a_one_second_pace_a_look_names_the_power_over_its_five_ticks()
    {
        _processes.Add(new FakeProcesses.Fake(200, "chrome.exe", path: ChromePath), 600, 600);
        using var watch = Watch(AppWatch.LookEvery);
        watch.Start();
        for (var s = 1; s <= 4; s++)
        {
            if (s == 2) _front.Add(200);
            if (s == 3) _front.Clear();
            Tick(watch, Nine.AddSeconds(s), cpuW: 3600 * s);
            watch.TakeLive().ShouldBeNull();
        }
        Tick(watch, Nine.AddSeconds(5), cpuW: 3600 * 5);
        var live = watch.TakeLive().ShouldNotBeNull().ShouldHaveSingleItem();
        (live.Key, live.Front).ShouldBe((Chrome, true));
        live.Watts.ShouldBe(3600 * 15 / 5.0, 1e-9);                 // 1 + 2 + 3 + 4 + 5 Wh over five seconds

        Tick(watch, Nine.AddSeconds(6), cpuW: 7200);
        watch.TakeLive().ShouldBeNull();
        watch.Write();
        watch.TakeLive().ShouldNotBeNull().ShouldHaveSingleItem().Watts.ShouldBe(7200, 1e-9);
    }

    [Fact]
    public void A_look_windows_will_not_give_names_no_apps_and_one_with_nothing_working_names_none()
    {
        AddMachine();
        using var watch = Watch();
        watch.Start();
        _processes.Failing = true;
        Tick(watch, Nine.AddSeconds(1));
        watch.TakeLive().ShouldNotBeNull().ShouldBeEmpty();

        _processes.Failing = false;
        Tick(watch, Nine.AddSeconds(2));
        foreach (var process in _processes.Processes) process.CyclesPerRead = 0;
        Tick(watch, Nine.AddSeconds(3), cpuW: 0);
        watch.TakeLive().ShouldNotBeNull().ShouldBeEmpty();
    }

    /// <summary>A frame must stay under the pipe's 64 KB whatever the paths: an app whose key is too long to name is left out
    /// of the look's list, a path too long goes without, and a long name is cut short. Its energy is booked all the same.</summary>
    [Fact]
    public void A_look_leaves_out_what_would_not_fit_on_the_pipe_and_books_it_all_the_same()
    {
        var deep = @"D:\" + string.Join('\\', Enumerable.Repeat("folder", 80)) + @"\deep.exe";
        _processes.Add(new FakeProcesses.Fake(200, "deep.exe", path: deep), 600, 600);
        _processes.Add(new FakeProcesses.Fake(300, "game.exe", path: @"D:\Games\game.exe"), 300, 300);
        using var watch = Watch();
        watch.Start();
        Tick(watch, Nine.AddSeconds(1));
        watch.TakeLive().ShouldNotBeNull().Select(app => app.Key).ShouldBe([@"d:\games\game.exe"]);
        watch.Write();
        Stored(Nine)[deep.ToLowerInvariant()].CpuWh.ShouldBe(2 / 3.0, 1e-12);
    }

    /// <summary>Plan AG: what each app is given while nobody is at the PC also counts as away, idle's resting part tick by
    /// tick among them, so an hour's away figures add up to the processor and graphics energy of its away ticks.</summary>
    [Fact]
    public void What_each_app_is_given_while_nobody_is_at_the_pc_also_counts_as_away()
    {
        AddMachine();
        using var watch = Watch();
        watch.Start();
        for (var s = 1; s <= 120; s++) Tick(watch, Nine.AddSeconds(s), cpuW: 2, load: 0.01, away: s > 60);   // a resting draw to learn
        watch.Write();
        var quiet = Stored(Nine);
        quiet.Values.Sum(row => row.AwayWh).ShouldBe(60 * 2 / 3600.0, 1e-12);

        Tick(watch, Nine.AddSeconds(121), cpuW: 3600, gpuW: 1800, away: true);
        Tick(watch, Nine.AddSeconds(122), cpuW: 3600, gpuW: 1800);
        watch.Write();
        var rows = Stored(Nine);
        var chrome = rows[Chrome];
        (chrome.AwayWh - quiet[Chrome].AwayWh).ShouldBe((chrome.CpuWh + chrome.GpuWh - quiet[Chrome].CpuWh - quiet[Chrome].GpuWh) / 2, 1e-12);
        (rows[AppKeys.Idle].AwayWh - quiet[AppKeys.Idle].AwayWh).ShouldBe(2 / 3600.0, 1e-12);
        rows.Values.Sum(row => row.AwayWh).ShouldBe((60 * 2 / 3600.0) + 1.5, 1e-12);   // the away tick's watt-hour and a half
    }

    /// <summary>Ticks pooled for one look give each app the share of its energy the pool drew while nobody was there.</summary>
    [Fact]
    public void Ticks_pooled_for_one_look_give_each_app_the_away_share_of_its_energy()
    {
        _processes.Add(new FakeProcesses.Fake(200, "chrome.exe", path: ChromePath), 600, 600);
        _processes.Add(new FakeProcesses.Fake(300, "game.exe", path: @"D:\Games\game.exe"), 400, 400);
        using var watch = Watch(AppWatch.LookEvery);
        watch.Start();
        for (var s = 1; s <= 5; s++) Tick(watch, Nine.AddSeconds(s), cpuW: 3600 * s, away: s >= 4);   // 9 of the 15 Wh away
        watch.Write();
        var rows = Stored(Nine);
        rows[Chrome].CpuWh.ShouldBe(9, 1e-12);
        rows[Chrome].AwayWh.ShouldBe(9 * 9 / 15.0, 1e-12);
        rows[@"d:\games\game.exe"].AwayWh.ShouldBe(6 * 9 / 15.0, 1e-12);
    }

    /// <summary>Plan AG: once someone is back, the time away just over is kept, with what each app was given of it and how
    /// long it kept the PC busy then; Windows' own among them, idle and closed programs not.</summary>
    [Fact]
    public void Once_someone_is_back_the_time_away_is_kept_with_the_apps_that_kept_the_pc_busy()
    {
        AddMachine();
        using var watch = Watch();
        watch.Start();
        var left = Fives(watch, Nine, 6, cpuW: 36, away: false);    // half a minute there
        var back = Fives(watch, left, 180, cpuW: 36, away: true);   // fifteen minutes away at 36 W: 9 Wh
        Fives(watch, back, 1, cpuW: 36, away: false);
        new AppHoursRepository(_database.Db).ReadAway().ShouldBeNull();   // kept with the next write
        watch.Write();

        var away = new AppHoursRepository(_database.Db).ReadAway().ShouldNotBeNull();
        (away.From, away.To).ShouldBe((left, back));
        away.Apps.Select(app => (app.Key, app.Name)).ShouldBe(
            [(Chrome, "Name of chrome"), (Calculator, "Name of CalculatorApp"), (AppKeys.Windows, "Windows"), (Notepad, "Name of notepad++")]);
        away.Apps.Select(app => app.Wh).ShouldBe([5.4, 1.8, 0.9, 0.9], 1e-9);
        away.Apps.Select(app => app.BusySeconds).ShouldBe([900.0, 900, 900, 900]);
        (away.Apps[0].User, away.Apps[0].Path, away.Apps[3].User).ShouldBe((AppUsers.Of(Me), ChromePath, AppUsers.Of(Someone)));
    }

    /// <summary>An app drawing under a watt above rest while nobody was there is given its energy but kept nothing busy;
    /// a sleep with nobody there leaves the time away open.</summary>
    [Fact]
    public void An_app_under_a_watt_kept_nothing_busy_and_a_sleep_leaves_the_time_away_open()
    {
        _processes.Add(new FakeProcesses.Fake(200, "chrome.exe", path: ChromePath), 990, 990);
        _processes.Add(new FakeProcesses.Fake(300, "quiet.exe", path: @"D:\quiet.exe"), 10, 10);
        using var watch = Watch();
        watch.Start();
        var asleep = Fives(watch, Nine, 90, cpuW: 50, away: true);  // quiet.exe draws 0.5 W
        var woke = Fives(watch, asleep.AddHours(1), 1, cpuW: 50, away: true, gapSeconds: 0);   // the tick across a sleep
        var back = Fives(watch, woke, 90, cpuW: 50, away: true);
        Fives(watch, back, 1, cpuW: 50, away: false);
        watch.Write();
        var away = new AppHoursRepository(_database.Db).ReadAway().ShouldNotBeNull();
        (away.From, away.To).ShouldBe((Nine, back));
        away.Apps.Single(app => app.Key == @"d:\quiet.exe").BusySeconds.ShouldBe(0);
        away.Apps.Single(app => app.Key == Chrome).BusySeconds.ShouldBe(900);
    }

    [Fact]
    public void A_short_time_away_is_not_kept_and_one_under_way_ends_with_the_service()
    {
        AddMachine();
        using var watch = Watch();
        watch.Start();
        var back = Fives(watch, Nine, 60, cpuW: 36, away: true);    // five minutes
        Fives(watch, back, 1, cpuW: 36, away: false);
        watch.Write();
        new AppHoursRepository(_database.Db).ReadAway().ShouldBeNull();

        var end = Fives(watch, Nine.AddHours(1), 150, cpuW: 36, away: true);
        watch.EndAway();
        watch.Write();
        var away = new AppHoursRepository(_database.Db).ReadAway().ShouldNotBeNull();
        (away.From, away.To).ShouldBe((Nine.AddHours(1), end));
        away.Apps[0].Wh.ShouldBe(150 * 5 * 36 / 3600.0 * 0.6, 1e-9);
    }

    [Theory]
    [InlineData(false, true, 0, false)]
    [InlineData(true, true, 0, true)]                               // the session locked
    [InlineData(false, false, 0, true)]                             // the display off
    [InlineData(false, true, 300, true)]                            // no input for the idle threshold, however busy the PC
    [InlineData(false, true, 299, false)]
    public void Nobody_is_at_the_pc_while_the_session_is_locked_the_display_off_or_the_user_idle_past_the_threshold(bool locked, bool displayOn, double idle, bool away)
        => AppWatch.NobodyAt(Sample(Nine) with { SessionLocked = locked, DisplayOn = displayOn, UserIdleSeconds = idle }, 300).ShouldBe(away);

    [Fact]
    public void A_process_is_opened_once_for_its_image_however_long_it_runs()
    {
        AddMachine();
        using var watch = Watch();
        watch.Start();
        var opens = _processes.Opens;
        for (var s = 1; s <= 10; s++) Tick(watch, Nine.AddSeconds(s));
        _processes.Opens.ShouldBe(opens);
    }
}
