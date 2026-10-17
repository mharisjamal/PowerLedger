using System.Globalization;

namespace PowerLedger.App;

/// <summary>
/// Aero's banner's Switch back (Aero look design §1): it goes to the look the move to Aero left (<see
/// cref="UiPreferences.LookBeforeAero"/>), Midnight when it left none, chosen through <see cref="SettingsViewModel.Look"/>
/// so it is saved. Settings' Look row chooses any look.
/// </summary>
internal static class AeroLooks
{
    /// <summary>Where Switch back goes: the look before Aero, Midnight when there was none (or it was Aero already).</summary>
    public static Look SwitchBackTo(Look? before) => before is Look.Classic or Look.Midnight ? before.Value : Look.Midnight;
}

/// <summary>
/// The top bar's bell (Aero look design §1): PCs waiting for approval, and today's unusual hours from Insights, three
/// at the most, newest first (§4), each worded for the menu.
/// </summary>
internal static class Bell
{
    /// <summary>"2:00 PM, 3.5 times the usual".</summary>
    public static string Line(UsageAnomaly alert, TimeZoneInfo zone, CultureInfo culture)
        => $"{TimeZoneInfo.ConvertTime(alert.Hour, zone).ToString(culture.DateTimeFormat.ShortTimePattern, culture)}, "
            + $"{Math.Round(alert.Times, 1).ToString("0.#", culture)} times the usual";

    /// <summary>The hour's energy, at the right of its line: "0.420 kWh".</summary>
    public static string Figure(UsageAnomaly alert, CultureInfo culture) => Format.Kwh(alert.Kwh, culture) + " kWh";

    /// <summary>The approvals line: nothing waiting, or how many PCs wait to join.</summary>
    public static string Approvals(int waiting) => waiting switch
    {
        <= 0 => "Nothing is waiting for you.",
        1 => "1 PC is waiting to join",
        _ => $"{waiting.ToString(CultureInfo.CurrentCulture)} PCs are waiting to join",
    };

    /// <summary>Whether the bell shows its dot: something waits in it.</summary>
    public static bool HasNews(int approvals, int alerts) => approvals > 0 || alerts > 0;
}

/// <summary>One of the sidebar's "Your PCs": its initials, its name, and its figure (its watts, or Offline), and its share
/// of the household's month and that energy ("34.2 kWh"), for This month's split; <see cref="Detail"/> says what the figure
/// is, for its tooltip and a screen reader.</summary>
internal sealed record PcRow(string Initials, string Name, string Figure, bool IsThisPc, double Share, string Energy, string Detail = "")
{
    /// <summary>The row's tooltip: its name, which a narrow sidebar's row doesn't show, and what its figure is.</summary>
    public string Tip => Detail.Length == 0 ? Name : $"{Name}: {Detail}";
}

/// <summary>
/// The sidebar's "Your PCs" and the household button (Aero look design §1), from <see cref="HouseholdViewModel.Members"/>
/// and the live reading. As the mockup's (This PC 146 W, Study PC 61 W) each PC shows its watts (Plan AG): this PC first
/// with its watts now; another PC with what it drew on average while awake over its newest hour, as the household's rows
/// come by the hour, or Offline when it has none lately (<see cref="HouseholdViewModel.RecentFor"/>). A PC that has left is
/// left out. Without a household, this PC alone.
/// </summary>
internal static class YourPcs
{
    /// <summary>Another PC's figure while it has no recent hour.</summary>
    public const string Offline = "Offline";

    public static IReadOnlyList<PcRow> Rows(IReadOnlyList<HouseholdMemberDisplay> members, double wattsNow, CultureInfo culture)
    {
        var live = double.IsFinite(wattsNow) ? Format.WholeWatts(wattsNow, culture) + " W" : Format.NoReading;
        var detail = double.IsFinite(wattsNow) ? live + " now" : Format.NoReading;
        var current = members.Where(m => !m.IsLeft).ToList();
        if (current.FirstOrDefault(m => m.IsThisPc) is not { } me)
            return [new PcRow(Initials.Letters(Environment.MachineName), "This PC", live, true, 1, Format.Missing, detail), .. Others(current, culture)];
        return [new PcRow(Initials.Letters(me.Name), "This PC", live, true, me.Share, me.Energy + " kWh", detail), .. Others(current, culture)];
    }

    private static IEnumerable<PcRow> Others(IEnumerable<HouseholdMemberDisplay> members, CultureInfo culture)
        => members.Where(m => !m.IsThisPc).Select(m =>
        {
            var watts = m.RecentWatts is { } w ? Format.WholeWatts(w, culture) + " W" : null;
            var detail = watts is null ? (m.Status.Length > 0 ? $"{Offline}, {m.Status}" : Offline) : watts + " on average over its last hour";
            return new PcRow(Initials.Letters(m.Name), m.Name, watts ?? Offline, false, m.Share, m.Energy + " kWh", detail);
        });

    /// <summary>The household button's second line, the mockup's "2 PCs".</summary>
    public static string Summary(int pcs) => pcs > 1 ? $"{pcs.ToString(CultureInfo.CurrentCulture)} PCs" : "1 PC";
}
