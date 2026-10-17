using Microsoft.Extensions.Time.Testing;
using PowerLedger.Contracts;
using PowerLedger.Core;
using PowerLedger.Sensors;
using PowerLedger.Storage;
using Shouldly;

namespace PowerLedger.Service.Tests;

/// <summary>
/// Plan AG: Windows' own estimate of each app's energy, read from SRUM once an hour, laid over PowerLedger's app hours and
/// kept beside them, and how far the two agree said on the status screen.
/// </summary>
public class WindowsEstimatesWorkerTests
{
    // 11:20 UTC: the hours before ten are settled, Windows having folded them; ten o'clock it may not have folded yet, and
    // eleven is under way.
    private static readonly DateTimeOffset Now = new(2026, 10, 17, 11, 20, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Ten = new(2026, 10, 17, 10, 0, 0, TimeSpan.Zero);
    private const string Me = "S-1-5-21-406668630-4069922469-1198050392-1001";
    private const string ChromeDevice = @"\Device\HarddiskVolume3\Program Files\Google\Chrome\Application\chrome.exe";
    private static readonly string Chrome = AppKeys.ForPath(@"C:\Program Files\Google\Chrome\Application\chrome.exe");
    private static readonly string Claude = AppKeys.Package("Claude_pzs8sxrjxfjjc");
    private static readonly int User = AppUsers.Of(Me);

    private static EstimateApps Apps() => new(new DevicePaths(new Dictionary<string, string> { [@"\Device\HarddiskVolume3"] = "C:" }), @"c:\windows\");

    private static EstimateRecord Record(DateTimeOffset end, double wh, string app = ChromeDevice, int kind = 0, double minutes = 60)
        => new(end, TimeSpan.FromMinutes(minutes), kind, app, Me, (ulong)Math.Round(wh * 3_600_000), 0);

    /// <summary>An hour of the apps' rows, PowerLedger reading the PC all through it (from <paramref name="seenFrom"/> on,
    /// minutes into the hour, when given).</summary>
    private static void Hour(TestDatabase t, DateTimeOffset hour, params (string Key, double Wh)[] apps) => Hour(t, hour, 0, apps);

    private static void Hour(TestDatabase t, DateTimeOffset hour, int seenFrom, params (string Key, double Wh)[] apps)
    {
        new AppHoursRepository(t.Db).ReplaceHour(hour, [.. apps.Select(a => new AppHourRow(a.Key, a.Key, null, a.Wh, 0, 3600, 0, User))]);
        var aggregates = new AggregateRepository(t.Db);
        if (hour.AddHours(1) <= Now)
        {
            aggregates.UpsertHour(Aggregate.Empty(hour) with { OnSeconds = 3600 - (seenFrom * 60), SampleCount = 1 });
            return;
        }
        for (var minute = hour.AddMinutes(seenFrom); minute < Now; minute = minute.AddMinutes(1)) aggregates.UpsertMinute(Aggregate.Empty(minute) with { OnSeconds = 60, SampleCount = 1 });
    }

    private static (WindowsEstimatesWorker Worker, StatusBoard Board) Worker(TestDatabase t, IWindowsEstimates windows)
    {
        var board = new StatusBoard();
        board.Publish(new ServiceStatus("1", Now, 1, [], 0, 0, new CalibrationStatus(0, 1, 0, 1), "", 0, null, null, null));
        return (new WindowsEstimatesWorker(windows, Apps, t.Db, board, new FakeTimeProvider(Now), new RecordingLogger<WindowsEstimatesWorker>()), board);
    }

    private static SourceStatus Line(StatusBoard board) => board.Status!.Sources.Single(s => s.Name == WindowsEstimatesWorker.SourceName);

    [Fact]
    public void A_run_lays_the_estimates_over_the_settled_hours_and_leaves_the_later_ones_alone()
    {
        using var t = new TestDatabase();
        Hour(t, Ten.AddHours(-2), (Chrome, 2), (Claude, 1));
        Hour(t, Ten.AddHours(-1), (Chrome, 2), (Claude, 1));
        Hour(t, Ten, (Chrome, 2));
        Hour(t, Ten.AddHours(1), (Chrome, 2));
        var windows = new FakeEstimates(
            Record(Ten.AddHours(-1).AddMinutes(15), 1.2),                                  // 8:15 to 9:15: by Chrome's own use, 0.9 then 0.3
            Record(Ten.AddMinutes(15), 0.8),                                               // 9:15 to 10:15: 0.6 in nine o'clock, the rest at ten
            Record(Ten.AddHours(-1), 0.5, "Claude_2.42304.0.0_x64__pzs8sxrjxfjjc", kind: 2));
        var (worker, board) = Worker(t, windows);

        worker.RunOnce();

        Near(Estimates(t), new Dictionary<(DateTimeOffset, string), double?>
        {
            [(Ten.AddHours(-2), Chrome)] = 0.9, [(Ten.AddHours(-2), Claude)] = 0.5,
            [(Ten.AddHours(-1), Chrome)] = 0.9, [(Ten.AddHours(-1), Claude)] = null,
            [(Ten, Chrome)] = null, [(Ten.AddHours(1), Chrome)] = null,
        });
        windows.Asked.ShouldBe([(Ten - WindowsEstimatesWorker.Reach, Now)]);
        // 2.3 Wh of Windows' against 5 of PowerLedger's for the same rows: 54% below.
        Line(board).ShouldBe(new SourceStatus(WindowsEstimatesWorker.SourceName, true,
            "Windows' own estimate is 54% below PowerLedger's for the same apps over the last 7 days (2 apps).", 0, null));
    }

    /// <summary>The first hours after PowerLedger is installed: Windows' stretches reach back before it began, so they are
    /// left out with the hours they cover rather than piled onto the few minutes PowerLedger saw.</summary>
    [Fact]
    public void Estimates_from_before_PowerLedger_began_are_left_out()
    {
        using var t = new TestDatabase();
        Hour(t, Ten.AddHours(-1), seenFrom: 50, (Chrome, 0.1));                              // began at 9:50
        Hour(t, Ten, (Chrome, 2));
        var (worker, _) = Worker(t, new FakeEstimates(Record(Ten.AddHours(-1).AddMinutes(15), 4), Record(Ten.AddMinutes(15), 3)));

        worker.RunOnce();

        Estimates(t).Values.ShouldAllBe(wh => wh == null);
    }

    [Fact]
    public void The_estimates_close_to_PowerLedgers_read_as_within_and_ones_above_as_above()
    {
        WindowsEstimatesWorker.Agreement(new WindowsAgreement(10.3, 10, 4))
            .ShouldBe("Windows' own estimate is within 3% of PowerLedger's for the same apps over the last 7 days (4 apps).");
        WindowsEstimatesWorker.Agreement(new WindowsAgreement(15, 10, 1))
            .ShouldBe("Windows' own estimate is 50% above PowerLedger's for the same apps over the last 7 days (1 app).");
        WindowsEstimatesWorker.Agreement(new WindowsAgreement(0, 0, 0))
            .ShouldBe("Windows' estimates are read; they are compared with PowerLedger's once an hour of them has settled.");
    }

    [Fact]
    public void A_read_that_fails_leaves_what_was_kept_and_says_why()
    {
        using var t = new TestDatabase();
        Hour(t, Ten.AddHours(-1), (Chrome, 2));
        new WindowsEstimateRepository(t.Db).Write(Ten.AddHours(-1), Ten, new Dictionary<HourKey, double> { [new(Ten.AddHours(-1), User, Chrome)] = 1 });
        var (worker, board) = Worker(t, new FakeEstimates("Windows did not answer within a minute."));

        worker.RunOnce();

        Estimates(t)[(Ten.AddHours(-1), Chrome)].ShouldBe(1);
        Line(board).ShouldBe(new SourceStatus(WindowsEstimatesWorker.SourceName, true, "Windows did not answer within a minute.", 0, null));
    }

    /// <summary>A Windows without the call, or one it was never checked on, is no passing problem: not on this machine.</summary>
    [Fact]
    public void A_windows_without_estimates_to_read_says_they_are_not_on_this_machine()
    {
        using var t = new TestDatabase();
        var (worker, board) = Worker(t, new FakeEstimates(EstimateRead.Failed("Windows' estimates are read on 64-bit Windows 11 24H2 and later.", lasting: true)));

        worker.RunOnce();

        Line(board).ShouldBe(new SourceStatus(WindowsEstimatesWorker.SourceName, false, "Windows' estimates are read on 64-bit Windows 11 24H2 and later.", 0, null));
    }

    /// <summary>A desktop, where E3 may keep nothing: said so, and nothing kept is cleared.</summary>
    [Fact]
    public void A_pc_where_Windows_keeps_no_estimates_says_so()
    {
        using var t = new TestDatabase();
        Hour(t, Ten.AddHours(-1), (Chrome, 2));
        var (worker, board) = Worker(t, new FakeEstimates());

        worker.RunOnce();

        Line(board).ShouldBe(new SourceStatus(WindowsEstimatesWorker.SourceName, false, "Windows keeps no estimates by app on this PC.", 0, null));
    }

    /// <summary>The worker waits a few minutes after the service starts, then reads once an hour from the start.</summary>
    [Fact]
    public async Task It_reads_a_few_minutes_after_start_and_then_every_hour()
    {
        using var t = new TestDatabase();
        var clock = new FakeTimeProvider(Now);
        var windows = new FakeEstimates();
        var board = new StatusBoard();
        using var worker = new WindowsEstimatesWorker(windows, Apps, t.Db, board, clock, new RecordingLogger<WindowsEstimatesWorker>());

        await worker.StartAsync(CancellationToken.None);
        clock.Advance(WindowsEstimatesWorker.FirstAfter - TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        windows.Asked.ShouldBeEmpty();
        clock.Advance(TimeSpan.FromSeconds(1));
        await WaitFor.True(() => windows.Asked.Count == 1);
        clock.Advance(WindowsEstimatesWorker.Every - WindowsEstimatesWorker.FirstAfter);
        await WaitFor.True(() => windows.Asked.Count == 2);
        await worker.StopAsync(CancellationToken.None);
    }

    private static Dictionary<(DateTimeOffset, string), double?> Estimates(TestDatabase t)
    {
        using var c = t.Db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT h.start_ms, a.key, h.windows_wh FROM app_hours h JOIN apps a ON a.id = h.app_id";
        using var r = cmd.ExecuteReader();
        var all = new Dictionary<(DateTimeOffset, string), double?>();
        while (r.Read()) all[(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)), r.GetString(1))] = r.IsDBNull(2) ? null : r.GetDouble(2);
        return all;
    }

    private sealed class FakeEstimates : IWindowsEstimates
    {
        private readonly EstimateRead _read;

        public FakeEstimates(params EstimateRecord[] records) => _read = new EstimateRead(records, EstimateScope.Everyone, null);

        public FakeEstimates(string problem) => _read = EstimateRead.Failed(problem);

        public FakeEstimates(EstimateRead read) => _read = read;

        public List<(DateTimeOffset From, DateTimeOffset To)> Asked { get; } = [];

        public EstimateRead Read(DateTimeOffset from, DateTimeOffset to)
        {
            lock (Asked) Asked.Add((from, to));
            return _read;
        }
    }

    /// <summary>The same rows with the same figures, to the nearest millionth.</summary>
    private static void Near(Dictionary<(DateTimeOffset, string), double?> actual, Dictionary<(DateTimeOffset, string), double?> expected)
    {
        actual.Keys.ShouldBe(expected.Keys, ignoreOrder: true);
        foreach (var (row, wh) in expected)
        {
            if (wh is null) actual[row].ShouldBeNull();
            else actual[row].ShouldNotBeNull().ShouldBe(wh.Value, 1e-6);
        }
    }
}
