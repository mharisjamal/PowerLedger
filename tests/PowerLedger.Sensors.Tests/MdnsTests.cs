using System.Net;
using System.Text;
using PowerLedger.Sensors.Plugs;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

/// <summary>Plan AG: the few parts of multicast DNS (RFC 6762) and DNS-SD (RFC 6763) that finding a Shelly takes.</summary>
public class MdnsTests
{
    [Fact]
    public void A_query_asks_for_each_service_s_pointers_with_a_unicast_answer_wanted()
    {
        var query = Mdns.Query(0x1234, "_shelly._tcp.local", "_http._tcp.local");

        query[..12].ShouldBe(new byte[] { 0x12, 0x34, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0 });
        var first = Name("_shelly._tcp.local");
        query.AsSpan(12, first.Length).ToArray().ShouldBe(first);
        query.AsSpan(12 + first.Length, 4).ToArray().ShouldBe(new byte[] { 0, 12, 0x80, 1 });   // PTR, IN with the QU bit
        query.Length.ShouldBe(12 + first.Length + 4 + Name("_http._tcp.local").Length + 4);
    }

    [Fact]
    public void An_answer_with_its_service_host_and_address_records_is_put_together()
    {
        var packet = new Packet()
            .Pointer("_shelly._tcp.local", "shellyplusplugs-e86beae8a5f4._shelly._tcp.local")
            .Service("shellyplusplugs-e86beae8a5f4._shelly._tcp.local", 80, "ShellyPlusPlugS-E86BEAE8A5F4.local")
            .Text("shellyplusplugs-e86beae8a5f4._shelly._tcp.local", "gen=2", "app=PlugS", "ver=1.0.8")
            .Address("ShellyPlusPlugS-E86BEAE8A5F4.local", "192.168.1.40")
            .Build(compress: true);

        var found = Mdns.Parse(packet, from: IPAddress.Parse("192.168.1.40"));

        found.Count.ShouldBe(1);
        var shelly = found[0];
        (shelly.Instance, shelly.Service, shelly.Host, shelly.Port).ShouldBe(
            ("shellyplusplugs-e86beae8a5f4", "_shelly._tcp.local", "ShellyPlusPlugS-E86BEAE8A5F4.local", 80));
        shelly.Address.ShouldBe(IPAddress.Parse("192.168.1.40"));
        shelly.Txt["gen"].ShouldBe("2");
        shelly.Txt["app"].ShouldBe("PlugS");
    }

    [Fact]
    public void An_answer_without_an_address_record_takes_the_address_it_came_from()
    {
        var packet = new Packet()
            .Pointer("_shelly._tcp.local", "shellyplug-a._shelly._tcp.local")
            .Service("shellyplug-a._shelly._tcp.local", 8080, "shellyplug-a.local")
            .Build(compress: false);

        var found = Mdns.Parse(packet, from: IPAddress.Parse("10.0.0.7"));

        found.Single().Address.ShouldBe(IPAddress.Parse("10.0.0.7"));
        found.Single().Port.ShouldBe(8080);
    }

    [Fact]
    public void Answers_for_services_not_asked_about_and_queries_are_passed_over()
    {
        var other = new Packet().Pointer("_googlecast._tcp.local", "tv._googlecast._tcp.local").Build(compress: true);
        var query = Mdns.Query(1, "_shelly._tcp.local");

        Mdns.Parse(other, IPAddress.Loopback, "_shelly._tcp.local").ShouldBeEmpty();
        Mdns.Parse(query, IPAddress.Loopback).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(new byte[] { 0, 0, 0x84 })]                                                  // shorter than a header
    [InlineData(new byte[] { 0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0xC0, 12 })]             // a name that points at itself
    [InlineData(new byte[] { 0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 0, 63, 1, 2 })]             // a label running off the end
    public void A_broken_packet_finds_nothing_and_throws_nothing(byte[] packet)
    {
        Mdns.Parse(packet, IPAddress.Loopback).ShouldBeEmpty();
    }

    private static byte[] Name(string name)
    {
        var bytes = new List<byte>();
        foreach (var label in name.Split('.'))
        {
            bytes.Add((byte)label.Length);
            bytes.AddRange(Encoding.ASCII.GetBytes(label));
        }
        bytes.Add(0);
        return [.. bytes];
    }

    /// <summary>A response packet, written as a responder writes one: every record an answer, names compressed against
    /// ".local" when asked.</summary>
    internal sealed class Packet
    {
        private readonly List<(string Name, ushort Type, byte[] Data, string? DataName, int Port)> _records = [];

        public Packet Pointer(string name, string target) => Add(name, 12, [], target, -1);

        public Packet Service(string name, int port, string target) => Add(name, 33, [], target, port);

        public Packet Text(string name, params string[] pairs)
        {
            var data = new List<byte>();
            foreach (var pair in pairs)
            {
                data.Add((byte)pair.Length);
                data.AddRange(Encoding.ASCII.GetBytes(pair));
            }
            return Add(name, 16, [.. data], null, -1);
        }

        public Packet Address(string name, string address) => Add(name, 1, IPAddress.Parse(address).GetAddressBytes(), null, -1);

        public byte[] Build(bool compress)
        {
            var bytes = new List<byte> { 0, 0, 0x84, 0, 0, 0, 0, (byte)_records.Count, 0, 0, 0, 0 };
            var local = -1;
            void WriteName(string name)
            {
                if (compress && local >= 0 && name.EndsWith(".local", StringComparison.Ordinal))
                {
                    foreach (var label in name[..^".local".Length].Split('.'))
                    {
                        bytes.Add((byte)label.Length);
                        bytes.AddRange(Encoding.ASCII.GetBytes(label));
                    }
                    bytes.Add((byte)(0xC0 | (local >> 8)));
                    bytes.Add((byte)local);
                    return;
                }
                var labels = name.Split('.');
                foreach (var label in labels)
                {
                    if (label == "local" && local < 0) local = bytes.Count;
                    bytes.Add((byte)label.Length);
                    bytes.AddRange(Encoding.ASCII.GetBytes(label));
                }
                bytes.Add(0);
            }
            foreach (var record in _records)
            {
                WriteName(record.Name);
                bytes.AddRange([0, (byte)record.Type, 0x80, 1, 0, 0, 0x11, 0x94]);   // cache flush, IN; TTL 4500
                var lengthAt = bytes.Count;
                bytes.AddRange([0, 0]);
                var start = bytes.Count;
                if (record.Port >= 0) bytes.AddRange([0, 0, 0, 0, (byte)(record.Port >> 8), (byte)record.Port]);
                if (record.DataName is { } target) WriteName(target);
                else bytes.AddRange(record.Data);
                var length = bytes.Count - start;
                bytes[lengthAt] = (byte)(length >> 8);
                bytes[lengthAt + 1] = (byte)length;
            }
            return [.. bytes];
        }

        private Packet Add(string name, ushort type, byte[] data, string? dataName, int port)
        {
            _records.Add((name, type, data, dataName, port));
            return this;
        }
    }
}
