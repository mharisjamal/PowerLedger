using System.Security.Cryptography;
using System.Text;
using PowerLedger.Contracts;
using PowerLedger.Sensors.Plugs;
using PowerLedger.Storage;

namespace PowerLedger.Service;

/// <summary>
/// The secret for the owner's smart plug (Plan AG): Home Assistant's long-lived access token, or a Shelly's password. It is
/// kept encrypted with Windows' data protection for this machine, in the settings table under a key of its own, never in the
/// settings themselves, never logged and never sent back to the App, so it is in no feedback and nothing shared. A secret
/// arrives inside settings from the App and is taken out of them before they are stored or published (see
/// <see cref="PlugSettings.Secret"/>). It belongs to one plug: settings for a plug of another kind or at another address
/// forget it, so the token for one is never sent to another.
/// </summary>
internal sealed class PlugSecret(SettingsRepository settings)
{
    internal const string Key = "plug.secret";

    private static readonly byte[] Entropy = "PowerLedger.plug.secret.v1"u8.ToArray();

    /// <summary>
    /// The settings without the secret: a new one is kept, an empty one forgotten, and none sent keeps what is held for the
    /// same plug. The secret goes too when no plug is set up any more, or when <paramref name="current"/>, the plug in force
    /// until now, is another kind or at another address. What comes back says whether a secret is held.
    /// </summary>
    public ServiceSettings Take(ServiceSettings incoming, PlugSettings? current)
    {
        var plug = incoming.Plug ?? PlugSettings.Off;
        if (!plug.IsSetUp || plug.Secret is "") settings.Remove(Key);
        else if (plug.Secret is { } secret) settings.Set(Key, Protect(secret));
        else if (!SameOwner(plug, current)) settings.Remove(Key);
        var held = !string.IsNullOrEmpty(settings.Get(Key));
        return incoming with { Plug = plug with { Secret = null, HasSecret = held } };
    }

    /// <summary>The secret held, or null when there is none or it can't be decrypted on this machine, as when the database came
    /// from another PC.</summary>
    public string? Secret()
    {
        if (settings.Get(Key) is not { Length: > 0 } kept) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(kept), Entropy, DataProtectionScope.LocalMachine));
        }
        catch (Exception error) when (error is CryptographicException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Whether a secret held for <paramref name="current"/> is also <paramref name="plug"/>'s: the same kind at the same
    /// address. Another sensor on the same Home Assistant keeps its token.</summary>
    internal static bool SameOwner(PlugSettings plug, PlugSettings? current)
        => current is not null && plug.Kind == current.Kind
           && string.Equals((plug.Address ?? "").Trim(), (current.Address ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    private static string Protect(string secret)
        => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Entropy, DataProtectionScope.LocalMachine));
}

/// <summary>
/// The owner's smart plug as the sensor thread sees it: the plug settings the loop last put in force, made into what the plug
/// source reads. The same target is handed back for as long as the settings are the same object, so the source keeps its
/// connection; any settings applied since are new objects, which starts over, so a new secret is always used. Nothing is read
/// once this sensor set has been retired.
/// </summary>
internal sealed class PlugSwitch(StatusBoard board, Func<string?> secret, CancellationToken retired)
{
    private readonly object _gate = new();
    private PlugSettings? _seen;
    private PlugTarget? _target;

    public PlugTarget? Current()
    {
        if (retired.IsCancellationRequested) return null;
        var plug = board.Settings?.Plug;
        lock (_gate)
        {
            if (ReferenceEquals(plug, _seen)) return _target;
            _seen = plug;
            _target = PlugTarget.From(plug, plug is { HasSecret: true } ? secret : null);
            return _target;
        }
    }
}
