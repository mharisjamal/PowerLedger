using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using PowerLedger.Contracts;
using Shouldly;

namespace PowerLedger.App.Tests;

/// <summary>Plan AG: Settings' smart plug, as every look shows it: finding a plug or connecting to Home Assistant, choosing one,
/// what it powers, the secret that goes one way, and the reading shown live.</summary>
public class PlugFormTests
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly FoundPlug Shelly = new(PlugKind.Shelly, "192.168.1.40", "PC plug", "Shelly Plus Plug S", 63.2);
    private static readonly FoundPlug Lamp = new(PlugKind.Kasa, "192.168.1.50", "Lamp", "Kasa HS100(UK)", null, Measures: false);
    private static readonly PlugSettings Assistant = new()
    {
        Kind = PlugKind.HomeAssistant, Address = "http://homeassistant.local:8123", Entity = "sensor.pc_plug_power", Name = "PC plug Power",
        HasSecret = true,
    };

    private readonly FakeLink _link = new();

    public PlugFormTests() => _link.Connect(true);

    [Fact]
    public void The_section_shows_only_for_a_service_that_reads_plugs()
    {
        var form = Form(ServiceSettings.Default);

        form.Plug.Supported.ShouldBeFalse();
        form.Plug.ShowStatus(WithPlugSource());
        form.Plug.Supported.ShouldBeTrue();
        form.Plug.ShowStatus(Statuses.Running());
        form.Plug.Supported.ShouldBeFalse();
    }

    [Fact]
    public async Task Finding_lists_the_plugs_that_answered_and_using_one_saves_it()
    {
        var form = Form(ServiceSettings.Default);
        _link.FoundPlugsAnswer = new FoundPlugsOutcome([Shelly, Lamp], null);

        await form.Plug.FindAsync(null);

        _link.PlugFinds.ShouldBe([(string?)null]);
        form.Plug.Found.Select(row => (row.Line, row.CanUse)).ShouldBe([
            ("PC plug · Shelly Plus Plug S · 192.168.1.40 · 63 W", true),
            ("Lamp · Kasa HS100(UK) · 192.168.1.50 · no power meter", false),
        ]);
        form.Plug.HasPlug.ShouldBeFalse();
        form.Plug.InUse.ShouldBe("None");

        form.Plug.Use(form.Plug.Found[0]);
        (await form.SaveAsync()).ShouldBeTrue();

        Sent().Plug.ShouldBe(new PlugSettings { Kind = PlugKind.Shelly, Address = "192.168.1.40", Name = "PC plug" });
        form.Plug.InUse.ShouldBe("PC plug at 192.168.1.40");
        form.Plug.Found[0].IsInUse.ShouldBeTrue();
    }

    [Fact]
    public async Task An_address_typed_is_looked_at_alone_and_nothing_found_says_why()
    {
        var form = Form(ServiceSettings.Default);
        form.Plug.Address = " 192.168.1.41 ";

        await form.Plug.FindAsync(form.Plug.Address);

        _link.PlugFinds.ShouldBe(["192.168.1.41"]);
        form.Plug.Found.ShouldBeEmpty();
        form.Plug.FindMessage.ShouldBe("No plug PowerLedger can read answered.");
    }

    [Fact]
    public async Task What_the_plug_powers_is_saved_with_it()
    {
        var form = Form(ServiceSettings.Default with { Plug = new PlugSettings { Kind = PlugKind.Shelly, Address = "192.168.1.40", Name = "PC plug" } });

        form.Plug.Load = PlugLoad.ThisPcAndMonitors;
        (await form.SaveAsync()).ShouldBeTrue();

        Sent().Plug.Load.ShouldBe(PlugLoad.ThisPcAndMonitors);
    }

    [Fact]
    public async Task A_password_typed_goes_with_the_next_save_once_and_is_then_let_go_of()
    {
        var form = Form(ServiceSettings.Default with { Plug = new PlugSettings { Kind = PlugKind.Shelly, Address = "192.168.1.40" } });

        form.Plug.NetworkPassword = "sec ret";
        (await form.SaveAsync()).ShouldBeTrue();
        Sent().Plug.Secret.ShouldBe("sec ret");
        form.Plug.NetworkHasPassword.ShouldBeTrue();

        (await form.SaveAsync()).ShouldBeTrue();
        Sent().Plug.Secret.ShouldBeNull();
        Sent().Plug.HasSecret.ShouldBeTrue();
    }

    [Fact]
    public async Task Connecting_to_home_assistant_lists_its_sensors_and_choosing_one_saves_it_with_the_token()
    {
        var form = Form(ServiceSettings.Default);
        form.Plug.Panel = PlugPanel.HomeAssistant;
        form.Plug.HomeAssistantAddress = "http://homeassistant.local:8123";
        form.Plug.Token = "abc.def.ghi";
        _link.PlugReadAnswer = plug => new PlugOutcome(true, "", Sensors:
        [
            new PlugSensor("sensor.pc_plug_power", "PC plug Power", "W", false, "63.2"),
            new PlugSensor("sensor.pc_plug_energy", "PC plug Energy", "kWh", true, "12.3"),
        ]);

        await form.Plug.ConnectAsync();

        _link.PlugReads.Single().ShouldBe(new PlugSettings { Kind = PlugKind.HomeAssistant, Address = "http://homeassistant.local:8123", Secret = "abc.def.ghi" });
        form.Plug.PowerSensors.Select(row => row.Line).ShouldBe(["PC plug Power · 63.2 W"]);
        form.Plug.EnergySensors.Select(row => row.Line).ShouldBe(["None", "PC plug Energy · 12.3 kWh"]);

        form.Plug.PowerSensor = form.Plug.PowerSensors[0];
        form.Plug.EnergySensor = form.Plug.EnergySensors[1];
        (await form.SaveAsync()).ShouldBeTrue();

        Sent().Plug.ShouldBe(new PlugSettings
        {
            Kind = PlugKind.HomeAssistant, Address = "http://homeassistant.local:8123", Entity = "sensor.pc_plug_power",
            EnergyEntity = "sensor.pc_plug_energy", Name = "PC plug Power", Secret = "abc.def.ghi",
        });
        form.Plug.InUse.ShouldBe("PC plug Power in Home Assistant");
        form.Plug.HasToken.ShouldBeTrue();
    }

    [Fact]
    public async Task A_token_typed_for_home_assistant_never_goes_with_a_plug_on_the_network()
    {
        var form = Form(ServiceSettings.Default with { Plug = new PlugSettings { Kind = PlugKind.Shelly, Address = "192.168.1.40" } });
        form.Plug.Panel = PlugPanel.HomeAssistant;
        form.Plug.Token = "abc.def.ghi";

        (await form.SaveAsync()).ShouldBeTrue();

        Sent().Plug.Kind.ShouldBe(PlugKind.Shelly);
        Sent().Plug.Secret.ShouldBeNull();
    }

    [Fact]
    public void Home_assistant_in_use_shows_its_address_sensor_and_a_saved_token_when_loaded()
    {
        var form = Form(ServiceSettings.Default with { Plug = Assistant with { EnergyEntity = "sensor.pc_plug_energy" } });

        form.Plug.Panel.ShouldBe(PlugPanel.HomeAssistant);
        form.Plug.HomeAssistantAddress.ShouldBe("http://homeassistant.local:8123");
        form.Plug.PowerSensor.ShouldNotBeNull().Entity.ShouldBe("sensor.pc_plug_power");
        form.Plug.EnergySensor.ShouldNotBeNull().Entity.ShouldBe("sensor.pc_plug_energy");
        form.Plug.HasToken.ShouldBeTrue();
        form.Plug.InUse.ShouldBe("PC plug Power in Home Assistant");
    }

    [Fact]
    public async Task Stopping_using_the_plug_turns_it_off()
    {
        var form = Form(ServiceSettings.Default with { Plug = Assistant });

        form.Plug.StopUsing.Execute(null);
        (await form.SaveAsync()).ShouldBeTrue();

        Sent().Plug.IsSetUp.ShouldBeFalse();
        form.Plug.HasPlug.ShouldBeFalse();
    }

    [Fact]
    public async Task A_form_that_saves_itself_sends_the_plug_chosen_at_once()
    {
        var form = new ServiceForm(_link, UiThreads.Inline, English, savesItself: true);
        form.Load(ServiceSettings.Default);
        _link.FoundPlugsAnswer = new FoundPlugsOutcome([Shelly], null);
        await form.Plug.FindAsync(null);

        form.Plug.Use(form.Plug.Found[0]);

        await WaitFor(() => _link.Writes.OfType<ServiceSettings>().Any());
        Sent().Plug.Address.ShouldBe("192.168.1.40");
    }

    [Fact]
    public void The_reading_is_shown_live_while_settings_show_and_a_plug_is_in_use()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 18, 10, 0, 0, TimeSpan.Zero));
        var form = Form(ServiceSettings.Default with { Plug = new PlugSettings { Kind = PlugKind.Kasa, Address = "192.168.1.50", Name = "PC" } });
        form.Plug.ShowStatus(WithPlugSource());
        _link.PlugReadAnswer = _ => new PlugOutcome(true, "", 63.2, "PC", EnergyWh: 12_345);

        form.Plug.Start(clock);
        form.Plug.Reading.ShouldBe("63 W at the wall · its own counter 12.3 kWh");
        _link.PlugReadAnswer = _ => new PlugOutcome(false, "PC can't be reached: nothing answered");
        clock.Advance(PlugForm.ReadEvery);
        (form.Plug.Reading, form.Plug.ReadingFailed).ShouldBe(("PC can't be reached: nothing answered", true));

        form.Plug.Stop();
        var reads = _link.PlugReads.Count;
        clock.Advance(PlugForm.ReadEvery * 3);
        _link.PlugReads.Count.ShouldBe(reads);
        _link.PlugReads.ShouldAllBe(plug => plug.Address == "192.168.1.50");
    }

    [Fact]
    public void Nothing_is_read_live_while_no_plug_is_in_use_or_the_service_reads_none()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 18, 10, 0, 0, TimeSpan.Zero));
        var off = Form(ServiceSettings.Default);
        off.Plug.ShowStatus(WithPlugSource());
        var older = Form(ServiceSettings.Default with { Plug = new PlugSettings { Kind = PlugKind.Kasa, Address = "192.168.1.50" } });

        off.Plug.Start(clock);
        older.Plug.Start(clock);
        clock.Advance(PlugForm.ReadEvery * 2);

        _link.PlugReads.ShouldBeEmpty();
        off.Plug.Reading.ShouldBeNull();
    }

    [Fact]
    public void What_the_service_says_of_the_plug_in_use_shows_when_it_can_t_read_it()
    {
        var form = Form(ServiceSettings.Default with { Plug = new PlugSettings { Kind = PlugKind.Shelly, Address = "192.168.1.40", Name = "PC plug" } });

        form.Plug.ShowStatus(WithPlugSource("PC plug asks for its password."));
        form.Plug.Said.ShouldBe("PC plug asks for its password.");
        form.Plug.ShowStatus(WithPlugSource(null));
        form.Plug.Said.ShouldBeNull();
        form.Plug.ShowStatus(WithPlugSource("PC plug not read yet"));
        form.Plug.Said.ShouldBeNull();
    }

    private static ServiceStatus WithPlugSource(string? said = "no smart plug is set up")
        => Statuses.Running() with { Sources = [.. Statuses.Running().Sources, new SourceStatus("plug", true, said, 0, null)] };

    private ServiceForm Form(ServiceSettings settings)
    {
        var form = new ServiceForm(_link, UiThreads.Inline, English);
        form.Load(settings);
        return form;
    }

    private ServiceSettings Sent() => _link.Writes.OfType<ServiceSettings>().Last();

    private static async Task WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10);
        condition().ShouldBeTrue();
    }
}
