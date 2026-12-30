using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Nvm;

/// <summary>Writes and reads the NVM models as JSON, in the form zwave-js uses (<c>nvmedit nvm2json</c> / <c>json2nvm</c>).</summary>
public static class NvmJson
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        MaxDepth = 32,
    };

    /// <summary>Writes a 700/800-series model as JSON.</summary>
    public static string Serialize(NvmModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return JsonSerializer.Serialize(model, Options);
    }

    /// <summary>Writes a 500-series model as JSON.</summary>
    public static string Serialize(Nvm500Model model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return JsonSerializer.Serialize(model, Options);
    }

    /// <summary>Reads a 700/800-series model from JSON. Fails with <see cref="ZWaveErrors.NvmModelInvalid"/>, also for the JSON of a 500-series NVM.</summary>
    public static Result<NvmModel> Deserialize700(string json) => Read<NvmModel>(json, wants500: false);

    /// <summary>Reads a 500-series model from JSON. Fails with <see cref="ZWaveErrors.NvmModelInvalid"/>, also for the JSON of a 700/800-series NVM.</summary>
    public static Result<Nvm500Model> Deserialize500(string json) => Read<Nvm500Model>(json, wants500: true);

    private static Result<T> Read<T>(string json, bool wants500) where T : class
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root)
                return Error.Validation(ZWaveErrors.NvmModelInvalid, "The NVM JSON is not an object.");
            var is500 = root["format"] is JsonValue format && format.TryGetValue(out int f) && f == 500;
            if (is500 != wants500)
                return Error.Validation(ZWaveErrors.NvmModelInvalid, $"The JSON describes a {(is500 ? "500" : "700/800")}-series NVM.");
            var model = root.Deserialize<T>(Options);
            return model is null ? Error.Validation(ZWaveErrors.NvmModelInvalid, "The NVM JSON is empty.") : model;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            return Error.Validation(ZWaveErrors.NvmModelInvalid, $"The NVM JSON is invalid: {ex.Message}");
        }
    }
}

// "0x0123abcd"
internal sealed class NvmHomeIdConverter : JsonConverter<uint>
{
    public override uint Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.TokenType == JsonTokenType.String ? reader.GetString()! : throw new JsonException("A home ID must be a string.");
        var digits = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
        return digits.Length == 8 && uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id)
            ? id
            : throw new JsonException($"\"{text}\" is not a home ID.");
    }

    public override void Write(Utf8JsonWriter writer, uint value, JsonSerializerOptions options) =>
        writer.WriteStringValue($"0x{value:x8}");
}

internal sealed class NvmHexConverter : JsonConverter<byte[]>
{
    public override byte[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String) throw new JsonException("Binary data must be a hex string.");
        try
        {
            return Convert.FromHexString(reader.GetString()!);
        }
        catch (FormatException ex)
        {
            throw new JsonException("Binary data must be a hex string.", ex);
        }
    }

    public override void Write(Utf8JsonWriter writer, byte[] value, JsonSerializerOptions options) =>
        writer.WriteStringValue(Convert.ToHexStringLower(value));
}

// false, "250ms" or "1000ms"
internal sealed class NvmFrequentListeningConverter : JsonConverter<FrequentListening>
{
    public override FrequentListening Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.False => FrequentListening.No,
        JsonTokenType.String when reader.ValueTextEquals("250ms") => FrequentListening.Every250Ms,
        JsonTokenType.String when reader.ValueTextEquals("1000ms") => FrequentListening.Every1000Ms,
        _ => throw new JsonException("Expected false, \"250ms\" or \"1000ms\"."),
    };

    public override void Write(Utf8JsonWriter writer, FrequentListening value, JsonSerializerOptions options)
    {
        switch (value)
        {
            case FrequentListening.Every250Ms: writer.WriteStringValue("250ms"); break;
            case FrequentListening.Every1000Ms: writer.WriteStringValue("1000ms"); break;
            default: writer.WriteBooleanValue(false); break;
        }
    }
}

// [40000, 9600, 100000], in the order zwave-js lists them
internal sealed class NvmDataRatesConverter : JsonConverter<DataRates>
{
    public override DataRates Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("Data rates must be an array.");
        var rates = DataRates.None;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            rates |= reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var rate)
                ? rate switch
                {
                    9600 => DataRates.Rate9600,
                    40000 => DataRates.Rate40k,
                    100000 => DataRates.Rate100k,
                    _ => throw new JsonException($"{rate} is not a data rate."),
                }
                : throw new JsonException("A data rate must be a number.");
        }
        return rates;
    }

    public override void Write(Utf8JsonWriter writer, DataRates value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        if (value.HasFlag(DataRates.Rate40k)) writer.WriteNumberValue(40000);
        if (value.HasFlag(DataRates.Rate9600)) writer.WriteNumberValue(9600);
        if (value.HasFlag(DataRates.Rate100k)) writer.WriteNumberValue(100000);
        writer.WriteEndArray();
    }
}

internal sealed class Nvm500LibraryConverter : JsonConverter<Nvm500Library>
{
    public override Nvm500Library Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.String when reader.ValueTextEquals("static") => Nvm500Library.Static,
        JsonTokenType.String when reader.ValueTextEquals("bridge") => Nvm500Library.Bridge,
        _ => throw new JsonException("Expected \"static\" or \"bridge\"."),
    };

    public override void Write(Utf8JsonWriter writer, Nvm500Library value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value == Nvm500Library.Bridge ? "bridge" : "static");
}

// The node information is not nested; a virtual node without information only has "isVirtual".
internal sealed class NvmNodeConverter : JsonConverter<NvmNode>
{
    private sealed record Flags
    {
        [JsonPropertyName("isVirtual")] public bool IsVirtual { get; init; }
        [JsonPropertyName("appRouteLock")] public bool AppRouteLock { get; init; }
        [JsonPropertyName("routeSlaveSUC")] public bool RouteSlaveSuc { get; init; }
        [JsonPropertyName("sucPendingUpdate")] public bool SucPendingUpdate { get; init; }
        [JsonPropertyName("pendingDiscovery")] public bool PendingDiscovery { get; init; }
        [JsonPropertyName("lwr")] public NvmRoute? Lwr { get; init; }
        [JsonPropertyName("nlwr")] public NvmRoute? Nlwr { get; init; }
    }

    public override NvmNode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (JsonNode.Parse(ref reader) is not JsonObject obj) throw new JsonException("A node must be an object.");
        var flags = obj.Deserialize<Flags>(options)!;
        if (flags.IsVirtual && obj.Count == 1) return new NvmNode { IsVirtual = true };
        return new NvmNode
        {
            IsVirtual = flags.IsVirtual,
            Info = obj.Deserialize<NvmNodeInfo>(options),
            AppRouteLock = flags.AppRouteLock,
            RouteSlaveSuc = flags.RouteSlaveSuc,
            SucPendingUpdate = flags.SucPendingUpdate,
            PendingDiscovery = flags.PendingDiscovery,
            LastWorkingRoute = flags.Lwr,
            NextToLastWorkingRoute = flags.Nlwr,
        };
    }

    public override void Write(Utf8JsonWriter writer, NvmNode value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteBoolean("isVirtual", value.IsVirtual);
        if (value.Info is { } info)
        {
            foreach (var (name, node) in JsonSerializer.SerializeToNode(info, options)!.AsObject()) WriteProperty(name, node);
            var flags = new Flags
            {
                AppRouteLock = value.AppRouteLock,
                RouteSlaveSuc = value.RouteSlaveSuc,
                SucPendingUpdate = value.SucPendingUpdate,
                PendingDiscovery = value.PendingDiscovery,
                Lwr = value.LastWorkingRoute,
                Nlwr = value.NextToLastWorkingRoute,
            };
            foreach (var (name, node) in JsonSerializer.SerializeToNode(flags, options)!.AsObject())
                if (name != "isVirtual") WriteProperty(name, node);
        }
        writer.WriteEndObject();

        void WriteProperty(string name, JsonNode? node)
        {
            writer.WritePropertyName(name);
            if (node is null) writer.WriteNullValue();
            else node.WriteTo(writer, options);
        }
    }
}
