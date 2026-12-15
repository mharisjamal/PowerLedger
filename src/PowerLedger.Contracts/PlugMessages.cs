namespace PowerLedger.Contracts;

/// <summary>
/// Look for smart plugs on this network (Plan AG): Shelly plugs by mDNS, Kasa plugs by their UDP broadcast, and the plug at
/// <paramref name="Address"/> when one is typed, answered with a <see cref="FoundPlugsReply"/>. Only status is asked of a plug
/// found. Sent only to a service whose status lists the "plug" source: an older one would take it for a broken line.
/// </summary>
/// <param name="Address">A name or IP address to look at, with a port after a colon if it isn't the usual one; null to look
/// over the whole network.</param>
public sealed record FindPlugsRequest(long Id, string? Address = null) : PipeRequest(Id)
{
    /// <summary>Null when the request is acceptable; otherwise the problem, in words the App can show.</summary>
    public string? Validate()
        => Address is { } address && new PlugSettings { Kind = PlugKind.Shelly, Address = address }.Validate() is { } problem ? problem : null;
}

/// <summary>The plugs found, each once; <paramref name="Message"/> says why there are none when something went wrong.</summary>
public sealed record FoundPlugsReply(long Id, IReadOnlyList<FoundPlug> Plugs, string? Message = null) : PipeMessage;

/// <summary>A smart plug found on this network.</summary>
/// <param name="Address">Where it answered, as <see cref="PlugSettings.Address"/> takes it: "192.168.1.40".</param>
/// <param name="Name">What its owner called it, or its model when it has no name of its own: "PC", "Shelly Plus Plug S".</param>
/// <param name="Model">What it is: "Shelly Plus Plug S", "Kasa HS110(EU)".</param>
/// <param name="Watts">What it measures now; null when it measures nothing, wants a password, or did not say.</param>
/// <param name="Measures">False for a plug without a power meter, which can't stand for the PC.</param>
/// <param name="NeedsPassword">It asks for a password before it says what it measures.</param>
public sealed record FoundPlug(PlugKind Kind, string Address, string Name, string Model, double? Watts, bool Measures = true, bool NeedsPassword = false);

/// <summary>
/// Read a smart plug once with these settings, to show the owner what it measures before or after choosing it (Plan AG),
/// answered with a <see cref="PlugReply"/>. For Home Assistant without a power sensor chosen, the reply lists its power and
/// energy sensors instead. A secret in the settings is used for this read alone and kept nowhere; without one, the one the
/// service holds is used when the plug is the one set up. Sent only to a service whose status lists the "plug" source.
/// </summary>
public sealed record ReadPlugRequest(long Id, PlugSettings Plug) : PipeRequest(Id);

/// <summary>What a read found: the watts and the plug's name, or, for Home Assistant without a sensor chosen, its sensors;
/// <paramref name="Message"/> says what went wrong when <paramref name="Ok"/> is false, in words the App can show.</summary>
/// <param name="EnergyWh">The plug's own energy counter, in watt-hours, when it has one (for Home Assistant, the energy sensor
/// chosen); null otherwise.</param>
public sealed record PlugReply(
    long Id, bool Ok, string Message, double? Watts = null, string? Name = null, IReadOnlyList<PlugSensor>? Sensors = null,
    double? EnergyWh = null) : PipeMessage;

/// <summary>One of Home Assistant's sensors a plug's watts or energy can be read from.</summary>
/// <param name="Entity">"sensor.pc_plug_power".</param>
/// <param name="Name">Its friendly name, "PC plug Power", or the entity when it has none.</param>
/// <param name="Unit">"W", "kW", "kWh".</param>
/// <param name="Energy">True for an energy sensor (Wh, kWh), false for a power sensor (W, kW).</param>
/// <param name="State">Its state as Home Assistant gave it, "63.2".</param>
public sealed record PlugSensor(string Entity, string Name, string Unit, bool Energy, string? State = null);
