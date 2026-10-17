using PowerLedger.Sensors;
using Shouldly;
using Xunit.Abstractions;

namespace PowerLedger.Sensors.Tests;

/// <summary>Each NVIDIA card's enforced power limit as the service reads it, on this machine. Read only: nothing is set.</summary>
[Trait("Category", "Hardware")]
public class NvmlLimitHardwareTests(ITestOutputHelper output)
{
    [Fact]
    public void Each_cards_limit_is_one_a_discrete_card_could_have_or_none_at_all()
    {
        using var nvml = new Nvml();
        if (!nvml.Available)
        {
            nvml.Unavailable.ShouldNotBeNull();
            return;
        }

        for (var index = 0; index < nvml.Devices.Count; index++)
        {
            // The development laptop's MX330 answers 5001 W, which is no limit, so it has none and keeps the table's rating.
            var reading = nvml.Read(index);
            output.WriteLine($"{nvml.Devices[index].Name}: limit {reading.LimitWatts?.ToString() ?? "none"}, watts {reading.PowerWatts?.ToString() ?? "none"}");
            if (reading.LimitWatts is { } limit) limit.ShouldBeInRange(NvmlPower.LowestLimitW, NvmlPower.HighestLimitW);
            if (nvml.Devices[index].Name.Contains("MX330", StringComparison.Ordinal)) reading.LimitWatts.ShouldBeNull();
        }
    }
}
