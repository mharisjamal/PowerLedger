using System.Runtime.InteropServices;

namespace PowerLedger.Sensors;

/// <summary>One reading of a counter Windows keeps as a running count over a running base, as it keeps % Processor
/// Utility: the count gains the busy time weighted by the clock the processor ran at, the base the time that passed.</summary>
/// <param name="Value">The running count.</param>
/// <param name="Base">The running base, which Windows keeps in 32 bits.</param>
internal readonly record struct AverageCount(long Value, long Base);

/// <summary>Windows' % Processor Utility for the whole machine, so a test can stand in for it.</summary>
internal interface IUtilityCounter : IDisposable
{
    /// <summary>The count and base as Windows has them now, or null when it gave nothing this time.</summary>
    AverageCount? Read();
}

/// <summary>
/// The processor's load as Task Manager shows it: <c>\Processor Information(_Total)\% Processor Utility</c>, the busy time
/// weighted by the clock the processor actually ran at over its nominal clock (research 7). A processor busy a quarter of the
/// time at a third of its clock is 8 % utilised, not 25 %, and draws power like it, which is why the power model takes this
/// load where Windows keeps it. Above the nominal clock it passes 100 %, and is then taken as fully loaded.
/// The counter is a PERF_AVERAGE_BULK: its figure is the count's gain over the base's gain between two readings, already in
/// percent. The base is a 32-bit count that wraps (on the development laptop, about every two hours), so its gain is taken
/// modulo 2^32 while it fits in 32 bits.
/// </summary>
internal static partial class ProcessorUtility
{
    internal const string CounterPath = @"\Processor Information(_Total)\% Processor Utility";

    /// <summary>The load between two readings, 0 to 1; null when there is no interval to divide by: the base did not move,
    /// or the count went backwards, as a counter that was reset does.</summary>
    public static double? Load(AverageCount before, AverageCount now)
    {
        var gained = now.Value - before.Value;
        if (gained < 0) return null;

        long elapsed = Fits(before.Base) && Fits(now.Base)
            ? unchecked((uint)now.Base - (uint)before.Base)
            : now.Base - before.Base;
        if (elapsed <= 0) return null;

        return Math.Clamp((double)gained / elapsed / 100, 0, 1);

        static bool Fits(long value) => value is >= 0 and <= uint.MaxValue;
    }

    /// <summary>The machine's utility counter, or null where Windows has none (before Windows 8, or with its performance
    /// counters switched off or damaged), which leaves the load to the busy share of time.</summary>
    public static IUtilityCounter? Open()
    {
        try
        {
            return PdhUtilityCounter.Open(CounterPath);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The counter read through its own Performance Data Helper query, one collection a tick. Its own, not the
    /// energy meter's, so that either works without the other. Single-threaded: the sampling loop owns it.</summary>
    private sealed partial class PdhUtilityCounter : IUtilityCounter
    {
        /// <summary>PERF_AVERAGE_BULK, the type % Processor Utility has. Any other would need another sum.</summary>
        private const uint AverageBulk = 0x40020500;

        /// <summary>PDH_CSTATUS_VALID_DATA and PDH_CSTATUS_NEW_DATA: the counter has a value.</summary>
        private const uint ValidData = 0, NewData = 1;

        private nint _query;
        private readonly nint _counter;

        private PdhUtilityCounter(nint query, nint counter)
        {
            _query = query;
            _counter = counter;
        }

        public static PdhUtilityCounter? Open(string path)
        {
            if (PdhOpenQuery(null, 0, out var query) != 0) return null;
            if (PdhAddEnglishCounter(query, path, 0, out var counter) != 0)
            {
                PdhCloseQuery(query);
                return null;
            }
            return new PdhUtilityCounter(query, counter);
        }

        public AverageCount? Read()
        {
            if (_query == 0 || PdhCollectQueryData(_query) != 0) return null;
            if (PdhGetRawCounterValue(_counter, out var type, out var raw) != 0) return null;
            if (type != AverageBulk || raw.CStatus is not (ValidData or NewData)) return null;
            return new AverageCount(raw.FirstValue, raw.SecondValue);
        }

        public void Dispose()
        {
            if (_query != 0) PdhCloseQuery(_query);
            _query = 0;
        }

        /// <summary>PDH_RAW_COUNTER: CStatus, a FILETIME, then FirstValue on its 8-byte boundary, SecondValue and
        /// MultiCount.</summary>
        [StructLayout(LayoutKind.Explicit, Size = 40)]
        private struct RawCounter
        {
            [FieldOffset(0)] public uint CStatus;
            [FieldOffset(16)] public long FirstValue;
            [FieldOffset(24)] public long SecondValue;
        }

        [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static partial uint PdhOpenQuery(string? dataSource, nint userData, out nint query);

        [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static partial uint PdhAddEnglishCounter(nint query, string path, nint userData, out nint counter);

        [LibraryImport("pdh.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static partial uint PdhCollectQueryData(nint query);

        [LibraryImport("pdh.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static partial uint PdhGetRawCounterValue(nint counter, out uint type, out RawCounter value);

        [LibraryImport("pdh.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static partial uint PdhCloseQuery(nint query);
    }
}
