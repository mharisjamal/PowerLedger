using PowerLedger.Sensors.Plugs;
using Shouldly;
using Xunit.Abstractions;

namespace PowerLedger.Sensors.Tests;

/// <summary>What only the real network can say (Plan AG): that finding plugs sends its queries out of this PC's adapters and
/// lists what answers, without throwing. Only an mDNS query and Kasa's status broadcast go out; nothing found is sent anything
/// but a request for its status.</summary>
[Trait("Category", "Hardware")]
public class PlugHardwareTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Finding_plugs_on_this_network_lists_what_answers_and_throws_nothing()
    {
        var adapters = PlugNetwork.Interfaces();
        foreach (var (address, broadcast) in adapters) output.WriteLine($"adapter {address}, broadcast {broadcast}");

        var started = DateTime.UtcNow;
        var found = await new PlugFinder().FindAsync(null, PlugFinder.DefaultWindow, default);

        foreach (var plug in found) output.WriteLine($"{plug.Kind} {plug.Address} {plug.Name} ({plug.Model}) {plug.Watts} W, measures {plug.Measures}, password {plug.NeedsPassword}");
        output.WriteLine($"{found.Count} found in {(DateTime.UtcNow - started).TotalSeconds:0.0} s");
        (DateTime.UtcNow - started).ShouldBeLessThan(TimeSpan.FromSeconds(15));
    }

    /// <summary>Whether answers to a legacy unicast mDNS query reach this PC at all, whatever answers: DNS-SD's list of the
    /// services on the network (RFC 6763 §9), asked out of each adapter as finding a Shelly asks.</summary>
    [Fact]
    public async Task Answers_to_a_legacy_unicast_mdns_query_reach_this_pc()
    {
        foreach (var (address, _) in PlugNetwork.Interfaces())
        {
            using var udp = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(address, 0));
            udp.Client.SetSocketOption(System.Net.Sockets.SocketOptionLevel.IP, System.Net.Sockets.SocketOptionName.MulticastInterface, address.GetAddressBytes());
            await udp.SendAsync(Mdns.Query(0x4242, "_services._dns-sd._udp.local"), Mdns.Group);
            using var window = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var answers = 0;
            var names = new List<string>();
            try
            {
                while (true)
                {
                    var received = await udp.ReceiveAsync(window.Token);
                    answers++;
                    names.AddRange(Mdns.Parse(received.Buffer, received.RemoteEndPoint.Address).Select(found => $"{found.Instance} ({found.Service}) from {received.RemoteEndPoint}"));
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (System.Net.Sockets.SocketException error)
            {
                output.WriteLine($"{address}: {error.SocketErrorCode}");
            }
            output.WriteLine($"{address}: {answers} answers");
            foreach (var name in names.Distinct().Take(20)) output.WriteLine("  " + name);
        }
    }
}
