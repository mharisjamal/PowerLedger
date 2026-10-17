using Microsoft.Data.Sqlite;
using PowerLedger.Core;

namespace PowerLedger.Storage;

/// <summary>Windows' estimates against PowerLedger's own figures, over the rows that have one: the two sums in Wh and
/// how many apps they cover.</summary>
public readonly record struct WindowsAgreement(double WindowsWh, double LedgerWh, int Apps);

/// <summary>One app's Windows estimate over a range and PowerLedger's own figure for the same hours, in Wh.</summary>
public readonly record struct WindowsShare(double WindowsWh, double LedgerWh);

/// <summary>
/// The service's side of app_hours.windows_wh (Schema.V7, Plan AG): Windows' own Energy Estimation Engine figure for each
/// app and hour, laid over PowerLedger's rows (<see cref="WindowsEstimateSplit"/>). The hours are written whole, every row
/// of them given its estimate or none, so writing the same hours again after Windows folds its last hour replaces what was
/// there. Only rows the service no longer rewrites are written: an hour under way is rewritten whole every minute
/// (<see cref="AppHoursRepository.ReplaceHour"/>). Never shared, never synced, never in an export.
/// </summary>
public sealed class WindowsEstimateRepository(SqliteDatabase db)
{
    /// <summary>Every app row of the hours from <paramref name="from"/> up to <paramref name="to"/>, the special keys left
    /// out: their energy and running time, to lay Windows' estimates over.</summary>
    public List<LedgerHour> ReadRows(DateTimeOffset from, DateTimeOffset to)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT h.start_ms, h.user_id, a.key, h.cpu_wh + h.gpu_wh, h.run_s FROM app_hours h JOIN apps a ON a.id = h.app_id " +
                          "WHERE h.start_ms >= $from AND h.start_ms < $to AND a.key NOT LIKE '::%'";
        Rows.Add(cmd, "$from", Rows.Ms(from));
        Rows.Add(cmd, "$to", Rows.Ms(to));
        using var r = cmd.ExecuteReader();
        var rows = new List<LedgerHour>();
        while (r.Read()) rows.Add(new LedgerHour(Rows.Time(r.GetInt64(0)), r.GetInt32(1), r.GetString(2), r.GetDouble(3), r.GetDouble(4)));
        return rows;
    }

    /// <summary>Gives every row of the hours from <paramref name="from"/> up to <paramref name="to"/> its estimate in
    /// <paramref name="estimates"/>, or none, in one transaction; estimates outside those hours, and any that is no number or
    /// below nothing, are left out. Returns how many rows were given one.</summary>
    public int Write(DateTimeOffset from, DateTimeOffset to, IReadOnlyDictionary<HourKey, double> estimates)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        using (var clear = c.CreateCommand())
        {
            clear.CommandText = "UPDATE app_hours SET windows_wh = NULL WHERE start_ms >= $from AND start_ms < $to AND windows_wh IS NOT NULL";
            Rows.Add(clear, "$from", Rows.Ms(from));
            Rows.Add(clear, "$to", Rows.Ms(to));
            clear.ExecuteNonQuery();
        }

        using var set = c.CreateCommand();
        set.CommandText = "UPDATE app_hours SET windows_wh = $wh WHERE start_ms = $start AND user_id = $user AND app_id = (SELECT id FROM apps WHERE key = $key)";
        foreach (var n in new[] { "$wh", "$start", "$user", "$key" }) set.Parameters.Add(new SqliteParameter(n, null));
        var written = 0;
        foreach (var (row, wh) in estimates)
        {
            if (row.Start < from || row.Start >= to || !double.IsFinite(wh) || wh < 0) continue;
            set.Parameters[0].Value = wh;
            set.Parameters[1].Value = Rows.Ms(row.Start);
            set.Parameters[2].Value = row.User;
            set.Parameters[3].Value = row.Key;
            written += set.ExecuteNonQuery();
        }
        tx.Commit();
        return written;
    }

    /// <summary>
    /// The share of each hour from <paramref name="from"/> on, 0 to 1, that PowerLedger accounted for, by the hour's start:
    /// the time it read the PC, at the end of each hour or minute row as the report takes it, and the time it knows the PC
    /// slept, laid back from each wake as the report lays it. The hour under way counts up to <paramref name="now"/>, from
    /// its minute rows. An hour with no share here PowerLedger missed, as before it was installed.
    /// </summary>
    public Dictionary<DateTimeOffset, double> Watched(DateTimeOffset from, DateTimeOffset now)
    {
        using var c = db.Open();
        using var snapshot = c.BeginTransaction(deferred: true);
        var hours = AggregateRepository.ReadHours(c, from, now);
        var tailFrom = hours.Count > 0 ? hours[^1].Start + Hour : from;
        var minutes = tailFrom < now ? AggregateRepository.ReadMinutes(c, tailFrom, now) : [];
        var seconds = new Dictionary<DateTimeOffset, double>();
        foreach (var (row, length) in hours.Select(r => (r, Hour)).Concat(minutes.Select(r => (r, Minute))))
        {
            var end = row.Start + length;
            var on = TimeSpan.FromSeconds(Math.Clamp(double.IsFinite(row.OnSeconds) ? row.OnSeconds : 0, 0, length.TotalSeconds));
            Spread(seconds, end - on, end);
            if (double.IsFinite(row.GapSeconds) && row.GapSeconds > 0) Spread(seconds, end - on - TimeSpan.FromSeconds(row.GapSeconds), end - on);
        }
        var shares = new Dictionary<DateTimeOffset, double>();
        foreach (var (hour, accounted) in seconds)
        {
            var length = Math.Min(Hour.TotalSeconds, (now - hour).TotalSeconds);
            if (length > 0) shares[hour] = Math.Clamp(accounted / length, 0, 1);
        }
        return shares;
    }

    /// <summary>Adds the time from <paramref name="begin"/> to <paramref name="end"/> to each hour it falls in.</summary>
    private static void Spread(Dictionary<DateTimeOffset, double> seconds, DateTimeOffset begin, DateTimeOffset end)
    {
        for (var hour = Floor(begin); hour < end; hour += Hour)
        {
            var b = begin > hour ? begin : hour;
            var e = end < hour + Hour ? end : hour + Hour;
            if (e > b) seconds[hour] = seconds.GetValueOrDefault(hour) + (e - b).TotalSeconds;
        }
    }

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static DateTimeOffset Floor(DateTimeOffset t) => new(t.UtcTicks - (t.UtcTicks % Hour.Ticks), TimeSpan.Zero);

    /// <summary>Windows' estimates and PowerLedger's own figures over the rows of the hours from <paramref name="from"/> up
    /// to <paramref name="to"/> that have an estimate, and how many apps those are.</summary>
    public WindowsAgreement Agreement(DateTimeOffset from, DateTimeOffset to)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT TOTAL(windows_wh), TOTAL(cpu_wh + gpu_wh), COUNT(DISTINCT user_id || ':' || app_id) FROM app_hours " +
                          "WHERE start_ms >= $from AND start_ms < $to AND windows_wh IS NOT NULL";
        Rows.Add(cmd, "$from", Rows.Ms(from));
        Rows.Add(cmd, "$to", Rows.Ms(to));
        using var r = cmd.ExecuteReader();
        return r.Read() ? new WindowsAgreement(r.GetDouble(0), r.GetDouble(1), r.GetInt32(2)) : default;
    }
}

/// <summary>
/// The App's read of Windows' estimates (Plan AG), for the Apps page: each app's estimate over a range of whole hours and
/// PowerLedger's own figure for the hours that have one, so the two are always told for the same hours. Each person sees
/// their own apps' and the machine's; everyone else's are pooled under Other users, which shows none. A database the
/// service has not upgraded to version 7 yet has none. Nothing here is ever written, shared or synced.
/// </summary>
/// <param name="viewer">Whose apps are shown by name (<see cref="AppUsers"/>); the account the App runs as when left out.</param>
public sealed class WindowsEstimateQueries(SqliteDatabase db, int? viewer = null)
{
    private readonly int _viewer = viewer ?? CurrentUser();

    /// <summary>Each app's estimate and PowerLedger's figure for the same hours, by the app's key, over the hours that start
    /// from <paramref name="from"/> up to <paramref name="to"/>.</summary>
    public Dictionary<string, WindowsShare> Read(DateTimeOffset from, DateTimeOffset to)
    {
        var shares = new Dictionary<string, WindowsShare>(StringComparer.Ordinal);
        using var c = db.Open();
        if (!HasEstimates(c)) return shares;
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT a.key, TOTAL(h.windows_wh), TOTAL(h.cpu_wh + h.gpu_wh) FROM app_hours h JOIN apps a ON a.id = h.app_id " +
                          "WHERE h.start_ms >= $from AND h.start_ms < $to AND h.windows_wh IS NOT NULL AND h.user_id IN (0, $viewer) GROUP BY a.key";
        Rows.Add(cmd, "$from", Rows.Ms(from));
        Rows.Add(cmd, "$to", Rows.Ms(to));
        Rows.Add(cmd, "$viewer", _viewer);
        using var r = cmd.ExecuteReader();
        while (r.Read()) shares[r.GetString(0)] = new WindowsShare(r.GetDouble(1), r.GetDouble(2));
        return shares;
    }

    private static bool HasEstimates(SqliteConnection c)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('app_hours') WHERE name = 'windows_wh'";
        return Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    /// <summary>The account the App runs as; the machine's where there is none to ask.</summary>
    private static int CurrentUser()
    {
        if (!OperatingSystem.IsWindows()) return AppUsers.Machine;
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return AppUsers.Of(identity.User?.Value);
    }
}
