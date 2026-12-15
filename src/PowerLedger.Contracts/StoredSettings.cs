using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace PowerLedger.Contracts;

/// <summary>
/// The settings as the service stores them, read and written by the generated code the pipe uses: a service compiled ahead
/// of time can use no other (Plan AG). The generated code builds a record with every init-only member at once, so a member
/// missing from settings an older version stored would come back as zero or null rather than its default. So before the
/// text is read, each record in it is given whatever it lacks from a record of its type built with its initialisers. That
/// is what reading by reflection gave, which built each record first and then set only what the text held.
/// </summary>
internal static class StoredSettings
{
    public static string Write(ServiceSettings settings) => JsonSerializer.Serialize(settings, PipeJson.Default.ServiceSettings);

    /// <summary>The settings in <paramref name="json"/>, or null for JSON's null. Throws a <see cref="JsonException"/> when
    /// the text isn't settings.</summary>
    public static ServiceSettings? Read(string json)
    {
        var stored = JsonNode.Parse(json);
        if (stored is JsonObject settings) FillIn(settings, PipeJson.Default.ServiceSettings);
        return stored.Deserialize(PipeJson.Default.ServiceSettings);
    }

    /// <summary>Gives <paramref name="record"/> each member of <paramref name="type"/> it lacks, as a fresh record of the type
    /// has it, and does the same for every record inside it, in lists too. A member it holds is left as it is, null included.</summary>
    private static void FillIn(JsonObject record, JsonTypeInfo type)
    {
        var fresh = Fresh(type.Type) is { } built ? JsonSerializer.SerializeToNode(built, type) as JsonObject : null;
        foreach (var member in type.Properties)
        {
            if (!record.TryGetPropertyValue(member.Name, out var value))
            {
                if (fresh is not null && fresh.TryGetPropertyValue(member.Name, out var initial)) record[member.Name] = initial?.DeepClone();
                continue;
            }
            var memberType = type.Options.GetTypeInfo(member.PropertyType);
            if (value is JsonObject inner && memberType.Kind == JsonTypeInfoKind.Object)
            {
                FillIn(inner, memberType);
            }
            else if (value is JsonArray items && memberType is { Kind: JsonTypeInfoKind.Enumerable, ElementType: { } itemType }
                && type.Options.GetTypeInfo(itemType) is { Kind: JsonTypeInfoKind.Object } item)
            {
                foreach (var entry in items)
                {
                    if (entry is JsonObject each) FillIn(each, item);
                }
            }
        }
    }

    /// <summary>A record of each type the settings hold, built with its initialisers. A record added to the settings must be
    /// added here; StoredSettingsTests fails until it is.</summary>
    private static object? Fresh(Type type)
        => type == typeof(ServiceSettings) ? new ServiceSettings()
            : type == typeof(MachineProfile) ? new MachineProfile()
            : type == typeof(MonitorChoice) ? new MonitorChoice()
            : type == typeof(NutSettings) ? new NutSettings()
            : type == typeof(PlugSettings) ? new PlugSettings()
            : null;
}
