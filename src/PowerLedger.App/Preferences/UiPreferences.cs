using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using PowerLedger.Core;

namespace PowerLedger.App;

/// <summary>Which palette to use: Windows' app mode, or one of the two forced.</summary>
internal enum ThemeChoice
{
    System,
    Dark,
    Light,
}

/// <summary>What only the App cares about (spec §9).</summary>
internal sealed record UiPreferences
{
    /// <summary>Grid intensity at or above this is not a real grid; the value is refused.</summary>
    public const double MaxCo2KgPerKwh = 2;

    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>Which front end the window opens in (Midnight look design §1, Aero look design §1): Midnight, the default
    /// since Aero became invite only (0.10.3, the owner's decision), for a new install and for a ui.json from before the
    /// look existed; Classic, or Aero once unlocked (<see cref="AeroApproved"/>), once chosen. A name this version doesn't
    /// know reads as the default rather than failing the whole file. It has a setter rather than init for the missing
    /// case: the JSON source generator gives an init-only property missing from the file its type's default, which is
    /// Classic, where a setter is left alone.</summary>
    [JsonConverter(typeof(LookJsonConverter))]
    public Look Look { get; set; } = Look.Midnight;

    /// <summary>The owner approved this PC's Aero request (0.10.7, <see cref="AeroAccess"/>), as the server last said, so
    /// Aero is a look it can choose; until then every load puts a saved Aero back to Midnight (<see cref="Locked"/>).
    /// False for a ui.json from before it existed, and for anything in it but true, which reads as locked rather than
    /// failing the file. 0.10.3's AeroUnlocked, from the invite code, is no longer read: those PCs ask again.</summary>
    [JsonConverter(typeof(TrueOnlyJsonConverter))]
    public bool AeroApproved { get; init; }

    /// <summary>The id this PC asked for Aero under (0.10.7), AERO- and 5 Crockford base32 characters, made once when
    /// Request Aero is first pressed; null before. Any other text in the file reads as null.</summary>
    public string? AeroRequestId { get; init; }

    /// <summary>The one-time banner that says this is the new look, with Switch back and Got it, has been retired: by one
    /// of its buttons or by any look switch (Midnight look design §1). It never shows again, in any look, until the move
    /// to Aero (<see cref="AeroIntroduced"/>) brings it back once.</summary>
    public bool LookIntroduced { get; init; }

    /// <summary>The one-time move to Aero of 0.10.0 to 0.10.2 was made. Retired in 0.10.3, when Aero became invite only
    /// (<see cref="Locked"/>): kept only so a ui.json that has it still reads and writes it.</summary>
    public bool AeroIntroduced { get; set; } = true;

    /// <summary>The look the one-time move to Aero moved this PC from, Classic or Midnight, for the banner's Switch back
    /// to return to (Aero look design §1); null for a PC that had none to leave (a new install, or no look saved, or one
    /// already on Aero). The move sets it; nothing else changes it.</summary>
    [JsonConverter(typeof(LookJsonConverter))]
    public Look? LookBeforeAero { get; init; }

    /// <summary>The Aero intro video has autoplayed once (Plan S intro), on the first Aero open after the move, before the
    /// banner; it never autoplays again, and Settings' Watch the Aero intro plays it without counting. False for a ui.json
    /// from before it existed, and for anything in it but true, which reads as unseen rather than failing the file.</summary>
    [JsonConverter(typeof(TrueOnlyJsonConverter))]
    public bool AeroIntroSeen { get; init; }

    /// <summary>Kilograms of CO₂ per kWh used for every CO₂ figure; spec §9's default is the world average, which a
    /// ui.json without the field keeps. It has a setter rather than init for that: the JSON source generator gives an
    /// init-only property missing from the file its type's default, 0, where a setter is left alone, and
    /// <see cref="Sanitised"/> cannot tell that 0 from a real factor.</summary>
    public double Co2KgPerKwh { get; set; } = Co2.DefaultKgPerKwh;

    /// <summary>The CO₂ factor has been seeded from Windows' region once (Plan AC, <see cref="Co2Once"/>). False for a new
    /// install and for a ui.json from before it, or with anything but true for it, which marks the file for the seeding.</summary>
    [JsonConverter(typeof(TrueOnlyJsonConverter))]
    public bool Co2Seeded { get; init; }

    /// <summary>The first-run wizard was finished once; it shows until then (spec §9).</summary>
    public bool FirstRunDone { get; init; }

    /// <summary>When the wizard finished (data-sharing design §3), for usage's "days since you started". Backfilled once
    /// for an install that already had <see cref="FirstRunDone"/> before this field existed.</summary>
    public DateTimeOffset? FirstRunAt { get; init; }

    /// <summary>Read each external monitor over its cable, read-only: whether it is on each minute, and its brightness every
    /// five minutes (Plans J and K). It stops only the requests sent to monitors; the refresh rate and HDR state Windows
    /// drives each at are read whatever it says, as that asks no monitor anything. On until the user unticks it; a ui.json
    /// from before it existed keeps it on. It has a setter rather than init for that: the JSON source generator gives an
    /// init-only property missing from the file its type's default, false, where a setter is left alone.</summary>
    public bool ReadMonitorBrightness { get; set; } = true;

    /// <summary>The newest version the tray has announced, so each version is announced once.</summary>
    public string? AnnouncedVersion { get; init; }

    /// <summary>The version that last ran, so the first start of a newer one can say it was updated.</summary>
    public string? LastVersion { get; init; }

    /// <summary>N2's signed-in e-mail, from the ID token, shown on the Household page; never sent anywhere, and never
    /// the account's authority, which is the session the service holds (households design §7).</summary>
    public string? SignedInEmail { get; init; }

    /// <summary>What the Midnight Dashboard's Energy used card covers, as its period menu last chose it. Since start until
    /// the menu is used: a ui.json from before the menu existed has no such field, and nothing older stood for it, so every
    /// PC starts there after the update. A name this version doesn't know reads as the default rather than failing the
    /// whole file; the setter keeps the default for a missing field, as <see cref="Look"/>'s does.</summary>
    [JsonConverter(typeof(EnergyPeriodJsonConverter))]
    public EnergyPeriod EnergyPeriod { get; set; } = EnergyPeriod.SinceStart;

    /// <summary>Aero's glass, as Settings' Glass section chose it (Aero look design §3). A ui.json from before it existed,
    /// or with null for it, takes the defaults; the setter keeps the default for a missing field, as
    /// <see cref="Look"/>'s does.</summary>
    public GlassSettings Glass { get; set; } = GlassSettings.Default;

    /// <summary>0.10.8's one-time Edge light reset has run (the owner's choice): a ui.json without it, or with anything
    /// but true for it, has its saved Edge light put to the new default, 10 %, as it loads (<see cref="EdgeLightOnce"/>);
    /// from then on the user's choice sticks. True for a new install, which starts at 10 % anyway. Init rather than a
    /// setter on purpose: the JSON source generator gives an init-only property missing from the file its type's
    /// default, false, which is what marks an older file for the reset.</summary>
    [JsonConverter(typeof(TrueOnlyJsonConverter))]
    public bool EdgeLightReset { get; init; } = true;

    /// <summary>The watts overlay, as Settings' Overlay section and its own menu chose it (Aero look design §5); missing or
    /// null reads as the defaults, as <see cref="Glass"/> does.</summary>
    public OverlaySettings Overlay { get; set; } = OverlaySettings.Default;

    /// <summary>Aero's window as last left (0.10.1, free-form): spread over the screen's work area, or the smaller
    /// centred layout at its bounds. Null until Aero's window has closed once, which opens it spread, as the demo.</summary>
    public AeroPlacement? AeroWindow { get; init; }

    /// <summary>Settings' "Tell me when an app uses power in the background" (Plan AG): off until the user turns it on, and
    /// for a ui.json from before it existed or with anything but true for it.</summary>
    [JsonConverter(typeof(TrueOnlyJsonConverter))]
    public bool BackgroundAlerts { get; init; }

    /// <summary>The apps the user said not to be told of again ("Not for this app", Plan AG), each with the name Settings
    /// lists it by; none for a ui.json from before, or with anything in it that is no such list. A setter, so a missing
    /// field keeps the default; held as an <see cref="EqualList{T}"/>, so preferences with the same apps are equal.</summary>
    [JsonConverter(typeof(QuietAppsJsonConverter))]
    public IReadOnlyList<QuietApp> QuietApps { get => _quietApps; set => _quietApps = EqualList<QuietApp>.Of(value); }

    private EqualList<QuietApp> _quietApps = EqualList<QuietApp>.Empty;

    /// <summary>The apps a background alert told of today, so each is told of once a day (Plan AG); null before any was.</summary>
    [JsonConverter(typeof(AlertsShownJsonConverter))]
    public AlertsShown? AlertsShown { get; init; }

    /// <summary>The most apps <see cref="QuietApps"/> keeps.</summary>
    public const int MostQuietApps = 200;

    public static UiPreferences Default { get; } = new();

    /// <summary>The same preferences with anything out of range put back to its default.</summary>
    public UiPreferences Sanitised() => this with
    {
        Theme = Enum.IsDefined(Theme) ? Theme : ThemeChoice.System,
        Look = Enum.IsDefined(Look) ? Look : Default.Look,
        AeroRequestId = AeroAccess.IsId(AeroRequestId) ? AeroRequestId : null,
        LookBeforeAero = LookBeforeAero is { } before && Enum.IsDefined(before) && before != Look.Aero ? before : null,
        EnergyPeriod = Enum.IsDefined(EnergyPeriod) ? EnergyPeriod : Default.EnergyPeriod,
        Co2KgPerKwh = double.IsFinite(Co2KgPerKwh) && Co2KgPerKwh >= 0 && Co2KgPerKwh < MaxCo2KgPerKwh ? Co2KgPerKwh : Co2.DefaultKgPerKwh,
        Glass = (Glass ?? GlassSettings.Default).Sanitised(),
        Overlay = (Overlay ?? OverlaySettings.Default).Sanitised(),
        AeroWindow = AeroWindow?.Sanitised(),
        QuietApps = [.. (QuietApps ?? []).Where(app => app is { Key.Length: > 0, Name: not null }).DistinctBy(app => app.Key, StringComparer.Ordinal).Take(MostQuietApps)],
        AlertsShown = AlertsShown is { Keys: not null } shown ? shown with { Keys = [.. shown.Keys.Where(key => key is { Length: > 0 }).Distinct(StringComparer.Ordinal)] } : null,
    };

    /// <summary>The same preferences with Aero's lock kept (0.10.3, by request since 0.10.7): Aero without
    /// <see cref="AeroApproved"/> goes to Midnight, with no new look's banner for the move. It runs on every load, so a
    /// ui.json from 0.10.3 to 0.10.6, unlocked by the old invite code, opens in Midnight.</summary>
    public UiPreferences Locked() => Look == Look.Aero && !AeroApproved
        ? this with { Look = Look.Midnight, LookIntroduced = true }
        : this;

    /// <summary>The same preferences with the CO₂ factor seeded, once: a factor still at a default (0.10's 0.40, which it
    /// called the world average, or the world's 481 g) takes <paramref name="suggestedKgPerKwh"/>, the grid of Windows'
    /// region; one the user chose is kept. Marked done either way, which the next save keeps.</summary>
    public UiPreferences Co2Once(double suggestedKgPerKwh) => Co2Seeded
        ? this
        : this with { Co2KgPerKwh = Co2.Seeded(Co2KgPerKwh, suggestedKgPerKwh), Co2Seeded = true };

    /// <summary>The same preferences with 0.10.8's Edge light reset made, once: a file from before it has its Edge light
    /// put to 10 % and the reset marked done, which the next save keeps.</summary>
    public UiPreferences EdgeLightOnce() => EdgeLightReset
        ? this
        : this with { Glass = (Glass ?? GlassSettings.Default) with { EdgeLight = GlassSettings.DefaultEdgeLight }, EdgeLightReset = true };
}

/// <summary>Where Aero's window was left: spread over the work area or not, and its smaller layout's bounds in the
/// window's units (zero width for none yet).</summary>
internal sealed record AeroPlacement
{
    public bool Spread { get; init; } = true;

    public double Left { get; init; }

    public double Top { get; init; }

    public double Width { get; init; }

    public double Height { get; init; }

    /// <summary>The same placement, or null when its bounds aren't numbers a window can take.</summary>
    public AeroPlacement? Sanitised()
        => new[] { Left, Top, Width, Height }.All(double.IsFinite) && Width >= 0 && Height >= 0 ? this : null;
}

/// <summary>An app the user said not to be told of again (Plan AG): its key, as the live frame names it, and the name
/// Settings lists it by.</summary>
internal sealed record QuietApp(string Key, string Name);

/// <summary>The apps a background alert told of on <see cref="Day"/>, a local date (Plan AG), by key; held as an
/// <see cref="EqualList{T}"/>, so two with the same keys are equal.</summary>
internal sealed record AlertsShown
{
    private readonly EqualList<string> _keys = EqualList<string>.Empty;

    public AlertsShown(DateOnly day, IReadOnlyList<string> keys)
    {
        Day = day;
        _keys = EqualList<string>.Of(keys);
    }

    public DateOnly Day { get; init; }

    public IReadOnlyList<string> Keys { get => _keys; init => _keys = EqualList<string>.Of(value); }
}

/// <summary>The apps not to be told of, and none for anything that is no list of them, so the file still loads whole.</summary>
internal sealed class QuietAppsJsonConverter : JsonConverter<IReadOnlyList<QuietApp>>
{
    public override IReadOnlyList<QuietApp> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        try
        {
            return document.RootElement.Deserialize(UiJson.Default.QuietAppArray) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<QuietApp> value, JsonSerializerOptions options)
        => JsonSerializer.Serialize(writer, value.ToArray(), UiJson.Default.QuietAppArray);
}

/// <summary>The apps told of today, and none for anything that is no such record, so the file still loads whole.</summary>
internal sealed class AlertsShownJsonConverter : JsonConverter<AlertsShown?>
{
    public override AlertsShown? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        try
        {
            return document.RootElement.Deserialize(UiJson.Default.AlertsShown);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, AlertsShown? value, JsonSerializerOptions options)
    {
        if (value is null) writer.WriteNullValue();
        else JsonSerializer.Serialize(writer, value, UiJson.Default.AlertsShown);
    }
}

/// <summary>Reads and writes ui.json. Reading never fails: a missing or damaged file gives the defaults.</summary>
internal sealed class UiPreferencesStore(string path)
{
    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerLedger", "ui.json");

    public UiPreferences Load()
    {
        try
        {
            if (!File.Exists(path)) return UiPreferences.Default;
            return (JsonSerializer.Deserialize(File.ReadAllText(path), UiJson.Default.UiPreferences) ?? UiPreferences.Default).Sanitised().Locked().EdgeLightOnce();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return UiPreferences.Default;
        }
    }

    public void Save(UiPreferences preferences)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(preferences, UiJson.Default.UiPreferences));
        File.Move(temporary, path, overwrite: true);
    }
}

/// <summary>A look by its name, and any name this version doesn't know as the default look, so a ui.json written by a
/// newer App still loads whole; the string-enum converter would refuse the file instead.</summary>
internal sealed class LookJsonConverter : JsonConverter<Look>
{
    public override Look Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType == JsonTokenType.String && Enum.TryParse<Look>(reader.GetString(), ignoreCase: true, out var look) && Enum.IsDefined(look)
            ? look
            : UiPreferences.Default.Look;

    public override void Write(Utf8JsonWriter writer, Look value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}

/// <summary>True for JSON's true, and false for anything else (false, null, a string, a number, an object), so a flag a
/// newer or damaged file wrote oddly still leaves the file loading whole.</summary>
internal sealed class TrueOnlyJsonConverter : JsonConverter<bool>
{
    public override bool HandleNull => true;

    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.TokenType == JsonTokenType.True;
        reader.Skip();   // an object or an array is passed over whole
        return value;
    }

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) => writer.WriteBooleanValue(value);
}

/// <summary>An energy period by its name, and anything else (a name this version doesn't know, a number, null) as the
/// default, so the file still loads whole.</summary>
internal sealed class EnergyPeriodJsonConverter : JsonConverter<EnergyPeriod>
{
    public override EnergyPeriod Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType == JsonTokenType.String && Enum.TryParse<EnergyPeriod>(reader.GetString(), ignoreCase: true, out var period)
           && Enum.IsDefined(period) && !int.TryParse(reader.GetString(), out _)
            ? period
            : UiPreferences.Default.EnergyPeriod;

    public override void Write(Utf8JsonWriter writer, EnergyPeriod value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(UiPreferences))]
[JsonSerializable(typeof(QuietApp[]))]
[JsonSerializable(typeof(AlertsShown))]
internal sealed partial class UiJson : JsonSerializerContext;
