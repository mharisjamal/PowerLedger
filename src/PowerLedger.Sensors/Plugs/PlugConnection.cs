using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using PowerLedger.Contracts;

namespace PowerLedger.Sensors.Plugs;

/// <summary>A smart plug as the owner set it up in Settings (Plan AG), made into what the plug source reads.</summary>
/// <param name="Address">A Shelly's or a Kasa plug's name or address, a port after a colon if it isn't the usual one; Home
/// Assistant's address.</param>
/// <param name="Entity">Home Assistant's power sensor.</param>
/// <param name="EnergyEntity">Home Assistant's energy sensor for the same plug, optional.</param>
/// <param name="Name">What the plug was called where it was found, for the status until it has been read.</param>
/// <param name="Secret">Asked for the secret each time a read needs it, so it is held decrypted no longer than that: Home
/// Assistant's token or a Shelly's password; null when none is held.</param>
public sealed record PlugTarget(
    PlugKind Kind, string Address, string? Entity = null, string? EnergyEntity = null, PlugLoad Load = PlugLoad.ThisPc, string? Name = null,
    Func<string?>? Secret = null)
{
    /// <summary>What the status calls the plug: its name, else its sensor or address.</summary>
    public string Label => !string.IsNullOrWhiteSpace(Name) ? Name.Trim()
        : Kind == PlugKind.HomeAssistant && !string.IsNullOrWhiteSpace(Entity) ? Entity.Trim()
        : Address.Trim();

    /// <summary>How often the plug is asked at most: a plug on the network every two seconds, Home Assistant, which passes on
    /// what its own integration read, every five.</summary>
    public TimeSpan ReadEvery => Kind == PlugKind.HomeAssistant ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(2);

    /// <summary>The target for <paramref name="plug"/>, or null when none is set up.</summary>
    public static PlugTarget? From(PlugSettings? plug, Func<string?>? secret)
        => plug is { IsSetUp: true }
            ? new PlugTarget(plug.Kind, plug.Address.Trim(), Blank(plug.Entity), Blank(plug.EnergyEntity), plug.Load, Blank(plug.Name), secret)
            : null;

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

/// <summary>What a plug measured, as one read found it.</summary>
/// <param name="Watts">At the wall, now.</param>
/// <param name="EnergyWh">The plug's own energy counter, in watt-hours; null when it has none or none was chosen.</param>
/// <param name="Name">What the plug calls itself, or its model: "PC plug", "Shelly Plus Plug S".</param>
public sealed record PlugReading(double Watts, double? EnergyWh, string Name);

/// <summary>
/// One plug, read as its kind is read (Plan AG): a Shelly over HTTP, the first generation's /status or a later generation's
/// Switch.GetStatus (PM1.GetStatus for a meter without a switch), with the password it asks for; a Kasa plug over its TCP
/// protocol; a Home Assistant sensor over REST with the owner's token. What the plug is, and a Shelly's challenge, are kept
/// between reads, so a read every few seconds is one request. Whatever goes wrong is a <see cref="PlugException"/> in words
/// the App can show; the secret is never in one. Not thread-safe: one read at a time.
/// </summary>
public sealed class PlugConnection(PlugTarget target, HttpClient? http = null, TimeSpan? timeout = null)
{
    private readonly HttpClient _http = http ?? PlugNetwork.Http;
    private readonly TimeSpan _timeout = timeout ?? PlugNetwork.DefaultTimeout;
    private ShellyIdentity? _shelly;
    private string _shellyPath = ShellyProtocol.SwitchPath;
    private ShellyDigest? _digest;
    private int _digestCount;
    private KasaAnswer? _kasa;

    public PlugTarget Target => target;

    /// <summary>What the plug measures now.</summary>
    /// <exception cref="PlugException">It can't be read now; the message says why.</exception>
    public async Task<PlugReading> ReadAsync(CancellationToken cancel)
    {
        try
        {
            return target.Kind switch
            {
                PlugKind.Shelly => await ReadShellyAsync(cancel).ConfigureAwait(false),
                PlugKind.Kasa => await ReadKasaAsync(cancel).ConfigureAwait(false),
                PlugKind.HomeAssistant => await ReadHomeAssistantAsync(cancel).ConfigureAwait(false),
                _ => throw new PlugException("No smart plug is set up."),
            };
        }
        catch (Exception error) when (Plain(error, cancel) is { } plain)
        {
            throw plain;
        }
    }

    /// <summary>What a Shelly says of itself, for finding plugs.</summary>
    internal async Task<ShellyIdentity> IdentifyShellyAsync(CancellationToken cancel)
    {
        try
        {
            return await IdentityAsync(cancel).ConfigureAwait(false);
        }
        catch (Exception error) when (Plain(error, cancel) is { } plain)
        {
            throw plain;
        }
    }

    /// <summary>What a Kasa plug says of itself and its meter, for finding plugs.</summary>
    internal async Task<KasaAnswer> AskKasaAsync(CancellationToken cancel)
    {
        try
        {
            return await KasaAsync(KasaProtocol.AskAll, cancel).ConfigureAwait(false);
        }
        catch (Exception error) when (Plain(error, cancel) is { } plain)
        {
            throw plain;
        }
    }

    /// <summary>Home Assistant's power and energy sensors, for the owner to choose from.</summary>
    public async Task<IReadOnlyList<PlugSensor>> HomeAssistantSensorsAsync(CancellationToken cancel)
    {
        try
        {
            return HomeAssistantProtocol.Sensors(await HomeAssistantAsync(HomeAssistantProtocol.StatesPath, cancel).ConfigureAwait(false));
        }
        catch (Exception error) when (Plain(error, cancel) is { } plain)
        {
            throw plain;
        }
    }

    private async Task<PlugReading> ReadShellyAsync(CancellationToken cancel)
    {
        var shelly = await IdentityAsync(cancel).ConfigureAwait(false);
        if (!shelly.Measures) throw new PlugException($"{Label} has no power meter.");
        var (host, port) = PlugNetwork.Split(target.Address, 80);
        (double? Watts, double? EnergyWh) read;
        if (shelly.Generation == 1)
        {
            read = ShellyProtocol.FirstGenerationStatus(await ShellyGetAsync(host, port, ShellyProtocol.FirstGenerationPath, shelly, cancel).ConfigureAwait(false));
        }
        else
        {
            read = SwitchStatus(await ShellyGetAsync(host, port, _shellyPath, shelly, cancel, quietMissing: true).ConfigureAwait(false));
            if (read.Watts is null && _shellyPath == ShellyProtocol.SwitchPath)
            {
                // A meter without a switch keeps its watts in its PM1 component; once found there, it is read there.
                var meter = SwitchStatus(await ShellyGetAsync(host, port, ShellyProtocol.MeterPath, shelly, cancel, quietMissing: true).ConfigureAwait(false));
                if (meter.Watts is not null)
                {
                    _shellyPath = ShellyProtocol.MeterPath;
                    read = meter;
                }
            }
        }
        // A later generation says nothing of a meter until it is asked, so one whose switch and PM1 give no watts has none; a
        // first generation meter that says its reading is not valid has one that gave nothing this time.
        if (read.Watts is not { } watts)
            throw new PlugException(shelly.Generation == 1 ? $"{Label} gave no reading of its power meter." : $"{Label} has no power meter.");
        return new PlugReading(watts, read.EnergyWh, shelly.Name ?? shelly.Model);
    }

    /// <summary>An RPC status, or no watts for an answer that isn't one, as a device without the method may give.</summary>
    private static (double? Watts, double? EnergyWh) SwitchStatus(string body)
    {
        try
        {
            return ShellyProtocol.SwitchStatus(body);
        }
        catch (FormatException)
        {
            return (null, null);
        }
    }

    private async Task<ShellyIdentity> IdentityAsync(CancellationToken cancel)
    {
        if (_shelly is { } known) return known;
        var (host, port) = PlugNetwork.Split(target.Address, 80);
        var (status, body, _) = await PlugNetwork.GetAsync(_http, PlugNetwork.HttpUri(host, port, ShellyProtocol.IdentityPath), null, _timeout, cancel)
            .ConfigureAwait(false);
        if (status != HttpStatusCode.OK) throw new PlugException($"{Label} didn't answer as a Shelly does.");
        try
        {
            _shelly = ShellyProtocol.Identify(body);
        }
        catch (FormatException error)
        {
            throw new PlugException($"{Label} didn't answer as a Shelly does.", inner: error);
        }
        return _shelly;
    }

    /// <summary>A GET on a Shelly with its password where it asks for one: a first generation device's basic authentication,
    /// a later one's digest, answered from the challenge it last sent and asked again when it challenges anew.</summary>
    /// <param name="quietMissing">An RPC method the device doesn't have answers with its error, which is no failure here.</param>
    private async Task<string> ShellyGetAsync(string host, int port, string path, ShellyIdentity shelly, CancellationToken cancel, bool quietMissing = false)
    {
        var uri = PlugNetwork.HttpUri(host, port, path);
        for (var attempt = 0; ; attempt++)
        {
            AuthenticationHeaderValue? authorization = null;
            if (shelly.Generation == 1 && shelly.NeedsPassword)
            {
                authorization = new AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes($"{ShellyProtocol.User}:{Password()}")));
            }
            else if (_digest is { } digest)
            {
                authorization = new AuthenticationHeaderValue("Digest", digest.Answer("GET", path, Password(), ++_digestCount, ClientNonce()));
            }
            var (status, body, headers) = await PlugNetwork.GetAsync(_http, uri, authorization, _timeout, cancel).ConfigureAwait(false);
            if (status == HttpStatusCode.Unauthorized)
            {
                var challenge = headers.WwwAuthenticate.Select(header => ShellyDigest.Parse(header.ToString())).OfType<ShellyDigest>().FirstOrDefault();
                var stale = challenge is not null && _digest is { } held && held.Nonce != challenge.Nonce && attempt == 0;
                if (shelly.Generation >= 2 && challenge is not null && (_digest is null || stale) && attempt == 0)
                {
                    _digest = challenge;
                    _digestCount = 0;
                    continue;
                }
                throw authorization is null && target.Secret?.Invoke() is not { Length: > 0 }
                    ? new PlugException($"{Label} asks for its password.", needsSecret: true)
                    : new PlugException($"{Label} turned down the password.", needsSecret: true);
            }
            if (status == HttpStatusCode.OK || (quietMissing && (int)status is 400 or 404 or 500)) return body;
            throw new PlugException($"{Label} answered {(int)status} to a request for its status.");
        }
    }

    private string Password()
        => target.Secret?.Invoke() is { Length: > 0 } password ? password : throw new PlugException($"{Label} asks for its password.", needsSecret: true);

    private static string ClientNonce() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    private async Task<PlugReading> ReadKasaAsync(CancellationToken cancel)
    {
        var first = _kasa is null;
        var answer = await KasaAsync(first ? KasaProtocol.AskAll : KasaProtocol.AskMeter, cancel).ConfigureAwait(false);
        if (first)
        {
            if (answer.Strip) throw new PlugException($"{Label} is a power strip, whose outlets PowerLedger can't read one by one. Read its outlet through Home Assistant.");
            if (!answer.Measures) throw new PlugException($"{Label} has no energy meter.");
            _kasa = answer;
        }
        if (answer.Watts is not { } watts) throw new PlugException($"{Label} gave no reading of its energy meter.");
        return new PlugReading(watts, answer.EnergyWh, _kasa!.Alias ?? (_kasa.Model is { } model ? "Kasa " + model : "Kasa plug"));
    }

    /// <summary>One question to a Kasa plug over TCP, and its answer.</summary>
    private async Task<KasaAnswer> KasaAsync(string question, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(_timeout);
        var (host, port) = PlugNetwork.Split(target.Address, KasaProtocol.Port);
        await using var stream = await PlugNetwork.OpenTcpAsync(host, port, limit.Token).ConfigureAwait(false);
        await stream.WriteAsync(KasaProtocol.Frame(question), limit.Token).ConfigureAwait(false);
        var head = new byte[4];
        await stream.ReadExactlyAsync(head, limit.Token).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32BigEndian(head);
        if (length is <= 0 or > KasaProtocol.LongestAnswer)
        {
            throw new PlugException($"{Label} didn't answer as a Kasa plug does. Newer Kasa plugs and Tapo plugs need your TP-Link password, so read them through Home Assistant.");
        }
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, limit.Token).ConfigureAwait(false);
        try
        {
            return KasaProtocol.Parse(KasaProtocol.Decrypt(body));
        }
        catch (FormatException error)
        {
            throw new PlugException($"{Label} didn't answer as a Kasa plug does. Newer Kasa plugs and Tapo plugs need your TP-Link password, so read them through Home Assistant.", inner: error);
        }
    }

    private async Task<PlugReading> ReadHomeAssistantAsync(CancellationToken cancel)
    {
        if (target.Entity is not { Length: > 0 } entity) throw new PlugException("Choose one of Home Assistant's power sensors.");
        var state = State(await HomeAssistantAsync(HomeAssistantProtocol.StatePath(entity), cancel, entity).ConfigureAwait(false));
        var watts = HomeAssistantProtocol.Watts(state);
        double? energy = null;
        if (target.EnergyEntity is { Length: > 0 } energyEntity)
        {
            try
            {
                energy = HomeAssistantProtocol.EnergyWh(State(await HomeAssistantAsync(HomeAssistantProtocol.StatePath(energyEntity), cancel, energyEntity).ConfigureAwait(false)));
            }
            catch (PlugException)
            {
                // The energy sensor is the owner's extra; the watts stand without it.
            }
        }
        return new PlugReading(watts, energy, state.Name);
    }

    private static HomeAssistantState State(string json)
    {
        try
        {
            return HomeAssistantProtocol.State(json);
        }
        catch (FormatException error)
        {
            throw new PlugException("Home Assistant didn't answer as its REST API does.", inner: error);
        }
    }

    /// <summary>A GET on Home Assistant's REST API with the owner's token.</summary>
    /// <param name="entity">The sensor asked about, named when Home Assistant has none of that name.</param>
    private async Task<string> HomeAssistantAsync(string path, CancellationToken cancel, string? entity = null)
    {
        if (PlugSettings.HomeAssistantUrl(target.Address) is not { } baseUri) throw new PlugException("Type Home Assistant's address, such as http://homeassistant.local:8123.");
        if (target.Secret?.Invoke() is not { Length: > 0 } token)
            throw new PlugException("Paste a long-lived access token from your Home Assistant profile.", needsSecret: true);
        var uri = new Uri(baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/') + path);
        var (status, body, headers) = await PlugNetwork.GetAsync(_http, uri, new AuthenticationHeaderValue("Bearer", token), _timeout, cancel)
            .ConfigureAwait(false);
        return (int)status switch
        {
            200 => body,
            401 or 403 => throw new PlugException("Home Assistant turned down the access token.", needsSecret: true),
            404 when entity is not null => throw new PlugException($"Home Assistant has no sensor {entity}."),
            >= 300 and < 400 => throw new PlugException(
                headers.Location is { } location
                    ? $"Home Assistant sent PowerLedger on to {location.GetLeftPart(UriPartial.Authority)}. Type that address instead."
                    : "Home Assistant sent PowerLedger on to another address. Type that address instead."),
            var code => throw new PlugException($"Home Assistant answered {code} to a request for {(entity ?? "its sensors")}."),
        };
    }

    private string Label => target.Kind == PlugKind.HomeAssistant ? "Home Assistant" : target.Label;

    /// <summary>What went wrong, in words the App can show; null for the caller's own cancellation, which goes back to it as
    /// it is. The secret is in no message: none is ever built from it, and the exceptions of the network carry none.</summary>
    private PlugException? Plain(Exception error, CancellationToken cancel)
    {
        if (error is OperationCanceledException && cancel.IsCancellationRequested) return null;
        if (error is PlugException plug) return plug;
        if (error.InnerException is PlugException inner) return inner;
        var where = target.Kind == PlugKind.HomeAssistant ? "Home Assistant" : target.Label;
        return error switch
        {
            OperationCanceledException or TimeoutException => new PlugException($"{where} did not answer in time.", inner: error),
            HttpRequestException { InnerException: AuthenticationException } =>
                new PlugException("Home Assistant's certificate isn't one Windows trusts. Type its http address on your network instead.", inner: error),
            HttpRequestException or SocketException or IOException => new PlugException($"{where} can't be reached: {Reason(error)}", inner: error),
            FormatException => new PlugException($"{where} didn't answer as expected.", inner: error),
            _ => null,
        };
    }

    /// <summary>The innermost plain reason, without its full stop: "No connection could be made because the target machine
    /// actively refused it".</summary>
    private static string Reason(Exception error)
    {
        var inner = error;
        while (inner.InnerException is { } deeper && deeper is not PlugException) inner = deeper;
        return inner.Message.TrimEnd('.', ' ');
    }
}
