namespace PowerLedger.Core;

/// <summary>
/// One app's part in a time away (Plan AG): what it was given while nobody was at the PC, and how long it kept the PC busy
/// then, the time of the looks in which it drew at least <see cref="AwayStretch.BusyWatts"/> above rest.
/// </summary>
/// <param name="Key">See <see cref="AppKeys"/>: an app's, or <see cref="AppKeys.Windows"/> for Windows' own.</param>
/// <param name="Name">What the App shows.</param>
/// <param name="Path">The image the App takes the icon from; null where there is none.</param>
/// <param name="Wh">Its processor and graphics energy while nobody was there, on the bands' own scale.</param>
/// <param name="BusySeconds">How long it kept the PC busy while nobody was there.</param>
/// <param name="User">Who ran it (<see cref="AppUsers"/>).</param>
public sealed record AwayApp(string Key, string Name, string? Path, double Wh, double BusySeconds, int User = AppUsers.Machine);

/// <summary>
/// The last time nobody was at the PC for at least <see cref="AwayStretch.Shortest"/> (Plan AG): from the first tick with
/// nobody there to the last before someone came back or the service stopped, and the apps given most of its energy, most
/// first. The service keeps it in its settings table under <see cref="SettingsKey"/>, where the App reads it for the "While
/// you were away" card. Never shared, never synced.
/// </summary>
public sealed record AwayTime(DateTimeOffset From, DateTimeOffset To, IReadOnlyList<AwayApp> Apps)
{
    /// <summary>Where the service keeps it, in its settings table.</summary>
    public const string SettingsKey = "apps.away";
}

/// <summary>
/// A time away as the service gathers it (Plan AG): it opens with the first tick with nobody at the PC and runs to the
/// latest; each look gives every app what it was given of that time. A sleep while it is open leaves it open, so a PC that
/// sleeps and wakes with nobody there is one time away. <see cref="Close"/> ends it, and keeps it when it lasted long
/// enough to be a time away. Single-threaded.
/// </summary>
public sealed class AwayStretch
{
    /// <summary>An app drawing at least this above rest over a look kept the PC busy through it.</summary>
    public const double BusyWatts = 1;

    /// <summary>A time away shorter than this is no time away: a coffee, or a long read without touching anything.</summary>
    public static readonly TimeSpan Shortest = TimeSpan.FromMinutes(10);

    /// <summary>The most apps a time away is kept with.</summary>
    public const int MostApps = 10;

    private readonly Dictionary<(int User, string Key), Part> _apps = [];
    private DateTimeOffset? _from;
    private DateTimeOffset _to;

    /// <summary>A time away is under way.</summary>
    public bool IsOpen => _from is not null;

    /// <summary>A tick of <paramref name="seconds"/> that ended at <paramref name="end"/> with nobody at the PC: the first
    /// opens a time away, from the tick's start, and each runs it on to the tick's end.</summary>
    public void Away(DateTimeOffset end, double seconds)
    {
        _from ??= end - TimeSpan.FromSeconds(Math.Max(0, seconds));
        _to = end;
    }

    /// <summary>What <paramref name="app"/> was given of a look's time away: <paramref name="wh"/> over
    /// <paramref name="seconds"/> of it, which it kept the PC busy through when that came to at least
    /// <see cref="BusyWatts"/>. Nothing while no time away is under way.</summary>
    public void Give(AppTotals app, double wh, double seconds)
    {
        if (!IsOpen || !(wh > 0) || !double.IsFinite(wh) || !(seconds > 0) || !double.IsFinite(seconds)) return;
        if (!_apps.TryGetValue((app.User, app.Key), out var part)) _apps[(app.User, app.Key)] = part = new Part();
        part.App = app;
        part.Wh += wh;
        if (wh * 3600 / seconds >= BusyWatts) part.BusySeconds += seconds;
    }

    /// <summary>Ends the time away under way: what it came to, its <see cref="MostApps"/> apps given most first, when it
    /// lasted at least <see cref="Shortest"/>; null otherwise, or with none under way. The next starts afresh either way.</summary>
    /// <param name="name">An app's name, for one that is no special key.</param>
    public AwayTime? Close(Func<AppTotals, string> name)
    {
        if (_from is not { } from)
        {
            _apps.Clear();
            return null;
        }
        AwayTime? away = null;
        if (_to - from >= Shortest)
        {
            var apps = _apps.Values
                .OrderByDescending(part => part.Wh)
                .ThenBy(part => part.App.Key, StringComparer.Ordinal)
                .Take(MostApps)
                .Select(part => new AwayApp(
                    part.App.Key, AppKeys.SpecialName(part.App.Key) ?? name(part.App), part.App.Path, part.Wh, part.BusySeconds, part.App.User))
                .ToList();
            away = new AwayTime(from, _to, apps);
        }
        _from = null;
        _apps.Clear();
        return away;
    }

    /// <summary>One app's part so far: its totals of the newest hour, for its key, name, path and who ran it.</summary>
    private sealed class Part
    {
        public AppTotals App = null!;
        public double Wh;
        public double BusySeconds;
    }
}
