namespace PowerLedger.App.Tests;

/// <summary>The App's preferences held in memory, recording each change.</summary>
internal sealed class FakeUiSettings : IUiSettings
{
    /// <summary>Aero approved, as the tests from before the lock (0.10.3) have it; a test of the lock locks it.</summary>
    public UiPreferences Current { get; set; } = UiPreferences.Default with { AeroApproved = true };

    public bool StartsWithWindows { get; private set; } = true;

    public List<string> Changes { get; } = [];

    public string? Choose(ThemeChoice theme)
    {
        Current = Current with { Theme = theme };
        Changes.Add($"theme {theme}");
        return null;
    }

    /// <summary>What <see cref="SetLook"/> answers instead of switching, for a test of a window that won't open.</summary>
    public string? LookProblem { get; set; }

    public string? SetAeroRequestId(string id)
    {
        Current = Current with { AeroRequestId = id };
        Changes.Add($"aero request {id}");
        return null;
    }

    public string? SetAeroApproved(bool approved)
    {
        Current = Current with { AeroApproved = approved };
        Changes.Add($"aero approved {approved}");
        if (!approved && Current.Look == Look.Aero)
        {
            Current = Current with { Look = Look.Midnight, LookIntroduced = true };
            Changes.Add("look Midnight");
        }
        return null;
    }

    public string? SetLook(Look look)
    {
        if (look == Look.Aero && !Current.AeroApproved) return AeroAccess.Locked;
        if (LookProblem is not null) return LookProblem;
        Current = Current with { Look = look, LookIntroduced = true };
        Changes.Add($"look {look}");
        return null;
    }

    public string? IntroduceLook()
    {
        Current = Current with { LookIntroduced = true };
        Changes.Add("look introduced");
        return null;
    }

    public string? SeeAeroIntro()
    {
        Current = Current with { AeroIntroSeen = true };
        Changes.Add("aero intro seen");
        return null;
    }

    public string? UseCo2(double kgPerKwh)
    {
        if (!(kgPerKwh >= 0 && kgPerKwh < UiPreferences.MaxCo2KgPerKwh)) return "refused";
        Current = Current with { Co2KgPerKwh = kgPerKwh };
        Changes.Add($"co2 {kgPerKwh}");
        return null;
    }

    public string? StartWithWindows(bool enabled)
    {
        StartsWithWindows = enabled;
        Changes.Add($"autostart {enabled}");
        return null;
    }

    public string? ReadMonitorBrightness(bool enabled)
    {
        Current = Current with { ReadMonitorBrightness = enabled };
        Changes.Add($"monitor brightness {enabled}");
        return null;
    }

    public string? Announced(string version)
    {
        Current = Current with { AnnouncedVersion = version };
        Changes.Add($"announced {version}");
        return null;
    }

    public string? Ran(string version)
    {
        Current = Current with { LastVersion = version };
        Changes.Add($"ran {version}");
        return null;
    }

    public string? FinishFirstRun()
    {
        Current = Current with { FirstRunDone = true, FirstRunAt = Current.FirstRunAt ?? Now() };
        Changes.Add("first run done");
        return null;
    }

    public string? EnsureFirstRunAt()
    {
        if (!Current.FirstRunDone || Current.FirstRunAt is not null) return null;
        Current = Current with { FirstRunAt = Now() };
        Changes.Add("first run backfilled");
        return null;
    }

    public string? SetSignedInEmail(string? email)
    {
        Current = Current with { SignedInEmail = email };
        Changes.Add($"signed in email {email}");
        return null;
    }

    public string? SetEnergyPeriod(EnergyPeriod period)
    {
        Current = Current with { EnergyPeriod = period };
        Changes.Add($"energy period {period}");
        return null;
    }

    public string? SetGlass(GlassSettings glass)
    {
        Current = Current with { Glass = glass.Sanitised() };
        Changes.Add($"glass {glass.Style}");
        return null;
    }

    public string? SetOverlay(OverlaySettings overlay)
    {
        Current = Current with { Overlay = overlay.Sanitised() };
        Changes.Add($"overlay {(overlay.Enabled ? "on" : "off")} {overlay.Position}");
        return null;
    }

    /// <summary>Kept, not counted among <see cref="Changes"/>: Aero's window saves where it was left as it closes.</summary>
    public string? PlaceAero(AeroPlacement placement)
    {
        Current = Current with { AeroWindow = placement.Sanitised() };
        return null;
    }

    /// <summary>Tests can set this to control what a first run is stamped with; UtcNow otherwise.</summary>
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    public string? SetBackgroundAlerts(bool enabled)
    {
        Current = Current with { BackgroundAlerts = enabled };
        Changes.Add($"background alerts {enabled}");
        return null;
    }

    public string? QuietApp(string key, string name)
    {
        if (Current.QuietApps.All(app => app.Key != key)) Current = Current with { QuietApps = [.. Current.QuietApps, new QuietApp(key, name)] };
        Changes.Add($"quiet {key}");
        return null;
    }

    public string? HearAllApps()
    {
        Current = Current with { QuietApps = [] };
        Changes.Add("hear all apps");
        return null;
    }

    public string? AlertShown(DateOnly day, string key)
    {
        Current = Current with { AlertsShown = BackgroundAlerts.Shown(Current.AlertsShown, day, key) };
        Changes.Add($"alert shown {day} {key}");
        return null;
    }
}
