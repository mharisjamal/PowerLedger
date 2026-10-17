using System.Diagnostics;
using PowerLedger.Contracts;

namespace PowerLedger.Sensors.Plugs;

/// <summary>
/// What a smart plug the PC is plugged into measures at the wall (Plan AG), for the model to take as the PC's total ahead of
/// every other meter on mains. The owner sets the plug up in Settings: a Shelly or a Kasa plug on this network, or a power
/// sensor in Home Assistant, and what the plug powers.
///
/// The plug is read on a thread of its own, as often as the ticks come but never more than its kind allows (a plug every two
/// seconds, Home Assistant every five), and the ticks carry the last reading for as long as it is fresh
/// (<see cref="StaleAfter"/>). Each read has a time limit; a plug that can't be read is said in <see cref="Unavailable"/> and
/// tried again after a wait that doubles to <see cref="LongestBackoff"/>. Settings are asked for on every tick, and a change of
/// them, the secret's included, starts over. Nothing that goes wrong reaches the tick, and only status is ever asked of a plug.
/// </summary>
public sealed class PlugSource : ISensorSource
{
    /// <summary>How old a reading may be and still fill a tick.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(15);

    /// <summary>The longest wait before a plug that keeps failing is tried again.</summary>
    public static readonly TimeSpan LongestBackoff = TimeSpan.FromMinutes(1);

    /// <summary>The slowest the plug is read while ticks come, as they do every five seconds while nobody watches.</summary>
    private static readonly TimeSpan SlowestRead = TimeSpan.FromSeconds(5);

    private const string NotSetUp = "no smart plug is set up";

    private readonly Func<PlugTarget?> _target;
    private readonly Func<TimeSpan> _clock;
    private readonly bool _runsItself;
    private readonly TimeSpan _timeout;
    private readonly object _gate = new();
    private Session? _session;
    private volatile string? _unavailable = NotSetUp;
    private TimeSpan? _lastTick;
    private long _tickGapTicks;

    /// <param name="target">The owner's settings, asked on every tick; null while none is set up.</param>
    public PlugSource(Func<PlugTarget?> target) : this(target, Elapsed(), runsItself: true, PlugNetwork.DefaultTimeout)
    {
    }

    /// <summary>Test seam: any clock, a source that reads only when <see cref="PollAsync"/> is called, and any time limit.</summary>
    internal PlugSource(Func<PlugTarget?> target, Func<TimeSpan> clock, bool runsItself, TimeSpan timeout)
    {
        _target = target;
        _clock = clock;
        _runsItself = runsItself;
        _timeout = timeout;
    }

    public string Name => "plug";

    /// <summary>Always true: a plug may be set up at any time.</summary>
    public bool Supported => true;

    public string? Unavailable => _unavailable;

    public void Contribute(SampleDraft draft)
    {
        var now = _clock();
        if (_lastTick is { } last && now > last) Interlocked.Exchange(ref _tickGapTicks, (now - last).Ticks);
        _lastTick = now;
        var session = Follow(_target());
        if (session?.Latest is not { } latest || now - latest.At > StaleAfter) return;
        draft.PlugW = latest.Reading.Watts;
        draft.PlugName = latest.Reading.Name;
        draft.PlugLoad = session.Target.Load;
    }

    /// <summary>Test seam: one read, as the source's thread does it; returns how long to wait before the next.</summary>
    internal Task<TimeSpan> PollAsync(CancellationToken cancel = default)
        => Volatile.Read(ref _session) is { } session ? session.PollAsync(cancel) : Task.FromResult(SlowestRead);

    public void Dispose() => Follow(null, disposing: true);

    /// <summary>How long to wait after a read that went well: as long as the ticks are apart, at least as long as the plug's
    /// kind allows and at most <see cref="SlowestRead"/>.</summary>
    private TimeSpan Wait(PlugTarget target)
    {
        var gap = TimeSpan.FromTicks(Interlocked.Read(ref _tickGapTicks));
        var wanted = gap > SlowestRead ? SlowestRead : gap;
        return wanted > target.ReadEvery ? wanted : target.ReadEvery;
    }

    /// <summary>Starts over when the settings changed: the old session is stopped and a new one made for the new ones.</summary>
    private Session? Follow(PlugTarget? target, bool disposing = false)
    {
        lock (_gate)
        {
            var current = _session;
            if (!disposing && ReferenceEquals(current?.Target, target)) return current;
            current?.Stop();
            _session = null;
            _unavailable = NotSetUp;
            if (disposing || target is null) return null;
            var session = new Session(this, target);
            _unavailable = $"{target.Label} not read yet";
            Volatile.Write(ref _session, session);
            if (_runsItself) session.Start();
            return session;
        }
    }

    private static Func<TimeSpan> Elapsed()
    {
        var clock = Stopwatch.StartNew();
        return () => clock.Elapsed;
    }

    /// <param name="Reading">What the plug measured.</param>
    /// <param name="At">When, on the source's clock.</param>
    private sealed record Latest(PlugReading Reading, TimeSpan At);

    /// <summary>The connection and the last reading for one set of settings.</summary>
    private sealed class Session(PlugSource owner, PlugTarget target)
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly PlugConnection _connection = new(target, timeout: owner._timeout);
        private int _failures;
        private Latest? _latest;

        public PlugTarget Target { get; } = target;

        public Latest? Latest => Volatile.Read(ref _latest);

        public void Start() => _ = Task.Run(() => RunAsync(_stop.Token));

        public void Stop() => _stop.Cancel();

        public async Task<TimeSpan> PollAsync(CancellationToken cancel)
        {
            using var both = CancellationTokenSource.CreateLinkedTokenSource(cancel, _stop.Token);
            try
            {
                var reading = await _connection.ReadAsync(both.Token).ConfigureAwait(false);
                _failures = 0;
                Volatile.Write(ref _latest, new Latest(reading, owner._clock()));
                Say(null);
                return owner.Wait(Target);
            }
            catch (PlugException error)
            {
                return Stumble(error.Message);
            }
            catch (Exception error) when (error is not OutOfMemoryException && !both.IsCancellationRequested)
            {
                // Anything nobody foresaw is said and tried again later, never the end of reading the plug.
                return Stumble($"{Target.Label} can't be read: {error.Message}");
            }
        }

        /// <summary>A read that went wrong: it is said, and each failure in a row waits twice as long as the last.</summary>
        private TimeSpan Stumble(string note)
        {
            Say(note);
            _failures++;
            var backoff = Target.ReadEvery * Math.Pow(2, Math.Min(_failures - 1, 10));
            return backoff < LongestBackoff ? backoff : LongestBackoff;
        }

        private async Task RunAsync(CancellationToken stop)
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var wait = await PollAsync(stop).ConfigureAwait(false);
                    await Task.Delay(wait, stop).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // Nothing but the settings changing ends the loop; an error nobody foresaw is said rather than lost.
                Say($"reading {Target.Label} stopped: {error.Message}");
            }
        }

        /// <summary>Says how the plug stands, unless the settings have moved on and another session speaks now.</summary>
        private void Say(string? note)
        {
            if (ReferenceEquals(Volatile.Read(ref owner._session), this)) owner._unavailable = note;
        }
    }
}
