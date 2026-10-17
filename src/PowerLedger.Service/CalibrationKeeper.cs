using PowerLedger.Contracts;
using PowerLedger.Core;
using PowerLedger.Storage;

namespace PowerLedger.Service;

/// <summary>
/// The calibration learners for the machine in use, keyed by its hardware hash (spec §5): a laptop's from its battery, and a
/// desktop's from any measured total at the wall (Plan AG), stored apart under the hash with <see cref="WallSuffix"/>. Saved
/// on a timer, on suspend, on stop and before switching machines; never by comparing states, which compare by reference
/// (Plan A handoff).
/// </summary>
internal sealed class CalibrationKeeper(CalibrationRepository repository, CalibrationOptions options, TimeSpan saveEvery)
{
    /// <summary>What a desktop's wall learner is stored under, after the hardware hash.</summary>
    public const string WallSuffix = ":wall";

    private DateTimeOffset _lastSave;

    public CalibrationLearner Learner { get; private set; } = new(options);

    /// <summary>A desktop's draw at the wall as learned from a smart plug, a UPS or a power meter (Plan AG).</summary>
    public CalibrationLearner Wall { get; private set; } = CalibrationLearner.ForWall(options);

    public string? Hash { get; private set; }

    /// <summary>Switches to the learners for <paramref name="hash"/>, saving the current ones first. A no-op for the same hash.</summary>
    public void Use(string hash, DateTimeOffset now)
    {
        if (hash == Hash) return;
        if (Hash is not null) Save(now);
        var learner = new CalibrationLearner(options);
        learner.Import(repository.Load(hash));
        var wall = CalibrationLearner.ForWall(options);
        wall.Import(repository.Load(hash + WallSuffix));
        Learner = learner;
        Wall = wall;
        Hash = hash;
        _lastSave = now;
    }

    /// <summary>
    /// Feeds a desktop's tick to the wall learner when a measured total gave its reading: a smart plug, a UPS read in real
    /// watts, the machine's own input meter, or a power supply's figures. What the meter read is the reading's total less the
    /// monitors with plugs of their own, which every reading adds or holds; the model's figure is its uncalibrated count at
    /// the wall for the same parts. A laptop learns from its battery instead.
    /// </summary>
    public void ObserveWall(ChassisKind chassis, Reading reading, Sample sample, double modelledW, double ownPlugW)
    {
        if (chassis != ChassisKind.Desktop || reading.Quality != Quality.Measured || reading.Suspect) return;
        if (reading.TotalSource is not (TotalSource.Plug or TotalSource.Ups or TotalSource.PowerMeter or TotalSource.Bmc
                or TotalSource.PowerSupplyWall or TotalSource.PowerSupply))
        {
            return;
        }
        Wall.ObserveTotal(sample, modelledW, reading.TotalW - ownPlugW);
    }

    public void SaveIfDue(DateTimeOffset now)
    {
        if (now - _lastSave >= saveEvery) Save(now);
    }

    public void Save(DateTimeOffset now)
    {
        if (Hash is null) return;
        repository.Save(Hash, Learner.Export(), now);
        repository.Save(Hash + WallSuffix, Wall.Export(), now);
        _lastSave = now;
    }

    /// <summary>Forgets what was learned for this machine, on battery and at the wall, in memory and in storage.</summary>
    public void Reset(DateTimeOffset now)
    {
        Learner.Reset();
        Wall.Reset();
        if (Hash is not null)
        {
            repository.Clear(Hash);
            repository.Clear(Hash + WallSuffix);
        }
        _lastSave = now;
    }

    public CalibrationStatus Status()
    {
        var trusted = 0;
        var trustedAtTheWall = 0;
        for (var bucket = CalibrationBuckets.DisplayOff; bucket <= CalibrationBuckets.MaxBucket; bucket++)
        {
            if (Learner.GetBaseline(bucket) is not null) trusted++;
            if (Wall.GetWall(bucket) is not null) trustedAtTheWall++;
        }
        var wall = Wall.TotalSeconds > 0
            ? new WallCalibrationStatus(Wall.TotalSeconds, options.MinTotalSeconds, trustedAtTheWall, CalibrationBuckets.Count, Wall.LearnedSlope)
            : null;
        return new CalibrationStatus(Learner.TotalSeconds, options.MinTotalSeconds, trusted, CalibrationBuckets.Count, Learner.LearnedRestPerCpuWatt, wall);
    }
}
