using PowerLedger.Sensors;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

public class WmiTests
{
    [Theory]
    [InlineData(WmiStatus.NotSupported)]     // what WMI refuses a monitor class with once no display is left
    [InlineData(WmiStatus.InvalidClass)]     // a class that isn't registered at all
    public void A_refusal_that_says_a_class_has_no_instances_means_it_has_none(WmiStatus status)
        => Wmi.MeansNoInstances(status).ShouldBeTrue();

    [Theory]
    [InlineData(WmiStatus.TimedOut)]
    [InlineData(WmiStatus.AccessDenied)]
    [InlineData(WmiStatus.ProviderFailure)]
    [InlineData(WmiStatus.ProviderLoadFailure)]
    [InlineData(WmiStatus.ShuttingDown)]
    [InlineData(WmiStatus.Failed)]
    [InlineData(WmiStatus.InvalidNamespace)]
    [InlineData(WmiStatus.InvalidQuery)]     // what a misspelt property gives
    public void Any_other_refusal_is_wmi_failing_to_answer(WmiStatus status)
        => Wmi.MeansNoInstances(status).ShouldBeFalse();
}
