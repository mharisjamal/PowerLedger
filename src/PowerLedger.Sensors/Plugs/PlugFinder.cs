using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using PowerLedger.Contracts;

namespace PowerLedger.Sensors.Plugs;

/// <summary>
/// Finds the smart plugs on this network that PowerLedger can read (Plan AG): Shelly devices by mDNS, the later generations
/// under _shelly._tcp and the first under _http._tcp with a name that starts "shelly", and Kasa plugs by the UDP broadcast
/// their app sends; or, when the owner types one, the plug at that address, asked as a Shelly and as a Kasa plug. Each plug
/// found is asked what it is and what it measures now, and nothing else: no plug is switched or set. Every network adapter
/// that is up is asked in turn, from an ordinary port, so the answers come straight back within the few seconds Windows'
/// firewall lets answers to a broadcast in.
/// </summary>
public sealed class PlugFinder
{
    /// <summary>How long the network is listened to for answers.</summary>
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(2.5);

    private static readonly string[] ShellyServices = ["_shelly._tcp.local", "_http._tcp.local"];

    private readonly Func<IReadOnlyList<(IPAddress Address, IPAddress Broadcast)>> _interfaces;
    private readonly IPEndPoint? _mdns;
    private readonly Func<IPAddress, IReadOnlyList<IPEndPoint>> _kasaTargets;
    private readonly int _kasaPort;
    private readonly TimeSpan _timeout;

    public PlugFinder()
        : this(PlugNetwork.Interfaces, Mdns.Group, broadcast => Distinct(new IPEndPoint(IPAddress.Broadcast, KasaProtocol.Port), new IPEndPoint(broadcast, KasaProtocol.Port)),
            KasaProtocol.Port, TimeSpan.FromSeconds(3))
    {
    }

    /// <summary>Test seam: the adapters to ask, where mDNS queries go (none to skip them), where each adapter's Kasa broadcast
    /// goes, the port a Kasa plug listens on, and how long asking one plug may take.</summary>
    internal PlugFinder(
        Func<IReadOnlyList<(IPAddress Address, IPAddress Broadcast)>> interfaces, IPEndPoint? mdns,
        Func<IPAddress, IReadOnlyList<IPEndPoint>> kasaTargets, int kasaPort, TimeSpan timeout)
    {
        _interfaces = interfaces;
        _mdns = mdns;
        _kasaTargets = kasaTargets;
        _kasaPort = kasaPort;
        _timeout = timeout;
    }

    /// <summary>The plugs that answer within <paramref name="window"/>, each once, or the plug at <paramref name="address"/>.</summary>
    /// <exception cref="PlugException">The address typed is not on this PC's own network.</exception>
    public async Task<IReadOnlyList<FoundPlug>> FindAsync(string? address, TimeSpan window, CancellationToken cancel)
    {
        if (!string.IsNullOrWhiteSpace(address)) return await AtAsync(address.Trim(), cancel).ConfigureAwait(false);
        var adapters = _interfaces();
        var shellies = Task.WhenAll(adapters.Select(adapter => BrowseAsync(adapter.Address, window, cancel)));
        var kasas = Task.WhenAll(adapters.Select(adapter => BroadcastAsync(adapter.Address, adapter.Broadcast, window, cancel)));
        await Task.WhenAll(shellies, kasas).ConfigureAwait(false);

        var found = new List<FoundPlug>();
        var services = shellies.Result.SelectMany(list => list).Where(service => service.Address is not null)
            .DistinctBy(service => (service.Address, service.Port)).ToList();
        foreach (var plug in await Task.WhenAll(services.Select(service => ShellyAsync(PlugNetwork.Join(service.Address!, service.Port, 80), cancel))).ConfigureAwait(false))
        {
            if (plug is not null) found.Add(plug);
        }
        foreach (var (from, answer) in kasas.Result.SelectMany(list => list).DistinctBy(pair => pair.From))
        {
            found.Add(Kasa(PlugNetwork.Join(from.Address, from.Port, KasaProtocol.Port), answer));
        }
        return [.. found.DistinctBy(plug => (plug.Kind, plug.Address)).OrderBy(plug => plug.Kind).ThenBy(plug => plug.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The plug at an address typed: a port that is Kasa's is asked as a Kasa plug, any other port as a Shelly, and an
    /// address without one as both.</summary>
    private async Task<IReadOnlyList<FoundPlug>> AtAsync(string address, CancellationToken cancel)
    {
        var (host, port) = PlugNetwork.Split(address, 0);
        await PlugNetwork.ResolveAsync(host, cancel).ConfigureAwait(false);          // refuses an address off this network first
        var asShelly = port == _kasaPort ? Task.FromResult<FoundPlug?>(null) : ShellyAsync(address, cancel);
        var asKasa = port != 0 && port != _kasaPort ? Task.FromResult<FoundPlug?>(null) : KasaAtAsync(port == 0 ? $"{Bracketed(host)}:{_kasaPort}" : address, cancel);
        var found = await Task.WhenAll(asShelly, asKasa).ConfigureAwait(false);
        return [.. found.OfType<FoundPlug>()];
    }

    private async Task<FoundPlug?> ShellyAsync(string address, CancellationToken cancel)
    {
        var connection = new PlugConnection(new PlugTarget(PlugKind.Shelly, address), timeout: _timeout);
        ShellyIdentity shelly;
        try
        {
            shelly = await connection.IdentifyShellyAsync(cancel).ConfigureAwait(false);
        }
        catch (PlugException)
        {
            return null;                                                              // nothing there, or not a Shelly
        }
        double? watts = null;
        if (shelly.Measures && !shelly.NeedsPassword)
        {
            try
            {
                watts = (await connection.ReadAsync(cancel).ConfigureAwait(false)).Watts;
            }
            catch (PlugException)
            {
                // Found, but not read: it is listed without watts.
            }
        }
        return new FoundPlug(PlugKind.Shelly, address, shelly.Name ?? shelly.Model, shelly.Model, watts, shelly.Measures, shelly.NeedsPassword);
    }

    private async Task<FoundPlug?> KasaAtAsync(string address, CancellationToken cancel)
    {
        try
        {
            var answer = await new PlugConnection(new PlugTarget(PlugKind.Kasa, address), timeout: _timeout).AskKasaAsync(cancel).ConfigureAwait(false);
            return Kasa(address, answer);
        }
        catch (PlugException)
        {
            return null;
        }
    }

    private static FoundPlug Kasa(string address, KasaAnswer answer)
    {
        var model = answer.Model is { } named ? "Kasa " + named : "Kasa plug";
        return new FoundPlug(PlugKind.Kasa, address, answer.Alias ?? model, model, answer.Measures && !answer.Strip ? answer.Watts : null,
            answer.Measures && !answer.Strip);
    }

    /// <summary>The Shelly instances that answer an mDNS query sent out of one adapter.</summary>
    private async Task<IReadOnlyList<MdnsService>> BrowseAsync(IPAddress adapter, TimeSpan window, CancellationToken cancel)
    {
        if (_mdns is not { } group) return [];
        var found = new List<MdnsService>();
        try
        {
            using var udp = Socket(adapter);
            if (IsMulticast(group.Address))
            {
                udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, adapter.GetAddressBytes());
                udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
            }
            var id = (ushort)RandomNumberGenerator.GetInt32(1, ushort.MaxValue);
            await udp.SendAsync(Mdns.Query(id, ShellyServices), group, cancel).ConfigureAwait(false);
            await foreach (var (from, packet) in Answers(udp, window, cancel).ConfigureAwait(false))
            {
                foreach (var service in Mdns.Parse(packet, from.Address, ShellyServices))
                {
                    var shelly = service.Service == ShellyServices[0] || service.Instance.StartsWith("shelly", StringComparison.OrdinalIgnoreCase);
                    if (shelly && service.Address is { } address && PlugNetwork.IsLocal(address)) found.Add(service);
                }
            }
        }
        catch (SocketException)
        {
            // An adapter that can't send is one network fewer to look on.
        }
        return found;
    }

    /// <summary>The Kasa plugs that answer the broadcast sent out of one adapter.</summary>
    private async Task<IReadOnlyList<(IPEndPoint From, KasaAnswer Answer)>> BroadcastAsync(IPAddress adapter, IPAddress broadcast, TimeSpan window, CancellationToken cancel)
    {
        var targets = _kasaTargets(broadcast);
        if (targets.Count == 0) return [];
        var found = new List<(IPEndPoint, KasaAnswer)>();
        try
        {
            using var udp = Socket(adapter);
            udp.EnableBroadcast = true;
            var question = KasaProtocol.Encrypt(KasaProtocol.AskAll);
            foreach (var target in targets) await udp.SendAsync(question, target, cancel).ConfigureAwait(false);
            await foreach (var (from, packet) in Answers(udp, window, cancel).ConfigureAwait(false))
            {
                if (!PlugNetwork.IsLocal(from.Address)) continue;
                try
                {
                    found.Add((from, KasaProtocol.Parse(KasaProtocol.Decrypt(packet))));
                }
                catch (FormatException)
                {
                    // Something else answered on Kasa's port.
                }
            }
        }
        catch (SocketException)
        {
            // An adapter that can't broadcast is one network fewer to look on.
        }
        return found;
    }

    /// <summary>Every datagram that arrives until the window closes.</summary>
    private static async IAsyncEnumerable<(IPEndPoint From, byte[] Packet)> Answers(UdpClient udp, TimeSpan window, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancel)
    {
        using var closing = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        closing.CancelAfter(window);
        while (true)
        {
            UdpReceiveResult received;
            try
            {
                received = await udp.ReceiveAsync(closing.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                yield break;
            }
            catch (SocketException error) when (error.SocketErrorCode == SocketError.ConnectionReset)
            {
                // A port that isn't listening answers with an ICMP error, which Windows hands back here unless told not to.
                continue;
            }
            catch (SocketException)
            {
                // The adapter has gone, or will take nothing more: no more answers come on it, and none is waited for.
                yield break;
            }
            yield return (received.RemoteEndPoint, received.Buffer);
        }
    }

    /// <summary>A socket for asking the network: bound to one adapter, and told not to turn an ICMP "port unreachable" into
    /// an error on the next receive (SIO_UDP_CONNRESET), since a closed port says only that nothing is there.</summary>
    private static UdpClient Socket(IPAddress adapter)
    {
        var udp = new UdpClient(new IPEndPoint(adapter, 0));
        try
        {
            const int UdpConnReset = -1744830452;
            udp.Client.IOControl(UdpConnReset, [0, 0, 0, 0], null);
        }
        catch (SocketException)
        {
            // Older stacks: the receive loop passes over the error instead.
        }
        return udp;
    }

    private static bool IsMulticast(IPAddress address) => address.AddressFamily == AddressFamily.InterNetwork && (address.GetAddressBytes()[0] & 0xF0) == 0xE0;

    private static string Bracketed(string host) => IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{host}]" : host;

    private static IReadOnlyList<IPEndPoint> Distinct(params IPEndPoint[] endpoints) => [.. endpoints.Distinct()];
}
