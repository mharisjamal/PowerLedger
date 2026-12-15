using System.Runtime.InteropServices;

namespace PowerLedger.Sensors;

/// <summary>Whose apps Windows' estimates cover.</summary>
public enum EstimateScope
{
    /// <summary>Every account's: how the service, as LocalSystem, reads them.</summary>
    Everyone,

    /// <summary>Only the account asking: all an account that is no administrator is given.</summary>
    ThisAccount,
}

/// <summary>What one read of Windows' estimates gave.</summary>
/// <param name="Problem">Why nothing could be read, for the status screen; null when the read worked.</param>
/// <param name="Lasting">Whether the problem lasts as long as this Windows does, as with a Windows without the call,
/// rather than passing, as with Windows not answering this time.</param>
public sealed record EstimateRead(IReadOnlyList<EstimateRecord> Records, EstimateScope Scope, string? Problem, bool Lasting = false)
{
    public static EstimateRead Failed(string problem, bool lasting = false) => new([], EstimateScope.ThisAccount, problem, lasting);
}

/// <summary>Windows' own estimates of each app's energy (Plan AG).</summary>
public interface IWindowsEstimates
{
    /// <summary>The records that end between <paramref name="from"/> and <paramref name="to"/>.</summary>
    EstimateRead Read(DateTimeOffset from, DateTimeOffset to);
}

/// <summary>
/// Reads Windows' own Energy Estimation Engine (E3) records from the System Resource Usage Monitor through srumapi.dll's
/// SruQueryStats (Plan AG), the call Windows' own Settings page for battery use and powercfg's /srumutil make: provider 7,
/// E3's (eeutil.dll's "e3"); a time range as two SYSTEMTIMEs in UTC; scope 2 for every account ("all"), which needs an
/// administrator, falling back to 1 for the account asking ("user"); and a record set freed with SruFreeRecordSet. Windows
/// keeps a record for each app and state about once an hour, and the last hour's minute by minute until it folds them.
/// The call is undocumented, so it is made only where its layout was read and checked (64-bit Windows 11 24H2 and later,
/// build 26100 on), on a thread of its own in the COM apartment it needs, with a time limit; a later layout is skipped
/// rather than misread (<see cref="SrumRecordSet"/>). Nothing it reads is ever shared or sent.
/// </summary>
public sealed partial class SrumEstimates : IWindowsEstimates
{
    /// <summary>E3's provider, as eeutil.dll numbers it.</summary>
    public const uint EnergyEstimation = 7;

    /// <summary>The first Windows build whose SRUM layout was checked.</summary>
    public const int FirstBuild = 26100;

    private const uint Everyone = 2;
    private const uint ThisAccount = 1;
    private const uint AccessDenied = 5;
    private const uint MultiThreaded = 0;

    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(1);
    private int _busy;

    /// <summary>Whether this Windows is one the call is made on.</summary>
    public static bool Supported => OperatingSystem.IsWindows() && Environment.Is64BitProcess && Environment.OSVersion.Version.Build >= FirstBuild;

    public EstimateRead Read(DateTimeOffset from, DateTimeOffset to)
    {
        if (!Supported) return EstimateRead.Failed("Windows' estimates are read on 64-bit Windows 11 24H2 and later.", lasting: true);
        // One read at a time: one Windows never answered is never joined by another.
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return EstimateRead.Failed("Windows has not answered the last request yet.");
        EstimateRead? result = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = ReadHere(from, to);
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                result = EstimateRead.Failed("This Windows has no estimates to read.", lasting: true);
            }
            catch (Exception error)
            {
                // A thread of its own: anything thrown here would end the service.
                result = EstimateRead.Failed($"Windows' estimates could not be read ({error.GetType().Name}).");
            }
            finally
            {
                Volatile.Write(ref _busy, 0);
            }
        })
        { IsBackground = true, Name = "PowerLedger Windows estimates" };
        thread.Start();
        return thread.Join(Limit) ? result ?? EstimateRead.Failed("Windows gave no answer.") : EstimateRead.Failed("Windows did not answer within a minute.");
    }

    /// <summary>The read itself, on a thread that joins the COM apartment srumapi.dll needs and leaves it after.</summary>
    private static unsafe EstimateRead ReadHere(DateTimeOffset from, DateTimeOffset to)
    {
        var joined = CoInitializeEx(0, MultiThreaded);
        try
        {
            var start = SystemTime.Of(from);
            var end = SystemTime.Of(to);
            nint set = 0;
            var scope = EstimateScope.Everyone;
            var status = SruQueryStats(EnergyEstimation, &start, &end, Everyone, &set);
            if (status == AccessDenied)
            {
                scope = EstimateScope.ThisAccount;
                status = SruQueryStats(EnergyEstimation, &start, &end, ThisAccount, &set);
            }
            if (status != 0) return EstimateRead.Failed($"Windows would not give its estimates (error {status}).");
            try
            {
                return new EstimateRead(SrumRecordSet.Read(set), scope, null);
            }
            finally
            {
                if (set != 0) SruFreeRecordSet(set);
            }
        }
        finally
        {
            if (joined >= 0) CoUninitialize();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTime
    {
        public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;

        public static SystemTime Of(DateTimeOffset time)
        {
            var t = time.UtcDateTime;
            return new SystemTime
            {
                Year = (ushort)t.Year, Month = (ushort)t.Month, DayOfWeek = (ushort)t.DayOfWeek, Day = (ushort)t.Day,
                Hour = (ushort)t.Hour, Minute = (ushort)t.Minute, Second = (ushort)t.Second, Milliseconds = (ushort)t.Millisecond,
            };
        }
    }

    [LibraryImport("srumapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial uint SruQueryStats(uint provider, SystemTime* start, SystemTime* end, uint scope, nint* recordSet);

    [LibraryImport("srumapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void SruFreeRecordSet(nint recordSet);

    [LibraryImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CoInitializeEx(nint reserved, uint concurrency);

    [LibraryImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void CoUninitialize();
}
