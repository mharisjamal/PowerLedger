using Shouldly;

namespace PowerLedger.App.Tests;

/// <summary>
/// Perf review 17: the App rests once every window has been hidden for a while (a minute in the App), on one timer armed
/// only while nothing shows; a window showing stops it, and the next hiding arms it again.
/// </summary>
public class HiddenRestTests
{
    private static readonly TimeSpan After = TimeSpan.FromMilliseconds(80);

    [Fact]
    public void Hidden_for_the_while_it_rests_once_and_the_timer_stops()
        => UiHarness.OnUi(() =>
        {
            var rests = 0;
            using var rest = new HiddenRest(() => rests++, After);
            rest.Shows(false);
            rest.Waiting.ShouldBeTrue();
            UiHarness.PumpUntil(() => rests == 1, TimeSpan.FromSeconds(5), "the rest");
            rest.Rested.ShouldBeTrue();
            rest.Waiting.ShouldBeFalse("nothing wakes once rested");
            UiHarness.Pump(After * 4);
            rests.ShouldBe(1);
        });

    [Fact]
    public void A_window_shown_before_the_while_is_up_stops_it_and_hiding_again_starts_it_over()
        => UiHarness.OnUi(() =>
        {
            var rests = 0;
            using var rest = new HiddenRest(() => rests++, TimeSpan.FromMilliseconds(400));
            rest.Shows(false);
            UiHarness.Pump(TimeSpan.FromMilliseconds(100));
            rest.Shows(true);
            rest.Waiting.ShouldBeFalse();
            UiHarness.Pump(TimeSpan.FromMilliseconds(600));
            rests.ShouldBe(0);
            rest.Shows(false);
            rest.Waiting.ShouldBeTrue();
            UiHarness.PumpUntil(() => rests == 1, TimeSpan.FromSeconds(5), "the rest");
        });

    [Fact]
    public void Shown_after_a_rest_and_hidden_again_it_rests_again()
        => UiHarness.OnUi(() =>
        {
            var rests = 0;
            using var rest = new HiddenRest(() => rests++, After);
            rest.Shows(false);
            UiHarness.PumpUntil(() => rests == 1, TimeSpan.FromSeconds(5), "the first rest");
            rest.Shows(false);
            rest.Waiting.ShouldBeFalse("still hidden: rested already");
            rest.Shows(true);
            rest.Rested.ShouldBeFalse();
            rest.Shows(false);
            UiHarness.PumpUntil(() => rests == 2, TimeSpan.FromSeconds(5), "the second rest");
        });

    [Fact]
    public void Shown_it_never_arms()
        => UiHarness.OnUi(() =>
        {
            using var rest = new HiddenRest(() => throw new InvalidOperationException("rested while shown"), After);
            rest.Shows(true);
            rest.Waiting.ShouldBeFalse();
            UiHarness.Pump(After * 3);
        });
}
