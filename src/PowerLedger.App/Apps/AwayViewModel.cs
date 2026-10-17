using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using PowerLedger.Core;
using PowerLedger.Storage;

namespace PowerLedger.App;

/// <summary>The "While you were away" card's read-only view of the database (Plan AG). Local only, as the Apps page is.</summary>
internal interface IAwayHistory
{
    /// <summary>The last time nobody was at the PC as the service kept it, the viewer's own apps and the machine's named and
    /// everyone else's pooled; null before there was one, or when the database cannot be read.</summary>
    AwayTime? LastAway();
}

/// <summary>One app on the card: "Microsoft Teams", "Kept your PC busy for 2 h 10 m", "40 Wh".</summary>
/// <param name="Spoken">What a screen reader says for the line.</param>
internal sealed record AwayRow(string Key, string Name, string? Path, AppGlyph Glyph, string Busy, string Energy, string Spoken);

/// <summary>The "While you were away" card as every look shows it (Plan AG).</summary>
/// <param name="When">"Yesterday, 23:10 to today, 07:05"; empty before there was a time away.</param>
/// <param name="Rows">The apps that kept the PC busy, most energy first, at most <see cref="AwayViewModel.MostRows"/>.</param>
/// <param name="Empty">Why there are no rows; null with rows.</param>
internal sealed record AwayCard(string When, IReadOnlyList<AwayRow> Rows, string? Empty)
{
    public static AwayCard Reading { get; } = new("", [], "Reading the history");

    /// <summary>Always true: the views bind their card's visibility to it, so one without a card to show stays hidden.</summary>
    public bool Shows => true;
}

/// <summary>
/// The "While you were away" card (Plan AG) on Aero's Insights, Midnight's Dashboard and Classic's Now: the apps that kept
/// the PC busy the last time nobody was at it, each with how long and how much. It reads off the UI thread as a page that
/// holds it shows and every <see cref="RefreshEvery"/> while it does; a read a newer one overtook is dropped.
/// </summary>
internal sealed class AwayViewModel(IAwayHistory history, UiThreads threads, TimeProvider clock, TimeZoneInfo zone, CultureInfo culture) : ObservableObject
{
    /// <summary>A time away is kept once someone is back; a few minutes is soon enough to show it.</summary>
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(5);

    /// <summary>The most apps the card names.</summary>
    public const int MostRows = 3;

    /// <summary>An app busy for less than this while nobody was there kept nothing busy worth a line.</summary>
    public const double LeastBusySeconds = 60;

    private const string NoneYet = "Nothing yet. After a time away, the apps that kept your PC busy show here.";
    private const string NothingBusy = "Nothing kept your PC busy while you were away.";

    private AwayCard _card = AwayCard.Reading;
    private ITimer? _timer;
    private int _reads;

    public AwayCard Card { get => _card; private set => SetProperty(ref _card, value); }

    /// <summary>A page holding the card shows: read now, and every <see cref="RefreshEvery"/> until it hides. Call on the UI
    /// thread.</summary>
    public void Show()
    {
        Refresh();
        _timer ??= clock.CreateTimer(_ => threads.Post(Refresh), null, RefreshEvery, RefreshEvery);
    }

    public void Hide()
    {
        _timer?.Dispose();
        _timer = null;
    }

    /// <summary>Reads off the UI thread; a read a newer one overtook is dropped. Call on the UI thread.</summary>
    internal void Refresh()
    {
        var read = ++_reads;
        var now = clock.GetUtcNow();
        threads.Background(() =>
        {
            var away = history.LastAway();
            threads.Post(() =>
            {
                if (read == _reads) Card = Word(away, now);
            });
        });
    }

    private AwayCard Word(AwayTime? away, DateTimeOffset now)
    {
        if (away is null) return new AwayCard("", [], NoneYet);
        var rows = away.Apps
            .Where(app => app.BusySeconds >= LeastBusySeconds && app.Wh > 0)
            .Take(MostRows)
            .Select(Row)
            .ToList();
        return new AwayCard(When(away.From, away.To, now), rows, rows.Count == 0 ? NothingBusy : null);
    }

    private AwayRow Row(AwayApp app)
    {
        var energy = Energy(app.Wh, culture);
        var glyph = app.Key switch
        {
            AppKeys.Windows => AppGlyph.System,
            AppQueries.OtherUsersKey => AppGlyph.Users,
            _ when app.Key.StartsWith(AppKeys.PackagePrefix, StringComparison.Ordinal) => AppGlyph.Store,
            _ => AppGlyph.Program,
        };
        var spokenEnergy = energy.Replace(" kWh", " kilowatt-hours", StringComparison.Ordinal).Replace(" Wh", " watt-hours", StringComparison.Ordinal);
        return new AwayRow(
            app.Key, app.Name, app.Path, glyph, $"Kept your PC busy for {Duration(app.BusySeconds)}", energy,
            $"{app.Name} kept your PC busy for {Format.SpokenDuration(app.BusySeconds)}, {spokenEnergy}");
    }

    /// <summary>"Yesterday, 23:10 to today, 07:05", "Today, 12:30 to 13:45", "Thu 15 Oct, 22:00 to Fri 16 Oct, 06:00".</summary>
    private string When(DateTimeOffset from, DateTimeOffset to, DateTimeOffset now)
    {
        var start = TimeZoneInfo.ConvertTime(from, zone);
        var end = TimeZoneInfo.ConvertTime(to, zone);
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        string Day(DateTimeOffset at) => at.Date == today ? "today" : at.Date == today.AddDays(-1) ? "yesterday" : at.ToString("ddd d MMM", culture);
        var said = start.Date == end.Date
            ? $"{Day(start)}, {start.ToString("HH:mm", culture)} to {end.ToString("HH:mm", culture)}"
            : $"{Day(start)}, {start.ToString("HH:mm", culture)} to {Day(end)}, {end.ToString("HH:mm", culture)}";
        return char.ToUpper(said[0], culture) + said[1..];
    }

    /// <summary>A time in hours and minutes: "2 h 10 m", "1 h", "45 m", "under a minute".</summary>
    internal static string Duration(double seconds)
    {
        var minutes = double.IsFinite(seconds) ? (long)Math.Round(Math.Max(0, seconds) / 60) : 0;
        if (minutes == 0) return "under a minute";
        var (hours, rest) = (minutes / 60, minutes % 60);
        static string Of(long n) => n.ToString(CultureInfo.InvariantCulture);
        return hours == 0 ? $"{Of(rest)} m" : rest == 0 ? $"{Of(hours)} h" : $"{Of(hours)} h {Of(rest)} m";
    }

    /// <summary>Energy in watt-hours, whole from 10, a tenth below; kilowatt-hours from 1000: "40 Wh", "2.5 Wh", "1.23 kWh".</summary>
    internal static string Energy(double wh, CultureInfo culture)
    {
        if (!double.IsFinite(wh) || wh < 0.05) return "under 0.1 Wh";
        if (wh >= 1000) return Format.Kwh(wh / 1000, culture) + " kWh";
        return wh.ToString(wh >= 10 ? "0" : "0.0", culture) + " Wh";
    }
}
