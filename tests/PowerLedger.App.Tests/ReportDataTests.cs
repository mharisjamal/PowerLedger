using System.Globalization;
using PowerLedger.Core;
using Shouldly;

namespace PowerLedger.App.Tests;

public class ReportDataTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 8, 14, 32, 0, TimeSpan.Zero);
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly SleepTimeouts Timeouts = new(TimeSpan.FromHours(3), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(5));

    private static ReportData Month(Func<RangeReport, RangeReport>? change = null)
    {
        var report = Reports.Typical(Ranges.ThisMonth(Now, Utc, English));
        return ReportData.From(change is null ? report : change(report), Timeouts, 0.38, Utc, English);
    }

    [Fact]
    public void A_month_so_far_reads_as_a_bill()
    {
        var data = Month();
        data.Title.ShouldBe("September 2026");
        data.Period.ShouldBe("1 Sep to 8 Sep 2026");
        data.HasData.ShouldBeTrue();
        data.Energy.ShouldBe("2.74");
        data.Cost.ShouldBe("$0.47");
        data.CostNote.ShouldBe("$0.17 / kWh");
        data.Co2.ShouldBe("1.04 kg");                                   // 2.74 kWh at 0.38 kg / kWh
        data.Co2Note.ShouldBe("at 0.38 kg / kWh");
        data.Average.ShouldBe("41");
        data.Peak.ShouldBe("68");
        data.PeakAt.ShouldBe("at 14:00, Tue 1 Sep");
        data.On.ShouldBe("60h 00m");
        data.Asleep.ShouldBe("50h 00m");
        data.Unmonitored.ShouldBe("5h 00m");
    }

    [Fact]
    public void Idle_waste_is_priced_and_the_advice_quotes_windows()
    {
        var data = Month();
        data.IdleWaste.ShouldBe("0.384 kWh");                          // 14% of 2.74 kWh
        data.IdleWasteNote.ShouldBe("≈ $0.07 · 14% of the energy");
        data.Advice.ShouldBe("Windows sleeps after 3 h idle when plugged in. Sleeping after 30 minutes would cut much of it.");
        data.IdleOn.ShouldBe("6h 00m");
        data.IdleOff.ShouldBe("2h 00m");
    }

    [Fact]
    public void Parts_equivalents_and_quality_are_written_out()
    {
        var data = Month();
        data.Parts.Select(p => p.Name).ShouldBe(new[] { "CPU package", "GPU", "Display", "Rest of system" });
        data.Parts[0].Energy.ShouldBe("1.18");
        data.Parts[0].Share.ShouldBe("43%");
        data.Parts[0].Fraction.ShouldBe(0.43, 1e-9);
        data.Equivalents.Select(e => e.Value).ShouldBe(new[] { "274 hours", "183", "15 km" });
        data.QualityText.ShouldBe("62% measured · 20% calibrated · 18% estimated");
        data.Quality.ShouldBe(new QualityMix(0.62, 0.2, 0.18));
    }

    [Fact]
    public void The_quality_legend_says_what_each_quality_is_and_where_the_monitors_watts_come_from()
    {
        // The Report screen and the PDF both show it. A monitor's watts come from its own figure whatever the quality, but
        // aren't always added: one running off the laptop is already in the battery's report.
        ReportData.QualityLegend.ShouldBe(
            "Measured: Windows' battery report. Calibrated: a model with a baseline learned on battery, or for a desktop from a smart plug, UPS or meter, ±10%. Estimated: the model alone, ±20%. "
            + "Smart plug, UPS, power supply, power meter, management controller and platform meter readings count as measured, except a UPS that gives its power only in VA, without its real watts. "
            + "External monitors' watts come from their own figures in every mode.");
    }

    [Fact]
    public void A_tariff_that_began_inside_the_range_says_from_when()
    {
        var range = Ranges.ThisMonth(Now, Utc, English);
        var data = Month(r => r with { Tariff = new Tariff(new DateTimeOffset(2026, 9, 5, 0, 0, 0, TimeSpan.Zero), 0.25m, "USD") });
        data.CostNote.ShouldBe("$0.25 / kWh from 5 Sep");
    }

    [Fact]
    public void Daily_bars_cover_every_day_of_the_month()
    {
        var data = Month();
        data.Days.Count.ShouldBe(30);
        data.Days[0].Day.ShouldBe(new DateOnly(2026, 9, 1));
        data.Days.Take(8).ShouldAllBe(d => d.Kwh > 0);
        data.Days.Skip(8).ShouldAllBe(d => d.Kwh == 0);
    }

    [Fact]
    public void Without_a_tariff_or_with_a_currency_change_the_cost_says_so()
    {
        var untariffed = Month(r => r with { Totals = r.Totals with { Currency = null, Cost = 0 } });
        untariffed.Cost.ShouldBe("N/A");
        untariffed.CostNote.ShouldBe("no tariff set");
        untariffed.IdleWasteNote.ShouldBe("14% of the energy");
        Month(r => r with { Totals = r.Totals with { CostIsPartial = true } }).CostNote
            .ShouldBe("partial: energy priced in an earlier currency is left out");
    }

    [Fact]
    public void A_day_reads_its_date_and_an_empty_range_has_no_data()
    {
        var today = ReportData.From(Reports.Typical(Ranges.Today(Now, Utc, English)), Timeouts, 0.38, Utc, English);
        today.Period.ShouldBe("Tue 8 Sep 2026");
        today.PeakAt.ShouldBe("at 14:00");
        today.Days.Count.ShouldBe(1);

        var empty = ReportData.From(Reports.Empty(Ranges.LastMonth(Now, Utc, English)), Timeouts, 0.38, Utc, English);
        empty.HasData.ShouldBeFalse();
        empty.Period.ShouldBe("1 Aug to 31 Aug 2026");
        empty.QualityText.ShouldBe("no readings");
    }

    /// <summary>Accuracy A10: what the PC drew asleep is in the energy and the cost, and shown on a line of its own, labelled
    /// as the estimate it is; the Breakdown table lists it above the total it is part of.</summary>
    [Fact]
    public void What_the_pc_drew_asleep_is_shown_apart_and_labelled_estimated()
    {
        Month().AsleepEnergy.ShouldBe("");
        var report = Reports.Typical(Ranges.ThisMonth(Now, Utc, English));
        var asleep = report with { Totals = report.Totals with { AsleepKwh = 0.123, EnergyKwh = report.Totals.EnergyKwh + 0.123 } };
        ReportData.From(asleep, Timeouts, 0.38, Utc, English).AsleepEnergy.ShouldBe("0.123");

        Bands.Rows(report.Totals, English, withTotal: true).Select(r => r.Name).ShouldBe(["CPU package", "GPU", "Display", "Rest of system", "Total"]);
        var rows = Bands.Rows(asleep.Totals, English, withTotal: true);
        rows.Select(r => r.Name).ShouldBe(["CPU package", "GPU", "Display", "Rest of system", "Asleep (estimated)", "Total"]);
        rows[4].Energy.ShouldBe("0.123");
        rows[4].Part.ShouldBeNull();
        Bands.Rows(asleep.Totals, English, withTotal: false).Count.ShouldBe(4);
    }

    /// <summary>Accuracy A9: what the battery gave is shown at its wall equivalent, labelled so; the Breakdown table lists
    /// what charging lost above the total it is part of.</summary>
    [Fact]
    public void What_the_battery_gave_is_shown_at_its_wall_equivalent()
    {
        Month().BatteryEnergy.ShouldBe("");
        var report = Reports.Typical(Ranges.ThisMonth(Now, Utc, English));
        var battery = report with { Totals = report.Totals with { BatteryKwh = 1.22 } };
        ReportData.From(battery, Timeouts, 0.38, Utc, English).BatteryEnergy.ShouldBe("1.22");

        var rows = Bands.Rows(battery.Totals, English, withTotal: true);
        rows.Select(r => r.Name).ShouldBe(["CPU package", "GPU", "Display", "Rest of system", "Battery charging losses", "Total"]);
        rows[4].Energy.ShouldBe(Format.Kwh(1.22 * (1 - (1 / BatteryRoundTrip.Factor)), English));
        rows[4].Energy.ShouldBe("0.219");
    }

    /// <summary>Plan AC review: the asleep and charging-loss lines are parts of the total, not totals, so they have a kind of
    /// their own to be drawn as; and in the table every share is of the total they and the bands add up to, which is then
    /// 100% of itself, while a chart's shares stay of the bands it draws.</summary>
    [Fact]
    public void The_lines_beside_the_bands_are_no_total_and_the_table_s_shares_are_of_its_total()
    {
        var losses = 0.25;
        var report = Reports.Typical(Ranges.ThisMonth(Now, Utc, English));
        var totals = report.Totals with
        {
            CpuKwh = 1, GpuKwh = 0.5, DisplayKwh = 0.25, RestKwh = 0.75, AsleepKwh = 0.25,
            BatteryKwh = losses / (1 - (1 / BatteryRoundTrip.Factor)), EnergyKwh = 3,
        };

        var rows = Bands.Rows(totals, English, withTotal: true);
        rows.Select(r => r.Kind).ShouldBe([PartRowKind.Band, PartRowKind.Band, PartRowKind.Band, PartRowKind.Band, PartRowKind.Beside, PartRowKind.Beside, PartRowKind.Total]);
        rows.Select(r => r.Share).ShouldBe(["33%", "17%", "8%", "25%", "8%", "8%", "100%"]);
        rows.Where(r => r.Kind != PartRowKind.Total).Sum(r => r.Fraction).ShouldBe(1, 1e-9);
        Bands.Rows(totals, English, withTotal: false).Select(r => r.Share).ShouldBe(["40%", "20%", "10%", "30%"]);

        var asleepOnly = Bands.Rows(Reports.Empty(Ranges.ThisMonth(Now, Utc, English)).Totals with { AsleepKwh = 0.2, EnergyKwh = 0.2 }, English, withTotal: true);
        asleepOnly.Select(r => r.Share).ShouldBe(["0%", "0%", "0%", "0%", "100%", "100%"]);
    }
}
