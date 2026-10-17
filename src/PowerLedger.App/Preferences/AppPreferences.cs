using System.IO;

namespace PowerLedger.App;

/// <summary>What only the App cares about, as Settings and the wizard change it. Each change applies at once and is saved
/// to ui.json; a method returns null when all went well, and otherwise says what went wrong.</summary>
internal interface IUiSettings
{
    UiPreferences Current { get; }

    bool StartsWithWindows { get; }

    string? Choose(ThemeChoice theme);

    /// <summary>Switches the window to <paramref name="look"/>, then saves it (Midnight look design §1), with the new look
    /// counted as introduced: whoever switches knows there are two. When the new window can't open, the old one stays,
    /// the choice is left as it was, and the answer says why.</summary>
    string? SetLook(Look look);

    /// <summary>Keeps the id this PC asked for Aero under (<see cref="UiPreferences.AeroRequestId"/>).</summary>
    string? SetAeroRequestId(string id);

    /// <summary>Keeps what the server last said of this PC's Aero request (0.10.7). Approval only unlocks: the look stays
    /// as it is. A revoke locks Aero again and, when the window is in Aero, switches it to Midnight.</summary>
    string? SetAeroApproved(bool approved);

    /// <summary>Retires the one-time banner about the new look for good (<see cref="UiPreferences.LookIntroduced"/>).</summary>
    string? IntroduceLook();

    /// <summary>Remembers that the Aero intro video autoplayed once (<see cref="UiPreferences.AeroIntroSeen"/>).</summary>
    string? SeeAeroIntro();

    string? UseCo2(double kgPerKwh);

    string? StartWithWindows(bool enabled);

    /// <summary>Whether the App reads the monitors' brightness; the next scheduled read follows it.</summary>
    string? ReadMonitorBrightness(bool enabled);

    /// <summary>Remembers that the tray announced <paramref name="version"/>.</summary>
    string? Announced(string version);

    /// <summary>Remembers that <paramref name="version"/> ran.</summary>
    string? Ran(string version);

    string? FinishFirstRun();

    /// <summary>N2's signed-in e-mail, kept in ui.json only (households design §7); null once signed out.</summary>
    string? SetSignedInEmail(string? email);

    /// <summary>What the Dashboard's Energy used card covers, as its period menu chose it.</summary>
    string? SetEnergyPeriod(EnergyPeriod period);

    /// <summary>Saves Aero's glass as Settings' Glass section chose it, put in range first (Aero look design §3). The look
    /// repaints from <see cref="SettingsViewModel.Glass"/>, which raises its change, not from here.</summary>
    string? SetGlass(GlassSettings glass);

    /// <summary>Saves the watts overlay's choices, put in range first (Aero look design §5).</summary>
    string? SetOverlay(OverlaySettings overlay);

    /// <summary>Remembers where Aero's window was left (<see cref="UiPreferences.AeroWindow"/>); nothing is written when
    /// it is where it was.</summary>
    string? PlaceAero(AeroPlacement placement);

    /// <summary>Stamps <see cref="UiPreferences.FirstRunAt"/> with now when the first run is done but nothing stamped it
    /// yet: an install from before this field existed. Does nothing before the first run finishes, or once stamped.</summary>
    string? EnsureFirstRunAt();

    /// <summary>Whether the App tells of an app using power in the background (Plan AG).</summary>
    string? SetBackgroundAlerts(bool enabled);

    /// <summary>"Not for this app" (Plan AG): the app keyed <paramref name="key"/> is never told of again, listed in
    /// Settings by <paramref name="name"/>; once, however often asked.</summary>
    string? QuietApp(string key, string name);

    /// <summary>Every app is told of again (Plan AG).</summary>
    string? HearAllApps();

    /// <summary>Remembers that the app keyed <paramref name="key"/> was told of on <paramref name="day"/> (Plan AG); a new
    /// day starts the list afresh.</summary>
    string? AlertShown(DateOnly day, string key);
}

/// <summary>
/// The App's live preferences. A theme goes to <paramref name="applyTheme"/>, a CO₂ factor to <paramref name="applyCo2"/>
/// (the screens that show CO₂), starting with Windows to the Run entry, and a look to <paramref name="switchLook"/>
/// (the look switcher, which answers with a message when the new window can't open; none means nothing to switch); each
/// is then saved. A change applies even when ui.json cannot be written, and the answer says so.
/// </summary>
internal sealed class AppPreferences(
    UiPreferencesStore store, UiPreferences initial, Action<ThemeChoice> applyTheme, Action<double> applyCo2, StartWithWindows autostart,
    Func<Look, string?>? switchLook = null) : IUiSettings
{
    public UiPreferences Current { get; private set; } = initial;

    public bool StartsWithWindows => autostart.IsEnabled;

    public string? Choose(ThemeChoice theme)
    {
        applyTheme(theme);
        return Save(Current with { Theme = theme });
    }

    public string? SetLook(Look look)
    {
        if (look == Look.Aero && !Current.AeroApproved) return AeroAccess.Locked;   // by request: nothing switches
        if (switchLook?.Invoke(look) is { } problem) return problem;   // the old window stays, and so does the saved choice
        return Save(Current with { Look = look, LookIntroduced = true });
    }

    public string? SetAeroRequestId(string id) => id == Current.AeroRequestId ? null : Save(Current with { AeroRequestId = id });

    public string? SetAeroApproved(bool approved)
    {
        if (approved == Current.AeroApproved) return null;
        var saved = Save(Current with { AeroApproved = approved });
        if (approved || Current.Look != Look.Aero) return saved;
        // Revoked while in Aero: Midnight, saved even if its window won't open, so the next start isn't Aero either.
        var problem = switchLook?.Invoke(Look.Midnight);
        return Save(Current with { Look = Look.Midnight, LookIntroduced = true }) ?? problem ?? saved;
    }

    public string? IntroduceLook() => Current.LookIntroduced ? null : Save(Current with { LookIntroduced = true });

    public string? SeeAeroIntro() => Current.AeroIntroSeen ? null : Save(Current with { AeroIntroSeen = true });

    public string? UseCo2(double kgPerKwh)
    {
        if (!(double.IsFinite(kgPerKwh) && kgPerKwh >= 0 && kgPerKwh < UiPreferences.MaxCo2KgPerKwh))
            return $"A grid's intensity is between 0 and {UiPreferences.MaxCo2KgPerKwh:0} kg of CO₂ per kWh.";
        applyCo2(kgPerKwh);
        return Save(Current with { Co2KgPerKwh = kgPerKwh });
    }

    public string? StartWithWindows(bool enabled)
    {
        try
        {
            autostart.Set(enabled);
            return null;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return "Couldn't change starting with Windows: " + error.Message;
        }
    }

    public string? ReadMonitorBrightness(bool enabled) => Save(Current with { ReadMonitorBrightness = enabled });

    public string? Announced(string version) => Save(Current with { AnnouncedVersion = version });

    public string? Ran(string version) => Save(Current with { LastVersion = version });

    public string? FinishFirstRun() => Save(Current with { FirstRunDone = true, FirstRunAt = Current.FirstRunAt ?? DateTimeOffset.UtcNow });

    public string? SetSignedInEmail(string? email) => Save(Current with { SignedInEmail = email });

    public string? SetEnergyPeriod(EnergyPeriod period) => Save(Current with { EnergyPeriod = period });

    public string? SetGlass(GlassSettings glass) => Save(Current with { Glass = glass.Sanitised() });

    public string? SetOverlay(OverlaySettings overlay) => Save(Current with { Overlay = overlay.Sanitised() });

    public string? PlaceAero(AeroPlacement placement)
        => placement.Sanitised() is { } kept && kept != Current.AeroWindow ? Save(Current with { AeroWindow = kept }) : null;

    public string? EnsureFirstRunAt()
        => Current.FirstRunDone && Current.FirstRunAt is null ? Save(Current with { FirstRunAt = DateTimeOffset.UtcNow }) : null;

    public string? SetBackgroundAlerts(bool enabled) => enabled == Current.BackgroundAlerts ? null : Save(Current with { BackgroundAlerts = enabled });

    public string? QuietApp(string key, string name)
        => Current.QuietApps.Any(app => app.Key == key) || Current.QuietApps.Count >= UiPreferences.MostQuietApps
            ? null
            : Save(Current with { QuietApps = [.. Current.QuietApps, new QuietApp(key, name)] });

    public string? HearAllApps() => Current.QuietApps.Count == 0 ? null : Save(Current with { QuietApps = [] });

    public string? AlertShown(DateOnly day, string key) => Save(Current with { AlertsShown = BackgroundAlerts.Shown(Current.AlertsShown, day, key) });

    /// <summary>Spec §9: starting with Windows is on by default. Until the first run is done the App turns it on as it
    /// starts, as the user who runs it (the installer can't: it runs as the elevating account); after that it is left
    /// as the user set it.</summary>
    public void ApplyFirstRunDefaults()
    {
        if (Current.FirstRunDone || autostart.IsEnabled) return;
        StartWithWindows(true);
    }

    private string? Save(UiPreferences next)
    {
        Current = next;
        try
        {
            store.Save(next);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "Couldn't save your preferences: " + error.Message;
        }
    }
}
