using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shouldly;

namespace PowerLedger.App.Tests;

/// <summary>Perf review P15 and Plan AG: both programs are published ahead of time compiled, and the App raises no
/// PropertyChanging, which nothing listens for.</summary>
public class BuildSettingsTests
{
    /// <summary>The App as ReadyToRun, self-contained (P15); the service as native code, NativeAOT, which its project sets
    /// so every build runs the AOT analysers (Plan AG), or as ReadyToRun on the JIT with -ServiceJit.</summary>
    [Fact]
    public void Every_program_is_published_compiled_ahead_of_time()
    {
        var script = File.ReadAllText(Path.Combine(Root(), "scripts", "publish.ps1"));

        var publishes = Regex.Matches(script, @"^\s*dotnet publish .*$", RegexOptions.Multiline).Select(match => match.Value).ToList();
        publishes.Count.ShouldBe(2, "the App, then the service");
        publishes[0].ShouldContain(@"src\PowerLedger.App");
        publishes[0].ShouldContain("-p:PublishReadyToRun=true");
        publishes[0].ShouldContain("--self-contained true");
        publishes[1].ShouldContain(@"src\PowerLedger.Service");
        script.ShouldContain("'--self-contained', 'true', '-p:PublishAot=false', '-p:PublishReadyToRun=true'");

        var service = System.Xml.Linq.XDocument.Load(Path.Combine(Root(), "src", "PowerLedger.Service", "PowerLedger.Service.csproj"));
        service.Descendants("PublishAot").ShouldHaveSingleItem().Value.ShouldBe("true");
    }

    [Fact]
    public void The_app_raises_no_property_changing()
    {
        // The App's own runtimeconfig, copied beside the tests: the switch the MVVM Toolkit reads at start.
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "PowerLedger.runtimeconfig.json")));

        config.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties")
            .GetProperty("MVVMTOOLKIT_ENABLE_INOTIFYPROPERTYCHANGING_SUPPORT").GetBoolean().ShouldBeFalse();
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PowerLedger.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("The repository root was not found above the test binaries.");
    }
}
