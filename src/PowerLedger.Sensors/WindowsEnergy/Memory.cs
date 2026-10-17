using System.Runtime.InteropServices;

namespace PowerLedger.Sensors;

/// <summary>
/// Whether memory another library handed over can be read, asked of Windows (VirtualQuery) before it is read, so a structure
/// whose layout a later Windows changed is skipped instead of taking the service down with an access violation.
/// </summary>
internal static unsafe partial class Memory
{
    private const uint Committed = 0x1000;
    private const uint NoAccess = 0x01;
    private const uint Guard = 0x100;
    /// <summary>PAGE_READONLY, PAGE_READWRITE, PAGE_WRITECOPY and their executable kinds.</summary>
    private const uint CanRead = 0x02 | 0x04 | 0x08 | 0x20 | 0x40 | 0x80;

    /// <summary>True when every byte from <paramref name="address"/> on for <paramref name="bytes"/> can be read.</summary>
    public static bool Readable(nint address, nuint bytes)
    {
        if (address == 0) return false;
        var at = (nuint)address;
        var end = at + bytes;
        if (end < at) return false;                                          // wrapped round
        while (at < end)
        {
            var room = Room((nint)at);
            if (room == 0) return false;
            at += room;
        }
        return true;
    }

    /// <summary>A string of UTF-16 characters ending in a nought, of at most <paramref name="most"/> characters; null when
    /// it runs into memory that cannot be read or past that length.</summary>
    public static string? Text(char* text, int most)
    {
        if (text == null) return null;
        var length = 0;
        while (length < most)
        {
            var room = Room((nint)(text + length)) / sizeof(char);
            if (room == 0) return null;
            var span = (int)Math.Min(room, (nuint)(most - length));
            for (var i = 0; i < span; i++)
            {
                if (text[length + i] == '\0') return new string(text, 0, length + i);
            }
            length += span;
        }
        return null;
    }

    /// <summary>How many bytes can be read from <paramref name="address"/> to the end of its region; 0 when none.</summary>
    private static nuint Room(nint address)
    {
        MemoryBasicInformation info;
        if (VirtualQuery(address, &info, (nuint)sizeof(MemoryBasicInformation)) == 0) return 0;
        if (info.State != Committed || (info.Protect & (NoAccess | Guard)) != 0 || (info.Protect & CanRead) == 0) return 0;
        var end = (nuint)info.BaseAddress + info.RegionSize;
        return end > (nuint)address ? end - (nuint)address : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryBasicInformation
    {
        public nint BaseAddress;
        public nint AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nuint VirtualQuery(nint address, MemoryBasicInformation* buffer, nuint length);
}
