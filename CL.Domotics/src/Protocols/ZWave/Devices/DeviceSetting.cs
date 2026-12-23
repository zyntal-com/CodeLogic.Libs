using System.Collections;
using System.Globalization;
using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Application;
using CL.Domotics.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.ZWave.Devices;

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

/// <summary>
/// One setting of a device: a configuration parameter, a part of one, or another value such as the wake-up interval.
/// </summary>
public sealed class DeviceSetting
{
    private Device? _device;

    /// <summary>A configuration parameter, or a part of one.</summary>
    /// <param name="parameter">The parameter number.</param>
    /// <param name="name">The name of the setting.</param>
    /// <param name="bitMask">The bits of a part, or null for the whole parameter.</param>
    /// <param name="endpoint">The endpoint that has the parameter.</param>
    public DeviceSetting(int parameter, string name, long? bitMask = null, byte endpoint = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        Parameter = parameter;
        BitMask = bitMask;
        ValueId = ConfigurationCc.ParamValue(parameter, bitMask, endpoint);
    }

    /// <summary>Another value that can be set.</summary>
    /// <param name="value">The value.</param>
    /// <param name="name">The name of the setting.</param>
    public DeviceSetting(ValueId value, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        ValueId = value;
    }

    /// <summary>The name in code, e.g. "ReportInterval".</summary>
    public string Name { get; }

    /// <summary>The configuration parameter, or null for another value.</summary>
    public int? Parameter { get; }

    /// <summary>The bits of a part of a parameter, or null.</summary>
    public long? BitMask { get; }

    /// <summary>The value it stands for.</summary>
    public ValueId ValueId { get; }

    /// <summary>The name for people.</summary>
    public required string Label { get; init; }

    /// <summary>What it does.</summary>
    public string? Description { get; init; }

    /// <summary>Bytes of the parameter: 1, 2 or 4 (3 for the few devices that use it).</summary>
    public int Size { get; init; } = 1;

    /// <summary>Lowest value, or null for what fits.</summary>
    public long? Min { get; init; }

    /// <summary>Highest value, or null for what fits.</summary>
    public long? Max { get; init; }

    /// <summary>Factory setting.</summary>
    public long? Default { get; init; }

    /// <summary>Unit.</summary>
    public string? Unit { get; init; }

    /// <summary>Whether the parameter is unsigned.</summary>
    public bool IsUnsigned { get; init; }

    /// <summary>Whether it can only be read.</summary>
    public bool IsReadOnly { get; init; }

    /// <summary>Whether it cannot be read back.</summary>
    public bool IsWriteOnly { get; init; }

    /// <summary>Only for experts.</summary>
    public bool IsAdvanced { get; init; }

    /// <summary>Named values.</summary>
    public IReadOnlyDictionary<long, string> Options { get; init; } = new Dictionary<long, string>();

    /// <summary>Whether only the <see cref="Options"/> can be set.</summary>
    public bool OnlyOptions { get; init; }

    /// <summary>The value recommended with CL.Domotics, or null when the factory setting is fine.</summary>
    public Recommendation? Recommended { get; init; }

    /// <summary>What it is for, the same for every device: one of <see cref="SettingPurpose"/>, maybe with a part after a dot. Null when it has none of them.</summary>
    public string? Purpose { get; init; }

    /// <summary>The values that can be set when that is not simply everything from <see cref="Min"/> to <see cref="Max"/>; else empty.</summary>
    public IReadOnlyList<AllowedValues> Allowed { get; init; } = [];

    /// <summary>Whether applications should not show it, e.g. calibration data of the factory.</summary>
    public bool IsHidden { get; init; }

    /// <summary>Whether changing it can destroy something, e.g. reset the device: an application should ask first.</summary>
    public bool IsDestructive { get; init; }

    /// <summary>The versions of the device that have it, or null for all. When several settings are for the same parameter, the first one that applies counts.</summary>
    public Func<DeviceTraits, bool>? When { get; init; }

    /// <summary>The first firmware that has it, or null.</summary>
    public Version? FirmwareMin { get; init; }

    /// <summary>The last firmware that has it, or null.</summary>
    public Version? FirmwareMax { get; init; }

    /// <summary>The device.</summary>
    /// <exception cref="InvalidOperationException">The setting does not belong to a node yet.</exception>
    public Device Device => _device ?? throw new InvalidOperationException($"The setting {Name} does not belong to a node yet.");

    /// <summary>The value as it was last reported or set, or null when it is not known.</summary>
    public object? Value => Device.Node.GetValue(ValueId);

    /// <summary>Whether it has the recommended value. False when there is none.</summary>
    public bool IsAsRecommended => Recommended is { } r && Same(Value, r.Value);

    /// <summary>Whether a firmware version has it. With an unknown firmware only settings of every version count.</summary>
    public bool AppliesTo(Version? firmware) => firmware is null
        ? FirmwareMin is null && FirmwareMax is null
        : (FirmwareMin is null || DeviceTraits.Compare(firmware, FirmwareMin) >= 0) && (FirmwareMax is null || DeviceTraits.Compare(firmware, FirmwareMax) <= 0);

    /// <summary>Sets it. A device that sleeps gets it at its next wake-up.</summary>
    /// <param name="value">A number, true or false, an enum member, or the name of one of the <see cref="Options"/>.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public async Task<Result> SetAsync(object value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (IsReadOnly) return Invalid("can only be read");
        if (Parameter is not { } number) return await SendAsync(value, cancellationToken).ConfigureAwait(false);

        if (ToNumber(value) is not { } n) return Invalid($"cannot be \"{value}\"");
        var (min, max) = Range;
        if (!Options.ContainsKey(n))
        {
            if (OnlyOptions) return Invalid($"cannot be {n}; use one of: {string.Join(", ", Options.Select(o => $"{o.Key} ({o.Value})"))}");
            if (n < min || n > max) return Invalid($"must be between {min} and {max}, got {n}");
            if (Allowed.Count > 0 && !Allowed.Any(a => a.Contains(n))) return Invalid($"cannot be {n}; it must be {string.Join(" or ", Allowed)}");
        }
        // A part is written with the whole parameter: read that first when another part is not known yet.
        if (BitMask is not null && Device.Settings.PartsOf(number, ValueId.Endpoint).Any(p => p.Value is null))
        {
            var read = await Device.DriverOfNode.PollValueAsync(Device.Node.Id, ConfigurationCc.ParamValue(number, null, ValueId.Endpoint), cancellationToken).ConfigureAwait(false);
            if (read.IsFailure) return Error.Unavailable(read.Error!.Code, $"Parameter {number} could not be read first: {read.Error.Message}");
        }
        return await SendAsync(n is >= int.MinValue and <= int.MaxValue ? (object)(int)n : n, cancellationToken).ConfigureAwait(false);

        Task<Result> SendAsync(object v, CancellationToken ct) => Device.DriverOfNode.SetValueAsync(Device.Node.Id, ValueId, v, null, ct);
        Error Invalid(string what) => Error.Validation(ZWaveErrors.PayloadInvalid, $"{Label} {what}.");
    }

    /// <summary>Sets it back to its factory setting.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public Task<Result> ResetAsync(CancellationToken cancellationToken = default) => Default is { } d
        ? SetAsync(d, cancellationToken)
        : Task.FromResult<Result>(Error.Validation(ZWaveErrors.PayloadInvalid, $"The factory setting of {Label} is not known."));

    /// <summary>Reads it from the device and returns it.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public async Task<Result<object?>> ReadAsync(CancellationToken cancellationToken = default)
    {
        var id = Parameter is { } number ? ConfigurationCc.ParamValue(number, null, ValueId.Endpoint) : ValueId;
        var r = await Device.DriverOfNode.PollValueAsync(Device.Node.Id, id, cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result<object?>.Success(Value);
    }

    /// <inheritdoc/>
    public override string ToString() => $"{Name} ({Label})";

    internal void Attach(Device device) => _device = device;

    /// <summary>The numbers that fit in a parameter of this size.</summary>
    internal static (long Min, long Max) RangeOf(int size, bool unsigned) => unsigned
        ? (0, (1L << (8 * size)) - 1)
        : (-(1L << (8 * size - 1)), (1L << (8 * size - 1)) - 1);

    // A part with more than one bit has a sign unless it is unsigned, as in zwave-js.
    internal bool IsSignedPart => BitMask is { } mask && ConfigurationCc.IsSignedPartial(mask, IsUnsigned);

    internal (long Min, long Max) Range
    {
        get
        {
            var (lo, hi) = BitMask is { } mask ? ConfigurationCc.PartialLimits(mask, IsSignedPart) : RangeOf(Size, IsUnsigned);
            return Allowed.Count > 0 ? (Allowed.Min(a => a.From), Allowed.Max(a => a.To)) : (Min ?? lo, Max ?? hi);
        }
    }

    internal ValueMetadata Metadata
    {
        get
        {
            var (lo, hi) = RangeOf(Size, IsUnsigned);
            return new ValueMetadata
            {
                Kind = ValueKind.Number,
                Readable = !IsWriteOnly,
                Writeable = !IsReadOnly,
                Label = Label,
                Description = Description,
                Min = Allowed.Count > 0 ? Range.Min : Min ?? (BitMask is { } mask ? ConfigurationCc.PartialLimits(mask, IsSignedPart).Min : lo),
                Max = Allowed.Count > 0 ? Range.Max : Max ?? (BitMask is null ? hi : null),
                Unit = Unit,
                States = Options.Count == 0 ? null : Options,
                AllowManualEntry = !IsReadOnly && !OnlyOptions,
                Default = Default,
            };
        }
    }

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

/// <summary>
/// The settings of a device. A device class has a class derived from this one, with a property for each setting that it adds in
/// its constructor with <see cref="Add"/>.
/// </summary>
/// <remarks>
/// Going through them gives the settings that the device has with its firmware, and then the configuration parameters that
/// the device told about itself.
/// </remarks>
public class DeviceSettings : IEnumerable<DeviceSetting>
{
    private readonly List<DeviceSetting> _all = [];
    private Device? _device;

    /// <summary>Every setting of the class, for all firmware versions.</summary>
    public IReadOnlyList<DeviceSetting> Defined => _all;

    /// <summary>Adds a setting.</summary>
    /// <exception cref="ArgumentException">One with this name exists for the same firmware.</exception>
    protected DeviceSetting Add(DeviceSetting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        if (_all.Any(s => s.Name.Equals(setting.Name, StringComparison.OrdinalIgnoreCase) && s.When is null && setting.When is null && Overlap(s, setting)))
            throw new ArgumentException($"The setting {setting.Name} is defined twice.");
        _all.Add(setting);
        return setting;
    }

    /// <summary>
    /// The setting with a name that this version of the device has, for the properties of settings that differ between versions. When it
    /// has none of them, the last one: setting that fails on the device.
    /// </summary>
    protected DeviceSetting Variant(string name) => Known().FirstOrDefault(s => s.Name == name) ?? _all.Last(s => s.Name == name);

    /// <summary>
    /// The settings for a purpose, which are the same for every device: <c>For(SettingPurpose.AutoOff)</c>. A purpose with parts, such
    /// as <see cref="SettingPurpose.ReportingInterval"/>, gives all of them.
    /// </summary>
    /// <param name="purpose">One of <see cref="SettingPurpose"/>, maybe with a part after a dot.</param>
    public IReadOnlyList<DeviceSetting> For(string purpose) =>
        [.. this.Where(s => s.Purpose is { } p && (p == purpose || p.StartsWith(purpose + ".", StringComparison.Ordinal)))];

    /// <summary>A setting by name, in any case.</summary>
    /// <exception cref="KeyNotFoundException">The device has no such setting.</exception>
    public DeviceSetting this[string name] => Find(name) ?? throw new KeyNotFoundException($"The device has no setting \"{name}\".");

    /// <summary>A setting by name, in any case; null when the device has none.</summary>
    public DeviceSetting? Find(string name) => this.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc/>
    public IEnumerator<DeviceSetting> GetEnumerator()
    {
        var known = Known().ToList();
        return known.Concat(Discovered(known)).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal void Attach(Device device)
    {
        _device = device;
        foreach (var s in _all) s.Attach(device);
    }

    internal IEnumerable<DeviceSetting> PartsOf(int parameter, byte endpoint) =>
        Known().Where(s => s.Parameter == parameter && s.ValueId.Endpoint == endpoint && s.BitMask is not null);

    // Those of the class that the device has.
    private IEnumerable<DeviceSetting> Known()
    {
        if (_device is not { } device) return _all;
        var traits = device.Traits;
        var seen = new HashSet<ValueId>(); // the first one that applies counts
        return _all.Where(s => s.AppliesTo(traits.Firmware) && (s.When is null || s.When(traits)) && seen.Add(s.ValueId) && (s.Parameter is not null || device.Node.Supports(s.ValueId.CommandClass, s.ValueId.Endpoint)));
    }

    // Parameters that only the device itself told about.
    private IEnumerable<DeviceSetting> Discovered(IReadOnlyList<DeviceSetting> known)
    {
        if (_device?.Node is not { } node) yield break;
        var numbers = known.Where(s => s.Parameter is not null && s.ValueId.Endpoint == 0).Select(s => s.Parameter!.Value).ToHashSet();
        var ids = node.Metadata.Keys.Concat(node.Values.Keys).Distinct()
            .Where(k => k.CommandClass == CommandClasses.Configuration && k.Endpoint == 0 && int.TryParse(k.Property, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            .Select(k => (Id: k, Number: int.Parse(k.Property, CultureInfo.InvariantCulture), Mask: long.TryParse(k.PropertyKey, NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? m : (long?)null))
            .Where(k => !numbers.Contains(k.Number)).ToList();
        var infos = node.GetValue(ConfigurationCc.ParameterInfoValue()) as IReadOnlyDictionary<int, ConfigurationParameterInfo>;
        foreach (var (id, number, mask) in ids.OrderBy(k => k.Number).ThenBy(k => k.Mask))
        {
            if (mask is null && ids.Any(k => k.Number == number && k.Mask is not null)) continue; // its parts are settings
            var m = node.GetMetadata(id);
            var info = infos?.GetValueOrDefault(number);
            var setting = new DeviceSetting(number, mask is null ? $"Parameter{number}" : $"Parameter{number}_{mask:X}", mask)
            {
                Label = m?.Label ?? $"Parameter {number}",
                Description = m?.Description,
                Size = info?.ValueSize is > 0 and <= 4 and var size ? size : 4,
                Min = (long?)m?.Min,
                Max = (long?)m?.Max,
                Unit = m?.Unit,
                IsUnsigned = info?.Format is not null and not ConfigValueFormat.SignedInteger,
                IsReadOnly = m?.Writeable == false,
                IsWriteOnly = m?.Readable == false,
                Options = m?.States ?? new Dictionary<long, string>(),
                OnlyOptions = m is { AllowManualEntry: false, States.Count: > 0 },
            };
            setting.Attach(_device);
            yield return setting;
        }
    }

    // Tells the driver what the parameters are: labels and ranges, and the size and parts it needs for writing.
    internal void DescribeParameters()
    {
        if (_device is not { } device) return;
        var node = device.Node;
        foreach (var endpoint in Known().Where(s => s.Parameter is not null).GroupBy(s => s.ValueId.Endpoint).ToList())
        {
            var infoId = ConfigurationCc.ParameterInfoValue(endpoint.Key);
            var infos = new Dictionary<int, ConfigurationParameterInfo>();
            var changed = false;
            if (node.GetValue(infoId) is IReadOnlyDictionary<int, ConfigurationParameterInfo> known)
            {
                foreach (var (k, v) in known) infos[k] = v;
            }
            foreach (var group in endpoint.GroupBy(s => s.Parameter!.Value))
            {
                foreach (var s in group) node.SetMetadata(s.ValueId, s.Metadata);
                // What the class says counts, also over what was stored before: the firmware may be known only now, or be a new one,
                // and it decides which parts a parameter has. Parts that are left out here would be written as 0.
                var whole = group.FirstOrDefault(s => s.BitMask is null);
                var parts = group.Where(s => s.BitMask is not null).ToList();
                var info = new ConfigurationParameterInfo(group.Key, (whole ?? group.First()).Size,
                    whole?.IsUnsigned ?? true ? ConfigValueFormat.UnsignedInteger : ConfigValueFormat.SignedInteger,
                    group.Any(s => s.IsAdvanced), null, null, [.. parts.Select(s => s.BitMask!.Value)])
                {
                    SignedBitMasks = [.. parts.Where(s => s.IsSignedPart).Select(s => s.BitMask!.Value)],
                };
                if (infos.TryGetValue(group.Key, out var before))
                {
                    if (Same(before, info)) continue;
                    info = info with { NoBulkSupport = before.NoBulkSupport, RequiresReInclusion = before.RequiresReInclusion };
                }
                infos[group.Key] = info;
                changed = true;
            }
            if (changed) device.DriverOfNode.StoreValue(node, new ValueUpdate(infoId, infos));
        }
    }

    private static bool Same(ConfigurationParameterInfo a, ConfigurationParameterInfo b) =>
        a.ValueSize == b.ValueSize && a.Format == b.Format && a.IsAdvanced == b.IsAdvanced
        && a.BitMasks.SequenceEqual(b.BitMasks) && a.SignedBitMasks.SequenceEqual(b.SignedBitMasks);

    // Reads the parameters that have no value yet. Those without an answer are asked for once more at the end: one can get lost on
    // the radio. Not when the device answered none of them.
    // False when the device was not reached: nothing answered, or the work was stopped. Then it is to be done again.
    internal async Task<bool> ReadUnknownAsync(MessagePriority priority, CancellationToken ct)
    {
        var (read, failed) = await ReadMissingAsync(priority, ct).ConfigureAwait(false);
        if (failed > 0 && read > 0) await ReadMissingAsync(priority, ct).ConfigureAwait(false);
        return !ct.IsCancellationRequested && (read > 0 || failed == 0);
    }

    private async Task<(int Read, int Failed)> ReadMissingAsync(MessagePriority priority, CancellationToken ct)
    {
        var options = new Driver.SendCommandOptions { Priority = priority };
        var (read, failed) = (0, 0);
        if (_device is not { } device) return (read, failed);
        var node = device.Node;
        foreach (var group in Known().Where(s => s is { Parameter: not null, IsWriteOnly: false }).GroupBy(s => (s.ValueId.Endpoint, Number: s.Parameter!.Value)).ToList())
        {
            var whole = ConfigurationCc.ParamValue(group.Key.Number, null, group.Key.Endpoint);
            var parts = group.Where(s => s.BitMask is not null).ToList();
            if (parts.Count > 0 ? parts.All(p => p.Value is not null) : node.GetValue(whole) is not null) continue;
            var r = await device.DriverOfNode.PollValueAsync(node.Id, whole, options, ct).ConfigureAwait(false);
            if (r.IsFailure)
            {
                device.Log.Debug($"Z-Wave: node {node.Id}: reading parameter {group.Key.Number} failed: {r.Error!.Message}");
                failed++;
                continue;
            }
            read++;
            if (r.Value is null) continue;
            var raw = Convert.ToInt64(r.Value, CultureInfo.InvariantCulture);
            var setting = group.FirstOrDefault(s => s.BitMask is null) ?? group.First();
            var value = setting.IsUnsigned && raw < 0 ? raw & ((1L << (8 * setting.Size)) - 1) : raw;
            if (value != raw) device.DriverOfNode.StoreValue(node, new ValueUpdate(whole, value));
            foreach (var p in parts)
                device.DriverOfNode.StoreValue(node, new ValueUpdate(p.ValueId, ConfigurationCc.ParsePartial(value, p.BitMask!.Value, p.IsSignedPart)));
        }
        return (read, failed);
    }

    // Whether some firmware has both.
    private static bool Overlap(DeviceSetting a, DeviceSetting b) =>
        (a.FirmwareMin is null || b.FirmwareMax is null || DeviceTraits.Compare(a.FirmwareMin, b.FirmwareMax) <= 0)
        && (b.FirmwareMin is null || a.FirmwareMax is null || DeviceTraits.Compare(b.FirmwareMin, a.FirmwareMax) <= 0);
}
