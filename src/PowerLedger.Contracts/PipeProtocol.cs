using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerLedger.Contracts;

/// <summary>The wire format the service and the App share (spec §8).</summary>
public static class PipeProtocol
{
    /// <summary>Opened as \\.\pipe\PowerLedger.v1. A breaking protocol change gets a new name.</summary>
    public const string PipeName = "PowerLedger.v1";

    /// <summary>The largest message either side accepts, newline excluded.</summary>
    public const int MaxMessageBytes = 64 * 1024;

    /// <summary>One message as a line of UTF-8 JSON ending in a newline.</summary>
    public static byte[] Serialize(PipeMessage message)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(message, PipeJson.Default.PipeMessage);
        if (json.Length > MaxMessageBytes)
            throw new PipeProtocolException($"A {message.GetType().Name} came to {json.Length} bytes, over the 64 KB limit.");
        var line = new byte[json.Length + 1];
        json.CopyTo(line, 0);
        line[^1] = (byte)'\n';
        return line;
    }

    /// <summary>One line, newline removed, back into a message. Anything that is not one is a <see cref="PipeProtocolException"/>.</summary>
    public static PipeMessage Deserialize(ReadOnlySpan<byte> line)
    {
        try
        {
            return JsonSerializer.Deserialize(line, PipeJson.Default.PipeMessage)
                ?? throw new PipeProtocolException("The message was empty.");
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            throw new PipeProtocolException("The line was not a PowerLedger message.", error);
        }
    }

    /// <summary>Settings as the service stores them (see <see cref="StoredSettings"/>).</summary>
    public static string SerializeSettings(ServiceSettings settings) => StoredSettings.Write(settings);

    /// <summary>Stored settings back, each setting the text lacks at its default, or null when the text is not settings at
    /// all.</summary>
    public static ServiceSettings? DeserializeSettings(string json)
    {
        try
        {
            return StoredSettings.Read(json);
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            // ArgumentException: a member named twice, which nothing PowerLedger writes holds.
            return null;
        }
    }
}

/// <summary>The other end broke the protocol: a message too long, not JSON, or of an unknown kind.</summary>
public sealed class PipeProtocolException(string message, Exception? inner = null) : Exception(message, inner);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PipeMessage))]
internal sealed partial class PipeJson : JsonSerializerContext;
