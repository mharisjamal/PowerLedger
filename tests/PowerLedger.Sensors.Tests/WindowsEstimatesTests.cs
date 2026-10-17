using System.Runtime.InteropServices;
using System.Text;
using PowerLedger.Core;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

/// <summary>
/// Windows' own estimates by app (Plan AG): the Energy Estimation Engine's records as SRUM hands them out. The blobs here
/// are real ones, read on the owner's Inspiron 3501 (Windows 11 build 26300) through srumapi!SruQueryStats, provider 7.
/// </summary>
public class WindowsEstimatesTests
{
    private static byte[] Hex(string hex) => Convert.FromHexString(hex);

    [Fact]
    public void A_blob_gives_its_time_and_each_part_it_names_in_bit_order()
    {
        // Bits 2 and 3 (loss, processor) of the parts; bit 3 of the attributed parts after them.
        var blob = Hex("02980000b8d837000c0000000800000000007401f465e8030000000000000000f2020000000000003101000000000000");

        E3Blob.TryDecode(blob, out var e).ShouldBeTrue();
        e.Milliseconds.ShouldBe(3_659_960u);
        (e.Cpu, e.Gpu, e.Display, e.Disk, e.Network).ShouldBe((754ul, 0ul, 0ul, 0ul, 0ul));
        e.Committed.ShouldBeTrue();
    }

    [Fact]
    public void The_work_on_behalf_and_attributed_parts_come_after_the_parts_and_add_nothing_to_them()
    {
        var display = Hex("7298000002b12e006c000800080000000000000040a502000000000000000000924d020000000000c52256000000000004010000000000000900000000000000e103000000000000");
        E3Blob.TryDecode(display, out var a).ShouldBeTrue();
        (a.Milliseconds, a.Cpu, a.Display, a.Disk).ShouldBe((3_059_970u, 150_930ul, 5_644_997ul, 260ul));

        var network = Hex("7298000059ea0000ec0008000800000000007401f465e803000000000000000020270000000000003917000000000000480000000000000028000000000000008c00000000000000cd14000000000000");
        E3Blob.TryDecode(network, out var b).ShouldBeTrue();
        (b.Milliseconds, b.Cpu, b.Display, b.Disk, b.Network).ShouldBe((59_993u, 10_016ul, 5_945ul, 72ul, 40ul));
    }

    [Fact]
    public void A_blob_without_the_long_header_has_its_values_straight_after_the_short_one()
    {
        // Byte 1 without bit 3: no extra eight bytes; parts 3 (processor), 4 (graphics) and 12 (measured rails).
        var blob = new byte[16 + (3 * 8)];
        blob[1] = 0x90;
        BitConverter.GetBytes(60_000u).CopyTo(blob, 4);
        BitConverter.GetBytes((ushort)((1 << 3) | (1 << 4) | (1 << 12))).CopyTo(blob, 8);
        BitConverter.GetBytes(11ul).CopyTo(blob, 16);
        BitConverter.GetBytes(22ul).CopyTo(blob, 24);
        BitConverter.GetBytes(33ul).CopyTo(blob, 32);

        E3Blob.TryDecode(blob, out var e).ShouldBeTrue();
        (e.Cpu, e.Gpu, e.Emi).ShouldBe((11ul, 22ul, 33ul));
    }

    [Fact]
    public void A_blob_shorter_than_its_parts_say_is_refused()
    {
        var blob = Hex("02980000b8d837000c0000000800000000007401f465e8030000000000000000f2020000000000003101000000000000");
        E3Blob.TryDecode(blob.AsSpan(0, blob.Length - 1), out _).ShouldBeFalse();
        E3Blob.TryDecode(blob.AsSpan(0, 12), out _).ShouldBeFalse();
    }

    /// <summary>The record set as srumapi.dll lays it out on x64: a count and the records, 0x40 bytes each (the time,
    /// the app, the account's SID, and entries of 0x18 bytes each pointing at a blob).</summary>
    [Fact]
    public unsafe void A_record_set_is_read_record_by_record_with_its_entries_added_up()
    {
        using var native = new NativeRecords();
        var sid = native.Sid(5, 21, 406668630, 4069922469, 1198050392, 1001);
        var app = native.Text(@"\Device\HarddiskVolume3\Program Files\Google\Chrome\Application\chrome.exe");
        var package = native.Text("Claude_2.42304.0.0_x64__pzs8sxrjxfjjc");
        var first = native.Blob(Hex("02980000b8d837000c0000000800000000007401f465e8030000000000000000f2020000000000003101000000000000"));
        var second = native.Blob(Hex("7298000002b12e006c000800080000000000000040a502000000000000000000924d020000000000c52256000000000004010000000000000900000000000000e103000000000000"));
        var set = native.Set(
            native.Record(new DateTime(2026, 10, 17, 20, 15, 0), 0, app, sid, (first, 48), (second, 72)),
            native.Record(new DateTime(2026, 10, 17, 21, 15, 0), 2, package, 0));

        var records = SrumRecordSet.Read(set);

        records.Count.ShouldBe(2);
        var chrome = records[0];
        chrome.End.ShouldBe(new DateTimeOffset(2026, 10, 17, 20, 15, 0, TimeSpan.Zero));
        chrome.Length.ShouldBe(TimeSpan.FromMilliseconds(3_659_960));        // the longest entry's
        (chrome.AppKind, chrome.App).ShouldBe((0, @"\Device\HarddiskVolume3\Program Files\Google\Chrome\Application\chrome.exe"));
        chrome.Sid.ShouldBe("S-1-5-21-406668630-4069922469-1198050392-1001");
        (chrome.CpuMj, chrome.GpuMj).ShouldBe((754ul + 150_930ul, 0ul));
        (records[1].AppKind, records[1].App, records[1].Sid, records[1].CpuMj).ShouldBe((2, "Claude_2.42304.0.0_x64__pzs8sxrjxfjjc", (string?)null, 0ul));
    }

    [Fact]
    public void A_device_path_becomes_the_drive_path_Windows_shows_and_a_device_it_does_not_know_none()
    {
        var paths = new DevicePaths(new Dictionary<string, string> { [@"\Device\HarddiskVolume3"] = "C:", [@"\Device\HarddiskVolume5"] = "D:" });

        paths.ToWin32(@"\Device\HarddiskVolume3\Program Files\Git\cmd\git.exe").ShouldBe(@"C:\Program Files\Git\cmd\git.exe");
        paths.ToWin32(@"\device\harddiskvolume5\PowerLedger\x.exe").ShouldBe(@"D:\PowerLedger\x.exe");
        paths.ToWin32(@"\Device\HarddiskVolume31\x.exe").ShouldBeNull();             // not volume 3
        paths.ToWin32(@"\Device\Mup\server\share\tool.exe").ShouldBe(@"\\server\share\tool.exe");
        paths.ToWin32(@"C:\already\win32.exe").ShouldBe(@"C:\already\win32.exe");
        paths.ToWin32(@"\Device\Unknown\x.exe").ShouldBeNull();
    }

    [Fact]
    public void This_pcs_system_drive_is_known_by_its_device()
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);                 // C:\Windows\system32
        var paths = DevicePaths.Current();
        var device = paths.Devices.Single(d => string.Equals(d.Value, system[..2], StringComparison.OrdinalIgnoreCase)).Key;
        device.ShouldStartWith(@"\Device\");
        paths.ToWin32(device + system[2..]).ShouldBe(system, StringCompareShould.IgnoreCase);
    }

    [Fact]
    public void A_program_is_keyed_by_its_path_as_PowerLedger_keys_it_and_a_service_host_by_its_file()
    {
        var apps = new EstimateApps(new DevicePaths(new Dictionary<string, string> { [@"\Device\HarddiskVolume3"] = "C:" }), @"c:\windows\");
        const string Me = "S-1-5-21-406668630-4069922469-1198050392-1001";

        var chrome = apps.Of(Record(0, @"\Device\HarddiskVolume3\Program Files\Google\Chrome\Application\chrome.exe", Me));
        chrome.ShouldNotBeNull();
        chrome.Value.User.ShouldBe(AppUsers.Of(Me));
        chrome.Value.Keys.ShouldBe([AppKeys.ForPath(@"C:\Program Files\Google\Chrome\Application\chrome.exe")]);

        // A version folder is left out, as PowerLedger leaves it out.
        apps.Of(Record(0, @"\Device\HarddiskVolume3\Program Files (x86)\Microsoft\EdgeWebView\Application\155.0.4283.45\msedgewebview2.exe", Me))!.Value.Keys
            .ShouldBe([@"c:\program files (x86)\microsoft\edgewebview\application\msedgewebview2.exe"]);

        // Windows' own processes are Windows' line, which shows no estimate: no key at all.
        apps.Of(Record(0, @"\Device\HarddiskVolume3\Windows\System32\svchost.exe [UnistackSvcGroup] [WpnUserService]", Me)).ShouldBeNull();
        apps.Of(Record(0, @"\Device\HarddiskVolume3\Tools\host.exe [Group] [Name]", null))!.Value
            .ShouldSatisfyAllConditions(a => a.User.ShouldBe(AppUsers.Machine), a => a.Keys.ShouldBe([@"c:\tools\host.exe"]));
        apps.Of(Record(0, @"\Device\HarddiskVolume9\x.exe", Me)).ShouldBeNull();
    }

    [Fact]
    public void A_store_app_is_keyed_by_its_family_and_a_program_in_a_package_folder_by_its_path_then_its_family()
    {
        var apps = new EstimateApps(new DevicePaths(new Dictionary<string, string> { [@"\Device\HarddiskVolume3"] = "C:" }), @"c:\windows\");

        apps.Of(Record(2, "Claude_2.42304.0.0_x64__pzs8sxrjxfjjc", null))!.Value.Keys.ShouldBe([AppKeys.Package("Claude_pzs8sxrjxfjjc")]);
        apps.Of(Record(2, "Microsoft.LockApp_10.0.26100.9549_neutral__cw5n1h2txyewy", null))!.Value.Keys.ShouldBe(["pkg:Microsoft.LockApp_cw5n1h2txyewy"]);
        apps.Of(Record(2, "NotAPackageName", null)).ShouldBeNull();
        apps.Of(Record(1, "anything", null)).ShouldBeNull();

        var pcManager = @"\Device\HarddiskVolume3\Program Files\WindowsApps\Microsoft.MicrosoftPCManager_3.23.0.0_x64__8wekyb3d8bbwe\PCManager\MSPCManagerCore.exe";
        apps.Of(Record(0, pcManager, null))!.Value.Keys.ShouldBe(
            [AppKeys.ForPath(@"C:\Program Files\WindowsApps\Microsoft.MicrosoftPCManager_3.23.0.0_x64__8wekyb3d8bbwe\PCManager\MSPCManagerCore.exe"),
             AppKeys.Package("Microsoft.MicrosoftPCManager_8wekyb3d8bbwe")]);
    }

    /// <summary>The real call on this PC: an account that is no administrator is given its own records (scope "user"),
    /// the service every account's. Run by hand: it needs a PC where E3 runs, as on a laptop.</summary>
    [Fact]
    [Trait("Category", "Hardware")]
    public void This_pc_gives_its_estimates_with_a_known_app_among_them()
    {
        var read = new SrumEstimates().Read(DateTimeOffset.UtcNow.AddHours(-24), DateTimeOffset.UtcNow);

        read.Problem.ShouldBeNull();
        read.Records.ShouldNotBeEmpty();
        read.Records.ShouldAllBe(r => r.End > DateTimeOffset.UtcNow.AddHours(-25) && r.End <= DateTimeOffset.UtcNow.AddMinutes(2));
        var apps = new EstimateApps(DevicePaths.Current(), Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant() + "\\");
        read.Records.Select(apps.Of).Where(a => a is not null).ShouldNotBeEmpty();
        read.Records.Sum(r => (double)r.CpuMj).ShouldBeGreaterThan(0);
    }

    private static EstimateRecord Record(int kind, string app, string? sid)
        => new(new DateTimeOffset(2026, 10, 17, 21, 15, 0, TimeSpan.Zero), TimeSpan.FromHours(1), kind, app, sid, 1000, 0);

    /// <summary>Native memory laid out as srumapi.dll lays out a record set, freed on dispose.</summary>
    private sealed unsafe class NativeRecords : IDisposable
    {
        private readonly List<nint> _blocks = [];

        public nint Alloc(int bytes)
        {
            var block = Marshal.AllocHGlobal(bytes);
            new Span<byte>((void*)block, bytes).Clear();
            _blocks.Add(block);
            return block;
        }

        public nint Text(string text)
        {
            var bytes = Encoding.Unicode.GetBytes(text + "\0");
            var block = Alloc(bytes.Length);
            Marshal.Copy(bytes, 0, block, bytes.Length);
            return block;
        }

        public nint Blob(byte[] bytes)
        {
            var block = Alloc(bytes.Length);
            Marshal.Copy(bytes, 0, block, bytes.Length);
            return block;
        }

        public nint Sid(byte authority, params uint[] subAuthorities)
        {
            var block = Alloc(8 + (4 * subAuthorities.Length));
            var p = (byte*)block;
            p[0] = 1;
            p[1] = (byte)subAuthorities.Length;
            p[7] = authority;
            for (var i = 0; i < subAuthorities.Length; i++) *(uint*)(p + 8 + (4 * i)) = subAuthorities[i];
            return block;
        }

        public nint Record(DateTime utc, uint kind, nint app, nint sid, params (nint Blob, uint Size)[] entries)
        {
            var record = Alloc(0x40);
            var p = (byte*)record;
            var time = (ushort*)p;
            (time[0], time[1], time[3], time[4], time[5], time[6]) = ((ushort)utc.Year, (ushort)utc.Month, (ushort)utc.Day, (ushort)utc.Hour, (ushort)utc.Minute, (ushort)utc.Second);
            *(uint*)(p + 0x10) = kind;
            *(nint*)(p + 0x18) = app;
            *(ulong*)(p + 0x20) = 0x1c;
            *(nint*)(p + 0x28) = sid;
            *(ushort*)(p + 0x30) = (ushort)entries.Length;
            var list = Alloc(Math.Max(1, entries.Length) * 0x18);
            for (var i = 0; i < entries.Length; i++)
            {
                var e = (byte*)list + (0x18 * i);
                *(uint*)(e + 4) = 3;
                *(uint*)(e + 8) = entries[i].Size;
                *(nint*)(e + 0x10) = entries[i].Blob;
            }
            *(nint*)(p + 0x38) = list;
            return record;
        }

        /// <summary>The set: a count, then a pointer to the records laid end to end.</summary>
        public nint Set(params nint[] records)
        {
            var array = Alloc(Math.Max(1, records.Length) * 0x40);
            for (var i = 0; i < records.Length; i++) Buffer.MemoryCopy((void*)records[i], (byte*)array + (0x40 * i), 0x40, 0x40);
            var set = Alloc(16);
            *(uint*)set = (uint)records.Length;
            *(nint*)((byte*)set + 8) = array;
            return set;
        }

        public void Dispose()
        {
            foreach (var block in _blocks) Marshal.FreeHGlobal(block);
        }
    }
}
