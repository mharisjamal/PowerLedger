using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace PowerLedger.App;

/// <summary>The screens of spec §9's rail, Midnight's Dashboard (Midnight look design §2), which stands in for Now there
/// as Now stands in for it in Classic, and Aero's Parts and Insights (Aero look design §1), which only Aero has: the
/// other looks show their landing page for them. Aero's Apps page (Plan AE) the other looks show as their History, which
/// lists the apps in a table.</summary>
internal enum Page
{
    Now,
    Breakdown,
    Report,
    Household,
    Settings,
    Dashboard,
    Parts,
    Insights,
    Apps,
}

/// <summary>The window: which page shows, the screens, the first-run wizard while it runs, and the version in the title bar.</summary>
internal sealed class ShellViewModel : ObservableObject
{
    private Page _page = Page.Now;
    private bool _isSetup;
    private bool _isShown = true;

    public ShellViewModel(
        NowViewModel now, BreakdownViewModel breakdown, ReportViewModel report, HouseholdViewModel household, SettingsViewModel settings,
        WizardViewModel wizard, string version, Updater? updates = null, DashboardViewModel? dashboard = null,
        InsightsViewModel? insights = null, AppsViewModel? apps = null)
    {
        Now = now;
        Breakdown = breakdown;
        Report = report;
        Household = household;
        Settings = settings;
        Wizard = wizard;
        Version = version;
        Updates = updates;
        Dashboard = dashboard;
        Insights = insights;
        Apps = apps;
        Wizard.Finished += EndSetup;
        Settings.SetupRequested += BeginSetup;
        Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.Look)) OnPropertyChanged(nameof(SwitchLookTip));
        };
        Feedback = new RelayCommand(() => FeedbackRequested?.Invoke());
        SwitchLook = new RelayCommand(() => Settings.Look = Settings.Look == Look.Classic ? Look.Midnight : Look.Classic);
    }

    public NowViewModel Now { get; }

    /// <summary>Midnight's landing page (Midnight look design §4); a Classic-only App has none, and shows Now for it.</summary>
    public DashboardViewModel? Dashboard { get; }

    /// <summary>Aero's Insights page (Aero look design §4); without it the page shows the Dashboard, or Now.</summary>
    public InsightsViewModel? Insights { get; }

    /// <summary>Aero's Apps page (Plan AE); without it the page shows History, whose table lists the apps.</summary>
    public AppsViewModel? Apps { get; }

    /// <summary>The title bars' Switch look button: the other look, chosen as in Settings, so the choice is kept.</summary>
    public IRelayCommand SwitchLook { get; }

    /// <summary>What the Switch look button offers.</summary>
    public string SwitchLookTip => Settings.Look == Look.Classic ? "Switch to the Midnight look" : "Switch to the Classic look";

    public BreakdownViewModel Breakdown { get; }

    public ReportViewModel Report { get; }

    public HouseholdViewModel Household { get; }

    public SettingsViewModel Settings { get; }

    public WizardViewModel Wizard { get; }

    public string Version { get; }

    /// <summary>The update card in the rail (spec §13); without one the card stays hidden.</summary>
    public Updater? Updates { get; }

    /// <summary>The rail's Send feedback button.</summary>
    public IRelayCommand Feedback { get; }

    /// <summary>Raised when the rail's Send feedback button is pressed; the App opens the window.</summary>
    public event Action? FeedbackRequested;

    /// <summary>The page shown. A screen that reads history or the service reads while it shows and stops when it does not.</summary>
    public Page Page
    {
        get => _page;
        set
        {
            if (!SetProperty(ref _page, value)) return;
            ShowPage();
            OnPropertyChanged(nameof(Current));
        }
    }

    /// <summary>The wizard has the window: the rail and the screens wait until it is finished.</summary>
    public bool IsSetup
    {
        get => _isSetup;
        private set
        {
            if (!SetProperty(ref _isSetup, value)) return;
            ShowPage();
            OnPropertyChanged(nameof(Current));
        }
    }

    /// <summary>Whether a window shows the shell. Hidden in the tray, no page reads; shown again, the page on show reads
    /// at once.</summary>
    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (SetProperty(ref _isShown, value)) ShowPage();
        }
    }

    public object Current => IsSetup ? Wizard : Page switch
    {
        Page.Now => Now,
        Page.Dashboard => Dashboard ?? (object)Now,
        Page.Parts => Dashboard ?? (object)Now,   // Aero's Parts page draws DashboardViewModel.Parts
        Page.Insights => Insights ?? Dashboard ?? (object)Now,
        Page.Apps => Apps ?? (object)Breakdown,
        Page.Breakdown => Breakdown,
        Page.Report => Report,
        Page.Household => Household,
        _ => Settings,
    };

    /// <summary>Shows the first-run wizard from its first step.</summary>
    public void BeginSetup()
    {
        Wizard.Start();
        IsSetup = true;
    }

    /// <summary>The wizard is done: back to the landing page, Now in Classic, the Dashboard in Midnight and Aero.</summary>
    public void EndSetup()
    {
        _page = Settings.Look != Look.Classic && Dashboard is not null ? Page.Dashboard : Page.Now;
        OnPropertyChanged(nameof(Page));
        IsSetup = false;
    }

    /// <summary>Lets only the screen on show read, and none while the wizard runs or the window is in the tray.</summary>
    private void ShowPage()
    {
        var shown = IsSetup || !IsShown ? (Page?)null : Page;
        if (shown is Page.Dashboard or Page.Parts || (shown == Page.Insights && Insights is null)) Dashboard?.Show();   // as Current has it
        else Dashboard?.Hide();
        if (shown == Page.Insights) Insights?.Show();
        else Insights?.Hide();
        if (shown == Page.Apps) Apps?.Show();
        else Apps?.Hide();
        if (shown == Page.Breakdown || (shown == Page.Apps && Apps is null)) Breakdown.Show();
        else Breakdown.Hide();
        if (shown == Page.Report) Report.Show();
        else Report.Hide();
        if (shown is Page.Household or Page.Dashboard) Household.Show();   // Aero's "Your PCs" and the split by PC stay fresh
        else Household.Hide();
        if (shown == Page.Settings) Settings.Show();
        else Settings.Hide();
        // Plan AG: the "While you were away" card is on Aero's Insights, Midnight's Dashboard and Classic's Now.
        if (shown is Page.Insights or Page.Dashboard or Page.Now) Now.Away?.Show();
        else Now.Away?.Hide();
    }
}
