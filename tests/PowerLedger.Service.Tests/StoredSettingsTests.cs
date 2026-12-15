using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using PowerLedger.Contracts;
using Shouldly;

namespace PowerLedger.Service.Tests;

/// <summary>
/// The settings as the service stores them. They were read and written by reflection until the service was compiled ahead
/// of time (Plan AG), which allows only generated code; these tests hold the generated code to what reflection did, using
/// reflection itself as the reference.
/// </summary>
public class StoredSettingsTests
{
    /// <summary>How the settings were stored before: reflection, camel case, nothing else.</summary>
    private static readonly JsonSerializerOptions Reflection = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    /// <summary>Settings with a value of its own in every member there was when this was written, a monitor choice and a
    /// UPS server among them.</summary>
    private static readonly ServiceSettings Chosen = ServiceSettings.Default with
    {
        IdleThresholdSeconds = 900,
        SampleIntervalSeconds = 2,
        RawRetentionHours = 72,
        HistoryRetentionYears = 3,
        Profile = MachineProfile.DefaultDesktop with
        {
            RamIsDdr5 = true,
            SsdCount = 2,
            HddCount = 1,
            PsuTier = PsuTier.Gold,
            ExtrasWatts = 12.5,
            ExternalMonitors = 1,
            IncludeMonitors = true,
            MonitorWatts = 30,
            DisplayDiagonalInches = 23.8,
            CpuTdpOverrideW = 65,
            GpuTdpOverrideW = 220,
            Monitors = [new MonitorChoice { Key = "DELA0B1-4C4A3833", Counted = false, Watts = 31.5, OwnPlug = true }],
            CountMonitorsByDefault = false,
            UpsLoad = UpsLoad.ThisPcAndMonitors,
            ReadPowerSupply = false,
        },
        Nut = new NutSettings { Host = "nas.local", Port = 3500, Ups = "myups", Username = "monitor", HasPassword = true },
        Plug = new PlugSettings
        {
            Kind = PlugKind.HomeAssistant,
            Address = "http://homeassistant.local:8123",
            Entity = "sensor.pc_plug_power",
            EnergyEntity = "sensor.pc_plug_energy",
            Name = "PC plug",
            Load = PlugLoad.ThisPcAndMonitors,
            HasSecret = true,
        },
    };

    [Fact]
    public void A_smart_plug_is_stored_and_read_back_whole_and_settings_without_one_read_it_as_off()
    {
        var loaded = PipeProtocol.DeserializeSettings(PipeProtocol.SerializeSettings(Chosen)).ShouldNotBeNull();
        loaded.Plug.ShouldBe(Chosen.Plug);
        loaded.ShouldBe(Chosen);

        var stored = JsonNode.Parse(PipeProtocol.SerializeSettings(Chosen))!.AsObject();
        stored.Remove("plug");
        PipeProtocol.DeserializeSettings(stored.ToJsonString()).ShouldNotBeNull().Plug.ShouldBe(PlugSettings.Off);

        var bare = JsonNode.Parse(PipeProtocol.SerializeSettings(Chosen))!.AsObject();
        bare["plug"] = new JsonObject { ["kind"] = (int)PlugKind.Shelly };
        PipeProtocol.DeserializeSettings(bare.ToJsonString()).ShouldNotBeNull().Plug
            .ShouldBe(PlugSettings.Off with { Kind = PlugKind.Shelly });
    }

    [Fact]
    public void Settings_are_stored_exactly_as_reflection_stored_them()
    {
        PipeProtocol.SerializeSettings(Chosen).ShouldBe(JsonSerializer.Serialize(Chosen, Reflection));
        PipeProtocol.SerializeSettings(ServiceSettings.Default).ShouldBe(JsonSerializer.Serialize(ServiceSettings.Default, Reflection));
    }

    [Fact]
    public void Settings_stored_by_reflection_load_as_they_were()
        => PipeProtocol.DeserializeSettings(JsonSerializer.Serialize(Chosen, Reflection)).ShouldBe(Chosen);

    /// <summary>
    /// Every member of every record the settings hold, at any depth and in a list's items too, is left out of the stored
    /// settings in turn, as settings an older version stored lack what came after it. The member must come back as the
    /// default of the record it belongs to, as reflection gave, which built each record with its initialisers before setting
    /// what the text held; everything else must come back as stored. A record added to the settings later is covered as
    /// soon as it is, with no change here.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_member_missing_from_stored_settings_takes_the_default_of_the_record_it_belongs_to(bool chosen)
    {
        var stored = JsonNode.Parse(JsonSerializer.Serialize(chosen ? Chosen : WithAnItemInEveryList(new ServiceSettings()), Reflection))!.AsObject();
        var members = Members(stored, typeof(ServiceSettings)).ToList();
        members.Count.ShouldBeGreaterThan(30);

        foreach (var (owner, type, name) in members)
        {
            var without = stored.DeepClone().AsObject();
            Find(without, owner).Remove(name).ShouldBeTrue();

            var expected = stored.DeepClone().AsObject();
            Find(expected, owner)[name] = Fresh(type)[name]?.DeepClone();

            var loaded = PipeProtocol.DeserializeSettings(without.ToJsonString()).ShouldNotBeNull($"left out {Path(owner, name)}");
            var actual = JsonNode.Parse(JsonSerializer.Serialize(loaded, Reflection))!.AsObject();
            JsonNode.DeepEquals(Settable(actual, typeof(ServiceSettings)), Settable(expected, typeof(ServiceSettings)))
                .ShouldBeTrue($"left out {Path(owner, name)}: got {actual.ToJsonString()}");
        }
    }

    [Theory]
    [InlineData("{ nope")]
    [InlineData("[1, 2]")]
    [InlineData("42")]
    [InlineData("""{"idleThresholdSeconds":"three hundred"}""")]
    [InlineData("""{"profile":{"monitors":{"key":"one"}}}""")]
    public void Text_that_isnt_settings_reads_as_none(string json)
        => PipeProtocol.DeserializeSettings(json).ShouldBeNull();

    [Fact]
    public void Null_reads_as_none_as_it_did()
        => PipeProtocol.DeserializeSettings("null").ShouldBeNull();

    [Fact]
    public void A_profile_stored_as_null_stays_null_for_the_checks_to_refuse()
        => PipeProtocol.DeserializeSettings("""{"profile":null}""").ShouldNotBeNull().Validate().ShouldBe("The machine profile is missing.");

    /// <summary>The settings records' settable members as the JSON names them: the path to the record that holds each, the
    /// record's type, and the member's name. A list of records is walked through its first item.</summary>
    private static IEnumerable<(string[] Owner, Type Type, string Name)> Members(JsonObject node, Type type, string[]? owner = null)
    {
        owner ??= [];
        foreach (var (name, value) in node.ToList())
        {
            if (Property(type, name) is not { SetMethod: not null } property) continue;
            yield return (owner, type, name);
            var inner = Record(property.PropertyType);
            if (inner is not null && value is JsonObject child)
            {
                foreach (var member in Members(child, inner, [.. owner, name])) yield return member;
            }
            else if (Item(property.PropertyType) is { } item && Record(item) is { } itemType && value is JsonArray { Count: > 0 } list && list[0] is JsonObject first)
            {
                foreach (var member in Members(first, itemType, [.. owner, name, "0"])) yield return member;
            }
        }
    }

    /// <summary>The JSON with only settable members, at every depth: a member worked out from others, such as whether a UPS
    /// server is set up, follows them rather than the text.</summary>
    private static JsonNode Settable(JsonObject node, Type type)
    {
        var copy = new JsonObject();
        foreach (var (name, value) in node.ToList())
        {
            if (Property(type, name) is not { SetMethod: not null } property) continue;
            copy[name] = value switch
            {
                JsonObject child when Record(property.PropertyType) is { } inner => Settable(child, inner),
                JsonArray list when Item(property.PropertyType) is { } item && Record(item) is { } itemType
                    => new JsonArray([.. list.Select(entry => entry is JsonObject record ? Settable(record, itemType) : entry?.DeepClone())]),
                _ => value?.DeepClone(),
            };
        }
        return copy;
    }

    /// <summary>A record built with its initialisers, as JSON.</summary>
    private static JsonObject Fresh(Type type) => JsonNode.Parse(JsonSerializer.Serialize(Activator.CreateInstance(type), type, Reflection))!.AsObject();

    /// <summary>The settings with one item, built with its initialisers, in every list of records, at any depth, so that the
    /// items' members are covered too.</summary>
    private static T WithAnItemInEveryList<T>(T record) where T : class
    {
        foreach (var property in record.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.SetMethod is not null))
        {
            if (Record(property.PropertyType) is not null && property.GetValue(record) is { } inner)
            {
                property.SetValue(record, WithAnItemInEveryList(Clone(inner)));
            }
            else if (Item(property.PropertyType) is { } item && Record(item) is not null)
            {
                var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(item))!;
                list.Add(WithAnItemInEveryList(Activator.CreateInstance(item)!));
                property.SetValue(record, list);
            }
        }
        return record;
    }

    /// <summary>A copy of a record, so the shared defaults are never changed.</summary>
    private static object Clone(object record) => JsonSerializer.Deserialize(JsonSerializer.Serialize(record, record.GetType(), Reflection), record.GetType(), Reflection)!;

    private static PropertyInfo? Property(Type type, string jsonName)
        => type.GetProperties(BindingFlags.Public | BindingFlags.Instance).SingleOrDefault(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name) == jsonName);

    /// <summary>The type when it is one of PowerLedger's records, whose members have initialisers of their own.</summary>
    private static Type? Record(Type type) => type.IsClass && type != typeof(string) && type.Namespace == typeof(ServiceSettings).Namespace ? type : null;

    /// <summary>The item type of a list.</summary>
    private static Type? Item(Type type)
        => type.IsGenericType && type.GetGenericArguments() is [var item] && typeof(IEnumerable<>).MakeGenericType(item).IsAssignableFrom(type) ? item : null;

    private static JsonObject Find(JsonObject root, string[] path)
    {
        JsonNode node = root;
        foreach (var step in path) node = int.TryParse(step, out var index) ? node[index]! : node[step]!;
        return node.AsObject();
    }

    private static string Path(string[] owner, string name) => string.Join('.', [.. owner, name]);
}
