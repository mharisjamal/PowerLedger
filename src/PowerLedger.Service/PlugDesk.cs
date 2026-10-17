using PowerLedger.Contracts;
using PowerLedger.Sensors.Plugs;

namespace PowerLedger.Service;

/// <summary>The pipe's smart plug requests (Plan AG): finding plugs on this network, and reading one for the owner to see.</summary>
internal interface IPlugRequests
{
    Task<PipeMessage> FindAsync(FindPlugsRequest request, CancellationToken cancel);

    Task<PipeMessage> ReadAsync(ReadPlugRequest request, CancellationToken cancel);
}

/// <summary>What the desk needs of one plug, so tests can stand in for one.</summary>
internal interface IPlugReader
{
    Task<PlugReading> ReadAsync(CancellationToken cancel);

    Task<IReadOnlyList<PlugSensor>> HomeAssistantSensorsAsync(CancellationToken cancel);
}

/// <summary>
/// Answers the App's smart plug requests (Plan AG). Finding looks over the network, or at an address typed, and lists what
/// answered. Reading reads a plug once with the settings sent, so the owner sees its watts before and after choosing it, and
/// for Home Assistant without a sensor chosen lists its power and energy sensors. A secret typed is used for that read alone;
/// without one, the secret held is used only for the plug it belongs to (<see cref="PlugSecret.SameOwner"/>). Nothing is kept
/// and nothing is logged.
/// </summary>
internal sealed class PlugDesk(
    StatusBoard board, PlugSecret secret, Func<string?, CancellationToken, Task<IReadOnlyList<FoundPlug>>> find, Func<PlugTarget, IPlugReader> connect)
    : IPlugRequests
{
    /// <summary>How long one read for the owner may take: under the pipe's own limit, even for Home Assistant's two sensors.</summary>
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(4);

    /// <summary>The desk as the service runs it: the real network, each plug read with <see cref="ReadTimeout"/>.</summary>
    public static PlugDesk ForService(StatusBoard board, PlugSecret secret)
    {
        var finder = new PlugFinder();
        return new PlugDesk(board, secret, (address, cancel) => finder.FindAsync(address, PlugFinder.DefaultWindow, cancel),
            target => new Reader(new PlugConnection(target, timeout: ReadTimeout)));
    }

    public async Task<PipeMessage> FindAsync(FindPlugsRequest request, CancellationToken cancel)
    {
        try
        {
            var plugs = await find(string.IsNullOrWhiteSpace(request.Address) ? null : request.Address.Trim(), cancel).ConfigureAwait(false);
            if (plugs.Count > 0) return new FoundPlugsReply(request.Id, plugs);
            return new FoundPlugsReply(request.Id, [], string.IsNullOrWhiteSpace(request.Address)
                ? "No plug PowerLedger can read answered. Check it is on the same network as this PC, or type its address."
                : $"Nothing at {request.Address.Trim()} answered as a Shelly or a Kasa plug.");
        }
        catch (PlugException error)
        {
            return new FoundPlugsReply(request.Id, [], error.Message);
        }
    }

    public async Task<PipeMessage> ReadAsync(ReadPlugRequest request, CancellationToken cancel)
    {
        var plug = request.Plug;
        if (plug is null) return new PlugReply(request.Id, false, "The smart plug's settings are missing.");
        if (plug.Validate() is { } problem) return new PlugReply(request.Id, false, problem);
        if (plug.Kind == PlugKind.None || string.IsNullOrWhiteSpace(plug.Address)) return new PlugReply(request.Id, false, "Choose a plug first.");
        var current = board.Settings?.Plug;
        var key = plug.Secret switch
        {
            { Length: > 0 } typed => typed,
            "" => null,
            _ => current is { HasSecret: true } && PlugSecret.SameOwner(plug, current) ? secret.Secret() : null,
        };
        var target = new PlugTarget(plug.Kind, plug.Address.Trim(), Blank(plug.Entity), Blank(plug.EnergyEntity), plug.Load, Blank(plug.Name), () => key);
        var reader = connect(target);
        try
        {
            if (plug.Kind == PlugKind.HomeAssistant && target.Entity is null)
            {
                var sensors = await reader.HomeAssistantSensorsAsync(cancel).ConfigureAwait(false);
                return new PlugReply(request.Id, true, sensors.Count > 0 ? "" : "Home Assistant has no power sensors in watts.", Sensors: sensors);
            }
            var reading = await reader.ReadAsync(cancel).ConfigureAwait(false);
            return new PlugReply(request.Id, true, "", reading.Watts, reading.Name, EnergyWh: reading.EnergyWh);
        }
        catch (PlugException error)
        {
            return new PlugReply(request.Id, false, error.Message);
        }
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private sealed class Reader(PlugConnection connection) : IPlugReader
    {
        public Task<PlugReading> ReadAsync(CancellationToken cancel) => connection.ReadAsync(cancel);

        public Task<IReadOnlyList<PlugSensor>> HomeAssistantSensorsAsync(CancellationToken cancel) => connection.HomeAssistantSensorsAsync(cancel);
    }
}
