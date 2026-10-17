using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace PowerLedger.Sensors.Plugs;

/// <summary>What a Kasa plug said of itself and what it measures now.</summary>
/// <param name="Alias">The name its owner gave it in the Kasa app, e.g. "PC"; null when it gave none.</param>
/// <param name="Model">"HS110(EU)", "KP115(UK)"; null when it gave none.</param>
/// <param name="Measures">It has an energy meter: its features hold ENE, or it answered the meter's question.</param>
/// <param name="Watts">What it measures now; null when it has no meter or said nothing of it.</param>
/// <param name="EnergyWh">Its energy counter, in watt-hours; null when it gave none.</param>
/// <param name="Strip">A power strip with outlets of its own, whose meter is per outlet.</param>
internal sealed record KasaAnswer(string? Alias, string? Model, bool Measures, double? Watts, double? EnergyWh, bool Strip = false);

/// <summary>
/// TP-Link Kasa's local protocol (Plan AG), as the older Kasa plugs with an energy meter speak it (HS110, KP115, KP125 and
/// the like): JSON on TCP port 9999, each byte XORed with the byte before it, the first with 171, after a four-byte big-endian
/// length; on UDP the same without the length, which is how the plugs answer a broadcast. Only two questions are ever asked:
/// the plug's own information (get_sysinfo) and what its meter reads now (emeter get_realtime). Newer plugs and every Tapo plug
/// speak an encrypted protocol that needs the owner's TP-Link password; they are read through Home Assistant instead.
/// The protocol's facts are from softScheck's public write-up; no code was taken from anywhere.
/// </summary>
internal static class KasaProtocol
{
    public const int Port = 9999;

    /// <summary>The first key the XOR runs from.</summary>
    private const byte FirstKey = 171;

    /// <summary>The plug's own information and its meter's reading, in one question.</summary>
    public const string AskAll = """{"system":{"get_sysinfo":{}},"emeter":{"get_realtime":{}}}""";

    /// <summary>The meter's reading alone, for the reads after the first.</summary>
    public const string AskMeter = """{"emeter":{"get_realtime":{}}}""";

    /// <summary>The longest answer taken: a plug's information is under a kilobyte.</summary>
    public const int LongestAnswer = 64 * 1024;

    public static byte[] Encrypt(string json)
    {
        var plain = Encoding.UTF8.GetBytes(json);
        var key = FirstKey;
        for (var i = 0; i < plain.Length; i++)
        {
            plain[i] = (byte)(key ^ plain[i]);
            key = plain[i];
        }
        return plain;
    }

    public static string Decrypt(ReadOnlySpan<byte> cipher)
    {
        var plain = new byte[cipher.Length];
        var key = FirstKey;
        for (var i = 0; i < cipher.Length; i++)
        {
            plain[i] = (byte)(key ^ cipher[i]);
            key = cipher[i];
        }
        return Encoding.UTF8.GetString(plain);
    }

    /// <summary>A question as it goes over TCP: its length, then the question.</summary>
    public static byte[] Frame(string json)
    {
        var body = Encrypt(json);
        var framed = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(framed, body.Length);
        body.CopyTo(framed, 4);
        return framed;
    }

    /// <summary>
    /// What a plug's answer says. A meter that answers without a figure in watts is read in the units of the newer hardware
    /// (power_mw, total_wh) or the older (power, total in kWh); a meter that says it is not there, or an error, leaves no
    /// watts. Anything that isn't Kasa's JSON is a <see cref="FormatException"/>.
    /// </summary>
    public static KasaAnswer Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new FormatException("The answer was not a Kasa plug's.");
            string? alias = null, model = null;
            var features = false;
            var strip = false;
            if (root.TryGetProperty("system", out var system) && system.ValueKind == JsonValueKind.Object
                && system.TryGetProperty("get_sysinfo", out var info) && info.ValueKind == JsonValueKind.Object)
            {
                alias = Text(info, "alias");
                model = Text(info, "model");
                features = Text(info, "feature") is { } feature && feature.Contains("ENE", StringComparison.OrdinalIgnoreCase);
                strip = info.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array && children.GetArrayLength() > 0;
            }
            double? watts = null, energy = null;
            var metered = false;
            if (root.TryGetProperty("emeter", out var emeter) && emeter.ValueKind == JsonValueKind.Object
                && emeter.TryGetProperty("get_realtime", out var now) && now.ValueKind == JsonValueKind.Object
                && (Number(now, "err_code") ?? 0) == 0)
            {
                watts = Number(now, "power_mw") is { } milliwatts ? milliwatts / 1000 : Number(now, "power");
                energy = Number(now, "total_wh") ?? (Number(now, "total") is { } kwh ? kwh * 1000 : null);
                metered = watts is not null;
            }
            if (watts is { } w && !(double.IsFinite(w) && w >= 0)) watts = null;
            if (energy is { } e && !(double.IsFinite(e) && e >= 0)) energy = null;
            return new KasaAnswer(alias, model, features || metered, watts, energy, strip);
        }
        catch (JsonException error)
        {
            throw new FormatException("The answer was not a Kasa plug's.", error);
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
}
