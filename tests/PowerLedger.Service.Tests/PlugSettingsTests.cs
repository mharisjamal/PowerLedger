using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PowerLedger.Contracts;
using PowerLedger.Storage;
using Shouldly;

namespace PowerLedger.Service.Tests;

/// <summary>Plan AG: the owner's smart plug, its settings, its secret, and what the sensors see.</summary>
public class PlugSettingsTests
{
    private static readonly PlugSettings Shelly = new() { Kind = PlugKind.Shelly, Address = "192.168.1.40", Name = "PC plug" };

    private static readonly PlugSettings Assistant = new()
    {
        Kind = PlugKind.HomeAssistant, Address = "http://homeassistant.local:8123", Entity = "sensor.pc_plug_power", EnergyEntity = "sensor.pc_plug_energy",
    };

    [Fact]
    public void Off_by_default_and_whole_plugs_pass_their_checks()
    {
        ServiceSettings.Default.Plug.IsSetUp.ShouldBeFalse();
        With(Shelly).ShouldBeNull();
        With(Shelly with { Address = "shelly-pc.local:8080", Kind = PlugKind.Kasa }).ShouldBeNull();
        With(Assistant with { Secret = "abc.def.ghi", Load = PlugLoad.ThisPcAndMonitors }).ShouldBeNull();
        With(Assistant with { Address = "https://192.168.1.5:8123/", EnergyEntity = "" }).ShouldBeNull();
        (Assistant with { Entity = "" }).IsSetUp.ShouldBeFalse();
    }

    [Theory]
    [InlineData(PlugKind.Shelly, "", "", "Choose a plug, or type its name or address on this network.")]
    [InlineData(PlugKind.Kasa, "two words", "", "Type the plug as a name or an IP address on this network.")]
    [InlineData(PlugKind.HomeAssistant, "homeassistant.local:8123", "sensor.x", "Type Home Assistant's address as http:// or https:// and its name or IP address, such as http://homeassistant.local:8123.")]
    [InlineData(PlugKind.HomeAssistant, "ftp://ha.local", "sensor.x", "Type Home Assistant's address as http:// or https:// and its name or IP address, such as http://homeassistant.local:8123.")]
    [InlineData(PlugKind.HomeAssistant, "http://user:pw@ha.local", "sensor.x", "Type Home Assistant's address as http:// or https:// and its name or IP address, such as http://homeassistant.local:8123.")]
    [InlineData(PlugKind.HomeAssistant, "http://ha.local/?x=1", "sensor.x", "Type Home Assistant's address as http:// or https:// and its name or IP address, such as http://homeassistant.local:8123.")]
    [InlineData(PlugKind.HomeAssistant, "http://ha.local", "Sensor X", "Choose one of Home Assistant's power sensors.")]
    public void Each_value_is_held_to_what_the_plug_takes(PlugKind kind, string address, string entity, string problem)
        => With(new PlugSettings { Kind = kind, Address = address, Entity = entity }).ShouldBe(problem);

    [Fact]
    public void A_secret_with_a_line_break_or_too_long_is_refused()
    {
        With(Assistant with { Secret = "abc\ndef" }).ShouldBe("Paste Home Assistant's access token as it is, on one line.");
        With(Shelly with { Secret = new string('x', 513) }).ShouldBe("The smart plug's password is at most 512 characters, on one line.");
        With(Shelly with { Kind = (PlugKind)9 }).ShouldBe("The smart plug's kind is not one PowerLedger knows.");
        With(Shelly with { Load = (PlugLoad)9 }).ShouldBe("What the smart plug powers is not an answer PowerLedger knows.");
    }

    [Fact]
    public void The_printed_settings_never_carry_the_secret()
    {
        var settings = ServiceSettings.Default with { Plug = Assistant with { Secret = "abc.def.ghi" } };

        settings.ToString().ShouldNotContain("abc.def.ghi");
        settings.Plug.ToString().ShouldContain("Secret = (hidden)");
    }

    [Fact]
    public void Settings_stored_before_the_plug_take_it_as_off()
    {
        var stored = PipeProtocol.DeserializeSettings("""{"profile":{"chassis":0},"idleThresholdSeconds":300}""").ShouldNotBeNull();

        stored.Plug.ShouldBe(PlugSettings.Off);
        stored.Validate().ShouldBeNull();
    }

    [Fact]
    public void A_secret_sent_is_kept_encrypted_and_taken_out_of_the_settings()
    {
        using var t = new TestDatabase();
        var repository = new SettingsRepository(t.Db);
        var secret = new PlugSecret(repository);

        var taken = secret.Take(ServiceSettings.Default with { Plug = Assistant with { Secret = "abc.def.ghi" } }, PlugSettings.Off);

        taken.Plug.Secret.ShouldBeNull();
        taken.Plug.HasSecret.ShouldBeTrue();
        secret.Secret().ShouldBe("abc.def.ghi");
        repository.Get(PlugSecret.Key).ShouldNotBeNull().ShouldNotContain("abc.def.ghi");
        PipeProtocol.SerializeSettings(taken).ShouldNotContain("abc.def.ghi");
    }

    [Fact]
    public void No_secret_sent_keeps_the_one_held_for_the_same_plug_and_forgets_it_for_another()
    {
        using var t = new TestDatabase();
        var secret = new PlugSecret(new SettingsRepository(t.Db));
        var held = secret.Take(ServiceSettings.Default with { Plug = Assistant with { Secret = "abc.def.ghi" } }, PlugSettings.Off).Plug;

        // Another sensor on the same Home Assistant keeps the token.
        secret.Take(ServiceSettings.Default with { Plug = Assistant with { Entity = "sensor.other" } }, held).Plug.HasSecret.ShouldBeTrue();
        secret.Secret().ShouldBe("abc.def.ghi");

        // A plug elsewhere is never sent the token held for this one.
        secret.Take(ServiceSettings.Default with { Plug = Shelly }, held).Plug.HasSecret.ShouldBeFalse();
        secret.Secret().ShouldBeNull();
    }

    [Fact]
    public void An_empty_secret_forgets_it_and_turning_the_plug_off_forgets_it_too()
    {
        using var t = new TestDatabase();
        var secret = new PlugSecret(new SettingsRepository(t.Db));
        var held = secret.Take(ServiceSettings.Default with { Plug = Shelly with { Secret = "pw" } }, PlugSettings.Off).Plug;

        secret.Take(ServiceSettings.Default with { Plug = Shelly with { Secret = "" } }, held).Plug.HasSecret.ShouldBeFalse();
        secret.Secret().ShouldBeNull();

        held = secret.Take(ServiceSettings.Default with { Plug = Shelly with { Secret = "again" } }, PlugSettings.Off).Plug;
        secret.Take(ServiceSettings.Default, held).Plug.HasSecret.ShouldBeFalse();
        secret.Secret().ShouldBeNull();
    }

    [Fact]
    public async Task The_loop_stores_and_publishes_settings_without_the_secret()
    {
        using var t = new TestDatabase();
        var board = new StatusBoard();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 18, 10, 0, 0, TimeSpan.Zero));
        var commands = new LoopCommands();
        var environment = new LoopEnvironment(
            Sensors: _ => new FakeSensorSet((ts, delta) => Samples.At(ts, delta, batteryW: 20)),
            Inventory: () => Facts.Laptop(), SystemUptime: () => TimeSpan.FromHours(1), SystemShuttingDown: () => false, DatabaseNotice: null);
        var loop = new SamplingLoop(t.Db, environment, commands, new LiveFeed(), board, new MonitorBoard(MonitorBoardTests.Catalogue, clock),
            clock, NullLogger<SamplingLoop>.Instance);
        await loop.StartAsync(CancellationToken.None);
        await loop.Ready.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            var sent = board.Settings.ShouldNotBeNull() with { Plug = Assistant with { Secret = "abc.def.ghi" } };
            await commands.SendAsync(new ApplySettingsCommand(sent)).WaitAsync(TimeSpan.FromSeconds(5));

            var published = board.Settings.ShouldNotBeNull();
            published.Plug.ShouldBe(Assistant with { HasSecret = true });
            new SettingsStore(new SettingsRepository(t.Db)).Load().ShouldNotBeNull().Plug.ShouldBe(Assistant with { HasSecret = true });
            new PlugSecret(new SettingsRepository(t.Db)).Secret().ShouldBe("abc.def.ghi");
        }
        finally
        {
            await loop.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void The_sensors_see_the_plug_set_up_and_the_same_target_while_the_settings_stay_the_same()
    {
        var board = new StatusBoard();
        var asked = 0;
        var plug = new PlugSwitch(board, () => { asked++; return "abc.def.ghi"; }, CancellationToken.None);

        plug.Current().ShouldBeNull();                                  // nothing published yet
        board.Publish(ServiceSettings.Default);
        plug.Current().ShouldBeNull();                                  // off

        var settings = ServiceSettings.Default with { Plug = Assistant with { Address = " http://homeassistant.local:8123 ", HasSecret = true, Load = PlugLoad.ThisPcAndMonitors } };
        board.Publish(settings);
        var target = plug.Current().ShouldNotBeNull();
        (target.Kind, target.Address, target.Entity, target.EnergyEntity, target.Load).ShouldBe(
            (PlugKind.HomeAssistant, "http://homeassistant.local:8123", "sensor.pc_plug_power", "sensor.pc_plug_energy", PlugLoad.ThisPcAndMonitors));
        target.Secret.ShouldNotBeNull()().ShouldBe("abc.def.ghi");
        plug.Current().ShouldBeSameAs(target);

        board.Publish(settings with { Plug = settings.Plug with { } });   // applied again, as after a new secret
        plug.Current().ShouldNotBeSameAs(target);

        board.Publish(ServiceSettings.Default with { Plug = Shelly });     // no secret held: none is said
        plug.Current().ShouldNotBeNull().Secret.ShouldBeNull();
        asked.ShouldBe(1);
    }

    [Fact]
    public void A_retired_sensor_set_reads_no_plug()
    {
        var board = new StatusBoard();
        board.Publish(ServiceSettings.Default with { Plug = Shelly });
        using var retired = new CancellationTokenSource();
        var plug = new PlugSwitch(board, () => null, retired.Token);
        plug.Current().ShouldNotBeNull();

        retired.Cancel();

        plug.Current().ShouldBeNull();
    }

    private static string? With(PlugSettings plug) => (ServiceSettings.Default with { Plug = plug }).Validate();
}
