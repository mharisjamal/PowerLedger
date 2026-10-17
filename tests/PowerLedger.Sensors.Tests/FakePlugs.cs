using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using PowerLedger.Sensors.Plugs;

namespace PowerLedger.Sensors.Tests;

/// <summary>
/// A Shelly on the loopback interface (Plan AG), answering as its API documents: /shelly always; a first generation device's
/// /status, with basic authentication when it has a password; a later one's Switch.GetStatus, or PM1.GetStatus for a meter
/// without a switch, with SHA-256 digest authentication when it has one. Its watts and counter can be changed between reads.
/// </summary>
internal sealed class FakeShelly : IAsyncDisposable
{
    private readonly FakeHttpServer _server;
    private int _nonces;

    public FakeShelly(int generation = 2, string? password = null, bool meter = true, bool pm1 = false)
    {
        Generation = generation;
        Password = password;
        Meter = meter;
        Pm1 = pm1;
        _server = new FakeHttpServer(Handle);
    }

    public int Generation { get; }

    public string? Password { get; set; }

    public bool Meter { get; }

    /// <summary>A meter without a switch: its watts are in PM1.GetStatus.</summary>
    public bool Pm1 { get; }

    public double Watts { get; set; } = 63.2;

    public double EnergyWh { get; set; } = 1234.567;

    public string Name { get; set; } = "PC plug";

    /// <summary>The digest nonce it challenges with; it changes when <see cref="NewNonce"/> is called.</summary>
    public string Nonce { get; private set; } = "60dc59c6";

    public FakeHttpServer Server => _server;

    public string Address => _server.Address;

    public void NewNonce() => Nonce = (++_nonces).ToString("x8", CultureInfo.InvariantCulture);

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    private FakeHttpResponse? Handle(FakeHttpRequest request)
    {
        if (request.Path == "/shelly")
        {
            return FakeHttpResponse.Json(Generation == 1
                ? $$"""{"type":"SHPLG-S","mac":"A4CF12F3B2C1","auth":{{(Password is null ? "false" : "true")}},"num_outputs":1,"num_meters":{{(Meter ? 1 : 0)}}}"""
                : $$"""{"name":"{{Name}}","id":"shellyplusplugs-e86beae8a5f4","model":"SNPL-00112EU","gen":{{Generation}},"app":"PlugS","auth_en":{{(Password is null ? "false" : "true")}}}""");
        }
        if (Generation == 1)
        {
            if (request.Path != "/status") return null;
            if (Password is not null && request.Header("Authorization") != "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:" + Password)))
                return new FakeHttpResponse(401, "", new Dictionary<string, string> { ["WWW-Authenticate"] = "Basic realm=\"shellyplug-s\"" });
            return FakeHttpResponse.Json(Meter
                ? string.Create(CultureInfo.InvariantCulture, $$"""{"relays":[{"ison":true}],"meters":[{"power":{{Watts}},"is_valid":true,"total":{{EnergyWh * 60}}}]}""")
                : """{"relays":[{"ison":true}]}""");
        }
        var path = request.Path;
        if (path != "/rpc/Switch.GetStatus?id=0" && path != "/rpc/PM1.GetStatus?id=0") return null;
        if (Password is not null && !Authorised(request))
        {
            return new FakeHttpResponse(401, """{"code":401,"message":"Unauthorized"}""", new Dictionary<string, string>
            {
                ["WWW-Authenticate"] = $"Digest qop=\"auth\", realm=\"shellyplusplugs-e86beae8a5f4\", nonce=\"{Nonce}\", algorithm=SHA-256",
            });
        }
        var pm1Asked = path.Contains("PM1", StringComparison.Ordinal);
        if (Pm1 != pm1Asked) return new FakeHttpResponse(500, """{"code":-105,"message":"Argument 'id', value 0 not found!"}""");
        return FakeHttpResponse.Json(Meter
            ? string.Create(CultureInfo.InvariantCulture, $$$"""{"id":0,"output":true,"apower":{{{Watts}}},"voltage":231.4,"aenergy":{"total":{{{EnergyWh}}},"by_minute":[1,2,3],"minute_ts":1}}""")
            : """{"id":0,"output":true}""");
    }

    /// <summary>Checks a digest answer as a Shelly does, with the formula of RFC 7616 written out here.</summary>
    private bool Authorised(FakeHttpRequest request)
    {
        if (request.Header("Authorization") is not { } header || !header.StartsWith("Digest ", StringComparison.Ordinal)) return false;
        var values = header[7..].Split(',').Select(part => part.Split('=', 2)).Where(pair => pair.Length == 2)
            .ToDictionary(pair => pair[0].Trim(), pair => pair[1].Trim().Trim('"'));
        if (values.GetValueOrDefault("nonce") != Nonce || values.GetValueOrDefault("username") != "admin") return false;
        static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        var first = Hash($"admin:{values["realm"]}:{Password}");
        var second = Hash($"GET:{values["uri"]}");
        return values["response"] == Hash($"{first}:{Nonce}:{values["nc"]}:{values["cnonce"]}:auth:{second}");
    }
}

/// <summary>
/// A Kasa plug on the loopback interface (Plan AG): Kasa's XOR protocol on TCP with a length in front, and on UDP without one
/// for a broadcast; it answers get_sysinfo and emeter get_realtime as an HS110 does, or as a plug without a meter.
/// </summary>
internal sealed class FakeKasa : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private readonly Task _answering;

    public FakeKasa(bool meter = true, string alias = "PC")
    {
        Meter = meter;
        Alias = alias;
        _listener.Start();
        _accepting = AcceptAsync();
        _answering = AnswerUdpAsync();
    }

    public bool Meter { get; }

    public string Alias { get; }

    public double Watts { get; set; } = 63.1;

    /// <summary>Answers anything with bytes that aren't Kasa's protocol, as a newer plug does.</summary>
    public bool Garbled { get; set; }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public string Address => $"127.0.0.1:{Port}";

    public IPEndPoint Broadcast => (IPEndPoint)_udp.Client.LocalEndPoint!;

    /// <summary>Every question asked, decrypted, TCP and UDP alike.</summary>
    public ConcurrentQueue<string> Questions { get; } = new();

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        _udp.Dispose();
        try
        {
            await Task.WhenAll(_accepting, _answering).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Stopping.
        }
        _stop.Dispose();
    }

    public string Answer(string question)
    {
        Questions.Enqueue(question);
        var parts = new List<string>();
        if (question.Contains("get_sysinfo", StringComparison.Ordinal))
        {
            parts.Add($$$"""
                "system":{"get_sysinfo":{"model":"{{{(Meter ? "HS110(EU)" : "HS100(UK)")}}}","alias":"{{{Alias}}}","feature":"{{{(Meter ? "TIM:ENE" : "TIM")}}}","relay_state":1,"err_code":0}}
                """.Trim());
        }
        if (question.Contains("emeter", StringComparison.Ordinal))
        {
            parts.Add(Meter
                ? string.Create(CultureInfo.InvariantCulture, $$$"""
                    "emeter":{"get_realtime":{"current":0.27,"voltage":231.2,"power":{{{Watts}}},"total":12.345,"err_code":0}}
                    """).Trim()
                : """ "emeter":{"err_code":-1,"err_msg":"module not support"} """.Trim());
        }
        return "{" + string.Join(",", parts) + "}";
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return;
            }
            _ = ServeAsync(client);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            var head = new byte[4];
            await stream.ReadExactlyAsync(head, _stop.Token).ConfigureAwait(false);
            var body = new byte[BinaryPrimitives.ReadInt32BigEndian(head)];
            await stream.ReadExactlyAsync(body, _stop.Token).ConfigureAwait(false);
            var answer = Answer(KasaProtocol.Decrypt(body));
            var reply = Garbled ? [0x16, 0x03, 0x01, 0x00, 0x05, 1, 2, 3, 4, 5] : KasaProtocol.Frame(answer);
            await stream.WriteAsync(reply, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The client went, or the plug is stopping.
        }
    }

    private async Task AnswerUdpAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var received = await _udp.ReceiveAsync(_stop.Token).ConfigureAwait(false);
                var answer = KasaProtocol.Encrypt(Answer(KasaProtocol.Decrypt(received.Buffer)));
                await _udp.SendAsync(answer, received.RemoteEndPoint, _stop.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                if (_stop.IsCancellationRequested) return;
            }
        }
    }
}

/// <summary>
/// Home Assistant on the loopback interface (Plan AG): /api/states and /api/states/&lt;entity&gt; with a bearer token, as its
/// REST API answers them.
/// </summary>
internal sealed class FakeHomeAssistant : IAsyncDisposable
{
    private readonly FakeHttpServer _server;

    public FakeHomeAssistant(string token = "abc.def.ghi")
    {
        Token = token;
        _server = new FakeHttpServer(Handle);
    }

    public string Token { get; set; }

    /// <summary>Each entity's state, unit and device class.</summary>
    public ConcurrentDictionary<string, (string State, string Unit, string? DeviceClass, string Name)> States { get; } = new(StringComparer.Ordinal)
    {
        ["sensor.pc_plug_power"] = ("63.2", "W", "power", "PC plug Power"),
        ["sensor.pc_plug_energy"] = ("12.345", "kWh", "energy", "PC plug Energy"),
        ["sensor.outside_temperature"] = ("12", "°C", "temperature", "Outside"),
    };

    public FakeHttpServer Server => _server;

    public string Url => $"http://127.0.0.1:{_server.Port}";

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    private FakeHttpResponse? Handle(FakeHttpRequest request)
    {
        if (request.Header("Authorization") != "Bearer " + Token) return new FakeHttpResponse(401, "401: Unauthorized");
        if (request.Path == "/api/states") return FakeHttpResponse.Json("[" + string.Join(",", States.Keys.Order().Select(State)) + "]");
        const string prefix = "/api/states/";
        if (request.Path.StartsWith(prefix, StringComparison.Ordinal) && States.ContainsKey(Uri.UnescapeDataString(request.Path[prefix.Length..])))
            return FakeHttpResponse.Json(State(Uri.UnescapeDataString(request.Path[prefix.Length..])));
        return new FakeHttpResponse(404, """{"message":"Entity not found."}""");
    }

    private string State(string entity)
    {
        var (state, unit, deviceClass, name) = States[entity];
        var deviceClassJson = deviceClass is null ? "" : $$""","device_class":"{{deviceClass}}" """.TrimEnd();
        return $$$"""{"entity_id":"{{{entity}}}","state":"{{{state}}}","attributes":{"unit_of_measurement":"{{{unit}}}"{{{deviceClassJson}}},"friendly_name":"{{{name}}}"}}""";
    }
}
