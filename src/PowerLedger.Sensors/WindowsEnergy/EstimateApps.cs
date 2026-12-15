using System.Runtime.InteropServices;
using PowerLedger.Core;

namespace PowerLedger.Sensors;

/// <summary>
/// Turns a device path as the kernel and SRUM name files ("\Device\HarddiskVolume3\Program Files\...") into the drive path
/// Windows shows ("C:\Program Files\..."), by the devices behind the drive letters, and a network path (\Device\Mup) into
/// its UNC form.
/// </summary>
/// <param name="devices">Each device behind a drive letter, as "\Device\HarddiskVolume3" to "C:".</param>
public sealed partial class DevicePaths(IReadOnlyDictionary<string, string> devices)
{
    private const string Mup = @"\Device\Mup\";

    /// <summary>The devices behind the drive letters.</summary>
    public IReadOnlyDictionary<string, string> Devices { get; } = devices;

    /// <summary>The drive path of <paramref name="path"/>; the path itself when it has a drive or is a UNC path already;
    /// null for a device no drive letter stands for.</summary>
    public string? ToWin32(string path)
    {
        if (path.Length >= 2 && path[1] == ':') return path;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return path;
        if (path.StartsWith(Mup, StringComparison.OrdinalIgnoreCase)) return @"\\" + path[Mup.Length..];
        foreach (var (device, drive) in Devices)
        {
            if (path.Length > device.Length && path[device.Length] == '\\' && path.StartsWith(device, StringComparison.OrdinalIgnoreCase))
                return drive + path[device.Length..];
        }
        return null;
    }

    /// <summary>This PC's drive letters and the devices behind them, as Windows says now.</summary>
    public static unsafe DevicePaths Current()
    {
        var devices = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var target = stackalloc char[1024];
        var name = stackalloc char[3];
        name[1] = ':';
        name[2] = '\0';
        for (var letter = 'A'; letter <= 'Z'; letter++)
        {
            name[0] = letter;
            var length = QueryDosDeviceW(name, target, 1024);
            if (length == 0) continue;
            var device = new string(target);                                   // the first of the names, nought ended
            if (device.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase)) devices.TryAdd(device, $"{letter}:");
        }
        return new DevicePaths(devices);
    }

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial uint QueryDosDeviceW(char* deviceName, char* targetPath, uint max);
}

/// <summary>An app as an E3 record names it, keyed as PowerLedger keys apps: who ran it and the keys to try, in order.</summary>
public readonly record struct EstimateApp(int User, IReadOnlyList<string> Keys);

/// <summary>
/// Keys Windows' estimates the way PowerLedger keys its apps (<see cref="AppKeys"/>), for the Apps page's cross-check (Plan AG):
/// a program by its drive path in lower case without its version folders, the services a host carries left off; a Store
/// app by its package's family; a program in a Store package's folder by its path and then by the package, since
/// PowerLedger keys a process with a package's identity by the package. Windows' own processes are Windows' line, which
/// shows no estimate, so they get no key; nor does anything named another way.
/// </summary>
/// <param name="windowsFolder">The Windows folder in lower case, ending in a backslash.</param>
public sealed class EstimateApps(DevicePaths paths, string windowsFolder)
{
    private const string PackageFolder = @"\windowsapps\";

    /// <summary>Keys for this PC as it is now: its drive letters and its Windows folder.</summary>
    public static EstimateApps ForThisPc()
        => new(DevicePaths.Current(), Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\').ToLowerInvariant() + "\\");

    /// <summary>The app <paramref name="record"/> is of; null for one PowerLedger shows no estimate for.</summary>
    public EstimateApp? Of(EstimateRecord record)
    {
        var user = AppUsers.Of(record.Sid);
        switch (record.AppKind)
        {
            case 0:
                if (paths.ToWin32(WithoutServices(record.App)) is not { } path) return null;
                var lower = path.ToLowerInvariant();
                if (AppKeys.IsWindows(lower, windowsFolder)) return null;
                var folder = lower.IndexOf(PackageFolder, StringComparison.Ordinal);
                if (folder >= 0 && Family(path[(folder + PackageFolder.Length)..].Split('\\')[0]) is { } family)
                    return new EstimateApp(user, [AppKeys.ForPath(path), AppKeys.Package(family)]);
                return new EstimateApp(user, [AppKeys.ForPath(path)]);
            case 2:
                return Family(record.App) is { } package ? new EstimateApp(user, [AppKeys.Package(package)]) : null;
            default:
                return null;
        }
    }

    /// <summary>A service host's image without the "[group] [service]" SRUM writes after it.</summary>
    private static string WithoutServices(string app)
    {
        var name = app.TrimEnd();
        while (name.EndsWith(']') && name.LastIndexOf(" [", StringComparison.Ordinal) is var open and > 0) name = name[..open].TrimEnd();
        return name;
    }

    /// <summary>A package's family from its full name, "Name_Version_Architecture_ResourceId_PublisherId": the name and
    /// the publisher's id. Null for anything else.</summary>
    private static string? Family(string fullName)
    {
        var parts = fullName.Split('_');
        return parts.Length == 5 && parts[0].Length > 0 && parts[4].Length > 0 ? parts[0] + "_" + parts[4] : null;
    }
}
