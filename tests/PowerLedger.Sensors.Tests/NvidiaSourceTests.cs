using PowerLedger.Contracts;
using PowerLedger.Core;
using PowerLedger.Sensors;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

public class NvidiaSourceTests
{
    private static NvidiaSource From(double? watts, double? load, bool present = true)
        => new(() => new GpuReading(present, watts, load), present, present ? null : "no NVIDIA GPU");

    [Fact]
    public void A_card_that_reports_power_fills_both_fields()
    {
        var draft = new SampleDraft();
        From(watts: 18.5, load: 0.42).Contribute(draft);

        draft.DGpuPresent.ShouldBeTrue();
        draft.DGpuW.ShouldBe(18.5);
        draft.DGpuLoad.ShouldBe(0.42);
    }

    [Fact]
    public void A_card_read_from_its_energy_counter_is_marked_exact_and_one_read_from_its_power_figure_is_not()
    {
        var draft = new SampleDraft();
        new NvidiaSource(() => new GpuReading(true, 150, 0.4, Exact: true), present: true, unavailable: null).Contribute(draft);
        draft.Gpus.ShouldHaveSingleItem().Exact.ShouldBeTrue();

        draft = new SampleDraft();
        From(watts: 18.5, load: 0.42).Contribute(draft);
        draft.Gpus.ShouldHaveSingleItem().Exact.ShouldBeFalse();
    }

    [Fact]
    public void A_card_with_no_power_sensor_still_reports_presence_and_load()
    {
        // The MX330 measured on the development laptop: utilisation yes, power not supported.
        var draft = new SampleDraft();
        From(watts: null, load: 0.31).Contribute(draft);

        draft.DGpuPresent.ShouldBeTrue();
        draft.DGpuW.ShouldBeNull();
        draft.DGpuLoad.ShouldBe(0.31);
    }

    [Fact]
    public void A_machine_with_no_nvidia_card_says_so_and_claims_nothing()
    {
        var source = new NvidiaSource(() => new GpuReading(false, null, null), present: false, unavailable: "no NVIDIA GPU");
        source.Supported.ShouldBeFalse();
        source.Unavailable.ShouldBe("no NVIDIA GPU");

        var draft = new SampleDraft();
        source.Contribute(draft);
        draft.DGpuPresent.ShouldBeFalse();
        draft.DGpuW.ShouldBeNull();
    }

    [Fact]
    public void A_switched_off_gpu_draws_nothing_and_nvml_is_never_asked()
    {
        // Measured on the development laptop: the MX330 sits in D3 on 39 ticks out of 40.
        var asked = false;
        var source = new NvidiaSource(() => { asked = true; return new GpuReading(true, null, 0.5); },
            present: true, unavailable: null, poweredOff: () => true);

        var draft = new SampleDraft();
        source.Contribute(draft);

        draft.DGpuPresent.ShouldBeTrue();
        draft.DGpuW.ShouldBe(0);
        draft.DGpuLoad.ShouldBe(0);
        asked.ShouldBeFalse();
    }

    [Fact]
    public void Every_card_is_added_with_its_name_pci_device_and_rating()
    {
        var source = new NvidiaSource(
        [
            new NvidiaCard("Quadro 6000", 0x06D8, new GpuRating(204, false), () => new GpuReading(true, null, 0.5), static () => false),
            new NvidiaCard("NVIDIA GeForce GTX 1080", 0x1B80, new GpuRating(180, false), () => new GpuReading(true, 150, 0.9), static () => false),
        ], present: true, unavailable: null, loadsEveryCard: true);

        var draft = new SampleDraft();
        source.Contribute(draft);

        draft.Gpus.Count.ShouldBe(2);
        draft.Gpus.ShouldAllBe(card => card.VendorId == DiscreteGpu.NvidiaVendor);
        draft.Gpus.Select(card => (card.Name, card.DeviceId, card.Watts, card.Load, card.Rating!.Value.Watts))
            .ShouldBe([("Quadro 6000", 0x06D8u, (double?)null, (double?)0.5, 204.0), ("NVIDIA GeForce GTX 1080", 0x1B80u, 150, 0.9, 180)]);
    }

    [Fact]
    public void Only_the_card_windows_has_switched_off_draws_nothing_and_is_not_asked()
    {
        var asked = 0;
        var source = new NvidiaSource(
        [
            new NvidiaCard("A", 1, null, () => { asked++; return new GpuReading(true, 99, 0.9); }, static () => true),
            new NvidiaCard("B", 2, null, () => new GpuReading(true, 40, 0.3), static () => false),
        ], present: true, unavailable: null, loadsEveryCard: true);

        var draft = new SampleDraft();
        source.Contribute(draft);

        draft.Gpus.Select(card => card.Watts).ShouldBe([0, 40]);
        asked.ShouldBe(0);
    }

    [Fact]
    public void A_card_that_breaks_leaves_the_tick_with_none_of_nvmls_cards()
    {
        // A lost GPU throws, the sampler backs the source off, and the tick keeps nothing half-read from it.
        var source = new NvidiaSource(
        [
            new NvidiaCard("A", 1, null, () => new GpuReading(true, 99, 0.9), static () => false),
            new NvidiaCard("B", 2, null, () => throw new InvalidOperationException("NVML error 15"), static () => false),
        ], present: true, unavailable: null, loadsEveryCard: true);

        var draft = new SampleDraft();
        Should.Throw<InvalidOperationException>(() => source.Contribute(draft));

        draft.Gpus.ShouldBeEmpty();
    }

    [Fact]
    public void The_source_is_named_for_the_status_screen()
        => From(1, 1).Name.ShouldBe("nvidia-gpu");

    [Fact]
    public void A_cards_enforced_limit_rates_it_in_place_of_the_tables_figure()
    {
        // The table can only guess a laptop card's rating from its name; the card knows what it is held to.
        var draft = Read(new GpuReading(true, null, 0.5, LimitWatts: 150), rating: new GpuRating(250, Rough: true));
        draft.Gpus.ShouldHaveSingleItem().Rating.ShouldBe(new GpuRating(150, Rough: false));
    }

    [Fact]
    public void Without_a_limit_the_tables_figure_rates_the_card()
    {
        var draft = Read(new GpuReading(true, null, 0.5), rating: new GpuRating(250, Rough: false));
        draft.Gpus.ShouldHaveSingleItem().Rating.ShouldBe(new GpuRating(250, Rough: false));
    }

    [Fact]
    public void A_card_worked_out_from_its_load_comes_to_no_more_than_its_enforced_limit()
    {
        // An RTX 4090 its owner holds to 300 W, flat out, with no reading of its own: the table's 450 W would count 150 W the
        // card cannot draw.
        var draft = Read(new GpuReading(true, null, 1.0, LimitWatts: 300), rating: new GpuRating(450, Rough: false));
        var model = new PowerModel(MachineProfile.DefaultDesktop, HardwareFacts.DesktopDefaults, new PowerModelOptions(), new NothingLearned());

        model.Evaluate(draft.ToSample(DateTimeOffset.UnixEpoch, 1)).Components.Gpu.ShouldBe(300, 1e-9);
    }

    private static SampleDraft Read(GpuReading reading, GpuRating rating)
    {
        var source = new NvidiaSource([new NvidiaCard("NVIDIA GeForce RTX 4090", 0x2684, rating, () => reading, static () => false)],
            present: true, unavailable: null, loadsEveryCard: true);
        var draft = new SampleDraft();
        source.Contribute(draft);
        return draft;
    }

    private sealed class NothingLearned : IBaselineProvider
    {
        public double? GetBaseline(int bucket) => null;
    }
}
