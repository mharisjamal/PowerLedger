namespace PowerLedger.Storage;

/// <summary>DDL per schema version. Never edit a shipped version; add a new one.</summary>
internal static class Schema
{
    public const string V1 = """
        CREATE TABLE samples_raw (
            ts_ms        INTEGER PRIMARY KEY,
            delta_s      REAL    NOT NULL,
            total_w      REAL    NOT NULL,
            quality      INTEGER NOT NULL,
            cpu_w        REAL    NOT NULL,
            gpu_w        REAL    NOT NULL,
            display_w    REAL    NOT NULL,
            ram_w        REAL    NOT NULL,
            storage_w    REAL    NOT NULL,
            board_w      REAL    NOT NULL,
            extras_w     REAL    NOT NULL,
            monitors_w   REAL    NOT NULL,
            psu_loss_w   REAL    NOT NULL,
            unattributed_w REAL NOT NULL,
            on_battery   INTEGER NOT NULL,
            display_on   INTEGER NOT NULL,
            user_idle    INTEGER NOT NULL,
            locked       INTEGER NOT NULL,
            cpu_load     REAL    NOT NULL,
            gpu_load     REAL,
            brightness   REAL,
            suspect      INTEGER NOT NULL
        );

        CREATE TABLE samples_1m (
            start_ms     INTEGER PRIMARY KEY,
            avg_w        REAL NOT NULL, max_w REAL NOT NULL,
            energy_wh    REAL NOT NULL, cpu_wh REAL NOT NULL, gpu_wh REAL NOT NULL, display_wh REAL NOT NULL, rest_wh REAL NOT NULL,
            idle_on_wh   REAL NOT NULL, idle_off_wh REAL NOT NULL,
            idle_on_s    REAL NOT NULL, idle_off_s REAL NOT NULL,
            on_s         REAL NOT NULL, battery_s REAL NOT NULL, gap_s REAL NOT NULL,
            sample_count INTEGER NOT NULL,
            measured_s   REAL NOT NULL, calibrated_s REAL NOT NULL, estimated_s REAL NOT NULL
        );

        CREATE TABLE samples_1h (
            start_ms     INTEGER PRIMARY KEY,
            avg_w        REAL NOT NULL, max_w REAL NOT NULL,
            energy_wh    REAL NOT NULL, cpu_wh REAL NOT NULL, gpu_wh REAL NOT NULL, display_wh REAL NOT NULL, rest_wh REAL NOT NULL,
            idle_on_wh   REAL NOT NULL, idle_off_wh REAL NOT NULL,
            idle_on_s    REAL NOT NULL, idle_off_s REAL NOT NULL,
            on_s         REAL NOT NULL, battery_s REAL NOT NULL, gap_s REAL NOT NULL,
            sample_count INTEGER NOT NULL,
            measured_s   REAL NOT NULL, calibrated_s REAL NOT NULL, estimated_s REAL NOT NULL
        );

        CREATE TABLE sessions (
            id         INTEGER PRIMARY KEY AUTOINCREMENT,
            start_ms   INTEGER NOT NULL,
            end_ms     INTEGER,
            reason     TEXT    NOT NULL,
            end_reason TEXT
        );
        CREATE INDEX ix_sessions_start ON sessions(start_ms);

        CREATE TABLE tariffs (
            id                INTEGER PRIMARY KEY AUTOINCREMENT,
            effective_from_ms INTEGER NOT NULL,
            price_micro       INTEGER NOT NULL,
            currency          TEXT    NOT NULL
        );

        CREATE TABLE calibration (
            inventory_hash TEXT    NOT NULL,
            bucket         INTEGER NOT NULL,
            baseline_w     REAL    NOT NULL,
            samples        INTEGER NOT NULL,
            updated_ms     INTEGER NOT NULL,   -- diagnostic only: when this bucket was last saved
            PRIMARY KEY (inventory_hash, bucket)
        );

        CREATE TABLE hardware_inventory (
            hash        TEXT PRIMARY KEY,
            detected_ms INTEGER NOT NULL,
            json        TEXT    NOT NULL
        );

        CREATE TABLE settings (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        """;

    /// <summary>Opt-in data sharing (data-sharing design §4): what each reading measured, and the outbox of minutes and
    /// events waiting to be sent. Readings from before read 0: the model, the whole card, nothing measured.</summary>
    public const string V2 = """
        ALTER TABLE samples_raw ADD COLUMN total_source  INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE samples_raw ADD COLUMN gpu_scope     INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE samples_raw ADD COLUMN measured_mask INTEGER NOT NULL DEFAULT 0;

        CREATE TABLE outbox_minutes (
            start_ms INTEGER PRIMARY KEY, day TEXT NOT NULL, minute INTEGER NOT NULL,
            avg_w REAL NOT NULL, max_w REAL NOT NULL,
            cpu_w REAL NOT NULL, gpu_w REAL NOT NULL, display_w REAL NOT NULL, ram_w REAL NOT NULL, storage_w REAL NOT NULL,
            board_w REAL NOT NULL, extras_w REAL NOT NULL, monitors_w REAL NOT NULL, psu_loss_w REAL NOT NULL,
            unattributed_w REAL NOT NULL,
            cpu_load REAL NOT NULL, gpu_load REAL, brightness REAL,
            display_on_s REAL NOT NULL, idle_s REAL NOT NULL, locked_s REAL NOT NULL, battery_s REAL NOT NULL,
            measured_s REAL NOT NULL, calibrated_s REAL NOT NULL, estimated_s REAL NOT NULL,
            samples INTEGER NOT NULL, total_source INTEGER NOT NULL, gpu_scope INTEGER NOT NULL, measured_mask INTEGER NOT NULL
        );
        CREATE INDEX outbox_minutes_day ON outbox_minutes(day);

        CREATE TABLE outbox_events (
            id   INTEGER PRIMARY KEY AUTOINCREMENT,
            day  TEXT NOT NULL,
            kind TEXT NOT NULL,         -- 'crash' (one row each), 'usage' and 'sources' (one row a day, merged)
            json TEXT NOT NULL
        );
        CREATE INDEX outbox_events_day ON outbox_events(day, kind);
        """;

    /// <summary>Households (households design §1): every member PC's hour rows, this PC's own among them, and the members as
    /// this PC knows them. A row is replaced only by one that changed later. A member's kind is its ChassisKind as a number.</summary>
    public const string V3 = """
        CREATE TABLE household_rows (
            device_id    TEXT    NOT NULL,
            hour_ms      INTEGER NOT NULL,
            energy_wh    REAL NOT NULL, cpu_wh REAL NOT NULL, gpu_wh REAL NOT NULL, display_wh REAL NOT NULL, rest_wh REAL NOT NULL,
            idle_on_wh   REAL NOT NULL, idle_off_wh REAL NOT NULL,
            on_s         REAL NOT NULL, battery_s REAL NOT NULL, idle_s REAL NOT NULL,
            measured_s   REAL NOT NULL, calibrated_s REAL NOT NULL, estimated_s REAL NOT NULL,
            cost_micro   INTEGER,            -- null with no tariff
            currency     TEXT,
            changed_ms   INTEGER NOT NULL,
            PRIMARY KEY (device_id, hour_ms)
        );
        CREATE INDEX household_rows_changed ON household_rows(device_id, changed_ms);

        CREATE TABLE household_members (
            device_id      TEXT PRIMARY KEY,
            name           TEXT    NOT NULL,
            kind           INTEGER NOT NULL,
            sign_key       BLOB    NOT NULL,
            dh_key         BLOB    NOT NULL,
            added_ms       INTEGER NOT NULL,
            left_ms        INTEGER,
            last_synced_ms INTEGER
        );
        """;

    /// <summary>The calibration learner of Plan AC: each bucket's mean CPU watts, the weight of its data in minutes on
    /// battery, and the spreads its slope is fitted from. A bucket from before has a null CPU mean, which the learner reads as
    /// one that kept only its mean rest.</summary>
    public const string V4 = """
        ALTER TABLE calibration ADD COLUMN cpu_w           REAL;
        ALTER TABLE calibration ADD COLUMN minutes         REAL NOT NULL DEFAULT 0;
        ALTER TABLE calibration ADD COLUMN cpu_spread      REAL NOT NULL DEFAULT 0;
        ALTER TABLE calibration ADD COLUMN cpu_draw_spread REAL NOT NULL DEFAULT 0;
        """;

    /// <summary>Asleep energy (accuracy A10): what the machine drew asleep, estimated, on the tick that reached back across
    /// the sleep, and in the minute and hour rows the sleep is stored in. Rows from before read none. And the energy the
    /// battery gave (accuracy A9), at the pack, which the totals count at the wall: a minute row from before takes its
    /// energy's share of its on-time spent on battery, which is exact for a minute on battery throughout, as most are. An
    /// hour row takes the sum of its minutes' (Plan AC review: a laptop draws less on battery, so the hour's own share gave
    /// the battery 9.7% too much on the owner's), and the share of what its minutes leave only where retention purged them.
    /// Each figure comes from the rows' own columns alone, so running it again gives the same. A tick on battery keeps what
    /// the pack itself gave, the total less a monitor with a plug of its own, since the minutes are folded from the ticks.</summary>
    public const string V5 = """
        ALTER TABLE samples_raw ADD COLUMN asleep_w REAL;
        ALTER TABLE samples_raw ADD COLUMN pack_w REAL;
        ALTER TABLE samples_1m  ADD COLUMN asleep_wh REAL NOT NULL DEFAULT 0;
        ALTER TABLE samples_1h  ADD COLUMN asleep_wh REAL NOT NULL DEFAULT 0;
        ALTER TABLE samples_1m  ADD COLUMN battery_wh REAL NOT NULL DEFAULT 0;
        ALTER TABLE samples_1h  ADD COLUMN battery_wh REAL NOT NULL DEFAULT 0;
        UPDATE samples_1m SET battery_wh = energy_wh * MIN(1.0, battery_s / on_s) WHERE on_s > 0 AND battery_s > 0;
        UPDATE samples_1h SET battery_wh = (
            SELECT MIN(h.energy_wh, MAX(0, COALESCE(SUM(m.battery_wh), 0) + CASE
                WHEN h.on_s - COALESCE(SUM(m.on_s), 0) > 0 AND h.battery_s - COALESCE(SUM(m.battery_s), 0) > 0
                THEN (h.energy_wh - COALESCE(SUM(m.energy_wh), 0))
                     * MIN(1.0, (h.battery_s - COALESCE(SUM(m.battery_s), 0)) / (h.on_s - COALESCE(SUM(m.on_s), 0)))
                ELSE 0 END))
            FROM samples_1h h LEFT JOIN samples_1m m ON m.start_ms >= h.start_ms AND m.start_ms < h.start_ms + 3600000
            WHERE h.start_ms = samples_1h.start_ms)
        WHERE on_s > 0 AND battery_s > 0;
        """;

    /// <summary>V6 (Plan AE, the Apps page): the energy each app used, per hour. Each app is a row of apps, once (review
    /// item 2: an hour's rows name it by number, not by its path twice over). Its key is its image path in lower case without
    /// version folders, "pkg:" and a Store package family, or one of "::windows" (Windows' own processes, and drivers'
    /// interrupts and deferred calls), "::idle" (the processor and graphics at rest, split by no app), "::closed" (busy time
    /// no running process explains: programs that ended, or started and ended, between two looks), "::otherusers" (another
    /// signed in user's apps) and "::other" (apps past the hour's busiest 25, and any time no look could split). Name is what
    /// the App shows, the newest the service read; path, where there is one, is the image the App takes the icon from.
    /// An app_hours row holds an app's share of the hour's processor and graphics energy in samples_1h (cpu_wh, gpu_wh, at
    /// the pack, the bands' own scale), so for an hour the service attributed throughout, each column summed over the hour's
    /// rows is that hour row's figure; run_s is how long the app had a process running in the hour, front_s how long it held
    /// the window in front. user_id is who ran it (review item 10): a number from the person's account (Core's AppUsers, a
    /// hash of the SID), 0 for the machine's own accounts and the special keys; the App shows a person their own apps by
    /// name and pools everyone else's under Other users. Never shared, never synced to a household.</summary>
    public const string V6 = """
        CREATE TABLE apps (
            id   INTEGER PRIMARY KEY,
            key  TEXT    NOT NULL UNIQUE,
            name TEXT    NOT NULL,
            path TEXT
        );
        CREATE TABLE app_hours (
            start_ms INTEGER NOT NULL,
            user_id  INTEGER NOT NULL,
            app_id   INTEGER NOT NULL,
            cpu_wh   REAL    NOT NULL,
            gpu_wh   REAL    NOT NULL,
            run_s    REAL    NOT NULL,
            front_s  REAL    NOT NULL,
            PRIMARY KEY (start_ms, user_id, app_id)
        ) WITHOUT ROWID;
        """;

    /// <summary>V7 (Plan AG): two figures more per app and hour. away_wh is the processor and graphics energy the app was
    /// given while nobody was at the PC (the user idle, the session locked or the display off), part of cpu_wh + gpu_wh, for
    /// the "While you were away" card. windows_wh is what Windows' own Energy Estimation Engine gave the app for the hour,
    /// for the cross-check on the Apps page; null where Windows gave nothing.</summary>
    public const string V7 = """
        ALTER TABLE app_hours ADD COLUMN away_wh REAL NOT NULL DEFAULT 0;
        ALTER TABLE app_hours ADD COLUMN windows_wh REAL;
        """;
}
