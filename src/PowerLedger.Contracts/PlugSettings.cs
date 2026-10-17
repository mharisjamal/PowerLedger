using System.Text;
using System.Text.RegularExpressions;

namespace PowerLedger.Contracts;

/// <summary>What kind of smart plug measures this PC at the wall (Plan AG). Stored and piped as an integer: append new members,
/// never renumber.</summary>
public enum PlugKind
{
    None = 0,

    /// <summary>A Shelly plug or switch with a power meter, read on the network: the first generation's HTTP status, or a
    /// later generation's Switch.GetStatus (apower and aenergy).</summary>
    Shelly = 1,

    /// <summary>A TP-Link Kasa plug with an energy meter, read over Kasa's own local protocol on TCP port 9999.</summary>
    Kasa = 2,

    /// <summary>A power sensor in Home Assistant, read over its REST API with a long-lived access token the owner made.</summary>
    HomeAssistant = 3,
}

/// <summary>What the outlet a smart plug measures powers, as the owner says. Stored and piped as an integer: append new
/// members, never renumber.</summary>
public enum PlugLoad
{
    /// <summary>This PC and nothing else, so the monitors with plugs of their own are added to the plug's reading.</summary>
    ThisPc = 0,

    /// <summary>This PC and its monitors, behind one plug: the plug's reading holds the monitors, so they are not added again.</summary>
    ThisPcAndMonitors = 1,
}

/// <summary>
/// A smart plug the PC is plugged into, as the owner sets it up in Settings (Plan AG): the plug's kind and where it is on this
/// network, or for Home Assistant its address and the power sensor to read, and what the plug powers. Off while
/// <see cref="Kind"/> is <see cref="PlugKind.None"/>. Read on the owner's own network only: nothing goes to a cloud, and
/// nothing is ever sent to a plug but a request for its status.
///
/// The secret travels one way, as the UPS server's password does (<see cref="NutSettings"/>): Home Assistant's access token,
/// or a Shelly's password. The App sends it in <see cref="Secret"/> only when the owner types one, an empty one to forget it,
/// and null to keep the one the service holds. The service keeps it encrypted apart from the settings, never logs it and
/// never sends it back: settings from the service carry null there, and <see cref="HasSecret"/> says whether it holds one.
/// The record's printed form leaves the secret out. Init-only properties with initialisers, so settings stored by an older
/// version take the default.
/// </summary>
public sealed partial record PlugSettings
{
    /// <summary>The longest secret taken: a Home Assistant long-lived token is about 180 characters.</summary>
    public const int MaxSecretLength = 512;

    public PlugKind Kind { get; init; } = PlugKind.None;

    /// <summary>A Shelly's or a Kasa plug's name or address on this network, a port after a colon if it isn't the usual one;
    /// for Home Assistant, its address, e.g. "http://homeassistant.local:8123". Blank for none.</summary>
    public string Address { get; init; } = "";

    /// <summary>Home Assistant's power sensor, e.g. "sensor.pc_plug_power"; blank for the other kinds.</summary>
    public string Entity { get; init; } = "";

    /// <summary>Home Assistant's energy sensor for the same plug, e.g. "sensor.pc_plug_energy"; optional, blank for none.</summary>
    public string EnergyEntity { get; init; } = "";

    /// <summary>What the plug is called where it was found, e.g. "Shelly Plus Plug S" or a Kasa plug's own name, for the status
    /// until the service has read it. Blank when nothing named it.</summary>
    public string Name { get; init; } = "";

    public PlugLoad Load { get; init; } = PlugLoad.ThisPc;

    /// <summary>A new secret from the App (empty to forget the one held), or null to keep it: Home Assistant's access token,
    /// or a Shelly's password. Never stored here and never sent by the service.</summary>
    public string? Secret { get; init; }

    /// <summary>Set by the service: it holds a secret for this plug.</summary>
    public bool HasSecret { get; init; }

    public static PlugSettings Off { get; } = new();

    /// <summary>A plug is chosen: a kind, its address and, for Home Assistant, its power sensor.</summary>
    public bool IsSetUp => Kind != PlugKind.None && (Address ?? "").Trim().Length > 0
                           && (Kind != PlugKind.HomeAssistant || (Entity ?? "").Trim().Length > 0);

    /// <summary>The same plug, read the same way: everything but the secret, which travels one way and is compared by whether
    /// one is held.</summary>
    public bool SamePlugAs(PlugSettings? other)
        => other is not null && Kind == other.Kind && Trimmed(Address) == Trimmed(other.Address) && Trimmed(Entity) == Trimmed(other.Entity)
           && Trimmed(EnergyEntity) == Trimmed(other.EnergyEntity);

    /// <summary>Null when every value is acceptable; otherwise the first problem, in words the App can show.</summary>
    public string? Validate()
    {
        if (Address is null || Entity is null || EnergyEntity is null || Name is null) return "The smart plug's settings are missing.";
        if (!Enum.IsDefined(Kind)) return "The smart plug's kind is not one PowerLedger knows.";
        if (!Enum.IsDefined(Load)) return "What the smart plug powers is not an answer PowerLedger knows.";
        if (Name.Length > 100 || Name.Any(char.IsControl)) return "The smart plug's name is at most 100 characters.";
        if (Secret is { } secret && (secret.Length > MaxSecretLength || secret.Any(char.IsControl)))
            return Kind == PlugKind.HomeAssistant
                ? "Paste Home Assistant's access token as it is, on one line."
                : "The smart plug's password is at most 512 characters, on one line.";
        var address = Address.Trim();
        switch (Kind)
        {
            case PlugKind.None:
                return null;
            case PlugKind.Shelly or PlugKind.Kasa:
                if (address.Length == 0) return "Choose a plug, or type its name or address on this network.";
                if (!HostName().IsMatch(address)) return "Type the plug as a name or an IP address on this network.";
                return null;
            default:
                if (address.Length == 0) return "Type Home Assistant's address, such as http://homeassistant.local:8123.";
                if (HomeAssistantUrl(address) is null) return "Type Home Assistant's address as http:// or https:// and its name or IP address, such as http://homeassistant.local:8123.";
                if (Entity.Trim().Length > 0 && !EntityId().IsMatch(Entity.Trim())) return "Choose one of Home Assistant's power sensors.";
                if (EnergyEntity.Trim().Length > 0 && !EntityId().IsMatch(EnergyEntity.Trim())) return "Choose one of Home Assistant's energy sensors, or none.";
                return null;
        }
    }

    /// <summary>Home Assistant's address as an absolute http or https address with nothing after the host and port but an
    /// optional path, or null when it isn't one. A user name, a query or a fragment is refused: nothing is sent anywhere but
    /// the address typed.</summary>
    public static Uri? HomeAssistantUrl(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || address.Trim().Length > 300) return null;
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.Host.Length == 0) return null;
        return uri;
    }

    /// <summary>The printed form, as a record prints itself but with the secret left out, so a settings object that reaches a
    /// log or an exception's message carries no token or password.</summary>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Kind = ").Append(Kind)
            .Append(", Address = ").Append(Address)
            .Append(", Entity = ").Append(Entity)
            .Append(", EnergyEntity = ").Append(EnergyEntity)
            .Append(", Name = ").Append(Name)
            .Append(", Load = ").Append(Load)
            .Append(", Secret = ").Append(Secret is null ? "null" : "(hidden)")
            .Append(", HasSecret = ").Append(HasSecret);
        return true;
    }

    private static string Trimmed(string? text) => (text ?? "").Trim();

    [GeneratedRegex(@"^[A-Za-z0-9._:\-\[\]%]{1,253}$")]
    private static partial Regex HostName();

    [GeneratedRegex(@"^[a-z0-9_]{1,64}\.[a-z0-9_]{1,190}$")]
    private static partial Regex EntityId();
}
