using PowerLedger.Contracts;
using PowerLedger.Core;

namespace PowerLedger.Sensors;

/// <summary>
/// One tick under construction. Each source fills only the fields it owns and leaves the rest alone,
/// so a source that fails contributes nothing instead of corrupting the tick.
/// </summary>
public sealed class SampleDraft
{
    private readonly List<GpuCardDraft> _gpus = [];

    public double? CpuPackageW { get; set; }
    public double? IGpuW { get; set; }
    public double CpuLoad { get; set; }
    /// <summary>Discharge watts, positive, whenever the machine's own battery is discharging: on battery, or on AC under a load
    /// the adapter can't carry. Null while charging, idle or unknown, and on a battery that reports relative units.</summary>
    public double? BatteryRateW { get; set; }

    /// <summary>Charge watts, positive, while the machine's own battery charges on AC; null otherwise. Never the PC's
    /// consumption (see <see cref="BatterySource"/>): it is only ever taken off a figure that holds it.</summary>
    public double? BatteryChargeW { get; set; }

    /// <summary>What a whole-platform energy rail measured (Snapdragon X's <c>system</c>), DC side, display included.</summary>
    public double? PlatformW { get; set; }

    /// <summary>True when <see cref="PlatformW"/> is what the adapter delivers, battery charge included, rather than the
    /// machine's own draw behind the charger (see <see cref="QualcommRails.SystemHoldsCharging"/>).</summary>
    public bool PlatformHoldsCharging { get; set; }

    public bool OnBattery { get; set; }
    public double? Brightness { get; set; }

    /// <summary>Assumed on until the display source says otherwise, so a missing source never invents a dark screen.</summary>
    public bool DisplayOn { get; set; } = true;

    public int MonitorCount { get; set; }

    /// <summary>True when Windows lists the built-in panel as showing nothing, as with a docked laptop's lid shut.</summary>
    public bool PanelInactive { get; set; }
    public double UserIdleSeconds { get; set; }
    public bool SessionLocked { get; set; }

    public double? UpsOutputW { get; set; }
    public UpsPowerSource UpsSource { get; set; }
    public string? UpsName { get; set; }
    public double? PsuOutputW { get; set; }

    /// <summary>What the supply says it draws from the wall, for the units that report that instead of their DC
    /// output. It is wall power already and is never divided by an efficiency.</summary>
    public double? PsuWallW { get; set; }

    public string? PsuName { get; set; }

    /// <summary>The machine's own input power, from a platform power meter or its management controller; wall power
    /// already. The first meter source to fill it wins.</summary>
    public double? SystemMeterW { get; set; }

    public SystemMeterKind SystemMeter { get; set; }

    public string? SystemMeterName { get; set; }

    /// <summary>What a smart plug the PC is plugged into measures at the wall (Plan AG): wall power already.</summary>
    public double? PlugW { get; set; }

    public string? PlugName { get; set; }

    /// <summary>What the plug powers, as the owner says.</summary>
    public PlugLoad PlugLoad { get; set; }

    /// <summary>The discrete graphics cards found so far this tick, in the order the sources added them.</summary>
    public IReadOnlyList<GpuCardDraft> Gpus => _gpus;

    /// <summary>True once any source has found a discrete card.</summary>
    public bool DGpuPresent => _gpus.Count > 0;

    /// <summary>The cards' watts together, only when every card measured its own (see <see cref="GpuCard.Totals"/>).</summary>
    public double? DGpuW => Totals.Watts;

    /// <summary>The busiest card's load.</summary>
    public double? DGpuLoad => Totals.Load;

    /// <summary>The least a measured card's watts cover.</summary>
    public GpuPowerScope DGpuScope => Totals.Scope;

    /// <summary>The busiest graphics' load over every engine, video included, a card's or the processor's own, for the idle
    /// test alone (see
    /// <see cref="Sample.DGpuBusyLoad"/>); Windows' load counters fill it.</summary>
    public double? DGpuBusyLoad { get; set; }

    /// <summary>Each process's time on the graphics engines, for the Apps page (see <see cref="Sample.Graphics"/>); Windows'
    /// load counters fill it.</summary>
    public GraphicsWork? Graphics { get; set; }

    private GpuTotals Totals => GpuCard.Totals(Cards());

    /// <summary>Adds a card a source has found. The card's own library adds it first; Windows' load counters then fill in
    /// what that library could not, and add each card no library reads.</summary>
    /// <param name="vendorId">The PCI vendor, e.g. 0x10DE for NVIDIA.</param>
    /// <param name="deviceId">The PCI device id, or 0 when the source doesn't know it.</param>
    public GpuCardDraft AddGpu(uint vendorId, uint deviceId = 0)
    {
        var card = new GpuCardDraft(vendorId, deviceId);
        _gpus.Add(card);
        return card;
    }

    /// <summary>Freezes the draft. Suspect is always false here; only the validator sets it.</summary>
    public Sample ToSample(DateTimeOffset timestamp, double deltaSeconds)
    {
        var cards = Cards();
        var totals = GpuCard.Totals(cards);
        return new(
            timestamp, deltaSeconds,
            CpuPackageW, IGpuW, CpuLoad,
            totals.Watts, totals.Load, totals.Present,
            BatteryRateW, OnBattery,
            Brightness, DisplayOn, MonitorCount,
            UserIdleSeconds, SessionLocked, Suspect: false,
            totals.Scope, UpsOutputW, UpsSource, UpsName, PsuOutputW, PsuName, PsuWallW,
            cards.Count > 0 ? cards : null, PlatformOwnDraw(),
            SystemMeterW, SystemMeter, SystemMeterName, PanelInactive, BatteryChargeW, DGpuBusyLoad: DGpuBusyLoad, Graphics: Graphics,
            PlugW: PlugW, PlugName: PlugName, PlugLoad: PlugLoad);
    }

    /// <summary>The platform rail as the machine's own draw. Charging the battery is never the PC's consumption, so a rail
    /// that holds the charge has the charge taken off it; where the charge rate is unknown the rail is taken as it is.</summary>
    private double? PlatformOwnDraw()
    {
        if (PlatformW is not { } platform || !PlatformHoldsCharging || OnBattery) return PlatformW;
        return BatteryChargeW is { } charge && double.IsFinite(charge) && charge > 0 ? Math.Max(0, platform - charge) : platform;
    }

    private List<GpuCard> Cards() => _gpus.ConvertAll(card => card.ToCard());
}

/// <summary>One discrete graphics card as this tick's sources found it. The PCI ids let a later source recognise a card an
/// earlier one already added, so no card is counted twice.</summary>
public sealed class GpuCardDraft
{
    internal GpuCardDraft(uint vendorId, uint deviceId)
    {
        VendorId = vendorId;
        DeviceId = deviceId;
    }

    /// <summary>The PCI vendor, e.g. 0x10DE for NVIDIA.</summary>
    public uint VendorId { get; }

    /// <summary>The PCI device id, or 0 when the source that added the card doesn't know it.</summary>
    public uint DeviceId { get; }

    /// <summary>The card's name, e.g. "Quadro 6000"; null until a source knows it.</summary>
    public string? Name { get; set; }

    /// <summary>What the card's own library measured; 0 for a card Windows has switched off; null when nothing measured it.</summary>
    public double? Watts { get; set; }

    /// <summary>0..1, or null when unknown.</summary>
    public double? Load { get; set; }

    /// <summary>What <see cref="Watts"/> covers.</summary>
    public GpuPowerScope Scope { get; set; } = GpuPowerScope.Board;

    /// <summary>True when <see cref="Watts"/> is the card's energy counter's gain over the tick (see <see cref="GpuCard.Exact"/>).</summary>
    public bool Exact { get; set; }

    /// <summary>The card's rating for working its watts out from its load; null until a source knows the card's name or memory.</summary>
    public GpuRating? Rating { get; set; }

    internal GpuCard ToCard() => new(Name ?? "", Watts, Load, Scope, Rating?.Watts, Exact);
}
