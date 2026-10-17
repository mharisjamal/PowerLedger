using System.Diagnostics;
using PowerLedger.Sensors;
using Shouldly;
using Xunit.Abstractions;

namespace PowerLedger.Sensors.Tests;

/// <summary>The processor load on this machine, read as the service reads it.</summary>
[Trait("Category", "Hardware")]
public class LoadHardwareTests(ITestOutputHelper output)
{
    [Fact]
    public void Windows_keeps_the_processor_utility_and_reading_it_costs_well_under_the_tick_budget()
    {
        // Windows 8 and later keep it; the development laptop runs Windows 11.
        using var counter = ProcessorUtility.Open().ShouldNotBeNull();
        var before = counter.Read().ShouldNotBeNull();
        Thread.Sleep(1000);
        var now = counter.Read().ShouldNotBeNull();
        var load = ProcessorUtility.Load(before, now).ShouldNotBeNull();
        load.ShouldBeInRange(0, 1);

        // Spec §4 budgets about 2 ms a tick for the fast sources. What a read costs is its fastest of twenty: the mean also
        // holds the time the thread waited for a processor, which on a machine running other work is most of it (a mean
        // of 0.09 ms on a quiet laptop, 1.7 ms with it 85 % busy).
        var fastest = double.MaxValue;
        var timer = new Stopwatch();
        for (var read = 0; read < 20; read++)
        {
            timer.Restart();
            counter.Read().ShouldNotBeNull();
            fastest = Math.Min(fastest, timer.Elapsed.TotalMilliseconds);
        }
        output.WriteLine($"utility {load:P1}, base {now.Base}, the fastest read took {fastest:0.000} ms");
        fastest.ShouldBeLessThan(2);
    }

    [Fact]
    public void The_source_gives_a_load_from_its_second_tick()
    {
        using var source = new CpuLoadSource();
        source.Contribute(new SampleDraft());
        Thread.Sleep(1000);

        var draft = new SampleDraft { CpuLoad = double.NaN };
        source.Contribute(draft);
        draft.CpuLoad.ShouldBeInRange(0, 1);
        output.WriteLine($"load {draft.CpuLoad:P1}");
    }
}
