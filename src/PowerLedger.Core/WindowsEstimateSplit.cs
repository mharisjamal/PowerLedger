namespace PowerLedger.Core;

/// <summary>
/// One app's processor and graphics energy as Windows' own Energy Estimation Engine estimated it (Plan AG), over the stretch
/// Windows gathered it in, keyed as PowerLedger keys apps (<see cref="AppKeys"/>): the keys are tried in order, so a program
/// Windows names by its file can still be a Store package's in PowerLedger.
/// </summary>
/// <param name="User">Who ran it (<see cref="AppUsers"/>).</param>
/// <param name="Wh">The energy, in watt-hours.</param>
public readonly record struct WindowsEstimate(int User, IReadOnlyList<string> Keys, double Wh, DateTimeOffset From, DateTimeOffset To);

/// <summary>One app's row in one hour as PowerLedger stored it: its processor and graphics energy and how long it ran.</summary>
public readonly record struct LedgerHour(DateTimeOffset Start, int User, string Key, double Wh, double RunSeconds);

/// <summary>An app's row in one hour: the hour's start, who ran it and its key as the row has it.</summary>
public readonly record struct HourKey(DateTimeOffset Start, int User, string Key);

/// <summary>
/// Lays Windows' estimates over PowerLedger's app hours (Plan AG). Windows hands its figures over by the stretch it gathered
/// them in, about an hour that seldom starts on the hour, and the first after a sleep spans the sleep. So each estimate is
/// shared among the hours its stretch covers by what PowerLedger saw the same app use in the part of each it covers, an
/// app's hour being taken as even throughout: by its energy, else by how long it ran, else evenly. An estimate for an app
/// PowerLedger has no row of in its stretch is left out, since there is no row to show it on. Windows also gathers while
/// PowerLedger is not watching, as before it was installed: an estimate whose stretch PowerLedger missed more than
/// <see cref="MostMissed"/> of is left out, and the app's hours its stretch covers get no estimate at all, so Windows' figure
/// is never told against a PowerLedger figure for less of the time.
/// </summary>
public static class WindowsEstimateSplit
{
    /// <summary>The most of an estimate's stretch PowerLedger may have missed for the estimate to be laid down.</summary>
    public static readonly TimeSpan MostMissed = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    /// <param name="watched">The share of each hour, 0 to 1, PowerLedger accounted for, reading the PC or knowing it
    /// asleep, by the hour's start; an hour it has none for it missed. Null to lay every estimate down.</param>
    public static Dictionary<HourKey, double> Of(
        IEnumerable<WindowsEstimate> estimates, IReadOnlyList<LedgerHour> rows, IReadOnlyDictionary<DateTimeOffset, double>? watched = null)
    {
        var byApp = new Dictionary<(int User, string Key), List<LedgerHour>>(new AppComparer());
        foreach (var row in rows)
        {
            if (!byApp.TryGetValue((row.User, row.Key), out var list)) byApp[(row.User, row.Key)] = list = [];
            list.Add(row);
        }

        var split = new Dictionary<HourKey, double>();
        var left = new HashSet<HourKey>();
        List<(LedgerHour Row, double Overlap)> covered = [];
        foreach (var estimate in estimates)
        {
            if (!double.IsFinite(estimate.Wh) || estimate.Wh <= 0 || estimate.To <= estimate.From) continue;
            foreach (var key in estimate.Keys)
            {
                if (!byApp.TryGetValue((estimate.User, key), out var hours)) continue;
                covered.Clear();
                foreach (var row in hours)
                {
                    var overlap = Overlap(row.Start, estimate.From, estimate.To);
                    if (overlap > 0) covered.Add((row, overlap));
                }
                if (covered.Count == 0) continue;
                if (watched is not null && Missed(estimate, watched) > MostMissed)
                {
                    foreach (var (row, _) in covered) left.Add(new HourKey(row.Start, row.User, row.Key));
                }
                else
                {
                    Lay(estimate.Wh, covered, split);
                }
                break;
            }
        }
        foreach (var hour in left) split.Remove(hour);
        return split;
    }

    /// <summary>How much of the estimate's stretch PowerLedger missed: of each hour it covers, the part PowerLedger did
    /// not account for, taken as even through the hour.</summary>
    private static TimeSpan Missed(WindowsEstimate estimate, IReadOnlyDictionary<DateTimeOffset, double> watched)
    {
        var missed = TimeSpan.Zero;
        for (var hour = Floor(estimate.From); hour < estimate.To; hour += Hour)
        {
            var share = watched.TryGetValue(hour, out var seen) && double.IsFinite(seen) ? Math.Clamp(seen, 0, 1) : 0;
            missed += Hour * (Overlap(hour, estimate.From, estimate.To) * (1 - share));
        }
        return missed;
    }

    private static DateTimeOffset Floor(DateTimeOffset t) => new(t.UtcTicks - (t.UtcTicks % Hour.Ticks), TimeSpan.Zero);

    /// <summary>Shares <paramref name="wh"/> among the hours covered: by the app's energy in the part of each, else by
    /// its running time there, else by the part of each covered.</summary>
    private static void Lay(double wh, List<(LedgerHour Row, double Overlap)> covered, Dictionary<HourKey, double> split)
    {
        Func<LedgerHour, double>[] measures = [row => Positive(row.Wh), row => Positive(row.RunSeconds), _ => 1];
        foreach (var measure in measures)
        {
            var total = covered.Sum(c => c.Overlap * measure(c.Row));
            if (total <= 0) continue;
            foreach (var (row, overlap) in covered)
            {
                var share = wh * overlap * measure(row) / total;
                if (share <= 0) continue;
                var key = new HourKey(row.Start, row.User, row.Key);
                split[key] = split.GetValueOrDefault(key) + share;
            }
            return;
        }
    }

    /// <summary>The part of the hour starting at <paramref name="start"/> that lies between the two times, 0 to 1.</summary>
    private static double Overlap(DateTimeOffset start, DateTimeOffset from, DateTimeOffset to)
    {
        var begin = start > from ? start : from;
        var end = start + Hour < to ? start + Hour : to;
        return end > begin ? (end - begin) / Hour : 0;
    }

    private static double Positive(double x) => double.IsFinite(x) && x > 0 ? x : 0;

    /// <summary>Keys match whatever their case: a path is kept in lower case, and a package's family as Windows wrote it.</summary>
    private sealed class AppComparer : IEqualityComparer<(int User, string Key)>
    {
        public bool Equals((int User, string Key) a, (int User, string Key) b) => a.User == b.User && string.Equals(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((int User, string Key) app) => HashCode.Combine(app.User, StringComparer.OrdinalIgnoreCase.GetHashCode(app.Key));
    }
}
