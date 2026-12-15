using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PowerLedger.App.Aero;
using PowerLedger.Contracts;
using PowerLedger.Core;

namespace PowerLedger.App;

/// <summary>A sensor source as About lists it: what it is, whether it works here, and why not.</summary>
internal sealed record SourceLine(string Name, string State, string Detail);

/// <summary>
/// The Settings screen (spec §9): the tariff and its history, the machine profile with what was detected and each external
/// monitor with its figure and brightness (Plan J), sampling and retention, calibration with a reset that asks first, the
/// App's own preferences, and About. It reads when shown, and the status again every ten seconds while shown, off the UI
/// thread. The service form is filled when the screen shows, and saves itself as the user changes it, with nothing filled
/// again after a save; when the service comes up while the screen shows, only an empty form is filled, and the monitors
/// follow each status without losing what was typed or ticked.
/// </summary>
internal sealed class SettingsViewModel : ObservableObject, IDisposable
{
    public static readonly TimeSpan StatusEvery = TimeSpan.FromSeconds(10);

    private readonly IServiceLink _link;
    private readonly IMachineHistory _history;
    private readonly IUiSettings _ui;
    private readonly UiThreads _threads;
    private readonly TimeProvider _clock;
    private readonly TimeZoneInfo _zone;
    private readonly CultureInfo _culture;
    private readonly Func<string?> _region;
    private ITimer? _timer;
    private ChassisKind? _chassis;
    private IReadOnlyList<string> _tariffHistory = [];
    private string _detected = "";
    private string _co2;
    private string? _co2Message;
    private string? _appMessage;
    private string _calibration = "";
    private bool _confirmingReset;
    private string? _calibrationMessage;
    private string _serviceState = "";
    private IReadOnlyList<SourceLine> _sources = [];
    private string _database = "";
    private string? _notice;

    public SettingsViewModel(
        IServiceLink link, IMachineHistory history, IUiSettings ui, UiThreads threads, TimeProvider clock, TimeZoneInfo zone,
        CultureInfo culture, string regionCurrency, Updater? updates = null, Action? openSent = null, Action<Uri>? openBrowser = null,
        Action<string>? copyToClipboard = null, Func<bool>? windowsReducesMotion = null, Func<string?>? windowsRegion = null,
        AeroAccess? aero = null)
    {
        _link = link;
        _history = history;
        _ui = ui;
        _threads = threads;
        _clock = clock;
        _zone = zone;
        _culture = culture;
        _co2 = ui.Current.Co2KgPerKwh.ToString("0.00", culture);
        Tariff = new TariffForm(link, threads, clock, zone, culture, regionCurrency);
        Service = new ServiceForm(link, threads, culture, savesItself: true);
        Privacy = new PrivacyViewModel(link, threads, zone, culture, openSent ?? (() => { }), openBrowser ?? (_ => { }), copyToClipboard ?? (_ => { }));
        Household = new HouseholdSettingsViewModel(link, threads);
        Tariff.Saved += ReadTariffs;
        Service.Saved += OnSaved;
        SaveCo2 = new RelayCommand(ApplyCo2);
        _region = windowsRegion ?? GridFactors.WindowsRegion;
        UseRegionCo2 = new RelayCommand(ApplyRegionCo2);
        ResetCalibration = new RelayCommand(() => ConfirmingReset = true);
        CancelReset = new RelayCommand(() => ConfirmingReset = false);
        ConfirmReset = new RelayCommand(() => _ = ConfirmResetAsync());
        RunSetup = new RelayCommand(() => SetupRequested?.Invoke());
        _link.ConnectionChanged += OnConnectionChanged;
        Updates = updates;
        GlassSection = new GlassSection(this, windowsReducesMotion ?? (() => !System.Windows.SystemParameters.ClientAreaAnimation));
        OverlaySection = new OverlaySection(this);
        ToggleOverlay = new RelayCommand(() => Overlay = Overlay with { Enabled = !Overlay.Enabled });
        Aero = aero;
        if (aero is not null) aero.LockChanged += OnAeroLockChanged;
    }

    /// <summary>"Run setup again": the shell shows the wizard.</summary>
    public event Action? SetupRequested;

    public TariffForm Tariff { get; }

    /// <summary>Every tariff, newest first: "From 1 Aug 2026 · $0.17 / kWh".</summary>
    public IReadOnlyList<string> TariffHistory { get => _tariffHistory; private set => SetProperty(ref _tariffHistory, value); }

    public ServiceForm Service { get; }

    public PrivacyViewModel Privacy { get; }

    /// <summary>Settings → Household (households design §2).</summary>
    public HouseholdSettingsViewModel Household { get; }

    /// <summary>What the service detected, in one line.</summary>
    public string Detected { get => _detected; private set => SetProperty(ref _detected, value); }

    /// <summary>Kilograms of CO₂ per kWh, as typed.</summary>
    public string Co2 { get => _co2; set => SetProperty(ref _co2, value); }

    public string? Co2Message { get => _co2Message; private set => SetProperty(ref _co2Message, value); }

    public ICommand SaveCo2 { get; }

    /// <summary>Aero's Settings (Aero look design §4): the built-in grid figure for Windows' region, saved as the one CO₂
    /// setting, in kg to two decimals as it is typed.</summary>
    public ICommand UseRegionCo2 { get; }

    /// <summary>The words on <see cref="UseRegionCo2"/>'s button: "Use France's figure", or the world average's.</summary>
    public string RegionCo2Offer => GridFactors.For(_region()) is { } grid ? $"Use {grid.Country}'s figure" : "Use the world average";

    /// <summary>Applies when chosen.</summary>
    public ThemeChoice Theme
    {
        get => _ui.Current.Theme;
        set
        {
            if (value == _ui.Current.Theme) return;
            AppMessage = _ui.Choose(value);
            OnPropertyChanged();
        }
    }

    /// <summary>Which look the window shows (Midnight look design §1). Applies when chosen: the window is replaced in
    /// place; when the new one can't open, the old stays, the choice with it, and the message says why (design §5).</summary>
    public Look Look
    {
        get => _ui.Current.Look;
        set
        {
            if (value == _ui.Current.Look) return;
            if (value == Look.Aero && AeroLocked)
            {
                AppMessage = AeroAccess.Locked;   // by request (0.10.7): nothing switches until the owner approves
                OnPropertyChanged();
                return;
            }
            AppMessage = _ui.SetLook(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(LookIntroduced));   // a switch that happened retires the new look's banner
        }
    }

    /// <summary>Aero is by request (0.10.7) and the owner hasn't approved this PC.</summary>
    public bool AeroLocked => !_ui.Current.AeroApproved;

    /// <summary>Request Aero, its id and where it stands, for the Look row while locked; null in tests without it.</summary>
    public AeroAccess? Aero { get; }

    /// <summary>Approved or revoked: the lock and, after a revoke out of Aero, the look show again.</summary>
    private void OnAeroLockChanged()
    {
        OnPropertyChanged(nameof(AeroLocked));
        OnPropertyChanged(nameof(Look));
        OnPropertyChanged(nameof(LookIntroduced));
    }

    /// <summary>Aero's glass (Aero look design §3), chosen as a whole by the Glass section: saved in range, then raised, so
    /// the look repaints from what was kept. The same settings again save nothing.</summary>
    public GlassSettings Glass
    {
        get => _ui.Current.Glass;
        set
        {
            if (value == _ui.Current.Glass) return;
            AppMessage = _ui.SetGlass(value);
            OnPropertyChanged();
        }
    }

    /// <summary>The watts overlay's choices (Aero look design §5), from the Overlay section, the tray and the overlay's own
    /// menu: saved in range, then raised, so the overlay shows, hides or moves from what was kept.</summary>
    public OverlaySettings Overlay
    {
        get => _ui.Current.Overlay;
        set
        {
            if (value == _ui.Current.Overlay) return;
            AppMessage = _ui.SetOverlay(value);
            OnPropertyChanged();
        }
    }

    /// <summary>Aero's Settings, Glass section (Aero look design §3): each of <see cref="Glass"/>'s fields for its own
    /// control, each change saved through <see cref="Glass"/>.</summary>
    public GlassSection GlassSection { get; }

    /// <summary>Aero's Settings, Overlay section (Aero look design §5), each change saved through <see cref="Overlay"/>.</summary>
    public OverlaySection OverlaySection { get; }

    /// <summary>The watts overlay on, or off again, keeping its place (Aero look design §5): Aero's top-bar button.</summary>
    public ICommand ToggleOverlay { get; }

    /// <summary>The one-time banner about the new look is retired (Midnight look design §1): by its buttons or any switch.</summary>
    public bool LookIntroduced => _ui.Current.LookIntroduced;

    /// <summary>The look the one-time move to Aero left (Aero look design §1), where Aero's banner's Switch back goes; null
    /// when it left none.</summary>
    public Look? LookBeforeAero => _ui.Current.LookBeforeAero;

    /// <summary>The banner's Got it, or its Switch back before the switch: never again, in either look.</summary>
    public void IntroduceLook()
    {
        if (LookIntroduced) return;
        AppMessage = _ui.IntroduceLook();
        OnPropertyChanged(nameof(LookIntroduced));
    }

    /// <summary>The Aero intro video has autoplayed once (Plan S intro); it never autoplays again.</summary>
    public bool AeroIntroSeen => _ui.Current.AeroIntroSeen;

    /// <summary>The intro's automatic start: counted once, and saved.</summary>
    public void SeeAeroIntro()
    {
        if (AeroIntroSeen) return;
        AppMessage = _ui.SeeAeroIntro();
        OnPropertyChanged(nameof(AeroIntroSeen));
    }

    /// <summary>Where Aero's window was left (0.10.1): spread or not, and its smaller layout's bounds; null before it
    /// was ever closed.</summary>
    public AeroPlacement? AeroPlacement => _ui.Current.AeroWindow;

    /// <summary>Saves where Aero's window is left. A file that can't be written loses only this, so nothing is said.</summary>
    public void PlaceAero(AeroPlacement placement) => _ui.PlaceAero(placement);

    /// <summary>Applies when ticked.</summary>
    public bool StartWithWindows
    {
        get => _ui.StartsWithWindows;
        set
        {
            if (value == _ui.StartsWithWindows) return;
            AppMessage = _ui.StartWithWindows(value);
            OnPropertyChanged();
        }
    }

    /// <summary>Applies at the next read of the monitors, within a minute.</summary>
    public bool ReadMonitorBrightness
    {
        get => _ui.Current.ReadMonitorBrightness;
        set
        {
            if (value == _ui.Current.ReadMonitorBrightness) return;
            AppMessage = _ui.ReadMonitorBrightness(value);
            OnPropertyChanged();
        }
    }

    /// <summary>"Tell me when an app uses power in the background" (Plan AG): off by default; applies from the next look.</summary>
    public bool BackgroundAlerts
    {
        get => _ui.Current.BackgroundAlerts;
        set
        {
            if (value == _ui.Current.BackgroundAlerts) return;
            AppMessage = _ui.SetBackgroundAlerts(value);
            OnPropertyChanged();
        }
    }

    /// <summary>The apps the alerts no longer tell of: "Not for Microsoft Teams and Steam"; null with none.</summary>
    public string? QuietAppsNote => _ui.Current.QuietApps is { Count: > 0 } quiet ? "Not for " + Joined(quiet.Select(app => app.Name).ToList()) : null;

    /// <summary>"Tell me about them again": every app is told of again.</summary>
    public ICommand HearAllApps => _hearAllApps ??= new RelayCommand(() =>
    {
        AppMessage = _ui.HearAllApps();
        OnPropertyChanged(nameof(QuietAppsNote));
    });

    private ICommand? _hearAllApps;

    /// <summary>An alert's window quieted an app: the note says so at once.</summary>
    internal void RefreshQuietApps() => OnPropertyChanged(nameof(QuietAppsNote));

    /// <summary>"A", "A and B", "A, B and C".</summary>
    private static string Joined(IReadOnlyList<string> names)
        => names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];

    /// <summary>Why a preference didn't stick, or null.</summary>
    public string? AppMessage { get => _appMessage; private set => SetProperty(ref _appMessage, value); }

    /// <summary>The Updates row (spec §13).</summary>
    public Updater? Updates { get; }

    /// <summary>How far calibration has got (spec §5).</summary>
    public string Calibration { get => _calibration; private set => SetProperty(ref _calibration, value); }

    /// <summary>The reset was pressed once; it waits for Reset or Keep.</summary>
    public bool ConfirmingReset { get => _confirmingReset; private set => SetProperty(ref _confirmingReset, value); }

    /// <summary>What the reset asks before it forgets: a laptop learns on battery, a desktop from a measured total (Plan AG).</summary>
    public string ResetQuestion => _chassis == ChassisKind.Desktop
        ? "Forget what was learned from the smart plug, UPS or meter?"
        : "Forget what was learned on battery?";

    public string? CalibrationMessage { get => _calibrationMessage; private set => SetProperty(ref _calibrationMessage, value); }

    public ICommand ResetCalibration { get; }

    public ICommand ConfirmReset { get; }

    public ICommand CancelReset { get; }

    /// <summary>"Service 0.1.0 · 12,345 readings since 15 Sep 2026 07:02".</summary>
    public string ServiceState { get => _serviceState; private set => SetProperty(ref _serviceState, value); }

    public IReadOnlyList<SourceLine> Sources { get => _sources; private set => SetProperty(ref _sources, value); }

    /// <summary>The database's size on disk.</summary>
    public string Database { get => _database; private set => SetProperty(ref _database, value); }

    /// <summary>Why the service's part is empty, or null.</summary>
    public string? Notice { get => _notice; private set => SetProperty(ref _notice, value); }

    public ICommand RunSetup { get; }

    /// <summary>The page is shown: read everything now, and the status every ten seconds until hidden, and the smart plug in
    /// use every few (Plan AG). Call on the UI thread.</summary>
    public void Show()
    {
        _threads.Background(() => _ = ReadAllAsync(refill: true));
        Aero?.Check();   // 0.10.7: where the Aero request stands, each time Settings shows
        _timer ??= _clock.CreateTimer(_ => _ = ReadStatusAsync(), null, StatusEvery, StatusEvery);
        OnPropertyChanged(nameof(QuietAppsNote));   // Plan AG: an alert's window may have quieted an app since
        Service.Plug.Start(_clock);
    }

    public void Hide()
    {
        _timer?.Dispose();
        _timer = null;
        Service.Plug.Stop();
    }

    public void Dispose()
    {
        Tariff.Saved -= ReadTariffs;
        Service.Saved -= OnSaved;
        _link.ConnectionChanged -= OnConnectionChanged;
        if (Aero is not null) Aero.LockChanged -= OnAeroLockChanged;
        Hide();
    }

    /// <summary>The second press of the reset: sends it, and says what came of it.</summary>
    internal async Task ConfirmResetAsync()
    {
        var result = await _link.ResetCalibrationAsync().ConfigureAwait(false);
        _threads.Post(() =>
        {
            ConfirmingReset = false;
            CalibrationMessage = !result.Succeeded ? result.Problem
                : _chassis == ChassisKind.Desktop ? "Calibration reset. The model learns again while a smart plug, UPS or meter measures this PC."
                : "Calibration reset. The model learns again the next time the machine runs on battery.";
        });
        await ReadStatusAsync().ConfigureAwait(false);
    }

    /// <param name="refill">Fill the service form even when it holds values; a reconnect only fills an empty one.</param>
    private async Task ReadAllAsync(bool refill)
    {
        var settings = await _link.GetSettingsAsync().ConfigureAwait(false);
        var status = await _link.GetStatusAsync().ConfigureAwait(false);
        var tariffs = _history.Tariffs();
        var detected = _history.Detected();
        _threads.Post(() =>
        {
            if (settings is not null)
            {
                _chassis = settings.Profile.Chassis;
                OnPropertyChanged(nameof(ResetQuestion));
                if (refill || !Service.IsLoaded) Service.Load(settings);
            }
            Notice = settings is null
                ? "The service isn't running. Its settings appear when it starts; the App's own preferences below work now."
                : null;
            ShowTariffs(tariffs);
            Detected = detected?.Summary(_culture) ?? "Nothing detected yet: the service detects the hardware when it starts.";
            ShowStatus(status);
        });
    }

    /// <summary>The service came up while the screen shows: read it. Raised on the link's thread.</summary>
    private void OnConnectionChanged(bool connected)
    {
        if (connected && _timer is not null) _threads.Background(() => _ = ReadAllAsync(refill: false));
    }

    private async Task ReadStatusAsync()
    {
        var status = await _link.GetStatusAsync().ConfigureAwait(false);
        _threads.Post(() => ShowStatus(status));
    }

    /// <summary>The service took the settings the form sent. The form is left as it is, since the user may have changed it
    /// since; the calibration line speaks of the chassis sent, from the status read again now while the screen shows.
    /// Raised on the UI thread.</summary>
    private void OnSaved(ServiceSettings settings)
    {
        _chassis = settings.Profile.Chassis;
        OnPropertyChanged(nameof(ResetQuestion));
        if (_timer is not null) _threads.Background(() => _ = ReadStatusAsync());
    }

    private void ReadTariffs()
    {
        var tariffs = _history.Tariffs();
        _threads.Post(() => ShowTariffs(tariffs));
    }

    private void ApplyRegionCo2()
    {
        var grid = GridFactors.Suggested(_region());
        var kg = Math.Round(grid.Grams / 1000, 2);
        Co2 = kg.ToString("0.00", _culture);
        var who = grid == GridFactors.World ? "the world's" : $"{grid.Country}'s";
        Co2Message = _ui.UseCo2(kg)
            ?? $"Saved {who} figure, {grid.Grams.ToString("0", _culture)} g per kWh ({grid.Source}, {grid.Year.ToString(CultureInfo.InvariantCulture)}).";
    }

    private void ApplyCo2()
    {
        const NumberStyles plain = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowDecimalPoint;
        if (!double.TryParse(Co2, plain, _culture, out var factor) && !double.TryParse(Co2, plain, CultureInfo.InvariantCulture, out factor))
        {
            Co2Message = "Type the kilograms of CO₂ per kWh as a number, like 0.40.";
            return;
        }
        Co2Message = _ui.UseCo2(factor) ?? "Saved.";
    }

    private void ShowTariffs(IReadOnlyList<Tariff>? tariffs)
        => TariffHistory = tariffs is null
            ? []
            : [.. tariffs.OrderByDescending(t => t.EffectiveFrom).Select(t =>
                $"From {TimeZoneInfo.ConvertTime(t.EffectiveFrom, _zone).ToString("d MMM yyyy", _culture)} · {Money.Rate(t.PricePerKwh, t.Currency, _culture)} / kWh")];

    private void ShowStatus(ServiceStatus? status)
    {
        Privacy.Apply(status?.Sharing);
        Household.Apply(status?.Household);
        Service.Plug.ShowStatus(status);                             // a service from before smart plugs shows no plug section
        if (status is null)
        {
            ServiceState = "The service isn't running.";
            Calibration = "Unknown while the service isn't running.";
            Sources = [];
            Database = Format.Missing;
            return;
        }
        Service.ShowMonitors(status.Monitors ?? []);                 // a service from before monitors lists none
        Service.ShowPowerDevices(status.PowerDevices ?? []);         // and one from before power devices reads none
        Service.ShowNut(status.Sources);
        var c = status.Calibration;
        var learned = Format.Duration(c.BatterySeconds / 3600.0);   // seconds on battery, whatever the tick rate
        // The battery on a desktop is a UPS, which powers more than the machine, so a desktop's readings never use it: a desktop
        // learns from a measured total instead (Plan AG).
        Calibration = _chassis == ChassisKind.Desktop
            ? DesktopCalibration(status)
            : c.TrustedBuckets > 0
                ? $"Learned from {learned} on battery; {c.TrustedBuckets.ToString(_culture)} of {c.Buckets.ToString(_culture)} brightness levels trusted"
                  + (c.RestPerCpuWatt is { } share ? $"; the rest of the laptop adds {share.ToString("0.00", _culture)} W for each CPU watt." : ".")
                : $"Learning on battery: {learned} of {Format.Duration(c.SecondsNeeded / 3600.0)} needed.";
        ServiceState = $"Service {status.Version.Split('+')[0]} · {status.Ticks.ToString("N0", _culture)} readings since "
                       + TimeZoneInfo.ConvertTime(status.StartedAt, _zone).ToString("d MMM yyyy HH:mm", _culture);
        Sources = [.. status.Sources.Select(Line)];
        var megabytes = status.DatabaseBytes / (1024.0 * 1024.0);
        Database = (megabytes < 10 ? megabytes.ToString("0.0", _culture) : megabytes.ToString("0", _culture)) + " MB";
    }

    /// <summary>
    /// How far a desktop has learned its draw at the wall from a smart plug, a UPS or a power meter (Plan AG): what it learned
    /// and what the PC draws for each watt the model counts, once anything is trusted; how far it has got while learning; and
    /// otherwise that a measured total gives its readings now, or that nothing has measured it yet. A service from before
    /// sends nothing of it, which reads as nothing learned.
    /// </summary>
    private string DesktopCalibration(ServiceStatus status)
    {
        if (status.Calibration.Wall is { TrustedBuckets: > 0 } learned)
        {
            return $"Learned from {Format.Duration(learned.Seconds / 3600.0)} of readings by a smart plug, UPS or meter, so its readings stay calibrated without one"
                   + (learned.PerModelWatt is { } slope ? $"; the PC draws {slope.ToString("0.00", _culture)} W at the wall for each watt the model counts." : ".");
        }
        if (status.Calibration.Wall is { } learning)
        {
            return $"Learning from what measures this PC: {Format.Duration(learning.Seconds / 3600.0)} of {Format.Duration(learning.SecondsNeeded / 3600.0)} needed.";
        }
        return status.Last?.Quality == Quality.Measured
            ? "A smart plug, UPS or meter measures its readings."
            : "A desktop learns from a smart plug, UPS or power meter while one measures it. None has yet, so its readings are estimated.";
    }

    internal static SourceLine Line(SourceStatus source)
    {
        var name = source.Name switch
        {
            "windows-estimates" => "Windows' own estimates",            // Plan AG: how far Windows' estimates by app agree
            "windows-model" => "Windows' power model",                    // and the power model tables Windows keeps
            "energy-meter" => "Processor energy meter",
            "battery" => "Battery",
            "cpu-load" => "Processor load",
            "nvidia-gpu" => "NVIDIA graphics",
            "amd-gpu" => "AMD graphics",
            "arc-gpu" => "Intel Arc graphics",
            "gpu-load" => "Graphics load",
            "display" => "Display brightness",
            "activity" => "Display and lock state",
            "ups" => "UPS",
            "power-supply" => "Power supply",
            "plug" => "Smart plug",
            _ => source.Name,
        };
        if (!source.Supported) return new SourceLine(name, "not on this machine", source.Unavailable ?? "");
        if (source.Failures > 0) return new SourceLine(name, $"failing ({source.Failures})", source.LastError ?? "");
        // Supported, but nothing to show yet: a UPS not yet found on USB says so here rather than passing for "working".
        return !string.IsNullOrEmpty(source.Unavailable)
            ? new SourceLine(name, "note", source.Unavailable)
            : new SourceLine(name, "working", "");
    }
}
