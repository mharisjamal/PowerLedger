using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace PowerLedger.Sensors.Plugs;

/// <summary>A service instance an mDNS answer named: where it listens and what its TXT record says.</summary>
/// <param name="Instance">The instance's own label, e.g. "shellyplusplugs-e86beae8a5f4".</param>
/// <param name="Service">The service it was found under, e.g. "_shelly._tcp.local".</param>
/// <param name="Host">The host its SRV record names, e.g. "ShellyPlusPlugS-E86BEAE8A5F4.local"; empty when it gave none.</param>
/// <param name="Address">The host's IPv4 address from the answer, else the address the answer came from.</param>
/// <param name="Port">The port its SRV record gives; 80 when it gave none.</param>
internal sealed record MdnsService(string Instance, string Service, string Host, IPAddress? Address, int Port, IReadOnlyDictionary<string, string> Txt);

/// <summary>
/// The few parts of multicast DNS (RFC 6762) and DNS-SD (RFC 6763) that finding a Shelly takes (Plan AG). A query asks for a
/// service's pointer records from an ordinary port, which makes it a "legacy unicast" query that responders answer straight
/// back to that port (RFC 6762 §6.7), with the unicast-response bit set as well (§5.4); so nothing listens on port 5353, which
/// Windows' own mDNS holds. An answer's pointer, service, text and address records are put together into the instances found.
/// A packet that is broken in any way finds nothing; nothing in one can make the parser read outside it or loop.
/// </summary>
internal static class Mdns
{
    public static readonly IPEndPoint Group = new(IPAddress.Parse("224.0.0.251"), 5353);

    private const ushort Pointer = 12, Text = 16, Service = 33, AddressV4 = 1;
    private const ushort InternetClass = 1;
    private const ushort UnicastResponse = 0x8000;

    /// <summary>The most pointer jumps one name may take: a real name takes one or two.</summary>
    private const int MostJumps = 32;

    /// <summary>A query for the pointer records of each of <paramref name="services"/>.</summary>
    public static byte[] Query(ushort id, params string[] services)
    {
        var bytes = new List<byte>(64) { (byte)(id >> 8), (byte)id, 0, 0, 0, (byte)services.Length, 0, 0, 0, 0, 0, 0 };
        foreach (var service in services)
        {
            foreach (var label in service.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                var ascii = Encoding.ASCII.GetBytes(label);
                bytes.Add((byte)ascii.Length);
                bytes.AddRange(ascii);
            }
            bytes.Add(0);
            bytes.AddRange([0, (byte)Pointer, (byte)((InternetClass | UnicastResponse) >> 8), (byte)InternetClass]);
        }
        return [.. bytes];
    }

    /// <summary>The instances an answer names under any of <paramref name="services"/> (all of DNS-SD's when none are
    /// given), each with its host, port, address and TXT record as far as the answer gives them.</summary>
    /// <param name="from">The address the answer came from, taken for an instance whose host has no address record in it.</param>
    public static IReadOnlyList<MdnsService> Parse(ReadOnlySpan<byte> packet, IPAddress? from, params string[] services)
    {
        try
        {
            return ParseCore(packet, from, services);
        }
        catch (FormatException)
        {
            return [];
        }
    }

    private static List<MdnsService> ParseCore(ReadOnlySpan<byte> packet, IPAddress? from, string[] services)
    {
        if (packet.Length < 12) return [];
        var flags = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
        if ((flags & 0x8000) == 0) return [];                                       // a query, not an answer
        var questions = BinaryPrimitives.ReadUInt16BigEndian(packet[4..]);
        var records = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) + BinaryPrimitives.ReadUInt16BigEndian(packet[8..])
                      + BinaryPrimitives.ReadUInt16BigEndian(packet[10..]);
        var at = 12;
        for (var i = 0; i < questions; i++)
        {
            ReadName(packet, ref at);
            at += 4;
        }

        var pointers = new List<(string Service, string Instance)>();
        var targets = new Dictionary<string, (string Host, int Port)>(StringComparer.OrdinalIgnoreCase);
        var texts = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var addresses = new Dictionary<string, IPAddress>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < records; i++)
        {
            var name = ReadName(packet, ref at);
            if (at + 10 > packet.Length) throw new FormatException();
            var type = BinaryPrimitives.ReadUInt16BigEndian(packet[at..]);
            var length = BinaryPrimitives.ReadUInt16BigEndian(packet[(at + 8)..]);
            at += 10;
            if (at + length > packet.Length) throw new FormatException();
            var data = at;
            switch (type)
            {
                case Pointer:
                    var pointed = data;
                    pointers.Add((name, ReadName(packet, ref pointed)));
                    break;
                case Service when length >= 7:
                    var port = BinaryPrimitives.ReadUInt16BigEndian(packet[(data + 4)..]);
                    var host = data + 6;
                    targets[name] = (ReadName(packet, ref host), port);
                    break;
                case Text:
                    texts[name] = Pairs(packet.Slice(data, length));
                    break;
                case AddressV4 when length == 4:
                    addresses[name] = new IPAddress(packet.Slice(data, 4));
                    break;
            }
            at = data + length;
        }

        var found = new List<MdnsService>();
        foreach (var (service, instance) in pointers)
        {
            if (services.Length > 0 && !services.Contains(service, StringComparer.OrdinalIgnoreCase)) continue;
            if (!instance.EndsWith("." + service, StringComparison.OrdinalIgnoreCase)) continue;
            if (found.Exists(known => known.Instance.Equals(instance[..^(service.Length + 1)], StringComparison.OrdinalIgnoreCase))) continue;
            var (hostName, hostPort) = targets.TryGetValue(instance, out var target) ? target : ("", 80);
            var address = addresses.TryGetValue(hostName, out var known) ? known : from;
            found.Add(new MdnsService(instance[..^(service.Length + 1)], service, hostName, address, hostPort,
                texts.TryGetValue(instance, out var txt) ? txt : new Dictionary<string, string>()));
        }
        return found;
    }

    /// <summary>A name at <paramref name="at"/>, which is moved past it; compression pointers are followed, but never more
    /// than <see cref="MostJumps"/> times and only backwards, so a packet can't make it loop.</summary>
    private static string ReadName(ReadOnlySpan<byte> packet, ref int at)
    {
        var labels = new StringBuilder();
        var position = at;
        var jumped = false;
        for (var jumps = 0; ; )
        {
            if (position >= packet.Length) throw new FormatException();
            var length = packet[position];
            if (length == 0)
            {
                if (!jumped) at = position + 1;
                return labels.ToString();
            }
            if ((length & 0xC0) == 0xC0)
            {
                if (position + 1 >= packet.Length || ++jumps > MostJumps) throw new FormatException();
                var target = ((length & 0x3F) << 8) | packet[position + 1];
                if (target >= position) throw new FormatException();                    // only ever backwards
                if (!jumped) at = position + 2;
                jumped = true;
                position = target;
                continue;
            }
            if ((length & 0xC0) != 0 || position + 1 + length > packet.Length) throw new FormatException();
            if (labels.Length > 0) labels.Append('.');
            labels.Append(Encoding.UTF8.GetString(packet.Slice(position + 1, length)));
            if (labels.Length > 255) throw new FormatException();
            position += 1 + length;
        }
    }

    /// <summary>A TXT record's key=value strings; a key without a value has an empty one.</summary>
    private static Dictionary<string, string> Pairs(ReadOnlySpan<byte> data)
    {
        var pairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var at = 0; at < data.Length;)
        {
            var length = data[at];
            if (at + 1 + length > data.Length) throw new FormatException();
            var pair = Encoding.UTF8.GetString(data.Slice(at + 1, length));
            var equals = pair.IndexOf('=');
            if (pair.Length > 0) pairs[equals < 0 ? pair : pair[..equals]] = equals < 0 ? "" : pair[(equals + 1)..];
            at += 1 + length;
        }
        return pairs;
    }
}
