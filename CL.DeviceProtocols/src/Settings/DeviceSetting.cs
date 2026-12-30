using System.Globalization;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols;

/// <summary>A recommended value, and why.</summary>
/// <param name="Value">The value.</param>
/// <param name="Reason">Why, for people.</param>
public sealed record Recommendation(object Value, string Reason);

/// <summary>Values that a setting takes.</summary>
/// <param name="From">The lowest one.</param>
/// <param name="To">The highest one.</param>
/// <param name="Step">The distance between them.</param>
public sealed record AllowedValues(long From, long To, long Step = 1)
{
    /// <summary>A single value.</summary>
    public AllowedValues(long value) : this(value, value) { }

    /// <summary>Whether a value is one of them.</summary>
    public bool Contains(long value) => value >= From && value <= To && (value - From) % Step == 0;

    /// <inheritdoc/>
    public override string ToString() => From == To ? $"{From}" : Step == 1 ? $"{From} to {To}" : $"{From} to {To} in steps of {Step}";
}

/// <summary>One setting of a device, the same for every protocol: only its <see cref="Addresses"/> differ.</summary>
/// <param name="name">The name in code, e.g. "ReportInterval".</param>
/// <param name="addresses">Where it is in the device. A product for two protocols has one for each.</param>
public sealed class DeviceSetting(string name, params IReadOnlyList<SettingAddress> addresses)
{
    private Device? _device;

    /// <summary>The name in code, e.g. "ReportInterval".</summary>
    public string Name { get; } = string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("A setting needs a name.", nameof(name)) : name;

    /// <summary>Where it is in the device, for each protocol.</summary>
    public IReadOnlyList<SettingAddress> Addresses { get; } = addresses.Count == 0 ? throw new ArgumentException("A setting needs an address.", nameof(addresses)) : addresses;

    /// <summary>The name for people.</summary>
    public required string Label { get; init; }

    /// <summary>What it does.</summary>
    public string? Description { get; init; }

    /// <summary>Lowest value, or null for what fits.</summary>
    public long? Min { get; init; }

    /// <summary>Highest value, or null for what fits.</summary>
    public long? Max { get; init; }

    /// <summary>Factory setting.</summary>
    public long? Default { get; init; }

    /// <summary>Unit.</summary>
    public string? Unit { get; init; }

    /// <summary>Whether it can only be read.</summary>
    public bool IsReadOnly { get; init; }

    /// <summary>Whether it cannot be read back.</summary>
    public bool IsWriteOnly { get; init; }

    /// <summary>Only for experts.</summary>
    public bool IsAdvanced { get; init; }

    /// <summary>Whether applications should not show it, e.g. calibration data of the factory.</summary>
    public bool IsHidden { get; init; }

    /// <summary>Whether changing it can destroy something, e.g. reset the device: an application should ask first.</summary>
    public bool IsDestructive { get; init; }

    /// <summary>Named values.</summary>
    public IReadOnlyDictionary<long, string> Options { get; init; } = new Dictionary<long, string>();

    /// <summary>Whether only the <see cref="Options"/> can be set.</summary>
    public bool OnlyOptions { get; init; }

    /// <summary>The values that can be set when that is not simply everything from <see cref="Min"/> to <see cref="Max"/>; else empty.</summary>
    public IReadOnlyList<AllowedValues> Allowed { get; init; } = [];

    /// <summary>The value recommended with this library, or null when the factory setting is fine.</summary>
    public Recommendation? Recommended { get; init; }

    /// <summary>The capability this setting belongs to.</summary>
    public SettingGroup Group
    {
        get => AssignedGroup ?? SettingGroups.Additional;
        init => AssignedGroup = value ?? throw new ArgumentNullException(nameof(value));
    }

    internal SettingGroup? AssignedGroup { get; private init; }

    /// <summary>What it is for, the same for every device: one of <see cref="SettingPurpose"/>, maybe with a part after a dot. Null when it has none of them.</summary>
    public string? Purpose { get; init; }

    /// <summary>The device.</summary>
    /// <exception cref="InvalidOperationException">The setting does not belong to a device yet.</exception>
    public Device Device => _device ?? throw new InvalidOperationException($"The setting {Name} does not belong to a device yet.");

    /// <summary>The address that counts for this device, or null when this version of it does not have the setting.</summary>
    public SettingAddress? Address => _device is { IsLinked: true } d ? Addresses.FirstOrDefault(d.Link.Has) : Addresses[0];

    /// <summary>The value as it was last reported or set, or null when it is not known.</summary>
    public object? Value => Address is { } a ? Device.Link.Read(a) : null;

    /// <summary>The value in words when it has any, else the value with its unit; null when it is not known.</summary>
    public string? Text => Value is not { } v ? null : ToNumber(v) is { } n && Options.TryGetValue(n, out var label) ? label
        : string.Create(CultureInfo.InvariantCulture, $"{v} {Unit}").TrimEnd();

    /// <summary>Whether it has the recommended value. False when there is none.</summary>
    public bool IsAsRecommended => Recommended is { } r && Same(Value, r.Value);

    /// <summary>The lowest and the highest number it takes, or null when it takes no numbers.</summary>
    public (long Min, long Max)? Range => (Address ?? Addresses[0]).Range is not { } fits ? null
        : Allowed.Count > 0 ? (Allowed.Min(a => a.From), Allowed.Max(a => a.To)) : (Min ?? fits.Min, Max ?? fits.Max);

    /// <summary>Checks a value without setting it: the value to send, or what is wrong with it.</summary>
    /// <param name="value">A number, true or false, an enum member, or the name of one of the <see cref="Options"/>.</param>
    public Result<object> Check(object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (IsReadOnly) return Invalid("can only be read");
        if (Range is not { } range) return value;
        if (ToNumber(value) is not { } n) return Invalid($"cannot be \"{value}\"");
        if (!Options.ContainsKey(n))
        {
            if (OnlyOptions) return Invalid($"cannot be {n}; use one of: {string.Join(", ", Options.Select(o => $"{o.Key} ({o.Value})"))}");
            if (n < range.Min || n > range.Max) return Invalid($"must be between {range.Min} and {range.Max}, got {n}");
            if (Allowed.Count > 0 && !Allowed.Any(a => a.Contains(n))) return Invalid($"cannot be {n}; it must be {string.Join(" or ", Allowed)}");
        }
        return n is >= int.MinValue and <= int.MaxValue ? (object)(int)n : n;

        Error Invalid(string what) => Error.Validation(DeviceProtocolsErrors.Invalid, $"{Label} {what}.");
    }

    /// <summary>Sets it. A device that sleeps gets it at its next wake-up.</summary>
    /// <param name="value">A number, true or false, an enum member, or the name of one of the <see cref="Options"/>.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public async Task<Result> SetAsync(object value, CancellationToken cancellationToken = default)
    {
        var good = Check(value);
        if (good.IsFailure) return good.Error!;
        return Address is not { } address ? NotThere() : await Device.Link.WriteAsync(this, address, good.Value!, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sets it back to its factory setting.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public Task<Result> ResetAsync(CancellationToken cancellationToken = default) => Default is { } d
        ? SetAsync(d, cancellationToken)
        : Task.FromResult<Result>(Error.Validation(DeviceProtocolsErrors.Invalid, $"The factory setting of {Label} is not known."));

    /// <summary>Reads it from the device and returns it.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public async Task<Result<object?>> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (Address is not { } address) return NotThere();
        var r = await Device.Link.RefreshAsync(address, cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result<object?>.Success(Value);
    }

    /// <inheritdoc/>
    public override string ToString() => $"{Name} ({Label})";

    internal void Attach(Device device) => _device = device;

    private Error NotThere() => Error.Validation(DeviceProtocolsErrors.NotSupported, $"This version of the device does not have the setting {Label}.");

    private long? ToNumber(object value)
    {
        switch (value)
        {
            case bool b: return b ? 1 : 0;
            case string s:
                foreach (var (n, label) in Options)
                {
                    if (string.Equals(label, s, StringComparison.OrdinalIgnoreCase)) return n;
                }
                return long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
            case Enum or byte or sbyte or short or ushort or int or uint or long: return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            case float or double or decimal:
                var d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return d == Math.Floor(d) && Math.Abs(d) <= uint.MaxValue ? (long)d : null;
            default: return null;
        }
    }

    private static bool Same(object? a, object? b)
    {
        if (a is null || b is null) return false;
        return IsNumber(a) && IsNumber(b)
            ? Convert.ToDouble(a, CultureInfo.InvariantCulture).Equals(Convert.ToDouble(b, CultureInfo.InvariantCulture))
            : Equals(a, b);

        static bool IsNumber(object v) => v is IConvertible and not (string or bool or char or DateTime);
    }
}
