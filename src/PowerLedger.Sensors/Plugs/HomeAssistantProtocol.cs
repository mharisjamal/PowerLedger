using System.Globalization;
using System.Text.Json;
using PowerLedger.Contracts;

namespace PowerLedger.Sensors.Plugs;

/// <summary>One entity's state, as Home Assistant's REST API gives it.</summary>
/// <param name="Name">Its friendly name, or its entity id when it has none.</param>
/// <param name="State">The state as Home Assistant gave it: a number for a sensor that has a reading.</param>
/// <param name="Unit">Its unit of measurement; empty when it has none.</param>
/// <param name="DeviceClass">"power", "energy"; null when it has none.</param>
internal sealed record HomeAssistantState(string Entity, string Name, string State, string Unit, string? DeviceClass);

/// <summary>Something a plug said or did that means it can't be read now, in words the App can show.</summary>
public sealed class PlugException(string message, bool needsSecret = false, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The plug asked for a password or a token it wasn't given, or turned down the one it was.</summary>
    public bool NeedsSecret { get; } = needsSecret;
}

/// <summary>
/// Home Assistant's REST API (Plan AG), as its developer documentation gives it: GET /api/states/&lt;entity&gt; with the
/// owner's long-lived access token as a bearer token, and GET /api/states for every entity, from which the power sensors (in
/// W or kW) and energy sensors (in Wh or kWh) are listed for the owner to choose from. One integration covers Zigbee, Z-Wave,
/// Matter, Tapo and the rest, so a plug PowerLedger can't read itself is read here. Only states are ever read.
/// </summary>
internal static class HomeAssistantProtocol
{
    /// <summary>The most sensors of each kind listed: enough for any house, and well within a pipe message.</summary>
    public const int MostListed = 150;

    private static readonly Dictionary<string, double> PowerUnits = new(StringComparer.Ordinal)
    {
        ["W"] = 1, ["kW"] = 1000, ["mW"] = 0.001, ["MW"] = 1_000_000,
    };

    private static readonly Dictionary<string, double> EnergyUnits = new(StringComparer.Ordinal)
    {
        ["Wh"] = 1, ["kWh"] = 1000, ["mWh"] = 0.001, ["MWh"] = 1_000_000, ["GWh"] = 1_000_000_000,
    };

    public static string StatePath(string entity) => "/api/states/" + Uri.EscapeDataString(entity);

    public const string StatesPath = "/api/states";

    /// <summary>One entity's state; anything that isn't one is a <see cref="FormatException"/>.</summary>
    public static HomeAssistantState State(string json)
    {
        using var document = Parse(json);
        return Read(document.RootElement) ?? throw new FormatException("The answer was not a Home Assistant state.");
    }

    /// <summary>A power sensor's watts, or what makes its state no reading in watts.</summary>
    /// <exception cref="PlugException">Its state is no number of watts.</exception>
    public static double Watts(HomeAssistantState state)
    {
        if (state.State is "unavailable" or "unknown")
            throw new PlugException($"Home Assistant has no reading from {state.Name} just now: it says {state.State}.");
        if (EnergyUnits.ContainsKey(state.Unit)) throw new PlugException($"{state.Name} is an energy sensor ({state.Unit}). Choose a power sensor, in watts.");
        if (!PowerUnits.TryGetValue(state.Unit, out var scale) || !TryNumber(state.State, out var value) || value < 0)
            throw new PlugException($"{state.Name} gives no watts. Choose a power sensor, in watts.");
        return value * scale;
    }

    /// <summary>An energy sensor's watt-hours; null when it has no reading in energy now.</summary>
    public static double? EnergyWh(HomeAssistantState state)
        => EnergyUnits.TryGetValue(state.Unit, out var scale) && TryNumber(state.State, out var value) && value >= 0 ? value * scale : null;

    /// <summary>Every power sensor, by name, then every energy sensor, by name, from GET /api/states; at most
    /// <see cref="MostListed"/> of each.</summary>
    public static IReadOnlyList<PlugSensor> Sensors(string json)
    {
        using var document = Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw new FormatException("The answer was not Home Assistant's states.");
        var power = new List<PlugSensor>();
        var energy = new List<PlugSensor>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (Read(element) is not { } state || !state.Entity.StartsWith("sensor.", StringComparison.Ordinal)) continue;
            if (state.DeviceClass == "power" || PowerUnits.ContainsKey(state.Unit))
            {
                if (PowerUnits.ContainsKey(state.Unit)) power.Add(new PlugSensor(state.Entity, state.Name, state.Unit, Energy: false, state.State));
            }
            else if ((state.DeviceClass == "energy" || EnergyUnits.ContainsKey(state.Unit)) && EnergyUnits.ContainsKey(state.Unit))
            {
                energy.Add(new PlugSensor(state.Entity, state.Name, state.Unit, Energy: true, state.State));
            }
        }
        return [.. Sorted(power), .. Sorted(energy)];
    }

    private static IEnumerable<PlugSensor> Sorted(List<PlugSensor> sensors)
        => sensors.OrderBy(sensor => sensor.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(sensor => sensor.Entity, StringComparer.Ordinal).Take(MostListed);

    private static HomeAssistantState? Read(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object || Text(element, "entity_id") is not { } entity) return null;
        if (!element.TryGetProperty("state", out var stateElement) || stateElement.ValueKind != JsonValueKind.String) return null;
        string? name = null, unit = null, deviceClass = null;
        if (element.TryGetProperty("attributes", out var attributes) && attributes.ValueKind == JsonValueKind.Object)
        {
            name = Text(attributes, "friendly_name");
            unit = Text(attributes, "unit_of_measurement");
            deviceClass = Text(attributes, "device_class");
        }
        return new HomeAssistantState(entity, Clip(name ?? entity), stateElement.GetString() ?? "", unit ?? "", deviceClass);
    }

    /// <summary>A name as long as a plug's may be.</summary>
    private static string Clip(string name) => name.Length <= 100 ? name : name[..100];

    private static bool TryNumber(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static JsonDocument Parse(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException error)
        {
            throw new FormatException("The answer was not Home Assistant's.", error);
        }
    }

    private static string? Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text.Trim()
            : null;
}
