using System.Text.Json.Serialization;

namespace PowerLedger.Contracts;

/// <summary>Watts per part for one tick, as the power model split them. Mirrors Core's Components.</summary>
public sealed record ComponentWatts(
    double Cpu, double Gpu, double Display, double Ram, double Storage,
    double Board, double Extras, double Monitors, double PsuLoss, double Unattributed);

/// <summary>
/// One of the busiest apps in the service's last look at the processes (Plan AG): its processor and graphics power above
/// rest over the look, as the service gives each app the energy of the Apps page (Plan AE, AF). Local only, as the Apps page
/// is: it travels to the Apps on this PC and nowhere else.
/// </summary>
/// <param name="Key">The app's key in the Apps page's rows: its image path in lower case, "pkg:" and a Store package family,
/// or the name Windows lists it by.</param>
/// <param name="Name">What the App shows.</param>
/// <param name="Path">The image the App takes the icon from; null where there is none.</param>
/// <param name="Watts">Its power above rest over the look, at the pack, on the bands' own scale.</param>
/// <param name="Front">It held the window in front, in some session, at some point in the look.</param>
/// <param name="User">Who ran it, as the Apps page tags it (Core's AppUsers): 0 for the machine's own accounts. The App
/// shows a person their own apps and the machine's by name, never anyone else's.</param>
public sealed record LiveApp(string Key, string Name, string? Path, double Watts, bool Front, int User = 0);

/// <summary>One tick as the App sees it, pushed to every subscriber (spec §8).</summary>
/// <param name="Quality">How far to trust the total.</param>
/// <param name="CpuMeasured">The processor's watts came from its energy meter this tick, not the load model.</param>
/// <param name="GpuMeasured">Every discrete card's watts were reported this tick (0 W for a card Windows has switched off);
/// false means the load model worked out at least one card's, or there is no card.</param>
/// <param name="GpuScope">What a measured GPU figure covers; a chip or package reading has the rest of the card estimated.</param>
/// <param name="Total">Where the total came from. Both came later: a frame without them is from an older service.</param>
/// <param name="Apps">The busiest apps of a look at the processes the service took since the frame before (Plan AG), most
/// watts first, at most <see cref="MostLiveApps"/>; empty when a look found none working, or could not split by app. Null
/// on a tick with no look since the frame before, which the App takes as the last look's apps still standing, and from a
/// service that never sends them; an older App reads past it.</param>
public sealed record ReadingFrame(
    DateTimeOffset Timestamp, double DeltaSeconds, double TotalW, Quality Quality, ComponentWatts Components,
    bool CpuMeasured, bool GpuMeasured,
    bool OnBattery, bool DisplayOn, bool UserIdle, bool SessionLocked,
    double CpuLoad, double? GpuLoad, double? Brightness, bool Suspect,
    GpuPowerScope GpuScope = GpuPowerScope.Board, TotalSource Total = TotalSource.Model,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<LiveApp>? Apps = null) : PipeMessage
{
    /// <summary>The most apps a frame names (Plan AG).</summary>
    public const int MostLiveApps = 5;

    /// <summary>The display band: the internal panel plus the external monitors counted (spec §6).</summary>
    [JsonIgnore]
    public double DisplayBandW => Components.Display + Components.Monitors;

    /// <summary>The rest band: everything that is not CPU, GPU or display (spec §6).</summary>
    [JsonIgnore]
    public double RestBandW => TotalW - Components.Cpu - Components.Gpu - DisplayBandW;
}
