using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// From the Z-Wave specification (Release 2024A, section 2.2.98) and the command class XML; zwave-js does not have this
// command class. The tables in the specification leave out the sensor type of the report, the XML has it.

/// <summary>Sensor Configuration CC (0x9E, obsolete): the level at which a sensor triggers.</summary>
/// <remarks>Sensor types and scales are those of Multilevel Sensor CC (<see cref="MultilevelSensorTypes"/>).</remarks>
public static class SensorConfigurationCc
{
    /// <summary>Trigger Level Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Trigger Level Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Trigger Level Report.</summary>
    public const byte Report = 0x03;

    /// <summary>"triggerValue" of a sensor type.</summary>
    public static ValueId TriggerValue(int sensorType, byte endpoint = 0) => new(CommandClasses.SensorConfiguration, endpoint, "triggerValue", Cch.Key(sensorType));
    /// <summary>"triggerScale" of a sensor type: the scale of the reported trigger value, also used to set it.</summary>
    public static ValueId TriggerScale(int sensorType, byte endpoint = 0) => new(CommandClasses.SensorConfiguration, endpoint, "triggerScale", Cch.Key(sensorType));
    /// <summary>"useCurrentValue" of a sensor type (write-only): true takes what the sensor measures now as trigger value.</summary>
    public static ValueId UseCurrentValue(int sensorType, byte endpoint = 0) => new(CommandClasses.SensorConfiguration, endpoint, "useCurrentValue", Cch.Key(sensorType));
    /// <summary>"restoreDefault" of a sensor type (write-only): true restores the factory default.</summary>
    public static ValueId RestoreDefault(int sensorType, byte endpoint = 0) => new(CommandClasses.SensorConfiguration, endpoint, "restoreDefault", Cch.Key(sensorType));

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.SensorConfiguration, 1, new Dictionary<byte, CcParser>
    {
        [Set] = SensorConfigurationSet.Parse,
        [Get] = (_, _) => new SensorConfigurationGet(),
        [Report] = SensorConfigurationReport.Parse,
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            ctx.Log("querying sensor trigger level...");
            return (await ctx.GetAsync(new SensorConfigurationGet(), ct).ConfigureAwait(false)).Ok();
        }),
        SetValue = SetValueFor,
        PollValue = id => id.Property is "triggerValue" or "useCurrentValue" or "restoreDefault" ? new SensorConfigurationGet() : null,
    };

    private static CommandClass? SetValueFor(ValueId id, object? value, ValueSetOptions options)
    {
        if (id.KeyAsInt() is not (>= 0 and <= 255 and var type)) return null;
        switch (id.Property)
        {
            case "triggerValue":
                var scale = Sg2.Number(Sg2.Stored(options, TriggerScale(type, id.Endpoint))) ?? 0;
                return new SensorConfigurationSet((byte)type, Cch.ToNumber(value), (byte)scale);
            case "useCurrentValue" or "restoreDefault":
                if (!Cch.ToBool(value)) throw new ArgumentException($"{id.Property} can only be set to true.");
                return id.Property == "restoreDefault" ? SensorConfigurationSet.ToDefault((byte)type) : SensorConfigurationSet.ToCurrentValue((byte)type);
            default:
                return null;
        }
    }

    internal static string TypeName(int sensorType) => MultilevelSensorTypes.Get(sensorType)?.Label ?? $"sensor type {Sg2.Hex(sensorType)}";
}

/// <summary>Sets the trigger level of a sensor.</summary>
/// <param name="sensorType">The sensor type.</param>
/// <param name="triggerValue">The trigger value.</param>
/// <param name="scale">Its scale.</param>
public sealed class SensorConfigurationSet(byte sensorType, double triggerValue, byte scale = 0) : CommandClass
{
    /// <summary>The sensor type.</summary>
    public byte SensorType => sensorType;

    /// <summary>The trigger value; without meaning when <see cref="UsesDefault"/> or <see cref="UsesCurrentValue"/> is set.</summary>
    public double TriggerValue => triggerValue;

    /// <summary>The scale.</summary>
    public byte Scale => scale;

    /// <summary>Whether the factory default is restored.</summary>
    public bool UsesDefault { get; private init; }

    /// <summary>Whether the value measured now becomes the trigger value.</summary>
    public bool UsesCurrentValue { get; private init; }

    /// <summary>Restores the factory default.</summary>
    /// <param name="sensorType">The sensor type.</param>
    public static SensorConfigurationSet ToDefault(byte sensorType) => new(sensorType, 0) { UsesDefault = true };

    /// <summary>Takes the value measured now as trigger value.</summary>
    /// <param name="sensorType">The sensor type.</param>
    public static SensorConfigurationSet ToCurrentValue(byte sensorType) => new(sensorType, 0) { UsesCurrentValue = true };

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SensorConfiguration;

    /// <inheritdoc/>
    public override byte Command => SensorConfigurationCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)((UsesDefault ? 0x80 : 0) | (UsesCurrentValue ? 0x40 : 0))).Byte(sensorType).WriteFloatWithScale(triggerValue, scale);

    internal static SensorConfigurationSet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 3) throw new PayloadTooShortException(3, p.Length);
        var (value, scale, _) = CcEncoding.ReadFloatWithScale(p[2..], allowEmpty: (p[0] & 0xC0) != 0);
        return new SensorConfigurationSet(p[1], value, scale) { UsesDefault = (p[0] & 0x80) != 0, UsesCurrentValue = (p[0] & 0x40) != 0 };
    }
}

/// <summary>Asks for the trigger level.</summary>
public sealed class SensorConfigurationGet : CcGet<SensorConfigurationReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SensorConfiguration;

    /// <inheritdoc/>
    public override byte Command => SensorConfigurationCc.Get;
}

/// <summary>The trigger level.</summary>
/// <param name="sensorType">The sensor type.</param>
/// <param name="triggerValue">The trigger value.</param>
/// <param name="scale">Its scale.</param>
public sealed class SensorConfigurationReport(byte sensorType, double triggerValue, byte scale = 0) : CommandClass
{
    /// <summary>The sensor type.</summary>
    public byte SensorType => sensorType;

    /// <summary>The trigger value.</summary>
    public double TriggerValue => triggerValue;

    /// <summary>The scale.</summary>
    public byte Scale => scale;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SensorConfiguration;

    /// <inheritdoc/>
    public override byte Command => SensorConfigurationCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(sensorType).WriteFloatWithScale(triggerValue, scale);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        var name = SensorConfigurationCc.TypeName(sensorType);
        yield return new ValueUpdate(SensorConfigurationCc.TriggerScale(sensorType, EndpointIndex), (int)scale);
        yield return new ValueUpdate(SensorConfigurationCc.TriggerValue(sensorType, EndpointIndex), triggerValue,
            ValueMetadata.Number($"Trigger value ({name})", unit: MultilevelSensorTypes.GetScale(sensorType, scale)?.Unit));
        yield return new ValueUpdate(SensorConfigurationCc.UseCurrentValue(sensorType, EndpointIndex), null,
            ValueMetadata.WriteOnly(ValueKind.Boolean, $"Use the current value as trigger value ({name})") with { States = Do });
        yield return new ValueUpdate(SensorConfigurationCc.RestoreDefault(sensorType, EndpointIndex), null,
            ValueMetadata.WriteOnly(ValueKind.Boolean, $"Restore the default trigger value ({name})") with { States = Do });
    }

    private static readonly IReadOnlyDictionary<long, string> Do = new Dictionary<long, string> { [1] = "Do it" };

    internal static SensorConfigurationReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        var (value, scale, _) = CcEncoding.ReadFloatWithScale(p[1..]);
        return new SensorConfigurationReport(p[0], value, scale);
    }
}
