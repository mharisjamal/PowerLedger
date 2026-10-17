using PowerLedger.Contracts;
using PowerLedger.Sensors.Plugs;
using PowerLedger.Storage;
using Shouldly;

namespace PowerLedger.Service.Tests;

/// <summary>Plan AG: the pipe's smart plug requests, finding plugs and reading one for the owner to see.</summary>
public class PlugDeskTests
{
    private static readonly PlugSettings Assistant = new()
    {
        Kind = PlugKind.HomeAssistant, Address = "http://homeassistant.local:8123", Entity = "sensor.pc_plug_power",
    };

    private readonly StatusBoard _board = new();
    private readonly List<PlugTarget> _read = [];

    [Fact]
    public async Task Finding_plugs_answers_with_what_was_found_or_says_why_there_are_none()
    {
        FoundPlug[] plugs = [new(PlugKind.Shelly, "192.168.1.40", "PC plug", "Shelly Plus Plug S", 63.2)];
        using var t = new TestDatabase();

        var found = await Desk(t, find: (_, _) => Task.FromResult<IReadOnlyList<FoundPlug>>(plugs)).FindAsync(new FindPlugsRequest(7), default);
        var none = await Desk(t, find: (_, _) => Task.FromResult<IReadOnlyList<FoundPlug>>([])).FindAsync(new FindPlugsRequest(8), default);
        var nothingThere = await Desk(t, find: (_, _) => Task.FromResult<IReadOnlyList<FoundPlug>>([])).FindAsync(new FindPlugsRequest(9, "10.0.0.9"), default);
        var refused = await Desk(t, find: (_, _) => throw new PlugException("8.8.8.8 isn't on this PC's own network, and PowerLedger reads plugs there only."))
            .FindAsync(new FindPlugsRequest(10, "8.8.8.8"), default);

        found.ShouldBe(new FoundPlugsReply(7, plugs));
        ((FoundPlugsReply)none).Message.ShouldBe("No plug PowerLedger can read answered. Check it is on the same network as this PC, or type its address.");
        ((FoundPlugsReply)nothingThere).Message.ShouldBe("Nothing at 10.0.0.9 answered as a Shelly or a Kasa plug.");
        ((FoundPlugsReply)refused).Message.ShouldBe("8.8.8.8 isn't on this PC's own network, and PowerLedger reads plugs there only.");
    }

    [Fact]
    public async Task A_plug_is_read_once_with_the_settings_sent_and_the_secret_typed()
    {
        using var t = new TestDatabase();
        var desk = Desk(t, reading: new PlugReading(63.2, 12345, "PC plug Power"));

        var reply = await desk.ReadAsync(new ReadPlugRequest(3, Assistant with { Secret = "typed" }), default);

        reply.ShouldBe(new PlugReply(3, true, "", 63.2, "PC plug Power", EnergyWh: 12345));
        _read.Single().Secret.ShouldNotBeNull()().ShouldBe("typed");
    }

    [Fact]
    public async Task Without_a_secret_typed_the_one_held_is_used_only_for_the_plug_it_belongs_to()
    {
        using var t = new TestDatabase();
        var secret = new PlugSecret(new SettingsRepository(t.Db));
        _board.Publish(secret.Take(ServiceSettings.Default with { Plug = Assistant with { Secret = "held" } }, PlugSettings.Off));
        var desk = Desk(t, reading: new PlugReading(63.2, null, "PC plug Power"));

        await desk.ReadAsync(new ReadPlugRequest(1, Assistant with { Entity = "sensor.other" }), default);
        await desk.ReadAsync(new ReadPlugRequest(2, Assistant with { Address = "http://192.168.1.9:8123" }), default);

        _read[0].Secret.ShouldNotBeNull()().ShouldBe("held");
        _read[1].Secret.ShouldNotBeNull()().ShouldBeNull();
    }

    [Fact]
    public async Task Home_assistant_without_a_sensor_chosen_lists_its_sensors()
    {
        using var t = new TestDatabase();
        PlugSensor[] sensors = [new("sensor.pc_plug_power", "PC plug Power", "W", false, "63.2")];
        var desk = Desk(t, sensors: sensors);

        var reply = await desk.ReadAsync(new ReadPlugRequest(4, Assistant with { Entity = "", Secret = "typed" }), default);

        reply.ShouldBe(new PlugReply(4, true, "", Sensors: sensors));
    }

    [Fact]
    public async Task A_read_that_fails_or_settings_that_are_wrong_say_why()
    {
        using var t = new TestDatabase();
        var desk = Desk(t, failure: new PlugException("Home Assistant turned down the access token.", needsSecret: true));

        var failed = await desk.ReadAsync(new ReadPlugRequest(5, Assistant), default);
        var wrong = await desk.ReadAsync(new ReadPlugRequest(6, Assistant with { Address = "ftp://x" }), default);
        var none = await desk.ReadAsync(new ReadPlugRequest(7, PlugSettings.Off), default);

        failed.ShouldBe(new PlugReply(5, false, "Home Assistant turned down the access token."));
        ((PlugReply)wrong).Ok.ShouldBeFalse();
        ((PlugReply)wrong).Message.ShouldStartWith("Type Home Assistant's address");
        none.ShouldBe(new PlugReply(7, false, "Choose a plug first."));
    }

    [Fact]
    public async Task The_pipe_hands_the_plug_requests_to_the_desk_and_an_older_set_up_says_it_doesn_t_handle_them()
    {
        using var t = new TestDatabase();
        var desk = Desk(t, reading: new PlugReading(10, null, "PC plug"));
        var handler = Handler(desk);
        var without = Handler(null);

        (await handler.HandleAsync(new ReadPlugRequest(1, Assistant with { Secret = "typed" }), "client", default)).ShouldBeOfType<PlugReply>().Watts.ShouldBe(10);
        (await handler.HandleAsync(new FindPlugsRequest(2, "two words"), "client", default)).ShouldBe(
            new FoundPlugsReply(2, [], "Type the plug as a name or an IP address on this network."));
        (await without.HandleAsync(new FindPlugsRequest(3), "client", default)).ShouldBe(new ErrorReply(3, "The service does not handle that request."));
    }

    private PlugDesk Desk(
        TestDatabase t, Func<string?, CancellationToken, Task<IReadOnlyList<FoundPlug>>>? find = null, PlugReading? reading = null,
        IReadOnlyList<PlugSensor>? sensors = null, PlugException? failure = null)
        => new(_board, new PlugSecret(new SettingsRepository(t.Db)), find ?? ((_, _) => Task.FromResult<IReadOnlyList<FoundPlug>>([])), target =>
        {
            _read.Add(target);
            return new FakeReader(reading, sensors, failure);
        });

    private PipeHandler Handler(IPlugRequests? plugs)
    {
        var clock = TimeProvider.System;
        return new PipeHandler(
            new LoopCommands(), _board, new MonitorBoard(MonitorBoardTests.Catalogue, clock), new ServiceSignals(clock), new TariffRepository(null!), clock,
            new Sharing.SharingCommands(), plugs: plugs);
    }

    private sealed class FakeReader(PlugReading? reading, IReadOnlyList<PlugSensor>? sensors, PlugException? failure) : IPlugReader
    {
        public Task<PlugReading> ReadAsync(CancellationToken cancel)
            => failure is not null ? Task.FromException<PlugReading>(failure) : Task.FromResult(reading ?? new PlugReading(1, null, "plug"));

        public Task<IReadOnlyList<PlugSensor>> HomeAssistantSensorsAsync(CancellationToken cancel)
            => failure is not null ? Task.FromException<IReadOnlyList<PlugSensor>>(failure) : Task.FromResult(sensors ?? []);
    }
}
