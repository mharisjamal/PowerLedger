using PowerLedger.Storage;

namespace PowerLedger.App.Tests;

/// <summary>The apps a test hands out (Plan AE), and the ranges asked for; a day of a PC unless told otherwise.</summary>
internal sealed class FakeAppHistory : IAppHistory
{
    public Func<DateRange, AppsRange?> Answer { get; set; } = range => AppLedgerTests.Day() with { From = range.From, To = range.To };

    public List<DateRange> Reads { get; } = [];

    /// <summary>Windows' own estimates for the apps read (Plan AG); none unless told.</summary>
    public Func<AppsRange, IReadOnlyDictionary<string, WindowsShare>>? Estimates { get; set; }

    public AppsRange? Apps(DateRange range)
    {
        lock (Reads) Reads.Add(range);
        return Answer(range);
    }

    IReadOnlyDictionary<string, WindowsShare> IAppHistory.Estimates(AppsRange apps) => Estimates?.Invoke(apps) ?? new Dictionary<string, WindowsShare>();
}
