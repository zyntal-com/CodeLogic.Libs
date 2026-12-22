using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CL.Data.Mapping.Conversion;

/// <summary>
/// The JSON form of collections, tuples and documents (locked, see docs/libs/data/stored-types.md). Times are UTC, and numbers
/// a database's JSON type would round (<c>decimal</c>, 128-bit, <see cref="BigInteger"/>) are texts.
/// </summary>
internal static class JsonForm
{
    private static readonly HashSet<Type> SimpleTypes =
    [
        typeof(bool), typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(Int128),
        typeof(UInt128), typeof(BigInteger), typeof(Half), typeof(float), typeof(double), typeof(decimal), typeof(char), typeof(string), typeof(Guid),
        typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly), typeof(TimeOnly), typeof(TimeSpan), typeof(Uri), typeof(Version), typeof(Rune),
        typeof(IPAddress), typeof(IPNetwork), typeof(IPEndPoint), typeof(PhysicalAddress), typeof(CultureInfo), typeof(TimeZoneInfo), typeof(byte[]),
    ];

    private static readonly HashSet<Type> Documents = [typeof(JsonDocument), typeof(JsonElement), typeof(JsonNode), typeof(JsonObject), typeof(JsonArray), typeof(JsonValue)];

    private static readonly HashSet<Type> Lists =
    [
        typeof(List<>), typeof(IList<>), typeof(ICollection<>), typeof(IEnumerable<>), typeof(IReadOnlyList<>), typeof(IReadOnlyCollection<>), typeof(HashSet<>),
        typeof(ISet<>), typeof(IReadOnlySet<>), typeof(SortedSet<>), typeof(Queue<>), typeof(LinkedList<>), typeof(Collection<>), typeof(ObservableCollection<>),
        typeof(ImmutableArray<>), typeof(ImmutableList<>), typeof(ImmutableHashSet<>), typeof(ImmutableSortedSet<>),
    ];

    private static readonly HashSet<Type> Dictionaries =
    [
        typeof(Dictionary<,>), typeof(IDictionary<,>), typeof(IReadOnlyDictionary<,>), typeof(SortedDictionary<,>), typeof(SortedList<,>),
        typeof(ConcurrentDictionary<,>), typeof(ImmutableDictionary<,>), typeof(ImmutableSortedDictionary<,>),
    ];

    // A dictionary's keys are JSON property names.
    private static readonly HashSet<Type> KeyTypes =
    [
        typeof(string), typeof(int), typeof(long), typeof(short), typeof(byte), typeof(uint), typeof(ulong), typeof(ushort), typeof(sbyte), typeof(Guid), typeof(DateOnly),
    ];

    private static readonly HashSet<Type> Tuples =
    [
        typeof(KeyValuePair<,>), typeof(ValueTuple<>), typeof(ValueTuple<,>), typeof(ValueTuple<,,>), typeof(ValueTuple<,,,>), typeof(ValueTuple<,,,,>),
        typeof(ValueTuple<,,,,,>), typeof(ValueTuple<,,,,,,>),
    ];

    /// <summary>True for a JSON document, or an array, collection, dictionary or tuple whose values are simple all the way down.</summary>
    public static bool IsSimpleCollection(Type type)
    {
        if (Documents.Contains(type)) return true;
        if (type.IsArray) return type.IsSZArray && IsSimple(type.GetElementType()!);
        if (!type.IsGenericType || type.IsGenericTypeDefinition) return false;
        var definition = type.GetGenericTypeDefinition();
        var arguments = type.GetGenericArguments();
        if (Dictionaries.Contains(definition)) return (KeyTypes.Contains(arguments[0]) || arguments[0].IsEnum) && IsSimple(arguments[1]);
        return (Lists.Contains(definition) || Tuples.Contains(definition)) && arguments.All(IsSimple);
    }

    private static bool IsSimple(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return SimpleTypes.Contains(type) || type.IsEnum || IsSimpleCollection(type);
    }

    /// <summary>The converter that stores <paramref name="type"/> as JSON; null where the app has no reflection-based serializer (Native AOT).</summary>
    public static BuiltInConverter? Create(Type type)
    {
        if (type == typeof(JsonElement))
            return Converter(type, "null", v => v is JsonElement { ValueKind: not JsonValueKind.Undefined } e ? e.GetRawText() : "null", s => Parse(s).RootElement);
        if (type == typeof(JsonDocument)) return Converter(type, "null", v => ((JsonDocument)v).RootElement.GetRawText(), Parse);
        if (typeof(JsonNode).IsAssignableFrom(type))
            return Converter(type, type == typeof(JsonObject) ? "{}" : type == typeof(JsonArray) ? "[]" : "null", v => ((JsonNode)v).ToJsonString(Compact), s => JsonNode.Parse(s)!);
        if (!JsonSerializer.IsReflectionEnabledByDefault) return null;

        var isObject = !IsSimpleCollection(type) || (type.IsGenericType && (Dictionaries.Contains(type.GetGenericTypeDefinition()) || Tuples.Contains(type.GetGenericTypeDefinition())));
        var empty = isObject ? "{}" : "[]";
        return Converter(type, empty, v => Serialize(v, type, empty), s => Deserialize(!isObject && s == "{}" ? "[]" : s, type));
    }

    private static BuiltInConverter Converter(Type type, string empty, Func<object, string> to, Func<string, object> from) =>
        new(type, typeof(string), DataType.Json, 0, empty, to, v => from((string)v));

    private static JsonDocument Parse(string text) => JsonDocument.Parse(text);

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Only used when the app has the reflection-based serializer (checked in Create).")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only used when the app has the reflection-based serializer (checked in Create).")]
    private static string Serialize(object value, Type type, string empty)
    {
        try
        {
            return JsonSerializer.Serialize(value, type, Options);
        }
        catch (InvalidOperationException) when (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableArray<>))
        {
            return empty;   // default(ImmutableArray<T>) has no array behind it
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Only used when the app has the reflection-based serializer (checked in Create).")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only used when the app has the reflection-based serializer (checked in Create).")]
    private static object Deserialize(string text, Type type) =>
        JsonSerializer.Deserialize(text, type, Options) ?? throw new JsonException($"The stored JSON is null, not a {type.Name}.");

    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true,   // tuples
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters =
        {
            new UtcDateTime(), new UtcDateTimeOffset(),
            new TextForm<decimal>(v => v.ToString(CultureInfo.InvariantCulture), s => decimal.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture)),
            new TextForm<Int128>(v => v.ToString(CultureInfo.InvariantCulture), s => Int128.Parse(s, CultureInfo.InvariantCulture)),
            new TextForm<UInt128>(v => v.ToString(CultureInfo.InvariantCulture), s => UInt128.Parse(s, CultureInfo.InvariantCulture)),
            new TextForm<BigInteger>(v => v.ToString(CultureInfo.InvariantCulture), s => BigInteger.Parse(s, CultureInfo.InvariantCulture)),
            new TextForm<Rune>(v => v.ToString(), s => Rune.GetRuneAt(s, 0)),
            new TextForm<IPAddress>(v => v.ToString(), IPAddress.Parse),
            new TextForm<IPNetwork>(v => v.ToString(), IPNetwork.Parse),
            new TextForm<IPEndPoint>(v => v.ToString(), IPEndPoint.Parse),
            new TextForm<PhysicalAddress>(v => v.ToString(), PhysicalAddress.Parse),
            new TextForm<CultureInfo>(v => v.Name, CultureInfo.GetCultureInfo),
            new TextForm<TimeZoneInfo>(v => v.Id, TimeZoneInfo.FindSystemTimeZoneById),
        },
    };

    private sealed class TextForm<T>(Func<T, string> to, Func<string, T> from) : JsonConverter<T>
    {
        // A number is accepted as well: JSON written by other programs has it.
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => from(reader.TokenType == JsonTokenType.Number
            ? Encoding.UTF8.GetString(reader.HasValueSequence ? System.Buffers.BuffersExtensions.ToArray(reader.ValueSequence) : reader.ValueSpan)
            : reader.GetString()!);

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(to(value));
    }

    private sealed class UtcDateTime : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => ValueConversion.AsUtc(reader.GetDateTime());
        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) => writer.WriteStringValue(ValueConversion.AsUtc(value));
    }

    private sealed class UtcDateTimeOffset : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDateTimeOffset().ToUniversalTime();
        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToUniversalTime());
    }
}
