using PowerLedger.Core;
using PowerLedger.Sensors;
using PowerLedger.Storage;

namespace PowerLedger.Service;

/// <summary>
/// The energy each app used, hour by hour (Plan AE, research §9), worked out inside the loop's own tick on the sensor
/// thread, with no timer of its own. A look at every process (<see cref="IProcessSource.Read"/>) gives what each did since
/// the last look, and the ticks' processor and graphics energy over that time, exactly as the integrator booked it into
/// the minute and hour rows, is split among the apps (<see cref="AppSplit"/>): the parts' resting draw to idle, tick by
/// tick; drivers to Windows, busy time no running process explains to closed programs, the rest by each process's cycles;
/// the graphics by each process's time on their engines, as the sensors read the GPU engine counters, under their watchdog
/// (review item 1). So an hour's apps add up to its hour row's processor and graphics energy, gaps left out the same way.
/// A look walks every thread on the machine, about 2 ms of the processor's time at 300 processes, so it is taken at most
/// every <see cref="LookEvery"/>: every tick at the loop's unwatched pace, and every fifth while someone watches. The ticks in
/// between are pooled and split by the look that ends them, over the same time; a gap, a write and a stop take a look at
/// once. Apps are keyed by image path, Store package or one of the special keys (<see cref="AppKeys"/>), and tagged by the
/// account that runs them (<see cref="AppUsers"/>), which the App reads to pool other people's: Windows' own processes and
/// the kernel's are one app, the machine's, and a process is opened for its image and account once, when it is new. The
/// hour in memory is written whole with each minute's readings, and an hour an earlier run wrote carries on from its rows.
/// An app's name is read from its image off the loop's thread (<see cref="AppNames"/>), so a slow disk never holds a tick.
/// Each look that splits a pool also names its busiest apps by their power above rest over it, for the live frame (Plan AG,
/// <see cref="TakeLive"/>). Never shared, never synced. Single-threaded: the loop's thread.
/// </summary>
/// <param name="lookEvery">How long the ticks pool at most before a look; <see cref="LookEvery"/> when left out, nought for
/// a look every tick.</param>
/// <param name="names">Where the apps' names come from; read on a thread of their own when left out.</param>
internal sealed class AppWatch(
    IProcessSource processes, AppHoursRepository repository, Action<List<uint>>? foreground = null, TimeSpan? lookEvery = null, AppNames? names = null)
    : IDisposable
{
    /// <summary>The least time between two looks, the loop's unwatched pace.</summary>
    public static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(5);

    /// <summary>The longest key and path a live app is sent with, and the longest name. A frame has to stay under the pipe's
    /// 64 KB however odd the paths: five apps at these lengths come to under 35 KB even with every character escaped.</summary>
    internal const int LongestKey = 512;

    internal const int LongestName = 128;

    private const string WebView2 = "msedgewebview2.exe";
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    /// <summary>The busier first, by energy given in the look, then by key, so equals come in a fixed order.</summary>
    private static readonly Comparison<Given> Busier = (a, b) =>
    {
        var byEnergy = b.Wh.CompareTo(a.Wh);
        return byEnergy != 0 ? byEnergy : string.CompareOrdinal(a.App.Key, b.App.Key);
    };

    /// <summary>The kernel's own processes, which have no image file: with the idle process, which is never an app, they
    /// are the ones Windows lists by these names in session 0.</summary>
    private static readonly HashSet<string> KernelProcesses = new(StringComparer.OrdinalIgnoreCase) { "System", "Registry", "Secure System", "Memory Compression" };

    private readonly double _lookEverySeconds = (lookEvery ?? LookEvery).TotalSeconds;
    private readonly List<ProcessCounts> _listed = [];
    private readonly List<Tracked> _live = [];
    private readonly Dictionary<uint, Tracked> _tracked = [];
    private readonly Dictionary<DateTimeOffset, AppHour> _hours = [];
    private readonly List<Pool> _pools = [];
    private readonly AppNames _names = names ?? new AppNames(processes.DisplayName);
    private readonly List<uint> _front = [];
    private readonly RestingWatts _cpuRest = new();
    private readonly RestingWatts _gpuRest = new();
    private readonly RestingWatts _graphicsRest = new();
    private readonly QuietRates _quiet = new();
    private readonly Dictionary<(int User, string Key), Group> _groups = [];
    private readonly Dictionary<(int User, string Key), double> _quietWork = [];
    private readonly Dictionary<(int User, string Key), Given> _given = [];
    private readonly Stack<Given> _spare = new();
    private readonly List<Given> _ranked = [];
    private readonly AwayStretch _away = new();
    private IReadOnlyList<Contracts.LiveApp>? _busiest;
    private AwayTime? _awayToKeep;
    private bool _back;
    private ProcessorTimes _processors;
    private GraphicsWork? _graphics;
    private bool _looked;
    private long _looks;
    private long _ticks;
    private double _pooledSeconds;
    private bool _poolQuiet = true;
    private DateTimeOffset? _hourNow;

    /// <summary>Looks taken, for the tests and the cost check.</summary>
    public long Looks => _looks;

    /// <summary>Takes the first look, which the first tick's work is measured from.</summary>
    public void Start() => Look(out _);

    /// <summary>
    /// The busiest apps of the newest look that split a pool since the last call (Plan AG), for the live frame: at most
    /// <see cref="Contracts.ReadingFrame.MostLiveApps"/> apps, most watts first, each with its power above rest over the
    /// look, whether it held the window in front in it and who ran it. Windows, idle, closed programs and other apps are
    /// no app of their own here. Null when no look has split a pool since; empty when the look found nothing working, or
    /// could not split by app.
    /// </summary>
    public IReadOnlyList<Contracts.LiveApp>? TakeLive()
    {
        var busiest = _busiest;
        _busiest = null;
        return busiest;
    }

    /// <summary>The service is stopping (Plan AG): a time away under way ends here, its pool split first, and is kept with
    /// the write that follows when it was long enough.</summary>
    public void EndAway()
    {
        if (_pools.Count > 0) Settle();
        if (_away.IsOpen) _awayToKeep = _away.Close(Name) ?? _awayToKeep;
        _back = false;
    }

    /// <summary>
    /// Nobody is at the PC (Plan AG): the session is locked, the display is off, or no one has touched it for the idle
    /// threshold, however busy the PC is. That last is not the reading's own idle, which also needs the PC doing nothing:
    /// an app keeping the PC busy while its user is away is what the away figures are for. Idle time no App reports, as
    /// with the App closed, comes in as nought, so the user counts as there unless the session is locked or the display off.
    /// </summary>
    public static bool NobodyAt(Sample sample, double idleThresholdSeconds)
        => sample.SessionLocked || !sample.DisplayOn || (double.IsFinite(sample.UserIdleSeconds) && sample.UserIdleSeconds >= idleThresholdSeconds);

    /// <summary>
    /// Books one tick: <paramref name="reading"/>'s processor and graphics energy, integrated with the gap threshold the
    /// rollups fold its minute with (nought for a tick that reaches back across a sleep). Its resting part goes to idle at
    /// once and its time in front to the app in front; the rest waits for the look that ends the pool. A gap books nothing
    /// and takes a look at once, so the next tick's work starts afresh. A tick with nobody at the PC
    /// (<paramref name="away"/>, <see cref="NobodyAt"/>) also counts what each app is given of it as away (Plan AG).
    /// </summary>
    public void Observe(Reading reading, Sample sample, double gapSeconds, bool away = false)
    {
        var energy = EnergyIntegrator.Integrate(reading, gapSeconds);
        var seconds = energy.OnSeconds;
        var rest = new RestWatts(_cpuRest.Watts, _gpuRest.Watts, _graphicsRest.Watts);
        if (seconds > 0) _poolQuiet &= Learn(reading, sample, seconds);
        _graphics = sample.Graphics;
        _ticks++;
        if (seconds > 0)
        {
            var hour = HourOf(reading.Timestamp);
            hour.Changed = true;
            var hours = seconds / 3600;
            var cpuWh = Positive(energy.CpuWh);
            var gpuWh = Positive(energy.GpuWh);
            var idleCpu = Math.Min(cpuWh, rest.Cpu * hours);
            var idleGpu = Math.Min(gpuWh, rest.Gpu * hours);
            Add(hour, AppKeys.Idle, idleCpu, idleGpu, away ? idleCpu + idleGpu : 0);
            var working = cpuWh - idleCpu;
            var pool = PoolOf(hour);
            pool.Working += working;
            pool.Graphics += sample.IGpuW is { } graphics && double.IsFinite(graphics) ? Math.Min(working, Positive(graphics - rest.IGpu) * hours) : 0;
            pool.Card += gpuWh - idleGpu;
            pool.Seconds += seconds;
            if (away)
            {
                pool.AwayWorking += working;
                pool.AwayCard += gpuWh - idleGpu;
                pool.AwaySeconds += seconds;
                _away.Away(reading.Timestamp, seconds);
            }
            else if (_away.IsOpen)
            {
                _back = true;                                       // the time away ends once its last pool is split
            }
            _pooledSeconds += seconds;
            Front(hour, seconds);
        }
        // A beat Windows put off a little must not leave the unwatched pace a look short every other tick.
        if (seconds <= 0 || _pooledSeconds >= _lookEverySeconds * 0.9) Settle();
    }

    /// <summary>Writes every hour that changed since it was last written, each whole, after a look settles the pool, and
    /// forgets those before the hour the ticks are in once written; and the time away that ended since, when there is one
    /// (Plan AG). Throws what storage throws; what failed is written next time.</summary>
    public void Write()
    {
        if (_pools.Count > 0) Settle();
        foreach (var hour in _hours.Values)
        {
            if (!hour.Changed) continue;
            repository.ReplaceHour(hour.Start, hour.Rows(Name));
            hour.Changed = false;
        }
        foreach (var (start, hour) in _hours)
        {
            if (start != _hourNow && !hour.Changed) _hours.Remove(start);
        }
        if (_awayToKeep is { } away)
        {
            repository.SaveAway(away);
            _awayToKeep = null;
        }
    }

    public void Dispose() => processes.Dispose();

    /// <summary>
    /// Takes a look and splits the pooled ticks of each hour by what the processes did since the last one (see
    /// <see cref="AppSplit"/>; the pool's resting part went to idle tick by tick, so it is split with nothing at rest). Each
    /// app running at the look ran through the pool. Without a look to split by, as when Windows will not list the
    /// processes, the pool goes to Other apps, since some app drew it.
    /// </summary>
    private void Settle()
    {
        var looked = Look(out var work);
        var engineWork = _graphics;
        if (_pools.Count == 0)
        {
            _poolQuiet = true;
            return;
        }
        var (card, graphics) = Engines(engineWork);
        var excess = looked ? Excess(work) : null;
        if (looked && _poolQuiet) LearnQuiet(work);
        double awaySeconds = 0;
        foreach (var pool in _pools)
        {
            var hour = pool.Hour;
            awaySeconds += pool.AwaySeconds;
            if (!looked)
            {
                Share(pool, AppKeys.Other, pool.Working, pool.Card);
                continue;
            }
            var energy = new TickEnergy(pool.Working, pool.Card, pool.Seconds, pool.Graphics > 0 ? pool.Graphics * 3600 / pool.Seconds : null);
            var split = AppSplit.Of(energy, default, work, card, graphics);
            Share(pool, AppKeys.Idle, split.IdleCpuWh, split.IdleGpuWh);
            if (excess is { } above && split.ProcessorWh > 0)
            {
                // Power above rest goes to work above rest (Plan AF): the processor's working part by each app's work above
                // its quiet rate, and the drivers' and closed programs' by theirs.
                var processorWh = split.ProcessorWh;
                Share(pool, AppKeys.Windows, processorWh * above.Drivers / above.Total, split.KernelGpuWh);
                Share(pool, AppKeys.Closed, split.GraphicsClosedCpuWh + (processorWh * above.Closed / above.Total), split.ClosedGpuWh);
                foreach (var group in _groups.Values)
                {
                    if (group.Weight > 0) Give(group.Process, pool, processorWh * group.Weight / above.Total, 0);
                }
                foreach (var process in _live)
                {
                    Give(process, pool, 0, process.CycleDelta * split.GpuWhPerCycle);
                    TotalsOf(process, hour).Run(_looks, pool.Seconds);
                }
            }
            else
            {
                Share(pool, AppKeys.Windows, split.KernelCpuWh, split.KernelGpuWh);
                Share(pool, AppKeys.Closed, split.ClosedCpuWh, split.ClosedGpuWh);
                foreach (var process in _live)
                {
                    Give(process, pool, process.CycleDelta * split.CpuWhPerCycle, process.CycleDelta * split.GpuWhPerCycle);
                    TotalsOf(process, hour).Run(_looks, pool.Seconds);
                }
            }
            if (engineWork?.ByProcess is { } byProcess && (split.CpuWhPerGraphicsTime > 0 || split.GpuWhPerCardTime > 0))
            {
                foreach (var (pid, time) in Each(byProcess))
                {
                    if (!_tracked.TryGetValue(pid, out var process)) continue;      // closed since: counted as closed
                    Give(process, pool,
                        (split.GraphicsByLoadEngines ? time.ProcessorLoad : time.ProcessorAny) * split.CpuWhPerGraphicsTime,
                        (split.CardByLoadEngines ? time.CardLoad : time.CardAny) * split.GpuWhPerCardTime);
                }
            }
        }
        Rank(looked);
        TallyAway(awaySeconds);
        _pools.Clear();
        _pooledSeconds = 0;
        _poolQuiet = true;
    }

    /// <summary>A process's share of a pool, to its app's totals for the hour, and to what its app was given in the look;
    /// the pool's away share of it counts as away too (Plan AG).</summary>
    private void Give(Tracked process, Pool pool, double cpuWh, double gpuWh)
    {
        var app = TotalsOf(process, pool.Hour);
        var away = pool.Away(cpuWh, gpuWh);
        app.CpuWh += cpuWh;
        app.GpuWh += gpuWh;
        app.AwayWh += away;
        if (cpuWh == 0 && gpuWh == 0) return;
        var given = GivenTo(app);
        given.Wh += cpuWh + gpuWh;
        given.AwayWh += away;
    }

    /// <summary>A special key's share of a pool, its away share with it. Windows' own is given in the look as an app's is, so a
    /// time away can name it; it is never one of the look's busiest apps.</summary>
    private void Share(Pool pool, string key, double cpuWh, double gpuWh)
    {
        var away = pool.Away(cpuWh, gpuWh);
        if (Add(pool.Hour, key, cpuWh, gpuWh, away) is not { } app || key != AppKeys.Windows) return;
        var given = GivenTo(app);
        given.Wh += cpuWh + gpuWh;
        given.AwayWh += away;
    }

    /// <summary>What <paramref name="app"/>'s app has been given since the last look that split a pool, made the first time
    /// it is given anything or holds the window in front; the app's totals of the newest hour stand for it.</summary>
    private Given GivenTo(AppTotals app)
    {
        if (!_given.TryGetValue((app.User, app.Key), out var given))
        {
            given = _spare.Count > 0 ? _spare.Pop() : new Given();
            given.Wh = 0;
            given.AwayWh = 0;
            given.Front = false;
            _given[(app.User, app.Key)] = given;
        }
        given.App = app;
        return given;
    }

    /// <summary>
    /// The time away the look's pools belong to (Plan AG): each app, and Windows' own, given what it was given of the look's
    /// <paramref name="awaySeconds"/> with nobody at the PC; then, once someone is back, the time away ends with the pools
    /// that ran up to it, to be kept with the next write.
    /// </summary>
    private void TallyAway(double awaySeconds)
    {
        if (awaySeconds > 0 && _away.IsOpen)
        {
            foreach (var given in _given.Values)
            {
                if (given.AwayWh > 0 && (!AppKeys.IsSpecial(given.App.Key) || given.App.Key == AppKeys.Windows)) _away.Give(given.App, given.AwayWh, awaySeconds);
            }
        }
        foreach (var given in _given.Values) _spare.Push(given);
        _given.Clear();
        if (!_back) return;
        _back = false;
        _awayToKeep = _away.Close(Name) ?? _awayToKeep;
    }

    /// <summary>
    /// The look's busiest apps (<see cref="TakeLive"/>), by what each was given over the pooled ticks. An app whose key is
    /// too long for the pipe is left out (<see cref="LongestKey"/>); a look that could not split by app names none.
    /// </summary>
    private void Rank(bool looked)
    {
        List<Contracts.LiveApp> busiest = [];
        if (looked && _pooledSeconds > 0)
        {
            _ranked.Clear();
            foreach (var given in _given.Values)
            {
                if (given.Wh > 0 && !AppKeys.IsSpecial(given.App.Key) && given.App.Key.Length <= LongestKey) _ranked.Add(given);
            }
            _ranked.Sort(Busier);
            for (var i = 0; i < _ranked.Count && i < Contracts.ReadingFrame.MostLiveApps; i++)
            {
                var app = _ranked[i].App;
                var name = Name(app);
                busiest.Add(new Contracts.LiveApp(
                    app.Key, name.Length > LongestName ? name[..LongestName] : name, app.Path is { Length: <= LongestKey } path ? path : null,
                    _ranked[i].Wh * 3600 / _pooledSeconds, _ranked[i].Front, app.User));
            }
        }
        _busiest = busiest;
    }

    /// <summary>
    /// The window's work above rest (Plan AF): each app's cycles above its quiet rate over the window, and the drivers' and
    /// closed programs' busy time above theirs, in cycles at the window's own cycles to busy time; null when nothing worked
    /// above rest, which leaves the split by all the work.
    /// </summary>
    private Above? Excess(ProcessorWork work)
    {
        _groups.Clear();
        foreach (var process in _live)
        {
            var id = (process.User, process.Key);
            if (!_groups.TryGetValue(id, out var group)) _groups[id] = group = new Group(process);
            group.Cycles += process.CycleDelta;
        }
        var seconds = _pooledSeconds;
        double total = 0;
        foreach (var (id, group) in _groups)
        {
            group.Weight = QuietRates.Excess(group.Cycles, _quiet.RateOf(id), seconds);
            total += group.Weight;
        }
        var (drivers, closed) = AppSplit.Unexplained(work);
        var cyclesPerTime = work.Explained > 0 ? work.Cycles / (double)work.Explained : 0;
        var driversWeight = QuietRates.Excess(drivers, _quiet.RateOf(DriversKey), seconds) * cyclesPerTime;
        var closedWeight = QuietRates.Excess(closed, _quiet.RateOf(ClosedKey), seconds) * cyclesPerTime;
        total += driversWeight + closedWeight;
        return total > 0 ? new Above(driversWeight, closedWeight, total) : null;
    }

    /// <summary>Learns each app's, the drivers' and closed programs' quiet rates from a window at rest throughout.</summary>
    private void LearnQuiet(ProcessorWork work)
    {
        _quietWork.Clear();
        foreach (var (id, group) in _groups) _quietWork[id] = group.Cycles;
        var (drivers, closed) = AppSplit.Unexplained(work);
        _quietWork[DriversKey] = drivers;
        _quietWork[ClosedKey] = closed;
        _quiet.Learn(_quietWork, _pooledSeconds);
    }

    /// <summary>The tick's time in front, to the app of the process in front in each session, as the last look knows it.</summary>
    private void Front(AppHour hour, double seconds)
    {
        if (foreground is null) return;
        foreground(_front);
        foreach (var pid in _front)
        {
            if (!_tracked.TryGetValue(pid, out var process)) continue;
            var app = TotalsOf(process, hour);
            app.Front(_ticks, seconds);
            GivenTo(app).Front = true;
        }
    }

    private Pool PoolOf(AppHour hour)
    {
        foreach (var pool in _pools)
        {
            if (pool.Hour == hour) return pool;
        }
        var added = new Pool(hour);
        _pools.Add(added);
        return added;
    }

    private static double Positive(double x) => double.IsFinite(x) && x > 0 ? x : 0;

    /// <summary>
    /// One look at every process: what each did since the last look, a process new since then counting everything it did,
    /// as it all happened since; the processors' busy and drivers' time likewise. A process is identified when it is first
    /// seen, by its id and start, so an id Windows gives to a later process is a new process; one no longer listed has
    /// ended. False when Windows would not list the processes, or there was no look before this one to measure from.
    /// </summary>
    private bool Look(out ProcessorWork work)
    {
        work = default;
        if (!processes.Read(_listed, out var times)) return false;
        _looks++;
        _live.Clear();
        ulong cycles = 0;
        long explained = 0;
        foreach (var listed in _listed)
        {
            if (listed.Pid == 0) continue;                         // the idle process: the processors' idle time, no app
            if (!_tracked.TryGetValue(listed.Pid, out var process) || process.Created != listed.CreateTime)
            {
                process = Identify(listed);
                _tracked[listed.Pid] = process;
                process.CycleDelta = _looked ? listed.Cycles : 0;
                process.TimeDelta = _looked ? Math.Max(0, listed.Time) : 0;
            }
            else
            {
                process.CycleDelta = listed.Cycles >= process.Cycles ? listed.Cycles - process.Cycles : 0;
                process.TimeDelta = Math.Max(0, listed.Time - process.Time);
            }
            process.Cycles = listed.Cycles;
            process.Time = listed.Time;
            process.Session = listed.Session;
            process.Seen = _looks;
            _live.Add(process);
            cycles += process.CycleDelta;
            explained += process.TimeDelta;
        }
        foreach (var (pid, process) in _tracked)
        {
            if (process.Seen != _looks) _tracked.Remove(pid);
        }

        var measured = _looked;
        if (measured) work = new ProcessorWork(cycles, Math.Max(0, times.Busy - _processors.Busy), explained, Math.Max(0, times.Drivers - _processors.Drivers));
        _processors = times;
        _looked = true;
        return measured;
    }

    /// <summary>What app a new process belongs to, and who runs it (review item 10: tagged by account, not by session, so
    /// a person over Remote Desktop has their own apps too). The kernel's processes, and any image under the Windows folder,
    /// are Windows', which is the machine's; an app's WebView2 processes are the app's (review item 6); a Store app is its
    /// package; anything else its image path. A process that cannot be opened goes by the name Windows lists it with.</summary>
    private Tracked Identify(ProcessCounts listed)
    {
        var process = new Tracked { Created = listed.CreateTime };
        var name = processes.ImageName(listed.Name);
        if (listed.Pid == 4 || (listed.Session == 0 && KernelProcesses.Contains(name)))
        {
            process.Key = AppKeys.Windows;
            return process;
        }
        // A WebView2 process is its parent's, so its app's: the parent, started before it, is either the app or a WebView2
        // process already given the app. One whose parent has gone, or whose parent's id now names a later process, stays
        // WebView2's own.
        if (name.Equals(WebView2, StringComparison.OrdinalIgnoreCase)
            && _tracked.TryGetValue(listed.ParentPid, out var parent) && parent.Created <= listed.CreateTime)
        {
            (process.Key, process.Path, process.User) = (parent.Key, parent.Path, parent.User);
            return process;
        }
        var image = processes.Image(listed.Pid, listed.CreateTime);
        process.User = AppUsers.Of(image?.UserSid);
        if (image?.Path is { Length: > 0 } path)
        {
            if (AppKeys.IsWindows(path.ToLowerInvariant(), processes.WindowsFolder))
            {
                process.Key = AppKeys.Windows;
                process.User = AppUsers.Machine;
                return process;
            }
            process.Path = path;
            // One key across an app's updates, its version folders left out (review item 5).
            process.Key = image.PackageFamily is { Length: > 0 } family ? AppKeys.Package(family) : AppKeys.ForPath(path);
            return process;
        }
        if (image?.PackageFamily is { Length: > 0 } package)
        {
            process.Key = AppKeys.Package(package);
            return process;
        }
        process.Key = name.Length > 0 ? name.ToLowerInvariant() : AppKeys.Other;
        return process;
    }

    /// <summary>The totals a process's figures go into this hour: its app's, as run by its account (the App pools other
    /// people's when it reads them). Kept with the process until the hour changes, so a tick looks nothing up.</summary>
    private AppTotals TotalsOf(Tracked process, AppHour hour)
    {
        if (process.Totals is null || process.Hour != hour)
        {
            process.Totals = hour.For(process.User, process.Key, process.Path);
            process.Hour = hour;
        }
        return process.Totals;
    }

    /// <summary>The time on the cards' engines and on the processor's graphics' of processes still running and of those
    /// that closed since the counters' window; nothing where nothing reads them.</summary>
    private (EngineWork? Card, EngineWork? Graphics) Engines(GraphicsWork? work)
    {
        if (work?.ByProcess is not { } byProcess) return (null, null);
        long cardLoad = 0, cardAny = 0, deadCardLoad = 0, deadCardAny = 0, load = 0, any = 0, deadLoad = 0, deadAny = 0;
        foreach (var (pid, time) in Each(byProcess))
        {
            if (_tracked.ContainsKey(pid))
            {
                cardLoad += time.CardLoad;
                cardAny += time.CardAny;
                load += time.ProcessorLoad;
                any += time.ProcessorAny;
            }
            else
            {
                deadCardLoad += time.CardLoad;
                deadCardAny += time.CardAny;
                deadLoad += time.ProcessorLoad;
                deadAny += time.ProcessorAny;
            }
        }
        return (new EngineWork(cardLoad, deadCardLoad, cardAny, deadCardAny), new EngineWork(load, deadLoad, any, deadAny));
    }

    /// <summary>The parts' resting draw, learned from the ticks the machine did nothing: the processor and every graphics
    /// under <see cref="RestingWatts.QuietLoad"/>, a load nobody read counting as none.</summary>
    private bool Learn(Reading reading, Sample sample, double seconds)
    {
        if (seconds <= 0) return false;
        var atRest = Quiet(sample.CpuLoad) && Quiet(sample.DGpuLoad) && Quiet(sample.DGpuBusyLoad);
        _cpuRest.Observe(reading.Timestamp, reading.Components.Cpu, seconds, atRest);
        _gpuRest.Observe(reading.Timestamp, reading.Components.Gpu, seconds, atRest);
        if (sample.IGpuW is { } graphics) _graphicsRest.Observe(reading.Timestamp, graphics, seconds, atRest);
        return atRest;

        static bool Quiet(double? load) => load is not { } l || (double.IsFinite(l) && l < RestingWatts.QuietLoad);
    }

    /// <summary>Energy to a special key's totals for the hour, <paramref name="awayWh"/> of it given while nobody was at the
    /// PC; the totals, or null when there was nothing to add.</summary>
    private static AppTotals? Add(AppHour hour, string key, double cpuWh, double gpuWh, double awayWh)
    {
        if (cpuWh <= 0 && gpuWh <= 0) return null;
        var app = hour.For(key, null);
        app.CpuWh += cpuWh;
        app.GpuWh += gpuWh;
        app.AwayWh += awayWh;
        return app;
    }

    /// <summary>The hour a tick counts in, by its timestamp as the hour rows have it, read back from storage the first time
    /// this run meets it, so a restart inside the hour, or a clock set back, adds to what was written.</summary>
    private AppHour HourOf(DateTimeOffset timestamp)
    {
        var start = Rollups.Floor(timestamp, Hour);
        _hourNow = start;
        if (!_hours.TryGetValue(start, out var hour))
        {
            hour = new AppHour(start, repository.ReadHour(start));
            _hours[start] = hour;
        }
        return hour;
    }

    /// <summary>An app's name for its row: its image's description where it has an image, as read off the loop's thread,
    /// its file name until then; a Store app's package name; or what it is keyed by.</summary>
    private string Name(AppTotals app)
    {
        if (app.Path is { } path) return _names.For(path) ?? Path.GetFileNameWithoutExtension(path);
        if (app.Key.StartsWith(AppKeys.PackagePrefix, StringComparison.Ordinal))
        {
            var family = app.Key[AppKeys.PackagePrefix.Length..];
            var publisher = family.LastIndexOf('_');
            return publisher > 0 ? family[..publisher] : family;
        }
        return app.Key;
    }

    /// <summary>The pairs as a dictionary, whose enumerator boxes nothing: the load counters give one already.</summary>
    private static Dictionary<uint, GraphicsTime> Each(IReadOnlyDictionary<uint, GraphicsTime> byProcess)
        => byProcess as Dictionary<uint, GraphicsTime> ?? new Dictionary<uint, GraphicsTime>(byProcess);

    /// <summary>A process the loop has seen, from its first look to the look it is no longer in.</summary>
    private sealed class Tracked
    {
        public long Created;
        public uint Session;
        public string Key = AppKeys.Other;
        public string? Path;
        public ulong Cycles;
        public long Time;
        public long Seen;
        public ulong CycleDelta;
        public long TimeDelta;
        public int User;
        public AppHour? Hour;
        public AppTotals? Totals;
    }

    /// <summary>One hour's ticks since the last look, their resting part taken out: the processor's working energy, the
    /// part of it the processor's graphics drew on their rail, the cards' working energy, and how long the ticks ran; and
    /// the processor's and the cards' working energy of the ticks with nobody at the PC (Plan AG).</summary>
    private sealed class Pool(AppHour hour)
    {
        public AppHour Hour { get; } = hour;
        public double Working;
        public double Graphics;
        public double Card;
        public double Seconds;
        public double AwayWorking;
        public double AwayCard;
        public double AwaySeconds;

        /// <summary>The part of a share of the pool drawn while nobody was at the PC: of a share of the processor's working
        /// energy, the pool's own part of it, and so for the cards'. A look splits the pool by the work of its whole time, so
        /// each app is given that part of its share; together they come to the pool's away energy.</summary>
        public double Away(double cpuWh, double gpuWh)
            => (Working > 0 ? cpuWh * Math.Clamp(AwayWorking / Working, 0, 1) : 0) + (Card > 0 ? gpuWh * Math.Clamp(AwayCard / Card, 0, 1) : 0);
    }

    private static readonly (int User, string Key) DriversKey = (AppUsers.Machine, "::drivers");
    private static readonly (int User, string Key) ClosedKey = (AppUsers.Machine, AppKeys.Closed);

    /// <summary>One app's processes in a look: their cycles together and their weight in the split by work above rest.</summary>
    private sealed class Group(Tracked process)
    {
        public Tracked Process { get; } = process;
        public ulong Cycles;
        public double Weight;
    }

    /// <summary>What one app was given since the last look that split a pool (Plan AG): the energy, the part of it while
    /// nobody was at the PC, and whether it held the window in front; <see cref="App"/> is its totals for the newest hour,
    /// for its key, name and path. Kept for the next look once tallied, so a look makes none.</summary>
    private sealed class Given
    {
        public AppTotals App = null!;
        public double Wh;
        public double AwayWh;
        public bool Front;
    }

    /// <summary>The drivers' and closed programs' weights in the split by work above rest, and every weight together.</summary>
    private readonly record struct Above(double Drivers, double Closed, double Total);
}
