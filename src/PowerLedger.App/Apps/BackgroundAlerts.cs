using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using PowerLedger.Contracts;
using PowerLedger.Core;

namespace PowerLedger.App;

/// <summary>
/// One app told of (Plan AG): it kept over <see cref="BackgroundAlerts.LeastWatts"/> of working power out of the front
/// for <see cref="BackgroundAlerts.Lasting"/>. <see cref="Title"/> and <see cref="Text"/> are the notification's, within
/// what Windows shows of each: 63 characters of title and 255 of text.
/// </summary>
internal sealed record BackgroundAlert(string Key, string Name, string? Path, double Watts)
{
    private const int TitleRoom = 63;
    private const int TextRoom = 255;
    private const string InBackground = " is using power in the background";
    private const string What = "drawn over 10 W for 10 minutes while other apps were in front.";
    private const string Choices = " Select this to see your apps or to stop these alerts for it.";

    /// <summary>"Microsoft Teams is using power in the background", or without the name when it would not fit.</summary>
    public string Title => Name.Length + InBackground.Length <= TitleRoom ? Name + InBackground : "An app" + InBackground;

    /// <summary>What it did and what selecting the notification offers; the name, when the title has no room for it.</summary>
    public string Text
    {
        get
        {
            if (Name.Length + InBackground.Length <= TitleRoom) return "It has " + What + Choices;
            var room = TextRoom - " has ".Length - What.Length - Choices.Length;
            var name = Name.Length <= room ? Name : Name[..(room - 1)] + "…";
            return name + " has " + What + Choices;
        }
    }
}

/// <summary>
/// The background alerts (Plan AG): off until Settings turns them on. When on, each look's busiest apps (this person's own
/// and the machine's, as <see cref="NowViewModel.LiveApps"/> has them) are watched for one that keeps over
/// <see cref="LeastWatts"/> of working power while not in front, look after look, for <see cref="Lasting"/>; it is told of
/// through <c>notify</c> once a day, and never once the user said "Not for this app". An app in front, at or under the
/// watts, missing from a look, or a gap of more than <see cref="LongestGap"/> between looks, starts its time over. Call on
/// the UI thread.
/// </summary>
internal sealed class BackgroundAlerts(IUiSettings ui, TimeZoneInfo zone, Action<BackgroundAlert> notify)
{
    /// <summary>The working power an app keeps above to be told of.</summary>
    public const double LeastWatts = 10;

    /// <summary>How long it keeps it.</summary>
    public static readonly TimeSpan Lasting = TimeSpan.FromMinutes(10);

    /// <summary>Looks come every five seconds; a longer gap, a sleep or the service gone, vouches for nothing between.</summary>
    public static readonly TimeSpan LongestGap = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, DateTimeOffset> _since = new(StringComparer.Ordinal);
    private readonly List<string> _gone = [];
    private DateTimeOffset? _last;

    /// <summary>A look's busiest apps, taken at <paramref name="at"/>.</summary>
    public void Look(DateTimeOffset at, IReadOnlyList<LiveApp> apps)
    {
        var preferences = ui.Current;
        if (!preferences.BackgroundAlerts)
        {
            _since.Clear();
            _last = null;
            return;
        }
        if (_last is { } last && (at - last > LongestGap || at < last)) _since.Clear();
        _last = at;
        _gone.Clear();
        foreach (var key in _since.Keys)
        {
            if (!Working(apps, key)) _gone.Add(key);
        }
        foreach (var key in _gone) _since.Remove(key);
        foreach (var app in apps)
        {
            if (!InBackground(app)) continue;
            if (!_since.TryGetValue(app.Key, out var since))
            {
                _since[app.Key] = at;
                continue;
            }
            if (at - since >= Lasting) Tell(app, at, preferences);
        }
    }

    /// <summary>The apps told of on <paramref name="day"/> with <paramref name="key"/> among them: added to the day's, or the
    /// day's own when <paramref name="shown"/> is of another.</summary>
    public static AlertsShown Shown(AlertsShown? shown, DateOnly day, string key)
        => shown is { } today && today.Day == day
            ? today.Keys.Contains(key) ? today : today with { Keys = [.. today.Keys, key] }
            : new AlertsShown(day, [key]);

    private static bool InBackground(LiveApp app) => !app.Front && app.Watts > LeastWatts && !AppKeys.IsSpecial(app.Key);

    private static bool Working(IReadOnlyList<LiveApp> apps, string key)
    {
        foreach (var app in apps)
        {
            if (app.Key == key) return InBackground(app);
        }
        return false;
    }

    private void Tell(LiveApp app, DateTimeOffset at, UiPreferences preferences)
    {
        if (preferences.QuietApps.Any(quiet => quiet.Key == app.Key)) return;
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
        if (preferences.AlertsShown is { } shown && shown.Day == day && shown.Keys.Contains(app.Key)) return;
        ui.AlertShown(day, app.Key);
        notify(new BackgroundAlert(app.Key, app.Name, app.Path, app.Watts));
    }
}

/// <summary>
/// The window a background alert opens (Plan AG): what the app did, with "Not for this app", which stops these alerts for
/// it, and "See apps", which opens the Apps page. Either closes it; so does its own close button, which changes nothing.
/// </summary>
internal sealed class BackgroundAlertViewModel
{
    public BackgroundAlertViewModel(BackgroundAlert alert, IUiSettings ui, Action seeApps)
    {
        Heading = alert.Name + " is using power in the background";
        NotForThisApp = new RelayCommand(() =>
        {
            ui.QuietApp(alert.Key, alert.Name);
            Closed?.Invoke();
        });
        SeeApps = new RelayCommand(() =>
        {
            seeApps();
            Closed?.Invoke();
        });
    }

    public string Heading { get; }

    public string Text => "It has drawn over 10 W for 10 minutes while other apps were in front. Choose Not for this app to stop these alerts for it, or turn them all off in Settings.";

    public ICommand NotForThisApp { get; }

    public ICommand SeeApps { get; }

    /// <summary>Answered: the window closes.</summary>
    public event Action? Closed;
}
