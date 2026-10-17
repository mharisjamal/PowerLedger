using System.Text.Json;
using System.Text.Json.Serialization;
using PowerLedger.Core;

namespace PowerLedger.Storage;

/// <summary>
/// The last time away (Plan AG, <see cref="AwayTime"/>) as the service keeps it in its settings table: JSON, by generated
/// code, so the service stays fit for native compilation. Read tolerantly: a time away that ends before it starts, or text
/// that is no time away, reads as none, and an app with a figure that is no number, or no key, is left out.
/// </summary>
internal static class AwayRecord
{
    public static string Write(AwayTime away) => JsonSerializer.Serialize(away, AwayJson.Default.AwayTime);

    public static AwayTime? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        AwayTime? read;
        try
        {
            read = JsonSerializer.Deserialize(text, AwayJson.Default.AwayTime);
        }
        catch (JsonException)
        {
            return null;
        }
        if (read is null || read.To < read.From) return null;
        var apps = (read.Apps ?? []).Where(app => app is { Key.Length: > 0, Name: not null }
            && double.IsFinite(app.Wh) && app.Wh >= 0 && double.IsFinite(app.BusySeconds) && app.BusySeconds >= 0).ToList();
        return read with { Apps = apps };
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AwayTime))]
internal sealed partial class AwayJson : JsonSerializerContext;
