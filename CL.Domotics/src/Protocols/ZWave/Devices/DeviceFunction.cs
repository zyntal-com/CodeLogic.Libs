using System.Collections;
using System.Globalization;
using System.Text.Json;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.ZWave.Devices;

/// <summary>What a function did.</summary>
/// <param name="Message">Text for people.</param>
/// <param name="Data">What it found, e.g. the learned tag, or null.</param>
public sealed record DeviceFunctionResult(string Message, object? Data = null)
{
    /// <summary>Whether it was not done yet, because the device sleeps: it gets it when it wakes up.</summary>
    public bool IsQueued { get; init; }
}

/// <summary>The kinds of arguments a function takes.</summary>
public enum ArgumentKind
{
    /// <summary>A number.</summary>
    Number,
    /// <summary>Text.</summary>
    Text,
    /// <summary>Yes or no.</summary>
    Flag,
}

/// <summary>An argument of a function, so that an application can ask for it.</summary>
/// <param name="Name">The name.</param>
/// <param name="Kind">The kind.</param>
/// <param name="Label">The name for people.</param>
public sealed record FunctionArgument(string Name, ArgumentKind Kind, string Label)
{
    /// <summary>Whether it can be left out.</summary>
    public bool IsOptional { get; init; }

    /// <summary>Lowest number.</summary>
    public double? Min { get; init; }

    /// <summary>Highest number.</summary>
    public double? Max { get; init; }

    /// <summary>Unit.</summary>
    public string? Unit { get; init; }

    /// <summary>The numbers to choose from, with their names; empty when any number between the lowest and the highest will do.</summary>
    public IReadOnlyDictionary<long, string> Options { get; init; } = new Dictionary<long, string>();
}

/// <summary>The arguments of a call, by name in any case: <c>new() { ["slot"] = 3 }</c>.</summary>
public sealed class DeviceArguments() : Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
{
    /// <summary>Arguments from a JSON object, e.g. from a web page.</summary>
    /// <param name="json">The object; null or anything else gives no arguments.</param>
    public static DeviceArguments FromJson(JsonElement? json)
    {
        var arguments = new DeviceArguments();
        if (json is { ValueKind: JsonValueKind.Object } o)
        {
            foreach (var p in o.EnumerateObject()) arguments[p.Name] = JsonValue.Read(p.Value);
        }
        return arguments;
    }

    /// <summary>A number, or null when it is missing or not a number.</summary>
    public double? Number(string name) => this.GetValueOrDefault(name) switch
    {
        null or bool => null,
        string s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null,
        IConvertible c => c.ToDouble(CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>A whole number, or null.</summary>
    public int? Whole(string name) => Number(name) is { } d && d == Math.Floor(d) && Math.Abs(d) <= int.MaxValue ? (int)d : null;

    /// <summary>Text, or null when it is missing or empty.</summary>
    public string? Text(string name) => Convert.ToString(this.GetValueOrDefault(name), CultureInfo.InvariantCulture) is { Length: > 0 } s ? s : null;

    /// <summary>Yes or no; no when it is missing.</summary>
    public bool Flag(string name) => this.GetValueOrDefault(name) is true;
}

/// <summary>Something a device can do.</summary>
/// <param name="name">The name in code, e.g. "learn".</param>
/// <param name="label">The name for people.</param>
/// <param name="run">Does it.</param>
/// <param name="arguments">What it needs.</param>
public sealed class DeviceFunction(string name, string label, Func<DeviceArguments, CancellationToken, Task<Result<DeviceFunctionResult>>> run,
    params IReadOnlyList<FunctionArgument> arguments)
{
    /// <summary>A function without arguments and without anything to return.</summary>
    /// <param name="name">The name in code.</param>
    /// <param name="label">The name for people.</param>
    /// <param name="run">Does it.</param>
    /// <param name="done">What to tell when it worked.</param>
    public DeviceFunction(string name, string label, Func<CancellationToken, Task<Result>> run, string done)
        : this(name, label, async (_, ct) =>
        {
            var r = await run(ct).ConfigureAwait(false);
            return r.IsFailure ? r.Error! : new DeviceFunctionResult(done);
        }) { }

    /// <summary>The name in code.</summary>
    public string Name => name;

    /// <summary>The name for people.</summary>
    public string Label => label;

    /// <summary>What it does.</summary>
    public string? Description { get; init; }

    /// <summary>What it needs.</summary>
    public IReadOnlyList<FunctionArgument> Arguments => arguments;

    /// <summary>Runs it. A device that sleeps does it at its next wake-up.</summary>
    /// <param name="values">The arguments, or null for none.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public async Task<Result<DeviceFunctionResult>> InvokeAsync(DeviceArguments? values = null, CancellationToken cancellationToken = default)
    {
        values ??= [];
        foreach (var a in arguments)
        {
            if (values.GetValueOrDefault(a.Name) is null)
            {
                if (a.IsOptional) continue;
                return Invalid($"{name} needs {a.Name} ({a.Label}).");
            }
            if (a.Kind == ArgumentKind.Number)
            {
                if (values.Number(a.Name) is not { } n) return Invalid($"{a.Label} must be a number.");
                if (a.Options.Count > 0 && !(n == Math.Floor(n) && a.Options.ContainsKey((long)n)))
                    return Invalid($"{a.Label} must be one of: {string.Join(", ", a.Options.Select(o => $"{o.Key} ({o.Value})"))}.");
                if (n < a.Min || n > a.Max) return Invalid($"{a.Label} must be between {a.Min?.ToString(CultureInfo.InvariantCulture) ?? "any"} and {a.Max?.ToString(CultureInfo.InvariantCulture) ?? "any"}.");
            }
        }
        return await run(values, cancellationToken).ConfigureAwait(false);

        static Error Invalid(string message) => Error.Validation(ZWaveErrors.PayloadInvalid, message);
    }

    /// <inheritdoc/>
    public override string ToString() => $"{name} ({label})";
}

/// <summary>The functions of a device.</summary>
public sealed class DeviceFunctions : IReadOnlyCollection<DeviceFunction>
{
    private readonly Dictionary<string, DeviceFunction> _own = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<IEnumerable<DeviceFunction>> _generic;

    internal DeviceFunctions(Func<IEnumerable<DeviceFunction>> generic) => _generic = generic;

    /// <inheritdoc/>
    public int Count => this.Count<DeviceFunction>();

    /// <summary>A function by name, in any case.</summary>
    /// <exception cref="KeyNotFoundException">The device cannot do that.</exception>
    public DeviceFunction this[string name] => Find(name) ?? throw new KeyNotFoundException($"The device has no function \"{name}\".");

    /// <summary>A function by name, in any case; null when the device has none.</summary>
    public DeviceFunction? Find(string name) => _own.GetValueOrDefault(name) ?? _generic().FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc/>
    public IEnumerator<DeviceFunction> GetEnumerator() => _own.Values.Concat(_generic().Where(f => !_own.ContainsKey(f.Name))).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal void Add(DeviceFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        if (!_own.TryAdd(function.Name, function)) throw new ArgumentException($"The function {function.Name} is defined twice.");
    }
}

// JSON that applications send for a value.
internal static class JsonValue
{
    public static object? Read(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number when e.TryGetInt32(out var i) => i,
        JsonValueKind.Number when e.TryGetInt64(out var l) => l,
        JsonValueKind.Number => e.GetDouble(),
        JsonValueKind.Array when e.EnumerateArray().All(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out _)) =>
            (IReadOnlyList<int>)[.. e.EnumerateArray().Select(x => x.GetInt32())],
        JsonValueKind.Array => (IReadOnlyList<object?>)[.. e.EnumerateArray().Select(Read)],
        _ => null,
    };
}
