using System.Buffers.Binary;

namespace PowerLedger.Sensors;

/// <summary>
/// One record of Windows' own Energy Estimation Engine (E3), as SRUM hands it out (Plan AG): what one app drew over the
/// stretch ending at <see cref="End"/>, its entries (one for each state the app was in, in front or behind, screen on or
/// off) added up.
/// </summary>
/// <param name="End">When the stretch ended, as SRUM stamps it (UTC).</param>
/// <param name="Length">The longest of its entries' times, which is the stretch the record covers.</param>
/// <param name="AppKind">How SRUM names the app: 0 an image's device path, perhaps with the services it hosts after it in
/// brackets; 2 a Store package's full name.</param>
/// <param name="App">The app as SRUM names it.</param>
/// <param name="Sid">The account that ran it, as a string; null when the record names none.</param>
/// <param name="CpuMj">The processor's energy E3 gave the app, in millijoules.</param>
/// <param name="GpuMj">The graphics' energy E3 gave the app, in millijoules.</param>
public readonly record struct EstimateRecord(DateTimeOffset End, TimeSpan Length, int AppKind, string App, string? Sid, ulong CpuMj, ulong GpuMj);

/// <summary>One E3 entry's figures, each part's energy in millijoules, as its blob holds them.</summary>
/// <param name="Milliseconds">The time the entry covers.</param>
/// <param name="Committed">Whether E3 marks the entry committed.</param>
internal readonly record struct E3Energy(
    uint Milliseconds, bool Committed, ulong Loss, ulong Cpu, ulong Gpu, ulong Display, ulong Disk, ulong Network, ulong Mbb, ulong Npu, ulong Other, ulong Emi);

/// <summary>
/// Reads an E3 entry's blob, the layout Windows' own reader of it, eeutil.dll (powercfg /srumutil), walks: byte 0 the
/// app's state, byte 1 flags (bit 3: eight bytes more of header; bit 7: committed), the time at 4, then three bit maps of
/// sixteen bits at 8, 10 and 12, one for the parts and one each for the work done on the app's behalf and the work
/// attributed to it. The values follow the header, eight bytes each, for each bit set: bits 2 to 10 and 12 of the first
/// map (loss, processor, graphics, display, disk, network, mobile broadband, NPU, other, and the measured rails), then bits
/// 2 to 10 of the other two, which break the parts down further and are left out here. A blob whose length is not exactly
/// what its maps say is refused, so a layout a later Windows changes is never misread.
/// </summary>
internal static class E3Blob
{
    private const int Header = 16;

    public static bool TryDecode(ReadOnlySpan<byte> blob, out E3Energy energy)
    {
        energy = default;
        if (blob.Length < Header) return false;
        var flags = blob[1];
        var parts = BinaryPrimitives.ReadUInt16LittleEndian(blob[8..]);
        var onBehalf = BinaryPrimitives.ReadUInt16LittleEndian(blob[10..]);
        var attributed = BinaryPrimitives.ReadUInt16LittleEndian(blob[12..]);
        var at = Header + ((flags & 0x08) != 0 ? 8 : 0);

        Span<ulong> values = stackalloc ulong[13];
        for (var bit = 2; bit <= 12; bit++)
        {
            if (bit == 11 || (parts & (1 << bit)) == 0) continue;
            if (at + 8 > blob.Length) return false;
            values[bit] = BinaryPrimitives.ReadUInt64LittleEndian(blob[at..]);
            at += 8;
        }
        at += 8 * (Count(onBehalf) + Count(attributed));
        if (at != blob.Length) return false;

        energy = new E3Energy(
            BinaryPrimitives.ReadUInt32LittleEndian(blob[4..]), (flags & 0x80) != 0,
            Loss: values[2], Cpu: values[3], Gpu: values[4], Display: values[5], Disk: values[6], Network: values[7], Mbb: values[8],
            Npu: values[9], Other: values[10], Emi: values[12]);
        return true;

        // Bits 2 to 10 of a breakdown map, each a value.
        static int Count(ushort map) => System.Numerics.BitOperations.PopCount((uint)(map & 0x07FC));
    }
}

/// <summary>
/// Walks a record set as srumapi.dll's SruQueryStats returns it on a 64-bit Windows: a count, then a pointer to the records,
/// 0x40 bytes each: the time (a SYSTEMTIME, UTC) at 0, how the app is named at 0x10 and the name at 0x18, the account's
/// SID at 0x28, the number of entries at 0x30 and a pointer to them at 0x38, 0x18 bytes each with the blob's size at 8 and
/// the blob at 0x10. Every pointer is checked to point at memory that can be read before it is read, and every figure to
/// be in range, so a layout a later Windows changes is skipped rather than crashing the service.
/// </summary>
internal static unsafe class SrumRecordSet
{
    private const int RecordSize = 0x40;
    private const int EntrySize = 0x18;
    private const int MostRecords = 1_000_000;
    private const int MostEntries = 256;
    private const int MostBlob = 64 * 1024;
    private const int MostName = 32 * 1024;

    public static List<EstimateRecord> Read(nint set)
    {
        var records = new List<EstimateRecord>();
        if (set == 0 || !Memory.Readable(set, 16)) return records;
        var count = *(uint*)set;
        var first = *(byte**)((byte*)set + 8);
        if (count == 0 || count > MostRecords || !Memory.Readable((nint)first, (nuint)(count * RecordSize))) return records;
        for (var i = 0; i < count; i++)
        {
            if (ReadOne(first + (i * RecordSize)) is { } record) records.Add(record);
        }
        return records;
    }

    private static EstimateRecord? ReadOne(byte* r)
    {
        if (Time((ushort*)r) is not { } end) return null;
        var kind = *(uint*)(r + 0x10);
        if (kind > 16 || Memory.Text(*(char**)(r + 0x18), MostName) is not { Length: > 0 } app) return null;
        var sid = Sid(*(byte**)(r + 0x28));
        var entries = *(ushort*)(r + 0x30);
        var list = *(byte**)(r + 0x38);
        if (entries > MostEntries || (entries > 0 && !Memory.Readable((nint)list, (nuint)(entries * EntrySize)))) return null;

        ulong cpu = 0, gpu = 0;
        uint longest = 0;
        var read = false;
        for (var j = 0; j < entries; j++)
        {
            var e = list + (j * EntrySize);
            var size = *(uint*)(e + 8);
            var blob = *(byte**)(e + 0x10);
            if (size is 0 or > MostBlob || !Memory.Readable((nint)blob, size)) continue;
            if (!E3Blob.TryDecode(new ReadOnlySpan<byte>(blob, (int)size), out var energy)) continue;
            cpu += energy.Cpu;
            gpu += energy.Gpu;
            longest = Math.Max(longest, energy.Milliseconds);
            read = true;
        }
        return read || entries == 0 ? new EstimateRecord(end, TimeSpan.FromMilliseconds(longest), (int)kind, app, sid, cpu, gpu) : null;
    }

    /// <summary>A SYSTEMTIME (UTC) as a time; null for one out of range.</summary>
    private static DateTimeOffset? Time(ushort* t)
    {
        int year = t[0], month = t[1], day = t[3], hour = t[4], minute = t[5], second = t[6], ms = t[7];
        if (year is < 2000 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)
            || hour > 23 || minute > 59 || second > 59 || ms > 999)
            return null;
        return new DateTimeOffset(year, month, day, hour, minute, second, ms, TimeSpan.Zero);
    }

    /// <summary>A binary SID as "S-1-5-21-...": the revision, the six-byte authority big end first, then each
    /// sub-authority; null for none, or for one that is not a SID.</summary>
    private static string? Sid(byte* sid)
    {
        if (sid == null || !Memory.Readable((nint)sid, 8)) return null;
        var revision = sid[0];
        var count = sid[1];
        if (revision != 1 || count > 15 || !Memory.Readable((nint)sid, (nuint)(8 + (4 * count)))) return null;
        ulong authority = 0;
        for (var i = 2; i < 8; i++) authority = (authority << 8) | sid[i];
        var text = new System.Text.StringBuilder("S-1-").Append(authority);
        for (var i = 0; i < count; i++) text.Append('-').Append(*(uint*)(sid + 8 + (4 * i)));
        return text.ToString();
    }
}
