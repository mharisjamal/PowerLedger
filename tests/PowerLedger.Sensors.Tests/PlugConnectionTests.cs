using System.Net;
using System.Net.Sockets;
using PowerLedger.Contracts;
using PowerLedger.Sensors.Plugs;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

/// <summary>Plan AG: one plug read as its kind is read, against fakes that answer as the plugs' APIs document. Each exchange
/// has the service's own time limit, which a loaded machine's first exchange can take a good part of; only the plug that never
/// answers is given a short one, which it always runs out (see <see cref="Limit"/>).</summary>
public class PlugConnectionTests
{
    /// <summary>
    /// The time limit the tests read plugs with: the service's own. With 500 ms, and finding plugs with a 600 ms window, the plug
    /// tests failed under load: two tests in the first full-suite run, and 3 of 20 runs of the plug tests beside 16 busy loops
    /// on this 8-core PC, against 0 of 30 with the service's limit and window (2026-10-18). The first exchange on a cold
    /// HttpClient, at the back of a starved thread pool, outran the short limit, and the plug read as one that did not answer in
    /// time, which is what the limit is for but not what these tests are about.
    /// </summary>
    private static readonly TimeSpan Limit = PlugNetwork.DefaultTimeout;

    /// <summary>For the plug that never answers: it runs out whatever the load.</summary>
    private static readonly TimeSpan Hung = TimeSpan.FromMilliseconds(500);

    [Fact]
    public async Task A_later_generation_shelly_is_asked_what_it_is_once_and_then_its_switch_each_read()
    {
        await using var shelly = new FakeShelly(generation: 2);
        var connection = Connection(new PlugTarget(PlugKind.Shelly, shelly.Address));

        var first = await connection.ReadAsync(default);
        shelly.Watts = 80.5;
        var second = await connection.ReadAsync(default);

        first.ShouldBe(new PlugReading(63.2, 1234.567, "PC plug"));
        second.Watts.ShouldBe(80.5);
        shelly.Server.Paths.ShouldBe(["/shelly", "/rpc/Switch.GetStatus?id=0", "/rpc/Switch.GetStatus?id=0"]);
    }

    [Fact]
    public async Task A_meter_without_a_switch_is_read_at_its_pm1_component_from_then_on()
    {
        await using var shelly = new FakeShelly(generation: 2, pm1: true);
        var connection = Connection(new PlugTarget(PlugKind.Shelly, shelly.Address));

        (await connection.ReadAsync(default)).Watts.ShouldBe(63.2);
        (await connection.ReadAsync(default)).Watts.ShouldBe(63.2);

        shelly.Server.Paths.ShouldBe(["/shelly", "/rpc/Switch.GetStatus?id=0", "/rpc/PM1.GetStatus?id=0", "/rpc/PM1.GetStatus?id=0"]);
    }

    [Fact]
    public async Task A_shelly_with_a_password_is_answered_with_a_digest_and_one_challenge_does_for_many_reads()
    {
        await using var shelly = new FakeShelly(generation: 2, password: "sec ret");
        var connection = Connection(new PlugTarget(PlugKind.Shelly, shelly.Address, Secret: () => "sec ret"));

        (await connection.ReadAsync(default)).Watts.ShouldBe(63.2);
        (await connection.ReadAsync(default)).Watts.ShouldBe(63.2);
        shelly.NewNonce();                                                       // the Shelly moved on: challenged again
        (await connection.ReadAsync(default)).Watts.ShouldBe(63.2);

        shelly.Server.Paths.Count(path => path.StartsWith("/rpc", StringComparison.Ordinal)).ShouldBe(5);   // 2, then 1, then 2
        shelly.Server.Requests.Last().Header("Authorization")!.ShouldContain("nc=00000001");
    }

    [Fact]
    public async Task A_shelly_that_asks_for_a_password_it_wasn_t_given_or_turns_one_down_says_so()
    {
        await using var shelly = new FakeShelly(generation: 2, password: "sec ret");

        var none = await Should.ThrowAsync<PlugException>(Connection(new PlugTarget(PlugKind.Shelly, shelly.Address, Name: "PC plug")).ReadAsync(default));
        var wrong = await Should.ThrowAsync<PlugException>(
            Connection(new PlugTarget(PlugKind.Shelly, shelly.Address, Name: "PC plug", Secret: () => "guess")).ReadAsync(default));

        (none.Message, none.NeedsSecret).ShouldBe(("PC plug asks for its password.", true));
        (wrong.Message, wrong.NeedsSecret).ShouldBe(("PC plug turned down the password.", true));
        wrong.Message.ShouldNotContain("guess");
    }

    [Fact]
    public async Task A_first_generation_shelly_gives_its_meter_with_basic_authentication_when_it_has_a_password()
    {
        await using var shelly = new FakeShelly(generation: 1, password: "pw");
        var connection = Connection(new PlugTarget(PlugKind.Shelly, shelly.Address, Secret: () => "pw"));

        var reading = await connection.ReadAsync(default);

        reading.Watts.ShouldBe(63.2);
        reading.EnergyWh.ShouldNotBeNull().ShouldBe(1234.567, 1e-6);
        reading.Name.ShouldBe("Shelly Plug S");
        shelly.Server.Paths.ShouldBe(["/shelly", "/status"]);
    }

    [Fact]
    public async Task A_shelly_without_a_power_meter_can_t_stand_for_the_pc()
    {
        await using var first = new FakeShelly(generation: 1, meter: false);
        await using var later = new FakeShelly(generation: 2, meter: false);

        (await Should.ThrowAsync<PlugException>(Connection(new PlugTarget(PlugKind.Shelly, first.Address, Name: "Lamp")).ReadAsync(default)))
            .Message.ShouldBe("Lamp has no power meter.");
        (await Should.ThrowAsync<PlugException>(Connection(new PlugTarget(PlugKind.Shelly, later.Address, Name: "Relay")).ReadAsync(default)))
            .Message.ShouldBe("Relay has no power meter.");
        later.Server.Paths.ShouldBe(["/shelly", "/rpc/Switch.GetStatus?id=0", "/rpc/PM1.GetStatus?id=0"]);
    }

    [Fact]
    public async Task A_kasa_plug_is_asked_what_it_is_with_its_first_reading_and_its_meter_alone_after()
    {
        await using var kasa = new FakeKasa();
        var connection = Connection(new PlugTarget(PlugKind.Kasa, kasa.Address));

        var first = await connection.ReadAsync(default);
        kasa.Watts = 71;
        var second = await connection.ReadAsync(default);

        first.ShouldBe(new PlugReading(63.1, 12345, "PC"));
        second.Watts.ShouldBe(71);
        kasa.Questions.ShouldBe([KasaProtocol.AskAll, KasaProtocol.AskMeter]);
    }

    [Fact]
    public async Task A_kasa_plug_without_a_meter_or_one_that_speaks_another_protocol_says_so()
    {
        await using var plain = new FakeKasa(meter: false, alias: "Lamp");
        await using var newer = new FakeKasa { Garbled = true };

        (await Should.ThrowAsync<PlugException>(Connection(new PlugTarget(PlugKind.Kasa, plain.Address, Name: "Lamp")).ReadAsync(default)))
            .Message.ShouldBe("Lamp has no energy meter.");
        (await Should.ThrowAsync<PlugException>(Connection(new PlugTarget(PlugKind.Kasa, newer.Address, Name: "Desk")).ReadAsync(default)))
            .Message.ShouldStartWith("Desk didn't answer as a Kasa plug does. Newer Kasa plugs and Tapo plugs need your TP-Link password");
    }

    [Fact]
    public async Task A_home_assistant_sensor_is_read_with_the_token_and_the_energy_sensor_when_one_is_chosen()
    {
        await using var assistant = new FakeHomeAssistant();
        var connection = Connection(new PlugTarget(PlugKind.HomeAssistant, assistant.Url, "sensor.pc_plug_power", "sensor.pc_plug_energy",
            Secret: () => assistant.Token));

        var reading = await connection.ReadAsync(default);

        reading.ShouldBe(new PlugReading(63.2, 12345, "PC plug Power"));
        assistant.Server.Requests.ShouldAllBe(request => request.Header("Authorization") == "Bearer abc.def.ghi");
        assistant.Server.Paths.ShouldBe(["/api/states/sensor.pc_plug_power", "/api/states/sensor.pc_plug_energy"]);
    }

    [Fact]
    public async Task Home_assistant_s_answers_that_are_no_reading_say_why()
    {
        await using var assistant = new FakeHomeAssistant();
        assistant.States["sensor.pc_plug_power"] = ("unavailable", "W", "power", "PC plug Power");

        async Task<PlugException> Read(string entity, string? token)
            => await Should.ThrowAsync<PlugException>(Connection(new PlugTarget(PlugKind.HomeAssistant, assistant.Url, entity, Secret: () => token)).ReadAsync(default));

        (await Read("sensor.pc_plug_power", assistant.Token)).Message.ShouldBe("Home Assistant has no reading from PC plug Power just now: it says unavailable.");
        (await Read("sensor.nothing", assistant.Token)).Message.ShouldBe("Home Assistant has no sensor sensor.nothing.");
        var refused = await Read("sensor.pc_plug_power", "wrong");
        (refused.Message, refused.NeedsSecret).ShouldBe(("Home Assistant turned down the access token.", true));
        var none = await Read("sensor.pc_plug_power", null);
        (none.Message, none.NeedsSecret).ShouldBe(("Paste a long-lived access token from your Home Assistant profile.", true));
    }

    [Fact]
    public async Task Home_assistant_lists_its_power_and_energy_sensors_to_choose_from()
    {
        await using var assistant = new FakeHomeAssistant();
        var connection = Connection(new PlugTarget(PlugKind.HomeAssistant, assistant.Url, Secret: () => assistant.Token));

        var sensors = await connection.HomeAssistantSensorsAsync(default);

        sensors.Select(sensor => (sensor.Entity, sensor.Energy)).ShouldBe([("sensor.pc_plug_power", false), ("sensor.pc_plug_energy", true)]);
    }

    [Fact]
    public async Task A_plug_that_isn_t_listening_can_t_be_reached_and_one_that_hangs_did_not_answer_in_time()
    {
        var closed = ClosedPort();
        await using var hung = new FakeHttpServer(_ => null) { Silent = true };

        // Windows tries a refused connection again for about two seconds before it gives up, well inside the limit.
        (await Should.ThrowAsync<PlugException>(Connection(new PlugTarget(PlugKind.Shelly, $"127.0.0.1:{closed}", Name: "PC plug")).ReadAsync(default)))
            .Message.ShouldStartWith("PC plug can't be reached: ");
        var never = new PlugConnection(new PlugTarget(PlugKind.Shelly, hung.Address, Name: "PC plug"), timeout: Hung);
        (await Should.ThrowAsync<PlugException>(never.ReadAsync(default))).Message.ShouldBe("PC plug did not answer in time.");
    }

    [Fact]
    public async Task A_plug_slow_to_answer_is_still_read_while_it_answers_within_the_limit()
    {
        await using var shelly = new FakeShelly();
        shelly.Server.Delay = TimeSpan.FromMilliseconds(700);

        (await Connection(new PlugTarget(PlugKind.Shelly, shelly.Address)).ReadAsync(default)).Watts.ShouldBe(63.2);
    }

    [Theory]
    [InlineData(PlugKind.Shelly, "8.8.8.8")]
    [InlineData(PlugKind.Kasa, "1.1.1.1")]
    [InlineData(PlugKind.HomeAssistant, "http://203.0.113.9:8123")]
    public async Task Nothing_is_sent_to_an_address_off_this_pc_s_own_network(PlugKind kind, string address)
    {
        var target = new PlugTarget(kind, address, kind == PlugKind.HomeAssistant ? "sensor.x" : null, Secret: () => "token");

        var refused = await Should.ThrowAsync<PlugException>(Connection(target).ReadAsync(default));

        refused.Message.ShouldEndWith("isn't on this PC's own network, and PowerLedger reads plugs there only.");
    }

    [Theory]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.1.40", true)]
    [InlineData("169.254.10.1", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("100.64.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("fe80::1", true)]
    [InlineData("fd12:3456::1", true)]
    [InlineData("2001:db8::1", false)]
    [InlineData("::ffff:192.168.1.40", true)]
    public void Only_private_link_local_and_loopback_addresses_are_on_this_pc_s_own_network(string address, bool local)
    {
        PlugNetwork.IsLocal(IPAddress.Parse(address)).ShouldBe(local);
    }

    [Theory]
    [InlineData("192.168.1.40", 80, "192.168.1.40", 80)]
    [InlineData("192.168.1.40:8080", 80, "192.168.1.40", 8080)]
    [InlineData("shelly.local:81", 80, "shelly.local", 81)]
    [InlineData("[fe80::1]:81", 80, "fe80::1", 81)]
    [InlineData("fd00::5", 9999, "fd00::5", 9999)]
    public void An_address_and_its_port_are_split_as_typed(string address, int usual, string host, int port)
    {
        PlugNetwork.Split(address, usual).ShouldBe((host, port));
    }

    private static PlugConnection Connection(PlugTarget target) => new(target, timeout: Limit);

    private static int ClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
