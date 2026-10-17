using System.Text.Json.Serialization;

namespace PowerLedger.Sensors;

/// <summary>The JSON this assembly reads and writes, generated at build time: the service is compiled ahead of time (Plan
/// AG), which allows no reflection. The default options, as reflection used: names as declared.</summary>
[JsonSerializable(typeof(InventoryFacts))]
[JsonSerializable(typeof(Dictionary<string, Dictionary<string, double>>))]
internal sealed partial class SensorsJson : JsonSerializerContext;
