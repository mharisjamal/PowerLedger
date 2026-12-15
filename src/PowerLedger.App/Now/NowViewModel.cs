using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PowerLedger.Contracts;
using PowerLedger.Storage;

namespace PowerLedger.App;

/// <summary>
/// The Now screen (spec §9): the live reading and its quality, the last minute, the meter, the power budget, today's and
/// the month's ledgers, and today's chart. Readings arrive on the link's thread and are posted to the UI thread; history
/// is read every minute and the status and settings every ten seconds, both off the UI thread; while no window shows,
/// every five minutes and every minute (perf review P13), and both at once when one shows again.
/// </summary>
internal sealed partial class NowViewModel : ObservableObject, IDisposable
{
    public static readonly TimeSpan HistoryEvery = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan StatusEvery = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan HiddenHistoryEvery = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan HiddenStatusEvery = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan ConnectGrace = TimeSpan.FromSeconds(3);

    private readonly IServiceLink _link;
    private readonly IHistory _history;
    private readonly UiThreads _threads;
    private readonly TimeProvider _clock;
    private readonly TimeZoneInfo _zone;
    private readonly CultureInfo _culture;
    private double _co2KgPerKwh;
    private readonly LiveWindow _window = new(TimeSpan.FromSeconds(60));
    private ITimer? _historyTimer;
    private ITimer? _statusTimer;
    private ITimer? _graceTimer;
    private HistorySnapshot? _snapshot;
    private ServiceSettings? _settings;
    private int _monitors;

    /// <summary>How many of the monitors counted said they were off or on standby: "1 off", "1 off, 1 on standby" or, when
    /// every one said the same, "off", "both off" or "all on standby"; null when none said either.</summary>
    private string? _monitorStates;

    /// <summary>Whether HDR is on for a monitor counted that draws its figure on, which may then draw much more.</summary>
    private bool _monitorsHdr;

    /// <summary>How the figures of the monitors counted were got, by the least sure of them: "estimated", "brightness
    /// assumed", or null when each was measured for its model, at a brightness read from it unless it is off or on standby,
    /// with nothing added for its refresh rate, or typed.</summary>
    private string? _monitorFigures;

    private ReadingFrame? _last;
    private double _livePeak;
    private DateOnly _liveDay;
    private bool _isWatched = true;

    private LivePanel _live = LivePanel.Waiting;
    private TodayLedger _today = TodayLedger.Empty;
    private MonthLedger _month = MonthLedger.Empty;
    private ChartModel _chart = ChartModel.Empty;
    private ChartLegend _legend = ChartLegend.Empty;
    private StatusLine _status = StatusLine.Down;
    private Connection _connection = Connection.Connecting;
    private bool _isSensorless;
    private bool _isCollecting = true;

    /// <summary>A look's apps older than this are no longer the apps right now (Plan AG): looks come every five seconds.</summary>
    public static readonly TimeSpan LiveAppsLast = TimeSpan.FromSeconds(30);

    private readonly int _viewer;
    private IReadOnlyList<LiveApp> _liveApps = [];
    private DateTimeOffset? _liveAppsAt;

    /// <param name="away">The "While you were away" card (Plan AG), which Classic's Now shows and Midnight's Dashboard and
    /// Aero's Insights show through it; none leaves it out.</param>
    /// <param name="viewer">Whose apps <see cref="LiveApps"/> names (Core's AppUsers): the account the App runs as when left out.</param>
    public NowViewModel(
        IServiceLink link, IHistory history, UiThreads threads, TimeProvider clock, TimeZoneInfo zone, CultureInfo culture,
        double co2KgPerKwh, Action startService, AwayViewModel? away = null, int? viewer = null)
    {
        _link = link;
        _history = history;
        _threads = threads;
        _clock = clock;
        _zone = zone;
        _culture = culture;
        _co2KgPerKwh = co2KgPerKwh;
        _viewer = viewer ?? Viewer();
        Away = away;
        StartService = new RelayCommand(startService);
        _link.FrameReceived += OnFrame;
        _link.ConnectionChanged += OnConnectionChanged;
    }

    public LivePanel Live { get => _live; private set => SetProperty(ref _live, value); }

    /// <summary>The "While you were away" card (Plan AG); null without one.</summary>
    public AwayViewModel? Away { get; }

    /// <summary>The busiest apps of the service's last look (Plan AG), most watts first: this person's own and the machine's,
    /// never anyone else's; none once the look is <see cref="LiveAppsLast"/> old, or without the service. Kept whether or
    /// not a window shows: the overlay and the background alerts follow it.</summary>
    public IReadOnlyList<LiveApp> LiveApps { get => _liveApps; private set => SetProperty(ref _liveApps, value); }

    /// <summary>A look's apps came, at the look's time, as <see cref="LiveApps"/> now has them (Plan AG); on the UI thread.</summary>
    public event Action<DateTimeOffset, IReadOnlyList<LiveApp>>? LookArrived;

    public TodayLedger Today { get => _today; private set => SetProperty(ref _today, value); }

    public MonthLedger Month { get => _month; private set => SetProperty(ref _month, value); }

    /// <summary>Today's stacked chart (spec §9).</summary>
    public ChartModel Chart { get => _chart; private set => SetProperty(ref _chart, value); }

    public ChartLegend Legend { get => _legend; private set => SetProperty(ref _legend, value); }

    /// <summary>Kilograms of CO₂ per kWh for today's ledger; a new factor redraws it (Settings, spec §9).</summary>
    public double Co2KgPerKwh
    {
        get => _co2KgPerKwh;
        set
        {
            _co2KgPerKwh = value;
            if (_snapshot is not null) Today = TodayOf(_snapshot, TimeZoneInfo.ConvertTime(_clock.GetUtcNow(), _zone));
        }
    }

    public StatusLine Status { get => _status; private set => SetProperty(ref _status, value); }

    public Connection Connection
    {
        get => _connection;
        private set
        {
            if (SetProperty(ref _connection, value)) OnPropertyChanged(nameof(IsServiceDown));
        }
    }

    public bool IsServiceDown => Connection == Connection.Down;

    public bool IsSensorless { get => _isSensorless; private set => SetProperty(ref _isSensorless, value); }

    public bool IsCollecting { get => _isCollecting; private set => SetProperty(ref _isCollecting, value); }

    /// <summary>Whether a window of the App's shows, the overlay among them (perf review P1). Unwatched, a reading keeps
    /// only the newest frame, the last minute's samples, the day's peak and the tray's text: the live panel, which no
    /// window would draw, is built again once, from all that, when one shows. The history and the status are read less
    /// often meanwhile (perf review P13), and both at once when one shows.</summary>
    public bool IsWatched
    {
        get => _isWatched;
        set
        {
            if (_isWatched == value) return;
            _isWatched = value;
            if (value) RebuildLive();
            // Shown, both are read at once and then as often as before; hidden, the next read waits a whole hidden period.
            _historyTimer?.Change(value ? TimeSpan.Zero : HiddenHistoryEvery, value ? HistoryEvery : HiddenHistoryEvery);
            _statusTimer?.Change(value ? TimeSpan.Zero : HiddenStatusEvery, value ? StatusEvery : HiddenStatusEvery);
        }
    }

    /// <summary>Each status the service answered a poll with, on the UI thread: the updater reads how updates stand from it
    /// (Plan Q §3, §4), whether or not a window shows.</summary>
    public event Action<ServiceStatus>? StatusRead;

    /// <summary>"Start service" on the banner (spec §9: a Start button, through UAC).</summary>
    public ICommand StartService { get; }

    /// <summary>The newest reading, for the tray icon.</summary>
    public ReadingFrame? Last => _last;

    /// <summary>The tray's tooltip: now, in whole watts as the icon has it, and today (spec §9). Whole, its words change only
    /// when the icon does or today's figures are read again, and each change is a message to Explorer (perf review P2).</summary>
    public string TrayTooltip => _last is { } frame
        ? $"{Format.WholeWatts(frame.TotalW, _culture)} W · {frame.Quality}\nToday {Today.Energy} kWh · {Today.Cost}"
        : IsServiceDown ? "PowerLedger · service not running" : "PowerLedger · waiting for the service";

    /// <summary>Starts the timers; the first history read happens at once. Call once, on the UI thread.</summary>
    public void Start()
    {
        var history = _isWatched ? HistoryEvery : HiddenHistoryEvery;
        var status = _isWatched ? StatusEvery : HiddenStatusEvery;
        _historyTimer = _clock.CreateTimer(_ => RefreshHistory(), null, TimeSpan.Zero, history);
        _statusTimer = _clock.CreateTimer(_ => _ = PollAsync(), null, status, status);
        _graceTimer = _clock.CreateTimer(_ => _threads.Post(EndGrace), null, ConnectGrace, Timeout.InfiniteTimeSpan);
        if (_link.IsConnected) OnConnectionChanged(true);
    }

    /// <summary>Reads history and hands it to the UI thread. Called off the UI thread.</summary>
    internal void RefreshHistory()
    {
        var snapshot = _history.Read(_clock.GetUtcNow(), _zone);
        _threads.Post(() => ApplyHistory(snapshot));
    }

    /// <summary>Asks the service for its status and its settings, which the wizard or Settings may have changed since the
    /// last poll. Nothing waits on it, so it never throws: a poll that fails is simply retried by the next.</summary>
    internal async Task PollAsync()
    {
        try
        {
            if (!_link.IsConnected) return;
            var status = await _link.GetStatusAsync().ConfigureAwait(false);
            var settings = await _link.GetSettingsAsync().ConfigureAwait(false);
            _threads.Post(() => ApplyStatus(status, settings));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // The next poll tries again.
        }
    }

    public void Dispose()
    {
        _link.FrameReceived -= OnFrame;
        _link.ConnectionChanged -= OnConnectionChanged;
        _historyTimer?.Dispose();
        _statusTimer?.Dispose();
        _graceTimer?.Dispose();
    }

    private void OnFrame(ReadingFrame frame) => _threads.Post(() => ApplyFrame(frame));

    private void OnConnectionChanged(bool connected) => _threads.Post(() =>
    {
        Connection = connected ? Connection.Connected : Connection.Down;
        if (connected)
        {
            _settings = null;
            _threads.Background(() =>
            {
                RefreshHistory();
                _ = PollAsync();
            });
            return;
        }
        _last = null;
        _window.Clear();
        Live = LivePanel.Waiting;
        Status = StatusLine.Down;
        _liveAppsAt = null;
        if (LiveApps.Count > 0) LiveApps = [];
        OnPropertyChanged(nameof(Last));
        OnPropertyChanged(nameof(TrayTooltip));
    });

    private void EndGrace()
    {
        if (Connection != Connection.Connecting) return;
        Connection = Connection.Down;
        OnPropertyChanged(nameof(TrayTooltip));
    }

    private void ApplyFrame(ReadingFrame frame)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(frame.Timestamp, _zone).DateTime);
        if (day != _liveDay)
        {
            _liveDay = day;
            _livePeak = 0;
        }
        _livePeak = Math.Max(_livePeak, double.IsFinite(frame.TotalW) ? frame.TotalW : 0);
        _window.Add(frame.Timestamp, frame.TotalW);
        _last = frame;
        TakeLiveApps(frame);
        ShowLive();
        OnPropertyChanged(nameof(Last));
    }

    /// <summary>A look's apps (Plan AG), this person's own and the machine's; without a look, the last one's until it is
    /// <see cref="LiveAppsLast"/> old.</summary>
    private void TakeLiveApps(ReadingFrame frame)
    {
        if (frame.Apps is { } apps)
        {
            _liveAppsAt = frame.Timestamp;
            LiveApps = [.. apps.Where(app => app.User == Core.AppUsers.Machine || app.User == _viewer)];
            LookArrived?.Invoke(frame.Timestamp, LiveApps);
            return;
        }
        if (_liveAppsAt is not { } at || frame.Timestamp - at <= LiveAppsLast) return;
        _liveAppsAt = null;
        LiveApps = [];
    }

    /// <summary>The account the App runs as, as the Apps page tags apps; the machine's where there is none to ask.</summary>
    private static int Viewer()
    {
        if (!OperatingSystem.IsWindows()) return Core.AppUsers.Machine;
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return Core.AppUsers.Of(identity.User?.Value);
    }

    /// <summary>The live panel while a window shows; unwatched, only the tray's text.</summary>
    private void ShowLive()
    {
        if (_isWatched) RebuildLive();
        else OnPropertyChanged(nameof(TrayTooltip));
    }

    private void RebuildLive()
    {
        if (_last is not { } frame)
        {
            Live = LivePanel.Waiting;
            return;
        }
        var local = TimeZoneInfo.ConvertTime(frame.Timestamp, _zone);
        var today = _snapshot?.Today;
        var peak = Math.Max(today?.PeakW ?? 0, _livePeak);
        var average = today is { OnHours: > 0 } ? today.AvgW : frame.TotalW;
        var spark = _window.Samples;
        var shares = Budget.Of(frame);
        Live = new LivePanel(
            frame.TotalW,
            $"Live · {Source(frame)} · {local.ToString("HH:mm:ss", _culture)}",
            frame.Quality, Note(frame), spark,
            MeterRange.For(Math.Max(peak, spark.Count > 0 ? spark.Max(s => s.Watts) : 0)),
            average, peak,
            [.. shares.Select(share => Row(share, frame))],
            shares.Sum(share => share.Watts));
        OnPropertyChanged(nameof(TrayTooltip));
    }

    private void ApplyHistory(HistorySnapshot? snapshot)
    {
        _snapshot = snapshot;
        IsCollecting = snapshot is null || snapshot.Today.OnHours <= 0;
        if (snapshot is null)
        {
            Today = TodayLedger.Empty;
            Month = MonthLedger.Empty;
            Chart = ChartModel.Empty;
            Legend = ChartLegend.Empty;
        }
        else
        {
            var local = TimeZoneInfo.ConvertTime(_clock.GetUtcNow(), _zone);
            Today = TodayOf(snapshot, local);
            Month = MonthOf(snapshot, local);
            Chart = Charts.Build(snapshot.TodayRange, snapshot.TodaySeries, ChartUnit.Watts, _zone, _culture);
            Legend = new ChartLegend(Wh(snapshot.Today.CpuKwh), Wh(snapshot.Today.GpuKwh), Wh(snapshot.Today.DisplayKwh), Wh(snapshot.Today.RestKwh));
        }
        ShowLive();
    }

    /// <summary>A desktop's readings never come from a battery: the one Windows shows there is a UPS, which powers more
    /// than the machine. So on a desktop the battery is no power sensor, and there is no calibration to speak of.</summary>
    private void ApplyStatus(ServiceStatus? status, ServiceSettings? settings)
    {
        if (settings is not null) _settings = settings;
        if (status is null) return;
        StatusRead?.Invoke(status);
        var counted = status.Monitors?.Where(monitor => monitor is { Counted: true }).ToList() ?? [];
        _monitors = counted.Count;
        _monitorStates = PowerStates(counted);
        // HDR can double what a monitor draws, and no figure for that is known. Off or on standby, a monitor counts at its off
        // or sleep figure whatever HDR is set to.
        _monitorsHdr = counted.Exists(monitor => monitor.Hdr == true && monitor.PowerState is not (MonitorPowerState.Off or MonitorPowerState.Standby));
        // Off, a monitor counts at its off figure and, on standby, at its sleep figure. Those are listed for its model or
        // estimated as its figure on is, so an estimated one is still estimated, but no brightness scales them. The status
        // doesn't say which a typed monitor's are, so, as when it is on, a typed monitor adds nothing. What a refresh rate
        // above 60 Hz adds is estimated, which makes a listed figure partly estimated; that part is smaller than an assumed
        // brightness can be out by, so it is said only where nothing less sure is.
        _monitorFigures = counted.Exists(monitor => monitor.Source == MonitorSource.Estimate) ? "estimated"
            : counted.Exists(monitor => monitor.Source == MonitorSource.Model && monitor.PowerState is not (MonitorPowerState.Off or MonitorPowerState.Standby)
                && !(monitor.Brightness is { } brightness && double.IsFinite(brightness)))
                ? "brightness assumed"
                : counted.Exists(monitor => monitor.RefreshWatts >= MonitorRow.LeastRefreshWatts) ? "estimated" : null;
        var desktop = _settings?.Profile.Chassis == ChassisKind.Desktop;
        // A UPS, a power supply or a smart plug that gives the total is a power sensor, whatever the machine's own rails report.
        IsSensorless = !Supported(status, "energy-meter") && (desktop || !Supported(status, "battery"))
                       && status.Last?.Total is not (TotalSource.Ups or TotalSource.PowerSupply or TotalSource.PowerSupplyWall
                           or TotalSource.PowerMeter or TotalSource.Bmc or TotalSource.Plug);
        var interval = _settings?.SampleIntervalSeconds ?? 1;
        // Seconds on battery, whatever the tick rate (the service reads every five seconds while nobody watches).
        var learned = Format.Duration(status.Calibration.BatterySeconds / 3600.0);
        var needed = Format.Duration(status.Calibration.SecondsNeeded / 3600.0);
        // A UPS or power supply reading is measured rather than estimated, and one that taught a desktop its draw at the wall
        // leaves it calibrated once it has gone (Plan AG), so a desktop is not always either.
        var calibration = desktop
            ? status.Last?.Quality switch
            {
                Quality.Measured => "Desktop · measured",
                Quality.Calibrated => "Desktop · calibrated",
                _ => "Desktop · estimated",
            }
            : status.Calibration.TrustedBuckets > 0 ? $"Calibration {learned} on battery"
            : $"Calibrating · {learned} of {needed} on battery";
        Status = new StatusLine(
            true,
            $"Service {status.Version.Split('+')[0]}",
            $"Sampling {interval.ToString(_culture)} s",
            calibration,
            $"Database {Megabytes(status.DatabaseBytes)}",
            status.WriteProblem ?? status.DatabaseNotice);
        if (_last is not null) RebuildLive();
    }

    private TodayLedger TodayOf(HistorySnapshot snapshot, DateTimeOffset local)
    {
        var t = snapshot.Today;
        var tariff = snapshot.Tariff;
        return new TodayLedger(
            local.ToString("ddd d MMM", _culture),
            Format.Kwh(t.EnergyKwh, _culture),
            t.Currency is { } currency ? Money.Format(t.Cost, currency, _culture) : Format.Missing,
            tariff is null ? "no tariff set" : $"at {Money.Rate(tariff.PricePerKwh, tariff.Currency, _culture)} / kWh" + (t.CostIsPartial ? " · partial" : ""),
            Format.WholeWatts(t.AvgW, _culture),
            Format.WholeWatts(t.PeakW, _culture),
            t.PeakAt is { } at ? "at " + TimeZoneInfo.ConvertTime(at, _zone).ToString("HH:mm", _culture) : "",
            Format.Duration(t.OnHours),
            // Idle with the display on or off, as the month's idle waste and the report count it (report finding 5).
            Format.Duration(t.IdleOnHours + t.IdleOffHours),
            $"{Format.WholeWatts((t.IdleOnKwh + t.IdleOffKwh) * 1000, _culture)} Wh wasted",
            Format.Duration(t.AsleepHours),
            Format.Kg(t.EnergyKwh * _co2KgPerKwh, _culture),
            $"{_co2KgPerKwh.ToString("0.00", _culture)} kg / kWh grid",
            t.AsleepKwh > 0 ? $"{Format.Kwh(t.AsleepKwh, _culture)} kWh, estimated" : "");
    }

    private MonthLedger MonthOf(HistorySnapshot snapshot, DateTimeOffset local)
    {
        var o = MonthOutlook.From(snapshot.Month, snapshot.MonthDays, local, snapshot.Tariff);
        string Cash(decimal? amount) => amount is { } value && o.Currency is { } currency ? Money.Format(value, currency, _culture) : Format.Missing;
        string DayEnergy(DayTotals? day) => day is null ? Format.Missing : Format.Kwh(day.EnergyKwh, _culture) + " kWh";
        string DayDate(DayTotals? day) => day is null ? "" : day.Day.ToString("ddd d MMM", _culture);
        return new MonthLedger(
            local.ToString("MMMM", _culture),
            $"{o.DaysRecorded.ToString(_culture)} {(o.DaysRecorded == 1 ? "day" : "days")} · {Format.Percent(o.MeasuredShare, _culture)} measured",
            Format.Kwh(o.EnergyKwh, _culture),
            Cash(o.Cost),
            Cash(o.ProjectedCost),
            o.ProjectedKwh is { } projected ? Format.Kwh(projected, _culture) + " kWh" : "after a full day",
            o.DailyAverageKwh is { } average ? Format.Kwh(average, _culture) + " kWh" : Format.Missing,
            Format.Kwh(o.IdleWasteKwh, _culture) + " kWh",
            o.Currency is null ? "" : Cash(o.IdleWasteCost),
            DayEnergy(o.Lowest), DayDate(o.Lowest), DayEnergy(o.Highest), DayDate(o.Highest),
            o.NextReport.ToString("d MMM", _culture));
    }

    private BudgetRow Row(BudgetShare share, ReadingFrame frame)
    {
        var machine = _snapshot?.Machine;
        var (name, detail) = share.Part switch
        {
            Part.Cpu => ("CPU package", Join(ShortName(machine?.Cpu), Load(frame.CpuLoad), frame.CpuMeasured ? "measured" : "modelled")),
            Part.Gpu => ("GPU", GpuDetail(machine, frame)),
            Part.Display => ("Display", DisplayDetail(machine, frame)),
            _ => ("Rest of system", Join("RAM, SSD, board, radios", Remainder(frame.Quality))),
        };
        return new BudgetRow(share.Part, name, detail, Format.Watts(share.Watts, _culture) + " W", Format.Percent(share.Share, _culture), share.Share);
    }

    /// <summary>The graphics row: every card the service names ("Quadro 6000 + GeForce GTX 1080"), the busiest card's load,
    /// and how the watts were known. They are measured only when every card measured its own; otherwise the service worked
    /// some out from the card's load and rating, which is a rough estimate when the rating is only its guess from the card's
    /// memory, unless the user typed the rating.</summary>
    private string GpuDetail(MachineNames? machine, ReadingFrame frame)
    {
        var name = ShortName(machine?.Gpu);
        if (frame.GpuMeasured && frame.Components.Gpu <= 0 && (frame.GpuLoad ?? 0) <= 0) return Join(name, "switched off");
        if (!frame.GpuMeasured && frame.GpuLoad is null && frame.Components.Gpu <= 0) return "no discrete GPU found";
        var rough = machine?.GpuRough == true && _settings?.Profile.GpuTdpOverrideW is null;
        // A chip or package figure leaves out the card's memory regulators, its regulator losses and its fans, which the
        // model adds (spec §3).
        var how = !frame.GpuMeasured ? (rough ? "rough estimate" : "estimated from load") : frame.GpuScope switch
        {
            GpuPowerScope.ChipOnly => "chip measured, rest of card estimated",
            GpuPowerScope.Package => "package measured, rest of card estimated",
            _ => "measured",
        };
        return Join(name, Load(frame.GpuLoad), how);
    }

    /// <summary>The display band: the built-in panel, as big and bright as it is, plus the external monitors the service
    /// counts (Plan J), how many of them said they were off or on standby, whether HDR is on for one drawing its figure on,
    /// and how the least sure of their figures was got: "plus 2 monitors, 1 off, HDR on, estimated".</summary>
    private string DisplayDetail(MachineNames? machine, ReadingFrame frame)
    {
        if (!frame.DisplayOn) return "display off";
        var size = machine is { DisplayDiagonalInches: > 0 } ? machine.DisplayDiagonalInches.ToString("0.#", _culture) + " in" : null;
        var brightness = frame.Brightness is { } b ? "brightness " + Format.Percent(b, _culture) : null;
        var panel = Join(size, brightness);
        var count = _monitors == 1 ? "1 monitor" : $"{_monitors.ToString(_culture)} monitors";
        var monitors = string.Join(", ", new[] { count, _monitorStates, _monitorsHdr ? "HDR on" : null, _monitorFigures }.OfType<string>());
        return (panel.Length > 0, _monitors > 0) switch
        {
            (true, true) => $"{panel} · plus {monitors}",
            (true, false) => panel,
            (false, true) => monitors,
            _ => frame.Components.Display > 0 ? "built-in panel" : "nothing counted",
        };
    }

    /// <summary>How many of the monitors counted said they were off, and how many on standby, as the display row says it.
    /// A monitor that said it was on, or hasn't said, counts at its figure on, so nothing is said of it.</summary>
    private string? PowerStates(List<MonitorStatus> counted)
    {
        string? Said(MonitorPowerState state, string word) => counted.Count(monitor => monitor.PowerState == state) switch
        {
            0 => null,
            var some when some < counted.Count => $"{some.ToString(_culture)} {word}",
            _ => counted.Count switch { 1 => word, 2 => "both " + word, _ => "all " + word },
        };
        var said = string.Join(", ", new[] { Said(MonitorPowerState.Off, "off"), Said(MonitorPowerState.Standby, "on standby") }.OfType<string>());
        return said.Length > 0 ? said : null;
    }

    private string? Load(double? load) => load is { } value ? Format.Percent(value, _culture) + " load" : null;

    private string Wh(double kwh) => Format.WholeWatts(kwh * 1000, _culture) + " Wh";

    private string Megabytes(long bytes)
    {
        var mb = bytes / (1024.0 * 1024.0);
        return (mb < 10 ? mb.ToString("0.0", _culture) : mb.ToString("0", _culture)) + " MB";
    }

    /// <summary>Where the reading came from. A UPS reading covers what the user said it powers, and a power supply's own
    /// reading is its DC output with its efficiency allowed for, so neither ends in what the monitors add. The external
    /// monitors counted in a modelled or battery reading come from their own figures in every mode, and the model's margin
    /// covers only what it models, so the margin stays with the model. A measured reading is the battery's report with the
    /// monitors' figures, not plus them: a monitor running off the laptop is already in the report, and its figure only splits
    /// it off; only a monitor with a plug of its own is added.</summary>
    private string Note(ReadingFrame frame)
    {
        var samples = $"{(_settings?.SampleIntervalSeconds ?? 1).ToString(_culture)} s samples";
        if (frame.Total == TotalSource.Ups) return "UPS output reading · " + samples;
        if (frame.Total == TotalSource.PowerSupplyWall) return "Power supply's own wall reading · " + samples;
        if (frame.Total == TotalSource.PowerSupply) return "Power supply's DC output, with its efficiency · " + samples;
        // Like the battery's report, the platform meter already holds a monitor running off the PC; its figure only splits it off.
        if (frame.Total == TotalSource.PlatformMeter)
        {
            return frame.Components.Monitors > 0
                ? "The processor's own meter of the whole machine, with the monitors' own figures · " + samples
                : "The processor's own meter of the whole machine · " + samples;
        }
        if (frame.Total == TotalSource.PowerMeter) return "This PC's own power meter reading · " + samples;
        if (frame.Total == TotalSource.Bmc) return "This PC's management controller reading · " + samples;
        if (frame.Total == TotalSource.Plug) return "Smart plug reading at the wall · " + samples;
        // A desktop calibrates from a measured total, never from its battery (Plan AG).
        var learnedFrom = Desktop ? "Model calibrated by a smart plug, UPS or meter" : "Model with a baseline learned on battery";
        return (frame.Quality, frame.Components.Monitors > 0) switch
        {
            (Quality.Measured, false) => "Windows battery report · " + samples,
            (Quality.Measured, true) => "Windows battery report, with the monitors' own figures · " + samples,
            (Quality.Calibrated, false) => learnedFrom + " · ±10%",
            (Quality.Calibrated, true) => learnedFrom + ", ±10%, plus the monitors' own figures",
            (_, false) => "Model from the sensors and the machine profile · ±20%",
            (_, true) => "Model from the sensors and the machine profile, ±20%, plus the monitors' own figures",
        };
    }

    /// <summary>The settings say this PC is a desktop, which calibrates from a measured total rather than a battery.</summary>
    private bool Desktop => _settings?.Profile.Chassis == ChassisKind.Desktop;

    /// <summary>What gave the total, over the eyebrow. A frame from a service from before the sources says the model, and
    /// its quality still tells a battery reading from a modelled one; a desktop's calibrated model learned from a meter.</summary>
    private string Source(ReadingFrame frame) => frame.Total switch
    {
        TotalSource.Ups => "UPS output",
        TotalSource.PowerSupply or TotalSource.PowerSupplyWall => "power supply reading",
        TotalSource.PlatformMeter => "platform meter",
        TotalSource.PowerMeter => "power meter reading",
        TotalSource.Bmc => "management controller",
        TotalSource.Plug => "smart plug",
        _ => frame.Quality switch
        {
            Quality.Measured => "battery discharge",
            Quality.Calibrated => Desktop ? "calibrated by a meter" : "calibrated model",
            _ => "estimate",
        },
    };

    private static string Remainder(Quality quality) => quality switch
    {
        Quality.Measured => "measured remainder",
        Quality.Calibrated => "learned baseline",
        _ => "estimated",
    };

    private static bool Supported(ServiceStatus status, string source) => status.Sources.Any(s => s.Name == source && s.Supported);

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));

    /// <summary>"11th Gen Intel(R) Core(TM) i7-1165G7 @ 2.80GHz" becomes "Core i7-1165G7".</summary>
    internal static string? ShortName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return Spaces().Replace(Noise().Replace(name, " "), " ").Trim();
    }

    [GeneratedRegex(@"\((R|TM|C)\)|@.*$|\b\d+(st|nd|rd|th) Gen\b|\bIntel\b|\bAMD\b|\bNVIDIA\b|\bProcessor\b|\bCPU\b|\bwith Radeon Graphics\b|\b\d+-Core\b", RegexOptions.IgnoreCase)]
    private static partial Regex Noise();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
