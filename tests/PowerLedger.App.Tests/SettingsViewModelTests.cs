using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using PowerLedger.Contracts;
using PowerLedger.Core;
using Shouldly;

namespace PowerLedger.App.Tests;

public class SettingsViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 15, 14, 30, 0, TimeSpan.Zero);
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private readonly FakeLink _link = new();
    private readonly FakeMachineHistory _history = new();
    private readonly FakeUiSettings _ui = new();
    private readonly FakeTimeProvider _clock = new(Now);

    private SettingsViewModel Model() => new(_link, _history, _ui, UiThreads.Inline, _clock, TimeZoneInfo.Utc, English, "USD");

    /// <summary>Runs what the service's answers left for the UI thread, and whatever that leaves in turn.</summary>
    private static void Answer(Queue<Action> answers)
    {
        while (answers.TryDequeue(out var next)) next();
    }

    [Fact]
    public void Showing_it_reads_the_service_the_tariffs_and_the_detection()
    {
        _link.Connect(true);
        var model = Model();
        model.Show();

        model.Service.IsLoaded.ShouldBeTrue();
        model.TariffHistory.ShouldBe(new[] { "From 1 Aug 2026 · $0.17 / kWh" });
        model.Detected.ShouldBe("Laptop · Core i7-1165G7 · GeForce MX330 · 2 × DDR4 · 1 SSD · 15.3 in panel · 1 display");
        model.Notice.ShouldBeNull();
        model.Calibration.ShouldBe("Learning on battery: 15m of 30m needed.");
        model.Sources.Select(s => s.Name).ShouldBe(new[] { "Processor energy meter", "Battery" });
        model.Sources[0].State.ShouldBe("working");
        model.ServiceState.ShouldBe("Service 0.1.0 · 10 readings since 1 Jan 1970 00:00");
        model.Database.ShouldBe("31 MB");
    }

    /// <summary>Plan AG: a desktop learns from a measured total rather than a battery, and is told so.</summary>
    [Fact]
    public void A_desktop_with_nothing_measured_yet_is_told_it_learns_from_a_meter_rather_than_on_battery()
    {
        _link.Settings = ServiceSettings.Default with { Profile = MachineProfile.DefaultDesktop };
        _link.Connect(true);
        var model = Model();
        model.Show();

        model.Calibration.ShouldBe(NothingMeasured);
        _clock.Advance(SettingsViewModel.StatusEvery);
        model.Calibration.ShouldBe(NothingMeasured);
    }

    [Fact]
    public void A_desktop_whose_total_is_measured_from_a_ups_or_power_supply_is_not_told_its_readings_are_estimated()
    {
        _link.Settings = ServiceSettings.Default with { Profile = MachineProfile.DefaultDesktop };
        _link.Status = Statuses.Running() with { Last = Frames.At(Now, quality: Quality.Measured) with { Total = TotalSource.PowerSupply } };
        _link.Connect(true);
        var model = Model();
        model.Show();

        model.Calibration.ShouldBe("A smart plug, UPS or meter measures its readings.");

        // A UPS that only gives its load as a share of its rated VA is stored as Estimated, so it still reads so here.
        _link.Status = Statuses.Running() with { Last = Frames.At(Now, quality: Quality.Estimated) with { Total = TotalSource.Ups } };
        _clock.Advance(SettingsViewModel.StatusEvery);
        model.Calibration.ShouldBe(NothingMeasured);
    }

    [Fact]
    public void A_desktop_says_how_far_it_has_learned_from_a_meter_and_once_learned_what_the_pc_draws_for_each_modelled_watt()
    {
        _link.Settings = ServiceSettings.Default with { Profile = MachineProfile.DefaultDesktop };
        var running = Statuses.Running();
        _link.Status = running with { Calibration = running.Calibration with { Wall = new WallCalibrationStatus(600, 1800, 0, 12) } };
        _link.Connect(true);
        var model = Model();
        model.Show();

        model.Calibration.ShouldBe("Learning from what measures this PC: 10m of 30m needed.");

        _link.Status = running with { Calibration = running.Calibration with { Wall = new WallCalibrationStatus(7200, 1800, 2, 12, 1.08) } };
        _clock.Advance(SettingsViewModel.StatusEvery);
        model.Calibration.ShouldBe(
            "Learned from 2h 00m of readings by a smart plug, UPS or meter, so its readings stay calibrated without one; the PC draws 1.08 W at the wall for each watt the model counts.");
    }

    private const string NothingMeasured = "A desktop learns from a smart plug, UPS or power meter while one measures it. None has yet, so its readings are estimated.";

    [Fact]
    public void A_calibrated_laptop_is_told_what_the_rest_of_it_adds_for_each_cpu_watt_once_that_is_learned()
    {
        _link.Status = Statuses.Running() with { Calibration = new CalibrationStatus(900, 1800, 5, 12) };
        _link.Connect(true);
        var model = Model();
        model.Show();
        model.Calibration.ShouldBe("Learned from 15m on battery; 5 of 12 brightness levels trusted.");

        _link.Status = Statuses.Running() with { Calibration = new CalibrationStatus(900, 1800, 5, 12, RestPerCpuWatt: 0.583) };
        _clock.Advance(SettingsViewModel.StatusEvery);
        model.Calibration.ShouldBe("Learned from 15m on battery; 5 of 12 brightness levels trusted; the rest of the laptop adds 0.58 W for each CPU watt.");
    }

    [Fact]
    public void About_names_the_arc_gpu_ups_and_power_supply_sources_and_says_when_the_ups_has_found_nothing()
    {
        _link.Status = Statuses.Running() with
        {
            Sources =
            [
                new SourceStatus("arc-gpu", false, "no Intel Arc discrete GPU", 0, null),
                new SourceStatus("ups", true, "no UPS found on USB", 0, null),
                new SourceStatus("power-supply", true, null, 0, null),
            ],
        };
        _link.Connect(true);
        var model = Model();
        model.Show();

        model.Sources.ShouldBe(
        [
            new SourceLine("Intel Arc graphics", "not on this machine", "no Intel Arc discrete GPU"),
            new SourceLine("UPS", "note", "no UPS found on USB"),
            new SourceLine("Power supply", "working", ""),
        ]);
    }

    [Fact]
    public void Without_the_service_the_apps_own_preferences_still_work()
    {
        var model = Model();
        model.Show();

        model.Notice.ShouldBe("The service isn't running. Its settings appear when it starts; the App's own preferences below work now.");
        model.Service.IsLoaded.ShouldBeFalse();
        model.Theme = ThemeChoice.Dark;
        _ui.Changes.ShouldBe(new[] { "theme Dark" });
        model.Theme.ShouldBe(ThemeChoice.Dark);
    }

    [Fact]
    public void A_service_that_comes_up_while_settings_shows_fills_it()
    {
        var model = Model();
        model.Show();
        model.Notice.ShouldNotBeNull();

        _link.Connect(true);
        model.Service.IsLoaded.ShouldBeTrue();
        model.Notice.ShouldBeNull();
    }

    [Fact]
    public void A_co2_factor_is_read_in_the_users_culture_and_applied()
    {
        var model = Model();
        model.Co2.ShouldBe("0.48");   // the world's 481 g until the App seeds the region's

        model.Co2 = "0.23";
        model.SaveCo2.Execute(null);
        _ui.Changes.ShouldBe(new[] { "co2 0.23" });
        model.Co2Message.ShouldBe("Saved.");

        model.Co2 = "x";
        model.SaveCo2.Execute(null);
        model.Co2Message.ShouldBe("Type the kilograms of CO₂ per kWh as a number, like 0.40.");

        model.Co2 = "3";
        model.SaveCo2.Execute(null);
        model.Co2Message.ShouldBe("refused");
    }

    [Fact]
    public void Starting_with_windows_applies_when_ticked()
    {
        var model = Model();
        model.StartWithWindows.ShouldBeTrue();
        model.StartWithWindows = false;
        _ui.Changes.ShouldBe(new[] { "autostart False" });
        model.StartWithWindows.ShouldBeFalse();
    }

    [Fact]
    public void Reading_brightness_from_monitors_applies_when_ticked()
    {
        var model = Model();
        var changed = new List<string?>();
        model.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        model.ReadMonitorBrightness.ShouldBeTrue();

        model.ReadMonitorBrightness = false;

        _ui.Changes.ShouldBe(new[] { "monitor brightness False" });
        model.ReadMonitorBrightness.ShouldBeFalse();
        changed.ShouldContain(nameof(SettingsViewModel.ReadMonitorBrightness));
    }

    /// <summary>Midnight look design §1, §5: the look applies when chosen; one whose window won't open leaves the choice
    /// as it was, says why on the preferences' message line, and tells a radio that was clicked to go back.</summary>
    [Fact]
    public void The_look_applies_when_chosen_and_one_that_will_not_open_stays_as_it_was_and_says_why()
    {
        var model = Model();
        var changed = new List<string?>();
        model.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        model.Look.ShouldBe(Look.Midnight, "the default");

        model.Look = Look.Classic;

        _ui.Changes.ShouldBe(["look Classic"]);
        model.Look.ShouldBe(Look.Classic);
        model.AppMessage.ShouldBeNull();
        changed.ShouldContain(nameof(SettingsViewModel.Look));

        model.Look = Look.Classic;
        _ui.Changes.Count.ShouldBe(1);

        _ui.LookProblem = "Couldn't open the Midnight look: no XAML";
        changed.Clear();
        model.Look = Look.Midnight;

        model.Look.ShouldBe(Look.Classic);
        model.AppMessage.ShouldBe("Couldn't open the Midnight look: no XAML");
        changed.ShouldContain(nameof(SettingsViewModel.Look));
    }

    /// <summary>The one-time word about the new look (Midnight look design §1): due until retired, retired for good by
    /// Got it or by any look switch, and a failed switch retires nothing.</summary>
    [Fact]
    public void The_new_look_is_introduced_until_it_is_retired_by_got_it_or_a_switch()
    {
        var model = Model();
        var changed = new List<string?>();
        model.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        model.LookIntroduced.ShouldBeFalse();

        _ui.LookProblem = "Couldn't open the Classic look: no XAML";
        model.Look = Look.Classic;
        model.LookIntroduced.ShouldBeFalse("a switch that didn't happen retires nothing");

        model.IntroduceLook();
        model.LookIntroduced.ShouldBeTrue();
        _ui.Changes.ShouldContain("look introduced");
        changed.ShouldContain(nameof(SettingsViewModel.LookIntroduced));

        _ui.LookProblem = null;
        _ui.Current = UiPreferences.Default;
        var switched = Model();
        switched.Look = Look.Classic;
        switched.LookIntroduced.ShouldBeTrue("switching looks knows there are two");
    }

    /// <summary>Aero look design §1: Aero, once unlocked, is one of the choices, and choosing it from another look switches to it.</summary>
    [Fact]
    public void Aero_can_be_chosen_from_another_look()
    {
        _ui.Current = UiPreferences.Default with { Look = Look.Classic, AeroApproved = true };
        var model = Model();

        model.Look = Look.Aero;

        _ui.Changes.ShouldBe(["look Aero"]);
        model.Look.ShouldBe(Look.Aero);
    }

    /// <summary>Aero look design §3: the Glass section's choices are saved as a whole and raise Glass, which the look
    /// repaints from; the same choice again saves nothing.</summary>
    [Fact]
    public void Glass_settings_are_saved_when_chosen_and_raise_their_change()
    {
        var model = Model();
        var changed = new List<string?>();
        model.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        model.Glass.ShouldBe(GlassSettings.Default);

        model.Glass = model.Glass with { Style = GlassStyle.Dark, Frost = 2 };

        _ui.Changes.ShouldBe(["glass Dark"]);
        model.Glass.ShouldBe(GlassSettings.Default with { Style = GlassStyle.Dark, Frost = 1 });
        changed.ShouldBe([nameof(SettingsViewModel.Glass)]);

        model.Glass = GlassSettings.Default with { Style = GlassStyle.Dark, Frost = 1 };
        _ui.Changes.Count.ShouldBe(1);
    }

    /// <summary>Aero look design §5: the overlay's choices are saved as a whole and raise Overlay, which shows or hides it.</summary>
    [Fact]
    public void Overlay_settings_are_saved_when_chosen_and_raise_their_change()
    {
        var model = Model();
        var changed = new List<string?>();
        model.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        model.Overlay.ShouldBe(OverlaySettings.Default);

        model.Overlay = model.Overlay with { Enabled = true, Position = OverlayPosition.BottomLeft };

        _ui.Changes.ShouldBe(["overlay on BottomLeft"]);
        model.Overlay.ShouldBe(OverlaySettings.Default with { Enabled = true, Position = OverlayPosition.BottomLeft });
        changed.ShouldBe([nameof(SettingsViewModel.Overlay)]);

        model.Overlay = model.Overlay with { };
        _ui.Changes.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_calibration_reset_asks_first()
    {
        _link.Connect(true);
        var model = Model();
        model.Show();

        model.ResetCalibration.Execute(null);
        model.ConfirmingReset.ShouldBeTrue();
        _link.Writes.ShouldBeEmpty();
        model.CancelReset.Execute(null);
        model.ConfirmingReset.ShouldBeFalse();

        model.ResetCalibration.Execute(null);
        model.ResetQuestion.ShouldBe("Forget what was learned on battery?");
        await model.ConfirmResetAsync();
        _link.Writes.ShouldBe(new object[] { "reset" });
        model.ConfirmingReset.ShouldBeFalse();
        model.CalibrationMessage.ShouldBe("Calibration reset. The model learns again the next time the machine runs on battery.");
    }

    [Fact]
    public async Task A_desktop_s_reset_speaks_of_what_it_learned_from_a_meter()
    {
        _link.Settings = ServiceSettings.Default with { Profile = MachineProfile.DefaultDesktop };
        _link.Connect(true);
        var model = Model();
        model.Show();

        model.ResetCalibration.Execute(null);
        model.ResetQuestion.ShouldBe("Forget what was learned from the smart plug, UPS or meter?");
        await model.ConfirmResetAsync();
        model.CalibrationMessage.ShouldBe("Calibration reset. The model learns again while a smart plug, UPS or meter measures this PC.");
    }

    [Fact]
    public async Task A_saved_tariff_shows_in_the_history()
    {
        _link.Connect(true);
        var model = Model();
        model.Show();

        _history.TariffList!.Add(new Tariff(Now, 0.2m, "USD"));
        model.Tariff.Price = "0.20";
        await model.Tariff.SaveAsync();

        model.TariffHistory.First().ShouldBe("From 15 Sep 2026 · $0.20 / kWh");
    }

    [Fact]
    public async Task A_save_finishing_after_the_screen_hid_starts_no_reading()
    {
        _link.Connect(true);
        var model = Model();
        model.Show();
        model.Hide();
        var before = _link.StatusReads;

        (await model.Service.SaveAsync()).ShouldBeTrue();
        _clock.Advance(SettingsViewModel.StatusEvery * 3);
        _link.StatusReads.ShouldBe(before);
    }

    [Fact]
    public void A_monitor_ticked_saves_itself_and_is_still_ticked_after_leaving_settings_and_coming_back()
    {
        // Leaving Settings fills it again from the service, which once dropped a tick that waited for a Save button further down.
        _link.Settings = ServiceSettings.Default with
        {
            Profile = MachineProfile.DefaultDesktop with { Monitors = [new MonitorChoice { Key = Statuses.Aoc.Key, Counted = false }] },
        };
        _link.Status = Statuses.WithMonitors(Statuses.Dell, Statuses.Aoc with { Counted = false, WattsNow = 0 });
        _link.Connect(true);
        var model = Model();
        model.Show();
        model.Service.Monitors[1].Counted.ShouldBeFalse();

        model.Service.Monitors[1].Counted = true;
        model.Service.Message.ShouldBe("Saved.");
        model.Hide();
        _link.Settings = (ServiceSettings)_link.Writes.Single();   // what the service holds now
        model.Show();

        model.Service.Monitors[1].Counted.ShouldBeTrue();
        _link.Writes.Count.ShouldBe(1);
    }

    [Fact]
    public void A_save_fills_no_box_again_so_what_is_changed_while_it_is_on_its_way_stays_and_is_sent_after_it()
    {
        var answers = new Queue<Action>();
        _link.Status = Statuses.WithMonitors();
        _link.Connect(true);
        var model = new SettingsViewModel(_link, _history, _ui, new UiThreads(answers.Enqueue, action => action()), _clock, TimeZoneInfo.Utc, English, "USD");
        model.Show();
        Answer(answers);
        var form = model.Service;
        var (dell, aoc) = (form.Monitors[0], form.Monitors[1]);

        form.FanCount = "2";   // sent, and its answer is on its way
        form.SsdCount = "3";
        aoc.Watts = "17";
        Answer(answers);

        (form.FanCount, form.SsdCount, aoc.Watts, aoc.Source).ShouldBe(("2", "3", "17", "typed"));
        form.Monitors.ShouldBe([dell, aoc]);
        var sent = _link.Writes.Cast<ServiceSettings>().ToList();
        sent.Count.ShouldBe(2);
        (sent[1].Profile.FanCount, sent[1].Profile.SsdCount).ShouldBe((2, 3));
        sent[1].Profile.Monitors.ShouldBe([new MonitorChoice { Key = Statuses.Aoc.Key, Watts = 17 }]);
    }

    [Fact]
    public void The_calibration_line_counts_seconds_on_battery_whatever_the_sample_interval_and_follows_the_chassis_saved()
    {
        _link.Connect(true);
        var model = Model();
        model.Show();

        model.Service.SampleInterval = "2";
        model.Calibration.ShouldBe("Learning on battery: 15m of 30m needed.");   // the service counts seconds, not ticks

        model.Service.Chassis = ChassisKind.Desktop;
        model.Calibration.ShouldBe(NothingMeasured);
    }

    [Fact]
    public void Filling_settings_reading_the_status_every_ten_seconds_and_the_service_coming_up_send_nothing()
    {
        _link.Status = Statuses.WithMonitors();
        var model = Model();
        model.Show();
        _link.Connect(true);   // the service comes up while Settings shows, and fills it
        _link.Status = Statuses.WithMonitors(Statuses.Dell with { OnWatts = 28.1 }, Statuses.Aoc with { CountedByDefault = false, Counted = false });
        _clock.Advance(SettingsViewModel.StatusEvery);
        model.Service.Monitors[0].Watts.ShouldBe("28.1");
        model.Hide();
        model.Show();

        _link.Writes.ShouldBeEmpty();
        model.Service.IsLoaded.ShouldBeTrue();
    }

    [Fact]
    public void Run_setup_again_asks_the_shell()
    {
        var model = Model();
        var asked = 0;
        model.SetupRequested += () => asked++;
        model.RunSetup.Execute(null);
        asked.ShouldBe(1);
    }

    [Fact]
    public void Showing_it_lists_each_monitor_with_its_figure_its_source_and_its_brightness()
    {
        _link.Status = Statuses.WithMonitors();
        _link.Connect(true);
        var model = Model();
        model.Show();

        model.Service.HasMonitors.ShouldBeTrue();
        model.Service.Monitors.Select(m => (m.Name, m.Size, m.Watts, m.Source, m.Brightness, m.Now, m.Counted)).ShouldBe(
        [
            ("DELL U2723QE", "27 in · 3840 × 2160", "26.9", "measured for this model", "brightness 60%, read from the monitor", "can't tell if it's on · 24.3 W now", true),
            ("24B1XH5", "23.8 in · 1920 × 1080", "13.4", "estimated from its size (correct it if you know better)", "brightness unknown, assumed 75%", "can't tell if it's on · 13.4 W now", true),
        ]);
    }

    [Fact]
    public void The_monitors_refresh_with_the_status_without_losing_a_figure_being_typed()
    {
        _link.Status = Statuses.WithMonitors();
        _link.Connect(true);
        var model = Model();
        model.Show();
        var aoc = model.Service.Monitors[1];
        aoc.Watts = "1";   // on the way to 18

        _link.Status = Statuses.WithMonitors(Statuses.Dell, Statuses.Aoc with { Brightness = 0.4, WattsNow = 10.6 });
        _clock.Advance(SettingsViewModel.StatusEvery);

        model.Service.Monitors[1].ShouldBeSameAs(aoc);
        (aoc.Watts, aoc.Brightness, aoc.Now).ShouldBe(("1", "brightness 40%, read from the monitor", "can't tell if it's on · 10.6 W now"));
    }

    [Fact]
    public void A_monitor_plugged_in_while_settings_shows_appears_within_ten_seconds()
    {
        _link.Status = Statuses.WithMonitors(Statuses.Dell);
        _link.Connect(true);
        var model = Model();
        model.Show();

        _link.Status = Statuses.WithMonitors();
        _clock.Advance(SettingsViewModel.StatusEvery);

        model.Service.Monitors.Select(m => m.Name).ShouldBe(["DELL U2723QE", "24B1XH5"]);
    }

    [Fact]
    public void Showing_it_lists_the_ups_and_the_power_supply_the_service_reads_and_what_is_said_of_them_saves_itself()
    {
        _link.Status = Statuses.WithPowerDevices();
        _link.Connect(true);
        var model = Model();
        model.Show();

        model.Service.Upses.ShouldBe(["UPS · APC Back-UPS ES 850G2 · 142 W (load of its rated watts)"]);
        model.Service.PowerSupplies.ShouldBe(["Power supply · Corsair HX1000i · 312 W (DC output, all rails)"]);
        (model.Service.UpsLoad, model.Service.ReadPowerSupply).ShouldBe((UpsLoad.NotSaid, true));
        _link.Writes.ShouldBeEmpty();

        model.Service.UpsLoad = UpsLoad.ThisPcAndMonitors;
        model.Service.ReadPowerSupply = false;

        var sent = _link.Writes.Cast<ServiceSettings>().ToList();
        sent.Count.ShouldBe(2);
        sent[0].Profile.UpsLoad.ShouldBe(UpsLoad.ThisPcAndMonitors);
        (sent[1].Profile.UpsLoad, sent[1].Profile.ReadPowerSupply).ShouldBe((UpsLoad.ThisPcAndMonitors, false));
        model.Service.Message.ShouldBe("Saved.");
    }

    [Fact]
    public void A_ups_plugged_in_while_settings_shows_appears_within_ten_seconds_and_a_service_from_before_them_lists_none()
    {
        _link.Connect(true);
        var model = Model();
        model.Show();
        (model.Service.HasUps, model.Service.HasPowerSupply).ShouldBe((false, false));

        _link.Status = Statuses.WithPowerDevices(Statuses.Ups);
        _clock.Advance(SettingsViewModel.StatusEvery);

        model.Service.Upses.ShouldHaveSingleItem().ShouldBe("UPS · APC Back-UPS ES 850G2 · 142 W (load of its rated watts)");
        model.Service.HasPowerSupply.ShouldBeFalse();
        _link.Writes.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_service_from_before_monitors_lists_none_and_its_settings_still_save()
    {
        _link.Status = Statuses.Running() with { Monitors = null };
        _link.Settings = ServiceSettings.Default with { Profile = MachineProfile.DefaultLaptop with { Monitors = null! } };
        _link.Connect(true);
        var model = Model();
        model.Show();

        model.Service.HasMonitors.ShouldBeFalse();
        (await model.Service.SaveAsync()).ShouldBeTrue();
        ((ServiceSettings)_link.Writes.Single()).Profile.Monitors.ShouldBeEmpty();
    }

    [Fact]
    public void The_status_is_read_again_every_ten_seconds_while_shown()
    {
        _link.Connect(true);
        var model = Model();
        model.Show();

        _link.Status = Statuses.Running() with { Ticks = 99 };
        _clock.Advance(SettingsViewModel.StatusEvery);
        model.ServiceState.ShouldContain("99 readings");

        model.Hide();
        _link.Status = Statuses.Running() with { Ticks = 5 };
        _clock.Advance(SettingsViewModel.StatusEvery * 2);
        model.ServiceState.ShouldContain("99 readings");
    }
}
