using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PowerLedger.Contracts;
using PowerLedger.Core;
using PowerLedger.Sensors;
using PowerLedger.Storage;

namespace PowerLedger.Service;

/// <summary>
/// Windows' own estimate of each app's energy beside PowerLedger's (Plan AG, research 2.1 and 9). Once an hour, from a few
/// minutes after start, it reads the Energy Estimation Engine's records from SRUM (<see cref="IWindowsEstimates"/>), keys
/// them as PowerLedger keys its apps (<see cref="EstimateApps"/>), lays their processor and graphics energy over PowerLedger's
/// own app hours (<see cref="WindowsEstimateSplit"/>) and keeps it in app_hours.windows_wh for the Apps page. Each run
/// writes the settled hours of the last day whole, from what Windows holds now, since Windows folds its last hour's minutes
/// into one record and a later run sees the fold: so nothing is ever counted twice. The hour under way, which the service
/// rewrites every minute, is left alone. The status screen says how far the two agree over the last week, for the same
/// apps and hours. It runs on its own thread, never the loop's; nothing it reads is ever shared or sent.
/// </summary>
internal sealed class WindowsEstimatesWorker(
    IWindowsEstimates windows, Func<EstimateApps> apps, SqliteDatabase database, StatusBoard board, TimeProvider clock,
    ILogger<WindowsEstimatesWorker> log) : BackgroundService
{
    /// <summary>The status line's name, which the App names "Windows' own estimates".</summary>
    public const string SourceName = "windows-estimates";

    /// <summary>How long after start the first read waits, so it never competes with the service starting.</summary>
    public static readonly TimeSpan FirstAfter = TimeSpan.FromMinutes(5);

    /// <summary>How often Windows is read: it keeps a record about once an hour.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    /// <summary>How far back each run writes, settled hours whole.</summary>
    public static readonly TimeSpan Reach = TimeSpan.FromHours(26);

    /// <summary>How long after its end an hour is settled: Windows folds its minutes into a record about once an hour, so an
    /// hour that ended an hour and a quarter ago is in one, for every app; and the service writes an hour a last time a
    /// minute or so after it ends.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(75);

    /// <summary>The longest stretch one record is taken to cover, however long Windows says: the first after a long sleep.</summary>
    public static readonly TimeSpan LongestStretch = TimeSpan.FromHours(48);

    /// <summary>How far back the status compares.</summary>
    public static readonly TimeSpan Compared = TimeSpan.FromDays(7);

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private const double MillijoulesPerWh = 3_600_000;

    private readonly WindowsEstimateRepository _repository = new(database);
    private PeriodicTimer? _timer;
    private DateTimeOffset _firstAt;
    private string? _lastProblem;

    /// <summary>Starts the clock on the first read and the hours after it now, as the service starts: the host runs
    /// <see cref="ExecuteAsync"/> on a thread of its own, a moment later.</summary>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _firstAt = clock.GetUtcNow() + FirstAfter;
        _timer ??= new PeriodicTimer(Every, clock);
        return base.StartAsync(cancellationToken);
    }

    public override void Dispose()
    {
        _timer?.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            var wait = _firstAt - clock.GetUtcNow();
            if (wait > TimeSpan.Zero) await Task.Delay(wait, clock, stop).ConfigureAwait(false);
            RunSafely();
            while (_timer is { } timer && await timer.WaitForNextTickAsync(stop).ConfigureAwait(false)) RunSafely();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
    }

    private void RunSafely()
    {
        try
        {
            RunOnce();
        }
        catch (Exception error)
        {
            log.LogWarning(error, "Windows' own estimates could not be kept this hour");
        }
    }

    /// <summary>One run: reads Windows' records for the last day, lays them over the settled hours and writes those hours
    /// whole, then says how far the two agree.</summary>
    internal void RunOnce()
    {
        var now = clock.GetUtcNow();
        var settled = Floor(now - Settle);
        var from = settled - Reach;
        var read = windows.Read(from, now);
        if (read.Problem is { } problem)
        {
            Say(!read.Lasting, problem);                       // a passing problem is a note, a lasting one "not on this machine"
            if (problem != _lastProblem) log.LogInformation("Windows' own estimates were not read: {Problem}", problem);
            _lastProblem = problem;
            return;
        }
        _lastProblem = null;
        if (read.Records.Count == 0)
        {
            Say(false, "Windows keeps no estimates by app on this PC.");
            return;
        }

        var keys = apps();
        List<WindowsEstimate> estimates = [];
        foreach (var record in read.Records)
        {
            var wh = (record.CpuMj + record.GpuMj) / MillijoulesPerWh;
            if (wh <= 0 || keys.Of(record) is not { } app) continue;
            var stretch = record.Length < Hour ? Hour : record.Length > LongestStretch ? LongestStretch : record.Length;
            estimates.Add(new WindowsEstimate(app.User, app.Keys, wh, record.End - stretch, record.End));
        }
        var earliest = estimates.Count > 0 ? Floor(estimates.Min(e => e.From)) : from;
        if (earliest > from) earliest = from;
        var rows = _repository.ReadRows(earliest, now);
        // What Windows gathered while PowerLedger was not watching, as before it was installed, is never told against it.
        var written = _repository.Write(from, settled, WindowsEstimateSplit.Of(estimates, rows, _repository.Watched(earliest, now)));
        Say(true, Agreement(_repository.Agreement(now - Compared, now)));
        log.LogDebug("Windows' own estimates: {Records} records, {Rows} app hours given one", read.Records.Count, written);
    }

    /// <summary>The status line: how far Windows' estimates are from PowerLedger's for the same apps and hours.</summary>
    internal static string Agreement(WindowsAgreement agreement)
    {
        if (agreement.Apps == 0 || agreement.LedgerWh <= 0)
            return "Windows' estimates are read; they are compared with PowerLedger's once an hour of them has settled.";
        var ratio = agreement.WindowsWh / agreement.LedgerWh;
        var percent = Math.Round(Math.Abs(ratio - 1) * 100).ToString("0", CultureInfo.InvariantCulture);
        var how = Math.Abs(ratio - 1) <= 0.05 ? $"within {percent}% of" : ratio < 1 ? $"{percent}% below" : $"{percent}% above";
        var count = agreement.Apps == 1 ? "1 app" : $"{agreement.Apps.ToString(CultureInfo.InvariantCulture)} apps";
        return $"Windows' own estimate is {how} PowerLedger's for the same apps over the last 7 days ({count}).";
    }

    private void Say(bool supported, string text) => board.PublishLine(new SourceStatus(SourceName, supported, text, 0, null));

    private static DateTimeOffset Floor(DateTimeOffset t) => new(t.UtcTicks - (t.UtcTicks % Hour.Ticks), TimeSpan.Zero);
}
