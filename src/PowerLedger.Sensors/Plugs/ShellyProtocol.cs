using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PowerLedger.Sensors.Plugs;

/// <summary>What a Shelly says of itself at /shelly, which it answers without a password.</summary>
/// <param name="Generation">1 for the first generation (HTTP /status), 2 and up for the RPC ones (Switch.GetStatus).</param>
/// <param name="Model">What it is, in words: "Shelly Plus Plug S".</param>
/// <param name="Name">The name its owner gave it; null when none.</param>
/// <param name="NeedsPassword">It asks for a password before it says anything else.</param>
/// <param name="Measures">It has a power meter, as far as it says: a first generation device counts its meters, a later one is
/// asked.</param>
internal sealed record ShellyIdentity(int Generation, string Model, string? Name, bool NeedsPassword, bool Measures);

/// <summary>
/// Shelly's local HTTP API (Plan AG), as its public documentation gives it. Every device answers /shelly with what it is.
/// The first generation gives its meters at /status, power in watts and its counter in watt-minutes; the later generations
/// answer RPC calls over HTTP GET, a plug's or a switch's meter being its Switch component's apower in watts and aenergy.total
/// in watt-hours, and a meter without a switch (the Plus PM Mini) its PM1 component's. Only these status calls are made: no
/// Shelly is ever switched or set.
/// </summary>
internal static class ShellyProtocol
{
    public const string IdentityPath = "/shelly";
    public const string FirstGenerationPath = "/status";
    public const string SwitchPath = "/rpc/Switch.GetStatus?id=0";
    public const string MeterPath = "/rpc/PM1.GetStatus?id=0";

    /// <summary>The user name a Shelly's password goes with: the later generations know only admin, and it is the first
    /// generation's own default.</summary>
    public const string User = "admin";

    /// <summary>The first generation's types with a name people know them by.</summary>
    private static readonly Dictionary<string, string> FirstGenerationModels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SHPLG-S"] = "Shelly Plug S",
        ["SHPLG-1"] = "Shelly Plug",
        ["SHPLG-U1"] = "Shelly Plug US",
        ["SHPLG2-1"] = "Shelly Plug E",
        ["SHSW-PM"] = "Shelly 1PM",
        ["SHSW-25"] = "Shelly 2.5",
        ["SHEM"] = "Shelly EM",
        ["SHEM-3"] = "Shelly 3EM",
    };

    /// <summary>The later generations' apps with a name people know them by.</summary>
    private static readonly Dictionary<string, string> Apps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PlugS"] = "Shelly Plus Plug S",
        ["PlugUS"] = "Shelly Plus Plug US",
        ["PlugUK"] = "Shelly Plus Plug UK",
        ["PlugIT"] = "Shelly Plus Plug IT",
        ["Plus1PM"] = "Shelly Plus 1PM",
        ["Plus2PM"] = "Shelly Plus 2PM",
        ["PlusPMMini"] = "Shelly Plus PM Mini",
        ["Pro1PM"] = "Shelly Pro 1PM",
        ["Pro2PM"] = "Shelly Pro 2PM",
    };

    /// <summary>What /shelly says; anything that isn't a Shelly's answer is a <see cref="FormatException"/>.</summary>
    public static ShellyIdentity Identify(string json)
    {
        using var document = Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("The answer was not a Shelly's.");
        if (Number(root, "gen") is { } generation && generation >= 2)
        {
            var app = Text(root, "app");
            var model = app is null ? "Shelly" : Apps.TryGetValue(app, out var known) ? known : "Shelly " + app;
            return new ShellyIdentity((int)generation, model, Text(root, "name"), Bool(root, "auth_en"), Measures: true);
        }
        if (Text(root, "type") is { } type)
        {
            var meters = (Number(root, "num_meters") ?? 0) + (Number(root, "num_emeters") ?? 0);
            var model = FirstGenerationModels.TryGetValue(type, out var known) ? known : "Shelly " + type;
            return new ShellyIdentity(1, model, null, Bool(root, "auth"), Measures: meters > 0);
        }
        throw new FormatException("The answer was not a Shelly's.");
    }

    /// <summary>A first generation device's /status: its first meter's watts, or its first energy meter's, and the counter
    /// in watt-hours. A meter that says its reading is not valid gives none.</summary>
    public static (double? Watts, double? EnergyWh) FirstGenerationStatus(string json)
    {
        using var document = Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("The answer was not a Shelly's status.");
        if (First(root, "meters") is { } meter)
        {
            return Valid(meter) ? (Watts(Number(meter, "power")), Energy(Number(meter, "total") / 60)) : (null, null);   // watt-minutes
        }
        if (First(root, "emeters") is { } emeter)
        {
            return Valid(emeter) ? (Watts(Number(emeter, "power")), Energy(Number(emeter, "total"))) : (null, null);
        }
        return (null, null);
    }

    /// <summary>A later generation's Switch.GetStatus or PM1.GetStatus: apower and aenergy.total. A switch without a meter, or
    /// an RPC error, gives no watts.</summary>
    public static (double? Watts, double? EnergyWh) SwitchStatus(string json)
    {
        using var document = Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("The answer was not a Shelly's status.");
        var energy = root.TryGetProperty("aenergy", out var counter) && counter.ValueKind == JsonValueKind.Object ? Number(counter, "total") : null;
        return (Watts(Number(root, "apower")), Energy(energy));
    }

    private static bool Valid(JsonElement meter) => !(meter.TryGetProperty("is_valid", out var valid) && valid.ValueKind == JsonValueKind.False);

    private static JsonElement? First(JsonElement root, string name)
        => root.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0
           && list[0].ValueKind == JsonValueKind.Object
            ? list[0]
            : null;

    private static double? Watts(double? watts) => watts is { } w && double.IsFinite(w) && w >= 0 ? w : null;

    private static double? Energy(double? wh) => wh is { } e && double.IsFinite(e) && e >= 0 ? e : null;

    private static JsonDocument Parse(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException error)
        {
            throw new FormatException("The answer was not a Shelly's.", error);
        }
    }

    private static string? Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text.Trim()
            : null;

    private static double? Number(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            ? number
            : null;

    private static bool Bool(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}

/// <summary>
/// A later generation Shelly's challenge, when its owner has set a password: HTTP digest authentication with SHA-256 (RFC
/// 7616), qop auth, the user always admin. The answer is worked out here so the password never leaves this machine; the
/// nonce is kept and its count raised for each request, until the Shelly challenges again.
/// </summary>
internal sealed record ShellyDigest(string Realm, string Nonce)
{
    /// <summary>The challenge in a WWW-Authenticate header, or null when it is none a Shelly sends: not digest, not SHA-256,
    /// or missing its realm or nonce.</summary>
    public static ShellyDigest? Parse(string? header)
    {
        if (header is null || !header.TrimStart().StartsWith("Digest ", StringComparison.OrdinalIgnoreCase)) return null;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in header.TrimStart()[7..].Split(','))
        {
            var equals = part.IndexOf('=');
            if (equals <= 0) continue;
            values[part[..equals].Trim()] = part[(equals + 1)..].Trim().Trim('"');
        }
        if (!values.TryGetValue("algorithm", out var algorithm) || !algorithm.Equals("SHA-256", StringComparison.OrdinalIgnoreCase)) return null;
        if (values.TryGetValue("qop", out var qop) && !qop.Split(' ', ',').Contains("auth", StringComparer.OrdinalIgnoreCase)) return null;
        return values.TryGetValue("realm", out var realm) && values.TryGetValue("nonce", out var nonce) && realm.Length > 0 && nonce.Length > 0
            ? new ShellyDigest(realm, nonce)
            : null;
    }

    /// <summary>The Authorization header's value after "Digest ", for request number <paramref name="count"/> on this nonce.</summary>
    public string Answer(string method, string uri, string password, int count, string clientNonce)
    {
        var nc = count.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
        var first = Hash($"{ShellyProtocol.User}:{Realm}:{password}");
        var second = Hash($"{method}:{uri}");
        var response = Hash($"{first}:{Nonce}:{nc}:{clientNonce}:auth:{second}");
        return $"username=\"{ShellyProtocol.User}\", realm=\"{Realm}\", nonce=\"{Nonce}\", uri=\"{uri}\", algorithm=SHA-256, "
               + $"response=\"{response}\", qop=auth, nc={nc}, cnonce=\"{clientNonce}\"";
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
