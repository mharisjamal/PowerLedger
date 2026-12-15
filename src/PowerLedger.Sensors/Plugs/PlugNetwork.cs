using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace PowerLedger.Sensors.Plugs;

/// <summary>
/// How PowerLedger reaches a smart plug (Plan AG): on this PC's own network and nowhere else. Every name is resolved here and
/// only an address on the local network is connected to: a private IPv4 range (10/8, 172.16/12, 192.168/16), a link-local
/// one, loopback, or an IPv6 unique-local or link-local address. So a plug's address, a Home Assistant URL and the token sent
/// with it can never be pointed at the internet, nor moved there by a name that resolves elsewhere later: the check is made
/// at every connection, on the address connected to. Redirects are not followed and no proxy is used.
/// </summary>
internal static class PlugNetwork
{
    /// <summary>How long one exchange with a plug may take, connecting included.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The largest answer read from a plug or from Home Assistant: its list of every state, which a big house makes
    /// a few megabytes.</summary>
    public const int LongestAnswer = 16 * 1024 * 1024;

    /// <summary>The HTTP client every plug is read with. One for the process, as HttpClient is meant to be used; its
    /// connections are pooled for a short while, so a plug read every few seconds keeps its connection.</summary>
    public static HttpClient Http { get; } = new(new SocketsHttpHandler
    {
        ConnectCallback = ConnectAsync,
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = DefaultTimeout,
        MaxResponseHeadersLength = 64,
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,                 // each request has its own limit
        MaxResponseContentBufferSize = LongestAnswer,
    };

    /// <summary>Whether an address is on this PC's own network.</summary>
    public static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return bytes[0] == 10 || (bytes[0] == 172 && (bytes[1] & 0xF0) == 16) || (bytes[0] == 192 && bytes[1] == 168)
                   || (bytes[0] == 169 && bytes[1] == 254);
        }
        return address.AddressFamily == AddressFamily.InterNetworkV6 && (address.IsIPv6LinkLocal || (bytes[0] & 0xFE) == 0xFC);
    }

    /// <summary>The local addresses <paramref name="host"/> stands for: itself when it is an address, else what it resolves
    /// to. A name that resolves to nothing local is refused, in words the App can show.</summary>
    public static async Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancel)
    {
        var bare = host.Trim().TrimStart('[').TrimEnd(']');
        IPAddress[] addresses;
        if (IPAddress.TryParse(bare, out var literal))
        {
            addresses = [literal];
        }
        else
        {
            try
            {
                addresses = await Dns.GetHostAddressesAsync(bare, cancel).ConfigureAwait(false);
            }
            catch (SocketException error)
            {
                throw new PlugException($"{bare} can't be found on this network.", inner: error);
            }
        }
        var local = addresses.Where(IsLocal).OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).ToArray();
        if (local.Length == 0) throw new PlugException($"{bare} isn't on this PC's own network, and PowerLedger reads plugs there only.");
        return local;
    }

    /// <summary>A TCP connection to <paramref name="host"/> on this network, to the first of its local addresses that answers.</summary>
    public static async Task<Stream> OpenTcpAsync(string host, int port, CancellationToken cancel)
    {
        SocketException? last = null;
        foreach (var address in await ResolveAsync(host, cancel).ConfigureAwait(false))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, port, cancel).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException error)
            {
                socket.Dispose();
                last = error;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        throw last ?? new SocketException((int)SocketError.HostUnreachable);
    }

    /// <summary>A name or address with a port after a colon, or a bracketed IPv6 address with one, split; the default port
    /// when none is given. An IPv6 address without brackets has no port.</summary>
    public static (string Host, int Port) Split(string address, int defaultPort)
    {
        var text = address.Trim();
        if (text.StartsWith('['))
        {
            var close = text.IndexOf(']');
            if (close > 0)
            {
                var rest = text[(close + 1)..];
                return (text[1..close], rest.StartsWith(':') && int.TryParse(rest[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : defaultPort);
            }
        }
        var colon = text.IndexOf(':');
        if (colon > 0 && colon == text.LastIndexOf(':')
            && int.TryParse(text[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535)
        {
            return (text[..colon], port);
        }
        return (text, defaultPort);
    }

    /// <summary>An address as <see cref="Split"/> takes it back: the port left off when it is the usual one.</summary>
    public static string Join(IPAddress address, int port, int defaultPort)
    {
        var host = address.AddressFamily == AddressFamily.InterNetworkV6 && port != defaultPort ? $"[{address}]" : address.ToString();
        return port == defaultPort ? host : $"{host}:{port.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>An http address for <paramref name="path"/> on a plug.</summary>
    public static Uri HttpUri(string host, int port, string path)
    {
        var bracketed = IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{host}]" : host;
        return new Uri($"http://{bracketed}:{port.ToString(CultureInfo.InvariantCulture)}{path}");
    }

    /// <summary>A GET with a time limit, its answer read whole up to <see cref="LongestAnswer"/>. The caller turns the status
    /// into words.</summary>
    public static async Task<(HttpStatusCode Status, string Body, HttpResponseHeaders Headers)> GetAsync(
        HttpClient http, Uri uri, AuthenticationHeaderValue? authorization, TimeSpan timeout, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.ParseAdd("application/json");
        if (authorization is not null) request.Headers.Authorization = authorization;
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is > LongestAnswer) throw new PlugException($"{uri.Host} sent more than PowerLedger reads.");
        var body = await ReadCappedAsync(response.Content, limit.Token).ConfigureAwait(false);
        return (response.StatusCode, body, response.Headers);
    }

    /// <summary>The local IPv4 addresses of this PC's network adapters that are up, for asking each network in turn.</summary>
    public static IReadOnlyList<(IPAddress Address, IPAddress Broadcast)> Interfaces()
    {
        var found = new List<(IPAddress, IPAddress)>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || !IsLocal(unicast.Address)) continue;
                    var address = unicast.Address.GetAddressBytes();
                    var mask = unicast.IPv4Mask.GetAddressBytes();
                    var broadcast = new byte[4];
                    for (var i = 0; i < 4; i++) broadcast[i] = (byte)(address[i] | ~mask[i]);
                    found.Add((unicast.Address, new IPAddress(broadcast)));
                }
            }
        }
        catch (NetworkInformationException)
        {
            // No adapters to ask: nothing is found.
        }
        return found;
    }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancel)
        => await OpenTcpAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, cancel).ConfigureAwait(false);

    private static async Task<string> ReadCappedAsync(HttpContent content, CancellationToken cancel)
    {
        await using var stream = await content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (await stream.ReadAsync(chunk, cancel).ConfigureAwait(false) is var read and > 0)
        {
            if (buffer.Length + read > LongestAnswer) throw new PlugException("The plug sent more than PowerLedger reads.");
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }
}
