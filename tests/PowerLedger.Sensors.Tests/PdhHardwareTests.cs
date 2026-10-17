using System.Diagnostics;
using PowerLedger.Sensors;
using Shouldly;
using Xunit.Abstractions;

namespace PowerLedger.Sensors.Tests;

/// <summary>
/// The performance counters read through PDH, which the service, compiled ahead of time (Plan AG), uses in place of .NET's
/// PerformanceCounter, held on this PC to what .NET's own classes read.
/// </summary>
[Trait("Category", "Hardware")]
public class PdhHardwareTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("Energy Meter", "Energy")]
    [InlineData("Power Meter", "Power")]
    public void The_instances_are_the_ones_dotnet_lists(string category, string counter)
    {
        var listed = PdhQuery.Instances($@"\{category}(*)\{counter}");
        if (!PerformanceCounterCategory.Exists(category))
        {
            listed.ShouldBeNull();
            return;
        }
        output.WriteLine($"{category}: {string.Join(", ", listed ?? [])}");
        listed.ShouldNotBeNull().Order(StringComparer.Ordinal)
            .ShouldBe(new PerformanceCounterCategory(category).GetInstanceNames().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void An_object_windows_does_not_publish_has_no_instances_to_list()
        => PdhQuery.Instances(@"\PowerLedger No Such Object(*)\Nothing").ShouldBeNull();

    /// <summary>A snapshot read through PDH against one read the way .NET reads a category, straight after: the same
    /// instances, apart from processes that came or went in between, each engine's time no less than PDH read just before,
    /// and the same clock, Windows' own in 100 ns units.</summary>
    [Fact]
    public void A_gpu_engine_snapshot_holds_what_dotnet_reads()
    {
        if (!GpuEngines.Published) return;
        var snapshot = new GpuEngines().Read();
        var data = new PerformanceCounterCategory("GPU Engine").ReadCategory()["Utilization Percentage"];
        long dotnetAt = 0;
        var dotnet = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (InstanceData instance in data.Values)
        {
            dotnet[instance.InstanceName] = instance.RawValue;
            dotnetAt = instance.Sample.TimeStamp100nSec;
        }

        output.WriteLine($"{snapshot.RunningTime.Count} instances through PDH at {DateTime.FromFileTimeUtc(snapshot.At):O}, {dotnet.Count} through .NET at {DateTime.FromFileTimeUtc(dotnetAt):O}");
        snapshot.RunningTime.Count.ShouldBeGreaterThan(0);
        var shared = snapshot.RunningTime.Keys.Count(dotnet.ContainsKey);
        shared.ShouldBeGreaterThan(snapshot.RunningTime.Count * 9 / 10);
        foreach (var (instance, time) in snapshot.RunningTime)
        {
            if (dotnet.TryGetValue(instance, out var later)) later.ShouldBeGreaterThanOrEqualTo(time, instance);
        }
        (dotnetAt - snapshot.At).ShouldBeInRange(0, TimeSpan.FromSeconds(30).Ticks);
        Math.Abs(DateTime.UtcNow.ToFileTimeUtc() - snapshot.At).ShouldBeLessThan(TimeSpan.FromMinutes(1).Ticks);
    }
}
