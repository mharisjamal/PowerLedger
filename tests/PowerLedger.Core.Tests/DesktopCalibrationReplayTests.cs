using PowerLedger.Contracts;
using PowerLedger.Core;
using Shouldly;
using Xunit.Abstractions;

namespace PowerLedger.Core.Tests;

/// <summary>
/// Plan AG, research item 6: a replay of desktop calibration. No desktop with a meter has recorded data yet, so a desktop is
/// simulated whose real draw differs from PowerLedger's defaults the way real ones do: a Gold 850 W supply where the profile
/// says Bronze at 650 W, a board, memory, drives and fans that draw more than the defaults, and the processor's regulators
/// on the motherboard adding a tenth of its package watts that the package figure leaves out. A smart plug reads it, one
/// tick late and to a tenth of a watt, for eight hours of mixed use, and the PC is then read for another eight with the plug
/// gone: the model as it stands, and the model with what the plug taught it, against what the PC really drew.
/// </summary>
public class DesktopCalibrationReplayTests(ITestOutputHelper output)
{
    private const double Tick = 5;     // seconds: the service's pace while nobody watches

    [Fact]
    public void Eight_hours_on_a_plug_leave_a_desktop_calibrated_to_within_a_few_percent_once_the_plug_is_gone()
    {
        var (learner, trained) = Train(new Random(42), Mixed);
        var (estimated, calibrated, minuteError) = Replay(learner, new Random(7), Mixed);

        output.WriteLine($"trained on {trained / 3600.0:0.0} h measured; slope {learner.LearnedSlope:0.000}");
        output.WriteLine($"energy bias, model as it stands: {estimated:+0.0%;-0.0%}; with what the plug taught it: {calibrated:+0.0%;-0.0%}");
        output.WriteLine($"minute error with the plug's lesson: {minuteError:0.0%}");
        Math.Abs(estimated).ShouldBeGreaterThan(0.08, "the defaults are well out for this PC, as for real ones");
        Math.Abs(calibrated).ShouldBeLessThan(0.02);
        minuteError.ShouldBeLessThan(0.04);
    }

    [Fact]
    public void A_plug_seen_only_at_light_loads_still_leaves_heavy_ones_far_nearer_than_the_defaults()
    {
        // The lesson is a line through what the plug saw; a load it never saw is read off that line, not measured.
        var (learner, _) = Train(new Random(42), Light);
        var (estimated, calibrated, minuteError) = Replay(learner, new Random(7), Heavy);

        output.WriteLine($"trained on light loads, read on heavy ones: bias as it stands {estimated:+0.0%;-0.0%}, calibrated {calibrated:+0.0%;-0.0%}, minute error {minuteError:0.0%}");
        Math.Abs(calibrated).ShouldBeLessThan(Math.Abs(estimated) / 2);
    }

    /// <summary>Kinds of use: idle, office work, a compile and a game, each with its processor and card watts and whether the
    /// display is on.</summary>
    private sealed record Use(double CpuW, double CpuSpread, double GpuW, double GpuSpread, bool DisplayOn);

    private static readonly Use Idle = new(9, 2, 17, 2, DisplayOn: true);
    private static readonly Use Away = new(8, 1, 15, 1, DisplayOn: false);
    private static readonly Use Office = new(22, 8, 24, 4, DisplayOn: true);
    private static readonly Use Compile = new(105, 15, 20, 3, DisplayOn: true);
    private static readonly Use Game = new(70, 20, 260, 50, DisplayOn: true);

    private static readonly Use[] Mixed = [Idle, Away, Office, Office, Compile, Game];
    private static readonly Use[] Light = [Idle, Away, Office];
    private static readonly Use[] Heavy = [Compile, Game, Office];

    /// <summary>What the simulated PC really draws at the wall: its parts, its regulators' losses on the processor's watts,
    /// through a Gold 850 W supply's curve.</summary>
    private static double Truth(double cpu, double gpu)
    {
        var dc = (cpu * 1.10) + gpu + 8 /* memory */ + 6 /* drives */ + 26 /* board */ + 5 /* fans */;
        return dc / PsuEfficiency.At(PsuTier.Gold, dc / 850);
    }

    private static PowerModel Model(IWallCalibration? wall)
        => new(MachineProfile.DefaultDesktop, HardwareFacts.DesktopDefaults, new PowerModelOptions(), new FixedBaseline(null), wall: wall);

    /// <summary>Eight hours read with a plug, fed to a wall learner as the service feeds it.</summary>
    private static (CalibrationLearner Learner, int Seconds) Train(Random random, Use[] uses)
    {
        var learner = CalibrationLearner.ForWall();
        var model = Model(null);
        var lastTruth = double.NaN;
        foreach (var (at, cpu, gpu, displayOn) in Ticks(random, uses))
        {
            var truth = Truth(cpu, gpu);
            var plug = Math.Round(double.IsNaN(lastTruth) ? truth : lastTruth, 1);    // a tick late, to a tenth of a watt
            lastTruth = truth;
            var s = Sample(at, cpu, gpu, displayOn) with { PlugW = plug };
            var r = model.Evaluate(s, out var monitors, out var modelled);
            if (r.TotalSource == TotalSource.Plug) learner.ObserveTotal(s, modelled, r.TotalW - monitors.OwnPlug);
        }
        return (learner, learner.TotalSeconds);
    }

    /// <summary>Eight more hours without the plug: the energy bias of the model as it stands and of the calibrated one against
    /// the truth, and the calibrated one's mean error minute by minute.</summary>
    private static (double Estimated, double Calibrated, double MinuteError) Replay(CalibrationLearner learner, Random random, Use[] uses)
    {
        var plain = Model(null);
        var calibrated = Model(learner);
        double truthWh = 0, plainWh = 0, calibratedWh = 0, minuteTruth = 0, minuteCalibrated = 0, errors = 0;
        var minutes = 0;
        var tick = 0;
        foreach (var (at, cpu, gpu, displayOn) in Ticks(random, uses))
        {
            var s = Sample(at, cpu, gpu, displayOn);
            var truth = Truth(cpu, gpu);
            var read = calibrated.Evaluate(s);
            read.Quality.ShouldBe(Quality.Calibrated);
            truthWh += truth * Tick / 3600;
            plainWh += plain.Evaluate(s).TotalW * Tick / 3600;
            calibratedWh += read.TotalW * Tick / 3600;
            minuteTruth += truth;
            minuteCalibrated += read.TotalW;
            if (++tick % (int)(60 / Tick) == 0)
            {
                errors += Math.Abs(minuteCalibrated - minuteTruth) / minuteTruth;
                minutes++;
                minuteTruth = minuteCalibrated = 0;
            }
        }
        return ((plainWh / truthWh) - 1, (calibratedWh / truthWh) - 1, errors / minutes);
    }

    /// <summary>Eight hours of ticks: kinds of use in turn for 2 to 20 minutes each, the watts moving about each use's level.</summary>
    private static IEnumerable<(DateTimeOffset At, double Cpu, double Gpu, bool DisplayOn)> Ticks(Random random, Use[] uses)
    {
        var at = TestData.T0;
        var end = at.AddHours(8);
        while (at < end)
        {
            var use = uses[random.Next(uses.Length)];
            var until = at.AddMinutes(2 + random.Next(19));
            for (; at < until && at < end; at = at.AddSeconds(Tick))
            {
                var cpu = Math.Max(3, use.CpuW + ((random.NextDouble() - 0.5) * 2 * use.CpuSpread));
                var gpu = Math.Max(8, use.GpuW + ((random.NextDouble() - 0.5) * 2 * use.GpuSpread));
                yield return (at, cpu, gpu, use.DisplayOn);
            }
        }
    }

    private static Sample Sample(DateTimeOffset at, double cpu, double gpu, bool displayOn)
        => TestData.Laptop(cpu: cpu, gpu: gpu, brightness: null, displayOn: displayOn, delta: Tick, ts: at);
}
