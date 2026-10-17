using System.ComponentModel;
using System.Runtime.InteropServices;

namespace PowerLedger.Sensors;

/// <summary>One instance of a wildcard counter as a collection found it.</summary>
/// <param name="Name">The instance, e.g. "RAPL_Package0_PKG".</param>
/// <param name="First">The raw value.</param>
/// <param name="Second">The second raw value: for a 100 ns timer, when Windows took the value, in 100 ns units (UTC).</param>
internal readonly record struct PdhItem(string Name, long First, long Second);

/// <summary>
/// One Performance Data Helper query: its counters are added once and then read together, with one collection a tick.
/// .NET's PerformanceCounter runs a whole query of its own through the registry each time its RawValue is read, so four
/// rails read that way cost four queries a tick; one query holds them all and reads them at once. A counter may name its
/// instance as a wildcard, as <c>\GPU Engine(*)\Utilization Percentage</c>, which <see cref="RawArray"/> reads instance by
/// instance; that took a quarter of the time .NET's category read took for the same 269 GPU engines on the development
/// laptop, and needs no reflection, which the service, compiled ahead of time (Plan AG), can't use. Counters are named by
/// their English paths, so a machine in any language answers. Single-threaded: the sampling loop owns it.
/// </summary>
internal sealed class PdhQuery : IDisposable
{
    /// <summary>PDH_CSTATUS_VALID_DATA and PDH_CSTATUS_NEW_DATA: the counter has a value.</summary>
    private const uint ValidData = 0;
    private const uint NewData = 1;

    /// <summary>PDH_MORE_DATA: the buffer is too small, and the size it needs has been given.</summary>
    private const uint MoreData = 0x800007D2;

    /// <summary>PDH_CSTATUS_NO_INSTANCE and PDH_NO_DATA: a wildcard counter with no instance to give.</summary>
    private const uint NoInstance = 0x800007D1;
    private const uint NoData = 0x800007D5;

    /// <summary>PDH_RAW_COUNTER_ITEM_W: the instance's name, then its PDH_RAW_COUNTER on the 8-byte boundary that structure's
    /// 64-bit values give it, in a 32-bit process too.</summary>
    private const int ItemBytes = 48;
    private const int ItemValueAt = 8;

    private readonly List<IntPtr> _counters = [];
    private IntPtr _query;

    /// <summary>Opens an empty query. Throws a <see cref="Win32Exception"/> when Windows will not open one.</summary>
    public PdhQuery()
    {
        var status = PdhOpenQueryW(null, IntPtr.Zero, out _query);
        if (status != 0) throw Failure(status, "would not open a performance counter query");
    }

    /// <summary>Adds a counter by its English path, as <c>\Energy Meter(RAPL_Package0_PKG)\Energy</c>, and gives the number it
    /// is read by; null when Windows has no such counter.</summary>
    public int? TryAdd(string path)
    {
        if (PdhAddEnglishCounterW(_query, path, IntPtr.Zero, out var counter) != 0) return null;
        _counters.Add(counter);
        return _counters.Count - 1;
    }

    /// <summary>Takes one reading of every counter in the query. Throws a <see cref="Win32Exception"/> when Windows will not
    /// answer.</summary>
    public void Collect()
    {
        var status = PdhCollectQueryData(_query);
        if (status != 0) throw Failure(status, "would not read its performance counters");
    }

    /// <summary>As <see cref="Collect"/>, but false when the query's wildcard counters find no instance at all
    /// (PDH_NO_DATA), which is an answer: none.</summary>
    public bool TryCollect()
    {
        var status = PdhCollectQueryData(_query);
        if (status is NoData) return false;
        if (status != 0) throw Failure(status, "would not read its performance counters");
        return true;
    }

    /// <summary>A counter's raw value as the last collection found it, or null when it had none.</summary>
    public long? Raw(int counter)
    {
        if (PdhGetRawCounterValue(_counters[counter], out _, out var value) != 0) return null;
        return value.CStatus is ValidData or NewData ? value.FirstValue : null;
    }

    /// <summary>The instances Windows publishes for a counter named with a wildcard instance, as <c>\Energy Meter(*)\Energy</c>
    /// names every rail, in a query of its own; null when Windows publishes no such counter. Throws a
    /// <see cref="Win32Exception"/> when Windows will not answer.</summary>
    public static IReadOnlyList<string>? Instances(string wildcardPath)
    {
        using var query = new PdhQuery();
        if (query.TryAdd(wildcardPath) is not { } counter) return null;
        return query.TryCollect() ? [.. query.RawArray(counter).Select(item => item.Name)] : [];
    }

    /// <summary>Every instance of a counter added with a wildcard instance, as the last collection found it; an instance
    /// Windows gave nothing for is left out. Throws a <see cref="Win32Exception"/> when Windows will not answer.</summary>
    public IReadOnlyList<PdhItem> RawArray(int counter)
    {
        var handle = _counters[counter];
        uint bytes = 0;
        var status = PdhGetRawCounterArrayW(handle, ref bytes, out _, IntPtr.Zero);
        if (status is NoInstance or NoData || (status == 0 && bytes == 0)) return [];
        if (status != MoreData) throw Failure(status, "would not list a counter's instances");

        var buffer = Marshal.AllocHGlobal((nint)bytes);
        try
        {
            status = PdhGetRawCounterArrayW(handle, ref bytes, out var count, buffer);
            if (status is NoInstance or NoData) return [];
            if (status != 0) throw Failure(status, "would not list a counter's instances");
            var items = new List<PdhItem>((int)count);
            for (var index = 0; index < count; index++)
            {
                var item = buffer + index * ItemBytes;
                var value = item + ItemValueAt;
                if ((uint)Marshal.ReadInt32(value) is not (ValidData or NewData)) continue;
                items.Add(new PdhItem(Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "", Marshal.ReadInt64(value, 16), Marshal.ReadInt64(value, 24)));
            }
            return items;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = IntPtr.Zero;
        _counters.Clear();
    }

    private static Win32Exception Failure(uint status, string what)
        => new(unchecked((int)status), FormattableString.Invariant($"Windows {what} (PDH error 0x{status:X8})"));

    /// <summary>PDH_RAW_COUNTER: CStatus, a FILETIME, then FirstValue on its 8-byte boundary, SecondValue and MultiCount.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct RawCounter
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(16)] public long FirstValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PdhGetRawCounterValue(IntPtr counter, out uint type, out RawCounter value);

    [DllImport("pdh.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PdhCloseQuery(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PdhGetRawCounterArrayW(IntPtr counter, ref uint bufferBytes, out uint itemCount, IntPtr items);
}
