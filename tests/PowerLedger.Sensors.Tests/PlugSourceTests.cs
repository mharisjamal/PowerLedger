using PowerLedger.Contracts;
using PowerLedger.Sensors.Plugs;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

/// <summary>Plan AG: the plug source, which reads the owner's smart plug on a thread of its own and fills the ticks with what
/// it last read while that is fresh.</summary>
public class PlugSourceTests
{
    /// <summary>The service's own time limit for a read: a shorter one turned a slow first exchange under load into "did not
    /// answer in time" (see <see cref="PlugConnectionTests"/>), which no test here is about.</summary>
    private static readonly TimeSpan Limit = PlugNetwork.DefaultTimeout;

    private TimeSpan _now = TimeSpan.FromMinutes(1);

    [Fact]
    public async Task A_plug_read_fills_the_tick_with_its_watts_name_and_what_it_powers()
    {
        await using var shelly = new FakeShelly();
        var target = new PlugTarget(PlugKind.Shelly, shelly.Address, Load: PlugLoad.ThisPcAndMonitors);
        using var source = Source(() => target);

        Tick(source).PlugW.ShouldBeNull();                       // takes up the settings; nothing read yet
        source.Unavailable.ShouldBe($"{shelly.Address} not read yet");
        await source.PollAsync();
        var draft = Tick(source);

        draft.PlugW.ShouldBe(63.2);
        draft.PlugName.ShouldBe("PC plug");
        draft.PlugLoad.ShouldBe(PlugLoad.ThisPcAndMonitors);
        source.Unavailable.ShouldBeNull();
    }

    [Fact]
    public async Task A_reading_older_than_fifteen_seconds_fills_nothing()
    {
        await using var shelly = new FakeShelly();
        var target = new PlugTarget(PlugKind.Shelly, shelly.Address);
        using var source = Source(() => target);
        Tick(source);
        await source.PollAsync();

        _now += PlugSource.StaleAfter + TimeSpan.FromSeconds(1);

        Tick(source).PlugW.ShouldBeNull();
    }

    [Fact]
    public async Task New_settings_start_over_and_the_old_plug_s_reading_is_never_used()
    {
        await using var shelly = new FakeShelly();
        await using var kasa = new FakeKasa();
        PlugTarget target = new(PlugKind.Shelly, shelly.Address);
        using var source = Source(() => target);
        Tick(source);
        await source.PollAsync();

        target = new PlugTarget(PlugKind.Kasa, kasa.Address);

        Tick(source).PlugW.ShouldBeNull();
        await source.PollAsync();
        Tick(source).PlugW.ShouldBe(63.1);
    }

    [Fact]
    public async Task A_plug_that_fails_says_why_and_is_tried_again_after_a_wait_that_doubles()
    {
        await using var shelly = new FakeShelly(password: "sec ret");
        var target = new PlugTarget(PlugKind.Shelly, shelly.Address, Name: "PC plug");
        using var source = Source(() => target);
        Tick(source);

        var first = await source.PollAsync();
        var second = await source.PollAsync();

        source.Unavailable.ShouldBe("PC plug asks for its password.");
        second.ShouldBe(first * 2);
        Tick(source).PlugW.ShouldBeNull();
    }

    [Fact]
    public void Without_a_plug_set_up_nothing_is_read_and_the_status_says_so()
    {
        using var source = Source(() => null);

        Tick(source).PlugW.ShouldBeNull();
        source.Unavailable.ShouldBe("no smart plug is set up");
        source.Supported.ShouldBeTrue();
        source.Name.ShouldBe("plug");
    }

    [Fact]
    public async Task The_plug_is_read_as_often_as_the_ticks_come_but_never_more_than_its_kind_allows()
    {
        await using var shelly = new FakeShelly();
        var target = new PlugTarget(PlugKind.Shelly, shelly.Address);
        using var source = Source(() => target);

        Tick(source);
        _now += TimeSpan.FromSeconds(1);
        Tick(source);
        (await source.PollAsync()).ShouldBe(TimeSpan.FromSeconds(2));       // ticks every second: the plug every two

        _now += TimeSpan.FromSeconds(5);
        Tick(source);
        (await source.PollAsync()).ShouldBe(TimeSpan.FromSeconds(5));       // nobody watching: every five, as the ticks
    }

    [Fact]
    public async Task A_source_that_runs_itself_reads_the_plug_on_its_own_thread_until_disposed()
    {
        await using var shelly = new FakeShelly();
        var target = new PlugTarget(PlugKind.Shelly, shelly.Address);
        var source = new PlugSource(() => target);

        source.Contribute(new SampleDraft());
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        double? watts = null;
        while (DateTime.UtcNow < deadline && watts is null)
        {
            await Task.Delay(50);
            var draft = new SampleDraft();
            source.Contribute(draft);
            watts = draft.PlugW;
        }
        source.Dispose();

        watts.ShouldBe(63.2);
    }

    private PlugSource Source(Func<PlugTarget?> target) => new(target, () => _now, runsItself: false, Limit);

    private static SampleDraft Tick(PlugSource source)
    {
        var draft = new SampleDraft();
        source.Contribute(draft);
        return draft;
    }
}
