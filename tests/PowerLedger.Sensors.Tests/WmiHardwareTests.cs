using System.Collections.Concurrent;
using System.Globalization;
using System.Management;
using System.Security.AccessControl;
using EnumerationOptions = System.Management.EnumerationOptions;
using PowerLedger.Sensors;
using Shouldly;
using Xunit.Abstractions;

namespace PowerLedger.Sensors.Tests;

/// <summary>
/// The service's own WMI client, which it uses in place of System.Management since it was compiled ahead of time (Plan AG),
/// held on this PC to what System.Management reads: every query the service runs, and more classes for the CIM types those
/// don't hold, each value of the same .NET type and the same value, embedded objects property by property, and each
/// refusal with the same status.
/// </summary>
[Trait("Category", "Hardware")]
public class WmiHardwareTests(ITestOutputHelper output)
{
    public static TheoryData<string, string> Queries => new()
    {
        // What the service asks.
        { @"\\.\root\cimv2", "SELECT ChassisTypes FROM Win32_SystemEnclosure" },
        { @"\\.\root\cimv2", "SELECT Name FROM Win32_Processor" },
        { @"\\.\root\cimv2", "SELECT SMBIOSMemoryType FROM Win32_PhysicalMemory" },
        { @"\\.\root\microsoft\windows\storage", "SELECT MediaType, BusType FROM MSFT_PhysicalDisk" },
        { @"\\.\root\wmi", "SELECT InstanceName, VideoOutputTechnology FROM WmiMonitorConnectionParams" },
        { @"\\.\root\wmi", "SELECT InstanceName, Active, MaxHorizontalImageSize, MaxVerticalImageSize FROM WmiMonitorBasicDisplayParams" },
        { @"\\.\root\wmi", "SELECT InstanceName, Active FROM WmiMonitorBasicDisplayParams" },
        { @"\\.\root\wmi", "SELECT InstanceName, ManufacturerName, ProductCodeID, SerialNumberID, UserFriendlyName FROM WmiMonitorID" },
        { @"\\.\root\wmi", "SELECT InstanceName, MonitorSourceModes, PreferredMonitorSourceModeIndex FROM WmiMonitorListedSupportedSourceModes" },
        { @"\\.\root\wmi", "SELECT CurrentBrightness FROM WmiMonitorBrightness" },
        { @"\\.\root\cimv2", "SELECT Name, AdapterCompatibility, PNPDeviceID, AdapterRAM FROM Win32_VideoController" },
        { @"\\.\root\cimv2", "SELECT PNPDeviceID FROM Win32_VideoController" },
        { @"root\cimv2\power", "SELECT DeviceID FROM Win32_PowerMeter" },
        { @"root\wmi", "SELECT * FROM Microsoft_IPMI" },
        // The other CIM types, from values that hold still between two reads: uint64, sint16, sint32, dates, string and
        // uint16 arrays, booleans and whole rows.
        { @"\\.\root\cimv2", "SELECT Caption, BuildNumber, InstallDate, MaxProcessMemorySize, Primary, ProductType, OSLanguage, MUILanguages, CurrentTimeZone FROM Win32_OperatingSystem" },
        { @"\\.\root\cimv2", "SELECT Capacity, Speed, FormFactor, DeviceLocator FROM Win32_PhysicalMemory" },
        { @"\\.\root\cimv2", "SELECT BIOSVersion, BiosCharacteristics, ReleaseDate, SMBIOSMajorVersion FROM Win32_BIOS" },
        { @"\\.\root\cimv2", "SELECT NumberOfCores, Architecture, AddressWidth, VirtualizationFirmwareEnabled FROM Win32_Processor" },
        { @"\\.\root\cimv2", "SELECT Bias, StandardName FROM Win32_TimeZone" },
        { @"\\.\root\cimv2", "SELECT * FROM Win32_ComputerSystemProduct" },
        { @"\\.\root\cimv2", "SELECT * FROM Win32_SystemEnclosure" },
        // Refusals: a class that isn't there, a namespace that isn't, and a query that isn't one.
        { @"\\.\root\cimv2", "SELECT Name FROM PowerLedger_NoSuchClass" },
        { @"\\.\root\powerledger_nosuchnamespace", "SELECT Name FROM Win32_Processor" },
        { @"\\.\root\cimv2", "SELEKT Name FROM Win32_Processor" },
    };

    [Theory]
    [MemberData(nameof(Queries))]
    public void Every_row_reads_as_system_management_read_it(string scope, string query)
    {
        List<string> expected;
        try
        {
            expected = Expected(scope, query, out var names);
            var actual = Wmi.Read(scope, query, rows => rows.Select(row => Row(names, name => row[name])).ToList());
            output.WriteLine($"{expected.Count} rows: {string.Join(" | ", expected)}");
            actual.Order(StringComparer.Ordinal).ShouldBe(expected.Order(StringComparer.Ordinal));
        }
        catch (ManagementException refused)
        {
            output.WriteLine($"refused: {refused.ErrorCode}");
            var error = Should.Throw<WmiException>(() => Wmi.Read(scope, query, rows => rows.Count));
            ((int)error.Status).ShouldBe((int)refused.ErrorCode);
        }
    }

    [Fact]
    public void A_method_taking_a_byte_array_answers_as_through_system_management()
    {
        var descriptor = new RawSecurityDescriptor("O:BAG:BAD:(A;;FA;;;SY)(A;;GR;;;BU)");
        var binary = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(binary, 0);

        using var helper = new ManagementClass(@"\\.\root\cimv2", "Win32_SecurityDescriptorHelper", null);
        using var inputs = helper.GetMethodParameters("BinarySDToSDDL");
        inputs["BinarySD"] = binary;
        using var expected = helper.InvokeMethod("BinarySDToSDDL", inputs, null);

        var (sddl, result) = Wmi.Invoke(@"\\.\root\cimv2", "Win32_SecurityDescriptorHelper", "Win32_SecurityDescriptorHelper", "BinarySDToSDDL",
            [("BinarySD", binary)], TimeSpan.FromSeconds(10), answer => (answer["SDDL"], answer["ReturnValue"]));
        output.WriteLine($"{sddl} ({result})");
        sddl.ShouldBe(expected["SDDL"]);
        result.ShouldBe(expected["ReturnValue"]);
        result.ShouldBe(0u);
    }

    [Fact]
    public void A_method_taking_a_uint_and_strings_answers_as_through_system_management()
    {
        const uint LocalMachine = 0x80000002;
        const string Key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

        using var registry = new ManagementClass(@"\\.\root\cimv2", "StdRegProv", null);
        using var inputs = registry.GetMethodParameters("GetStringValue");
        inputs["hDefKey"] = LocalMachine;
        inputs["sSubKeyName"] = Key;
        inputs["sValueName"] = "ProductName";
        using var expected = registry.InvokeMethod("GetStringValue", inputs, null);

        var (value, result) = Wmi.Invoke(@"\\.\root\cimv2", "StdRegProv", "StdRegProv", "GetStringValue",
            [("hDefKey", LocalMachine), ("sSubKeyName", Key), ("sValueName", "ProductName")], TimeSpan.FromSeconds(10),
            answer => (answer["sValue"], answer["ReturnValue"]));
        output.WriteLine($"{value} ({result})");
        value.ShouldBe(expected["sValue"]);
        value.ShouldBeOfType<string>().ShouldNotBeNullOrWhiteSpace();
        result.ShouldBe(expected["ReturnValue"]);
    }

    /// <summary>A call asks for the method's inputs first, as the service's call to the BMC did through System.Management.</summary>
    [Fact]
    public void A_method_a_class_does_not_have_is_refused_as_system_management_refused_it()
    {
        using var registry = new ManagementClass(@"\\.\root\cimv2", "StdRegProv", null);
        var refused = Should.Throw<ManagementException>(() => registry.GetMethodParameters("PowerLedgerNoSuchMethod"));

        var error = Should.Throw<WmiException>(() => Wmi.Invoke(@"\\.\root\cimv2", "StdRegProv", "StdRegProv", "PowerLedgerNoSuchMethod",
            [], TimeSpan.FromSeconds(10), answer => answer));
        output.WriteLine($"{refused.ErrorCode}: {error.Message}");
        ((int)error.Status).ShouldBe((int)refused.ErrorCode);
    }

    [Fact]
    public void Reads_from_many_threads_at_once_each_answer_in_full()
    {
        const string Query = "SELECT Name, NumberOfCores, Architecture, ProcessorId FROM Win32_Processor";
        var expected = Expected(@"\\.\root\cimv2", Query, out var names);
        var answers = new List<string>[16];
        Parallel.For(0, answers.Length, index => answers[index] = Wmi.Read(@"\\.\root\cimv2", Query,
            rows => rows.Select(row => Row(names, name => row[name])).ToList()));
        foreach (var answer in answers) answer.Order(StringComparer.Ordinal).ShouldBe(expected.Order(StringComparer.Ordinal));
    }

    /// <summary>Each row as System.Management reads it, and the names of the properties it holds, the system ones that
    /// say where the row is from among them.</summary>
    private static List<string> Expected(string scope, string query, out IReadOnlyList<string> names)
    {
        var options = new EnumerationOptions { ReturnImmediately = true, Rewindable = false, Timeout = TimeSpan.FromSeconds(5) };
        using var searcher = new ManagementObjectSearcher(scope, query, options);
        using var results = searcher.Get();
        var rows = new List<string>();
        IReadOnlyList<string> found = [];
        foreach (var row in results)
        {
            using (row)
            {
                found = Names(row);
                rows.Add(Row(found, name => row[name]));
            }
        }
        names = found;
        return rows;
    }

    private static IReadOnlyList<string> Names(ManagementBaseObject row)
        => [.. row.Properties.Cast<PropertyData>().Select(property => property.Name), "__CLASS", "__RELPATH", "__PATH"];

    /// <summary>A row as text: each property's type and value, arrays item by item, an embedded object property by property
    /// under the names System.Management gives it.</summary>
    private static string Row(IReadOnlyList<string> names, Func<string, object?> read)
        => string.Join("; ", names.Select(name => $"{name}={Value(read(name))}"));

    private static string Value(object? value)
    {
        switch (value)
        {
            case null:
                return "null";
            case ManagementBaseObject embedded:
                using (embedded)
                {
                    var names = Names(embedded);
                    EmbeddedNames[embedded.ClassPath.ClassName] = names;
                    return $"{{{Row(names, name => embedded[name])}}}";
                }
            case WmiObject embedded:
                using (embedded)
                {
                    var names = EmbeddedNames[embedded["__CLASS"] as string ?? ""];
                    return $"{{{Row(names, name => embedded[name])}}}";
                }
            case Array items:
                // An array of embedded objects is each library's own type of them; what matters is what they hold.
                var element = items.GetType().GetElementType()!;
                var kind = element == typeof(ManagementBaseObject) || element == typeof(WmiObject) ? "Embedded" : element.Name;
                return $"{kind}[{string.Join(",", items.Cast<object?>().Select(Value))}]";
            case IFormattable formattable:
                return $"{value.GetType().Name}:{formattable.ToString(null, CultureInfo.InvariantCulture)}";
            default:
                return $"{value.GetType().Name}:{value}";
        }
    }

    /// <summary>The names of an embedded object's properties by its class, as System.Management's read of the same objects
    /// gave them, which comes first.</summary>
    private static readonly ConcurrentDictionary<string, IReadOnlyList<string>> EmbeddedNames = new(StringComparer.OrdinalIgnoreCase);
}
