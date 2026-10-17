using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using PowerLedger.Contracts;
using PowerLedger.Sensors.Plugs;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

/// <summary>Plan AG: finding plugs on this network, with an mDNS responder and a Kasa plug that answer on the loopback
/// interface as their real counterparts answer on a network.</summary>
public class PlugFinderTests
{
    /// <summary>How long the network is listened to: the service's own window. The fakes answer at once, but under the whole
    /// suite's load an answer can sit unread past a shorter one.</summary>
    private static readonly TimeSpan Window = PlugFinder.DefaultWindow;

    [Fact]
    public async Task A_shelly_that_answers_mdns_and_a_kasa_plug_that_answers_the_broadcast_are_found_with_what_they_measure()
    {
        await using var shelly = new FakeShelly();
        await using var kasa = new FakeKasa();
        using var mdns = new FakeMdnsResponder(shelly.Server.Port);

        var found = await Finder(mdns.EndPoint, kasa.Broadcast).FindAsync(null, Window, default);

        found.ShouldBe([
            new FoundPlug(PlugKind.Kasa, kasa.Broadcast.Address + ":" + kasa.Broadcast.Port, "PC", "Kasa HS110(EU)", 63.1),
            new FoundPlug(PlugKind.Shelly, shelly.Address, "PC plug", "Shelly Plus Plug S", 63.2),
        ], ignoreOrder: true);
        mdns.Queries.Single().ShouldBe(Mdns.Query(mdns.LastId, "_shelly._tcp.local", "_http._tcp.local"));
        kasa.Questions.ShouldBe([KasaProtocol.AskAll]);
    }

    [Fact]
    public async Task A_shelly_with_a_password_is_found_but_not_read()
    {
        await using var shelly = new FakeShelly(password: "sec ret");
        using var mdns = new FakeMdnsResponder(shelly.Server.Port);

        var found = await Finder(mdns.EndPoint, null).FindAsync(null, Window, default);

        found.Single().ShouldBe(new FoundPlug(PlugKind.Shelly, shelly.Address, "PC plug", "Shelly Plus Plug S", null, NeedsPassword: true));
        shelly.Server.Paths.ShouldBe(["/shelly"]);
    }

    [Fact]
    public async Task A_plug_without_a_meter_is_listed_as_one_that_measures_nothing()
    {
        await using var kasa = new FakeKasa(meter: false, alias: "Lamp");

        var found = await Finder(null, kasa.Broadcast).FindAsync(null, Window, default);

        found.Single().ShouldBe(new FoundPlug(PlugKind.Kasa, kasa.Broadcast.Address + ":" + kasa.Broadcast.Port, "Lamp", "Kasa HS100(UK)", null, Measures: false));
    }

    [Fact]
    public async Task An_address_typed_is_asked_as_a_shelly_and_as_a_kasa_plug_and_whichever_answers_is_found()
    {
        await using var shelly = new FakeShelly(generation: 1);
        await using var kasa = new FakeKasa();

        var atShelly = await Finder(null, null, kasaPort: kasa.Port).FindAsync(shelly.Address, Window, default);
        var atKasa = await Finder(null, null, kasaPort: kasa.Port).FindAsync($"127.0.0.1:{kasa.Port}", Window, default);

        atShelly.Single().ShouldBe(new FoundPlug(PlugKind.Shelly, shelly.Address, "Shelly Plug S", "Shelly Plug S", 63.2));
        atKasa.Single().Kind.ShouldBe(PlugKind.Kasa);
        atKasa.Single().Address.ShouldBe($"127.0.0.1:{kasa.Port}");
    }

    [Fact]
    public async Task Nothing_answering_finds_nothing_and_throws_nothing()
    {
        var found = await Finder(new IPEndPoint(IPAddress.Loopback, ClosedUdpPort()), new IPEndPoint(IPAddress.Loopback, ClosedUdpPort()))
            .FindAsync(null, Window, default);

        found.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_address_off_this_pc_s_own_network_is_not_asked()
    {
        await Should.ThrowAsync<PlugException>(Finder(null, null).FindAsync("8.8.8.8", Window, default));
    }

    private static PlugFinder Finder(IPEndPoint? mdns, IPEndPoint? kasa, int kasaPort = KasaProtocol.Port)
        => new(() => [(IPAddress.Loopback, IPAddress.Loopback)], mdns, kasa is null ? _ => [] : _ => [kasa], kasaPort, PlugNetwork.DefaultTimeout);

    private static int ClosedUdpPort()
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
    }

    /// <summary>An mDNS responder on the loopback interface that answers a query for Shelly's service with one Shelly at
    /// 127.0.0.1, straight back to the port it came from, as a responder answers a legacy unicast query.</summary>
    private sealed class FakeMdnsResponder : IDisposable
    {
        private readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly CancellationTokenSource _stop = new();

        public FakeMdnsResponder(int shellyPort)
        {
            _ = AnswerAsync(shellyPort);
        }

        public IPEndPoint EndPoint => (IPEndPoint)_udp.Client.LocalEndPoint!;

        public ConcurrentQueue<byte[]> Queries { get; } = new();

        public ushort LastId { get; private set; }

        public void Dispose()
        {
            _stop.Cancel();
            _udp.Dispose();
        }

        private async Task AnswerAsync(int shellyPort)
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    var query = await _udp.ReceiveAsync(_stop.Token);
                    Queries.Enqueue(query.Buffer);
                    LastId = (ushort)((query.Buffer[0] << 8) | query.Buffer[1]);
                    var answer = new MdnsTests.Packet()
                        .Pointer("_shelly._tcp.local", "shellyplusplugs-e86beae8a5f4._shelly._tcp.local")
                        .Service("shellyplusplugs-e86beae8a5f4._shelly._tcp.local", shellyPort, "ShellyPlusPlugS-E86BEAE8A5F4.local")
                        .Text("shellyplusplugs-e86beae8a5f4._shelly._tcp.local", "gen=2", "app=PlugS")
                        .Address("ShellyPlusPlugS-E86BEAE8A5F4.local", "127.0.0.1")
                        .Build(compress: true);
                    await _udp.SendAsync(answer, query.RemoteEndPoint, _stop.Token);
                }
                catch (Exception)
                {
                    if (_stop.IsCancellationRequested) return;
                }
            }
        }
    }
}
