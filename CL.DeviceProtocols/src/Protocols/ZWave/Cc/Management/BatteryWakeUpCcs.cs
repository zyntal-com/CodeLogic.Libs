using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Management;

// Ported from zwave-js cc/src/cc/BatteryCC.ts (implemented version 3) and WakeUpCC.ts (implemented version 3),
// including the interview / refreshValues logic of both.

/// <summary>Battery CC (0x80).</summary>
public static class BatteryCc
{
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;
    /// <summary>Health Get (version 2).</summary>
    public const byte HealthGet = 0x04;
    /// <summary>Health Report (version 2).</summary>
    public const byte HealthReport = 0x05;

    /// <summary>"level": battery level in percent.</summary>
    public static ValueId Level(byte endpoint = 0) => new(CommandClasses.Battery, endpoint, "level");

    /// <summary>"isLow": the battery needs replacing.</summary>
    public static ValueId IsLow(byte endpoint = 0) => new(CommandClasses.Battery, endpoint, "isLow");

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Battery, 3, new Dictionary<byte, CcParser>
    {
        [Get] = (_, _) => new BatteryGet(),
        [Report] = BatteryReport.Parse,
        [HealthGet] = (_, _) => new BatteryHealthGet(),
        [HealthReport] = BatteryHealthReport.Parse,
    })
    {
        Interviewer = new RefreshOnlyInterviewer(RefreshAsync),
        PollValue = id => id.Property switch
        {
            "level" or "isLow" or "chargingStatus" or "rechargeable" or "backup" or "overheating" or "lowFluid" or "rechargeOrReplace"
                or "lowTemperatureStatus" or "disconnected" => new BatteryGet(),
            "maximumCapacity" or "temperature" => new BatteryHealthGet(),
            _ => null,
        },
    };

    // zwave-js BatteryCC.refreshValues: the status, and on version 2 always the health.
    private static async Task<Result> RefreshAsync(ICcInterviewContext ctx, CancellationToken ct)
    {
        ctx.Log("querying battery status...");
        var status = await ctx.GetAsync(new BatteryGet(), ct).ConfigureAwait(false);
        if (status.IsSuccess)
        {
            var s = status.Value!;
            ctx.Log("received response for battery information: "
                + (s.Disconnected == true ? "is disconnected" : $"level {(s.IsLow ? "low" : $"{s.Level} %")}")
                + (s.ChargingStatus is { } cs ? $", status {cs}, rechargeable {s.Rechargeable}, is backup {s.Backup}, "
                    + $"is overheating {s.Overheating}, fluid is low {s.LowFluid}, needs to be replaced or charged {s.RechargeOrReplace}, "
                    + $"is low temperature {s.LowTemperatureStatus}" : ""));
        }
        if (ctx.Version >= 2)
        {
            ctx.Log("querying battery health...");
            var health = await ctx.GetAsync(new BatteryHealthGet(), ct).ConfigureAwait(false);
            if (health.IsSuccess)
                ctx.Log($"received response for battery health: max. capacity {health.Value!.MaximumCapacity} %, temperature {health.Value.Temperature}");
        }
        return Result.Success();
    }
}

/// <summary>Charging status (version 2).</summary>
public enum BatteryChargingStatus : byte
{
    /// <summary>Discharging.</summary>
    Discharging = 0,
    /// <summary>Charging.</summary>
    Charging = 1,
    /// <summary>Maintaining.</summary>
    Maintaining = 2,
}

/// <summary>Replace or recharge indication (version 2).</summary>
public enum BatteryReplacementStatus : byte
{
    /// <summary>No.</summary>
    No = 0,
    /// <summary>Soon.</summary>
    Soon = 1,
    /// <summary>Now.</summary>
    Now = 2,
}

/// <summary>Asks for the battery level.</summary>
public sealed class BatteryGet : CcGet<BatteryReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Battery;

    /// <inheritdoc/>
    public override byte Command => BatteryCc.Get;
}

/// <summary>The battery level.</summary>
public sealed class BatteryReport : CommandClass
{
    // Versions of the sender, taken when parsing: what is stored depends on them.
    private byte _version = BatteryCc.Definition.ImplementedVersion;
    private byte _notificationVersion;

    /// <summary>Creates a report; a level of 0xFF means "low battery" (reported as level 0, <see cref="IsLow"/>).</summary>
    public BatteryReport(byte level)
    {
        IsLow = level == 0xFF;
        Level = IsLow ? (byte)0 : level;
    }

    /// <summary>Level 0–100 %.</summary>
    public byte Level { get; }

    /// <summary>Low battery warning.</summary>
    public bool IsLow { get; }

    /// <summary>Charging status (version 2).</summary>
    public BatteryChargingStatus? ChargingStatus { get; init; }

    /// <summary>Rechargeable (version 2).</summary>
    public bool? Rechargeable { get; init; }

    /// <summary>Backup battery (version 2).</summary>
    public bool? Backup { get; init; }

    /// <summary>Overheating (version 2).</summary>
    public bool? Overheating { get; init; }

    /// <summary>Low fluid (version 2).</summary>
    public bool? LowFluid { get; init; }

    /// <summary>Recharge or replace (version 2).</summary>
    public BatteryReplacementStatus? RechargeOrReplace { get; init; }

    /// <summary>Disconnected (version 2).</summary>
    public bool? Disconnected { get; init; }

    /// <summary>Too cold to charge (version 3).</summary>
    public bool? LowTemperatureStatus { get; init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Battery;

    /// <inheritdoc/>
    public override byte Command => BatteryCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        // CC:0080.02.03.11.010: the level MUST be 0 when the battery is disconnected.
        writer.Byte(Disconnected == true ? (byte)0 : IsLow ? (byte)0xFF : Level);
        if (ChargingStatus is { } cs)
        {
            var b = (byte)((byte)cs << 6);
            if (Rechargeable == true) b |= 0b0010_0000;
            if (Backup == true) b |= 0b0001_0000;
            if (Overheating == true) b |= 0b1000;
            if (LowFluid == true) b |= 0b0100;
            b |= RechargeOrReplace switch { BatteryReplacementStatus.Now => 0b10, BatteryReplacementStatus.Soon => 0b01, _ => 0 };
            writer.Byte(b).Byte((byte)((LowTemperatureStatus == true ? 0b10 : 0) | (Disconnected == true ? 0b1 : 0)));
        }
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        // Some devices send trailing bytes although they only support version 1: don't trust the later fields then.
        var hasV2Fields = ChargingStatus is not null && _version >= 2;
        // Level and charging status mean nothing while the battery is disconnected: they become unknown.
        var disconnected = hasV2Fields && Disconnected == true;
        // 0xFF is a "low battery" warning, not a level: the last known level stays.
        if (disconnected || !IsLow)
            yield return new ValueUpdate(Value("level"), disconnected ? null : (int)Level, ValueMetadata.ReadOnlyNumber("Battery level", 0, 100, "%"));
        yield return new ValueUpdate(Value("isLow"), IsLow, ValueMetadata.ReadOnlyBoolean("Low battery level"));
        if (!hasV2Fields) yield break;
        yield return new ValueUpdate(Value("chargingStatus"), disconnected ? null : (int?)ChargingStatus, ChargingStatusMetadata);
        yield return new ValueUpdate(Value("rechargeable"), Rechargeable, ValueMetadata.ReadOnlyBoolean("Rechargeable"));
        yield return new ValueUpdate(Value("backup"), Backup, ValueMetadata.ReadOnlyBoolean("Used as backup"));
        yield return new ValueUpdate(Value("overheating"), Overheating, ValueMetadata.ReadOnlyBoolean("Overheating"));
        yield return new ValueUpdate(Value("lowFluid"), LowFluid, ValueMetadata.ReadOnlyBoolean("Fluid is low"));
        yield return new ValueUpdate(Value("rechargeOrReplace"), (int?)RechargeOrReplace, RechargeOrReplaceMetadata);
        yield return new ValueUpdate(Value("disconnected"), Disconnected, ValueMetadata.ReadOnlyBoolean("Battery is disconnected"));
        if (LowTemperatureStatus is not null && _version >= 3)
            yield return new ValueUpdate(Value("lowTemperatureStatus"), LowTemperatureStatus, ValueMetadata.ReadOnlyBoolean("Battery temperature is low"));
    }

    /// <summary>
    /// The values, plus idling the "Battery level status" notification when the battery is full again: nodes with
    /// Notification CC before version 8 do not send the idle event themselves (zwave-js <c>persistValues</c>).
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        ArgumentNullException.ThrowIfNull(storedValue);
        foreach (var update in GetValues()) yield return update;
        if (IsLow || Level < 90 || (Disconnected == true && _version >= 2) || _notificationVersion is 0 or >= 8) yield break;
        var status = Application.NotificationCc.NotificationVariable("Power Management", "Battery level status", EndpointIndex);
        if (storedValue(status) is { } stored && Cch.ToInt(stored) != 0) yield return new ValueUpdate(status, 0);
    }

    private static ValueMetadata ChargingStatusMetadata { get; } = ValueMetadata.ReadOnlyNumber("Charging status", 0, 255) with
    {
        States = Enum.GetValues<BatteryChargingStatus>().ToDictionary(s => (long)s, s => s.ToString()),
    };

    private static ValueMetadata RechargeOrReplaceMetadata { get; } = ValueMetadata.ReadOnlyNumber("Recharge or replace", 0, 255) with
    {
        States = Enum.GetValues<BatteryReplacementStatus>().ToDictionary(s => (long)s, s => s.ToString()),
    };

    internal static BatteryReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var level = r.ReadByte();
        // The level MUST be 0..100 or 0xFF.
        if (level is > 100 and < 0xFF) throw new ArgumentException($"Invalid battery level {level}.");
        var version = Math.Max((byte)1, context.GetSupportedVersion(frame.NodeId, frame.EndpointIndex, CommandClasses.Battery));
        var notificationVersion = context.GetSupportedVersion(frame.NodeId, frame.EndpointIndex, CommandClasses.Notification);
        if (r.Remaining < 2) return new BatteryReport(level) { _version = version, _notificationVersion = notificationVersion };
        var b1 = r.ReadByte();
        var b2 = r.ReadByte();
        return new BatteryReport(level)
        {
            _version = version,
            _notificationVersion = notificationVersion,
            ChargingStatus = (BatteryChargingStatus)(b1 >> 6),
            Rechargeable = (b1 & 0b0010_0000) != 0,
            Backup = (b1 & 0b0001_0000) != 0,
            Overheating = (b1 & 0b1000) != 0,
            LowFluid = (b1 & 0b0100) != 0,
            RechargeOrReplace = (b1 & 0b10) != 0 ? BatteryReplacementStatus.Now : (b1 & 0b1) != 0 ? BatteryReplacementStatus.Soon : BatteryReplacementStatus.No,
            LowTemperatureStatus = (b2 & 0b10) != 0,
            Disconnected = (b2 & 0b1) != 0,
        };
    }
}

/// <summary>Asks for battery health (version 2).</summary>
public sealed class BatteryHealthGet : CcGet<BatteryHealthReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Battery;

    /// <inheritdoc/>
    public override byte Command => BatteryCc.HealthGet;
}

/// <summary>Battery health.</summary>
/// <param name="maximumCapacity">Maximum capacity in % (null: unknown).</param>
/// <param name="temperature">Temperature (null: unknown).</param>
/// <param name="temperatureScale">0 = Celsius.</param>
public sealed class BatteryHealthReport(byte? maximumCapacity, double? temperature, byte temperatureScale = 0) : CommandClass
{
    /// <summary>Maximum capacity in %.</summary>
    public byte? MaximumCapacity => maximumCapacity;

    /// <summary>Temperature.</summary>
    public double? Temperature => temperature;

    /// <summary>Temperature scale (0 = Celsius).</summary>
    public byte TemperatureScale => temperatureScale;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Battery;

    /// <inheritdoc/>
    public override byte Command => BatteryCc.HealthReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(maximumCapacity ?? 0xFF);
        if (temperature is { } t) writer.WriteFloatWithScale(t, temperatureScale);
        else writer.Byte(0x00);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("maximumCapacity"), (int?)maximumCapacity, ValueMetadata.ReadOnlyNumber("Maximum capacity", 0, 100, "%"));
        yield return new ValueUpdate(Value("temperature"), temperature, ValueMetadata.ReadOnlyNumber("Temperature", unit: temperatureScale == 0 ? "°C" : null));
    }

    internal static BatteryHealthReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var cap = r.ReadByte();
        var rest = r.ReadRest();
        if (rest.Length == 0) throw new PayloadTooShortException(2, 1);
        double? temp = null;
        byte scale = 0;
        // Size 0 means no temperature.
        if ((rest[0] & 0b111) != 0)
        {
            var (value, s, _) = CcEncoding.ReadFloatWithScale(rest);
            temp = value;
            scale = s;
        }
        return new BatteryHealthReport(cap == 0xFF ? null : cap, temp, scale);
    }
}

/// <summary>Wake Up CC (0x84).</summary>
public static class WakeUpCc
{
    /// <summary>Interval Set.</summary>
    public const byte IntervalSet = 0x04;
    /// <summary>Interval Get.</summary>
    public const byte IntervalGet = 0x05;
    /// <summary>Interval Report.</summary>
    public const byte IntervalReport = 0x06;
    /// <summary>Wake Up Notification.</summary>
    public const byte Notification = 0x07;
    /// <summary>No More Information.</summary>
    public const byte NoMoreInformation = 0x08;
    /// <summary>Interval Capabilities Get (version 2).</summary>
    public const byte IntervalCapabilitiesGet = 0x09;
    /// <summary>Interval Capabilities Report (version 2).</summary>
    public const byte IntervalCapabilitiesReport = 0x0A;

    /// <summary>"wakeUpInterval".</summary>
    public static ValueId WakeUpInterval => new(CommandClasses.WakeUp, 0, "wakeUpInterval");

    /// <summary>"controllerNodeId": the node that receives Wake Up Notifications.</summary>
    public static ValueId ControllerNodeId => new(CommandClasses.WakeUp, 0, "controllerNodeId");


    /// <summary>
    /// Interview of Wake Up CC (zwave-js <c>WakeUpCC.interview</c>): reads the capabilities (version 2) and the current
    /// interval, and points the Wake Up Notifications at us when they go to another node, keeping the interval (limited
    /// to the allowed range, but a 0 "never wake up" interval is kept). Skipped on endpoints, for the controller itself
    /// and for listening/FLiRS nodes.
    /// </summary>
    private sealed class WakeUpInterviewer : ICcInterviewer
    {
        private const int IntervalAttempts = 3;

        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log($"Interviewing {ctx.CommandClass}...");
            if (ctx.EndpointIndex != 0)
            {
                ctx.Log("skipping wakeup configuration on an endpoint");
                return Result.Success();
            }
            if (ctx.NodeId == ctx.CcContext.OwnNodeId)
            {
                ctx.Log("skipping wakeup configuration for the controller");
                return Result.Success();
            }
            if (ctx.IsFrequentListening)
            {
                ctx.Log("skipping wakeup configuration for frequent listening device");
                return Result.Success();
            }

            uint? minInterval = null, maxInterval = null;
            if (ctx.Version >= 2)
            {
                ctx.Log("retrieving wakeup capabilities from the device...");
                var caps = await ctx.GetAsync(new WakeUpIntervalCapabilitiesGet(), ct).ConfigureAwait(false);
                if (caps.IsSuccess)
                {
                    var c = caps.Value!;
                    ctx.Log($"received wakeup capabilities: default {c.DefaultInterval} s, minimum {c.MinimumInterval} s, "
                        + $"maximum {c.MaximumInterval} s, steps {c.IntervalSteps} s, wakeup on demand supported: {c.WakeUpOnDemandSupported}");
                    minInterval = c.MinimumInterval;
                    maxInterval = c.MaximumInterval;
                    ctx.SetMetadata(WakeUpCc.WakeUpInterval, new ValueMetadata
                    {
                        Kind = ValueKind.Number, Readable = true, Writeable = true, Label = "Wake up interval", Unit = "seconds",
                        Min = c.MinimumInterval, Max = c.MaximumInterval, Default = c.DefaultInterval,
                    });
                }
            }

            // SDS14223 prescribes an Interval Set followed by a check. The interval is kept; only the destination is set.
            ctx.Log("retrieving wakeup interval from the device...");
            var current = await ctx.GetAsync(new WakeUpIntervalGet(), ct).ConfigureAwait(false);
            for (var attempt = 1; current.IsFailure && attempt < IntervalAttempts && !ct.IsCancellationRequested; attempt++)
                current = await ctx.GetAsync(new WakeUpIntervalGet(), ct).ConfigureAwait(false);
            if (current.IsFailure)
            {
                // zwave-js guesses 6 hours here. One lost answer would then change an interval the user has set, even to one the
                // device does not allow.
                ctx.Log("the device did not report its wakeup interval; leaving it as it is");
                return current.Error!;
            }
            var desiredInterval = current.Value!.WakeUpInterval;
            int currentControllerNodeId = current.Value.ControllerNodeId;
            ctx.Log($"received wakeup configuration: wakeup interval {desiredInterval} seconds, controller node {currentControllerNodeId}");

            var ownNodeId = ctx.CcContext.OwnNodeId;
            if (currentControllerNodeId != ownNodeId)
            {
                // Limit to the allowed range, but keep a "never wake up" configuration (zwave-js #6367).
                if (desiredInterval != 0 && minInterval is { } min && maxInterval is { } max)
                    desiredInterval = Math.Clamp(desiredInterval, min, Math.Max(min, max));
                ctx.Log("configuring wakeup destination node");
                var set = await ctx.SendAsync(new WakeUpIntervalSet(desiredInterval, (byte)ownNodeId), ct).ConfigureAwait(false);
                if (set.IsFailure) return set;
                ctx.SetValue(ControllerNodeId, (int)ownNodeId);
                ctx.Log("wakeup destination node changed!");
            }
            return Result.Success();
        }
    }

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.WakeUp, 3, new Dictionary<byte, CcParser>
    {
        [IntervalSet] = WakeUpIntervalSet.Parse,
        [IntervalGet] = (_, _) => new WakeUpIntervalGet(),
        [IntervalReport] = WakeUpIntervalReport.Parse,
        [Notification] = (_, _) => new WakeUpNotification(),
        [NoMoreInformation] = (_, _) => new WakeUpNoMoreInformation(),
        [IntervalCapabilitiesGet] = (_, _) => new WakeUpIntervalCapabilitiesGet(),
        [IntervalCapabilitiesReport] = WakeUpIntervalCapabilitiesReport.Parse,
    })
    {
        Interviewer = new WakeUpInterviewer(),
        PollValue = id => id.Property is "wakeUpInterval" or "controllerNodeId" ? new WakeUpIntervalGet() : null,
        // zwave-js WakeUpCCAPI setValue: the interval is set with the controller as the node to notify.
        SetValue = (id, value, _) => id.Property == "wakeUpInterval"
            ? new WakeUpIntervalSet((uint)Math.Clamp(Cch.ToInt(value), 0, 0xFFFFFF), 0)
            : null,
    };
}

/// <summary>Sets the wake-up interval and the node to notify.</summary>
/// <param name="wakeUpInterval">Seconds (24 bits).</param>
/// <param name="controllerNodeId">Node to send Wake Up Notifications to; 0 for our own node.</param>
public sealed class WakeUpIntervalSet(uint wakeUpInterval, byte controllerNodeId) : CommandClass
{
    /// <summary>Seconds.</summary>
    public uint WakeUpInterval => wakeUpInterval;

    /// <summary>Node to notify.</summary>
    public byte ControllerNodeId => controllerNodeId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.WakeUp;

    /// <inheritdoc/>
    public override byte Command => WakeUpCc.IntervalSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.UInt24(wakeUpInterval).Byte(controllerNodeId != 0 ? controllerNodeId : (byte)context.OwnNodeId);

    internal static WakeUpIntervalSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new WakeUpIntervalSet(r.ReadUInt24(), r.ReadByte());
    }
}

/// <summary>Asks for the wake-up interval.</summary>
public sealed class WakeUpIntervalGet : CcGet<WakeUpIntervalReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.WakeUp;

    /// <inheritdoc/>
    public override byte Command => WakeUpCc.IntervalGet;
}

/// <summary>The wake-up interval.</summary>
/// <param name="wakeUpInterval">Seconds.</param>
/// <param name="controllerNodeId">Node it notifies.</param>
public sealed class WakeUpIntervalReport(uint wakeUpInterval, byte controllerNodeId) : CommandClass
{
    /// <summary>Seconds.</summary>
    public uint WakeUpInterval => wakeUpInterval;

    /// <summary>Node it notifies.</summary>
    public byte ControllerNodeId => controllerNodeId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.WakeUp;

    /// <inheritdoc/>
    public override byte Command => WakeUpCc.IntervalReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.UInt24(wakeUpInterval).Byte(controllerNodeId);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("wakeUpInterval"), (int)wakeUpInterval, IntervalMetadata);
        yield return new ValueUpdate(Value("controllerNodeId"), (int)controllerNodeId, ValueMetadata.ReadOnlyNumber("Node ID of the controller"));
    }

    /// <summary>
    /// The values, with the range and default of a stored Wake Up Interval Capabilities Report as metadata of the interval
    /// (zwave-js stores them there).
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        ArgumentNullException.ThrowIfNull(storedValue);
        foreach (var update in GetValues())
        {
            yield return update.Id.Property == "wakeUpInterval" && storedValue(Value("maxWakeUpInterval")) is { } max
                ? update with
                {
                    Metadata = IntervalMetadata with
                    {
                        Max = Cch.ToNumber(max),
                        Default = storedValue(Value("defaultWakeUpInterval")),
                        States = new Dictionary<long, string> { [0] = "Disabled" },
                    },
                }
                : update;
        }
    }

    private static ValueMetadata IntervalMetadata { get; } = ValueMetadata.Number("Wake Up interval", 0, 0xFFFFFF, "seconds");

    internal static WakeUpIntervalReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new WakeUpIntervalReport(r.ReadUInt24(), r.ReadByte());
    }
}

/// <summary>The node woke up and listens for a while.</summary>
public sealed class WakeUpNotification : CommandClass
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.WakeUp;

    /// <inheritdoc/>
    public override byte Command => WakeUpCc.Notification;
}

/// <summary>Tells the node it may go back to sleep.</summary>
public sealed class WakeUpNoMoreInformation : CommandClass
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.WakeUp;

    /// <inheritdoc/>
    public override byte Command => WakeUpCc.NoMoreInformation;
}

/// <summary>Asks for the allowed wake-up intervals (version 2).</summary>
public sealed class WakeUpIntervalCapabilitiesGet : CcGet<WakeUpIntervalCapabilitiesReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.WakeUp;

    /// <inheritdoc/>
    public override byte Command => WakeUpCc.IntervalCapabilitiesGet;
}

/// <summary>The allowed wake-up intervals.</summary>
/// <param name="minimum">Minimum seconds.</param>
/// <param name="maximum">Maximum seconds.</param>
/// <param name="default">Default seconds.</param>
/// <param name="steps">Step in seconds.</param>
/// <param name="wakeUpOnDemandSupported">Version 3: supports Wake Up on demand.</param>
public sealed class WakeUpIntervalCapabilitiesReport(uint minimum, uint maximum, uint @default, uint steps, bool wakeUpOnDemandSupported = false) : CommandClass
{
    /// <summary>Minimum seconds.</summary>
    public uint MinimumInterval => minimum;

    /// <summary>Maximum seconds.</summary>
    public uint MaximumInterval => maximum;

    /// <summary>Default seconds.</summary>
    public uint DefaultInterval => @default;

    /// <summary>Step in seconds.</summary>
    public uint IntervalSteps => steps;

    /// <summary>Supports Wake Up on demand.</summary>
    public bool WakeUpOnDemandSupported => wakeUpOnDemandSupported;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.WakeUp;

    /// <inheritdoc/>
    public override byte Command => WakeUpCc.IntervalCapabilitiesReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.UInt24(minimum).UInt24(maximum).UInt24(@default).UInt24(steps).Byte(wakeUpOnDemandSupported ? (byte)1 : (byte)0);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("minWakeUpInterval"), (int)minimum, ValueMetadata.ReadOnlyNumber("Minimum Wake Up interval", unit: "seconds"));
        yield return new ValueUpdate(Value("maxWakeUpInterval"), (int)maximum, ValueMetadata.ReadOnlyNumber("Maximum Wake Up interval", unit: "seconds"));
        yield return new ValueUpdate(Value("defaultWakeUpInterval"), (int)@default, ValueMetadata.ReadOnlyNumber("Default Wake Up interval", unit: "seconds"));
        yield return new ValueUpdate(Value("wakeUpIntervalSteps"), (int)steps, ValueMetadata.ReadOnlyNumber("Wake Up interval steps", unit: "seconds"));
        yield return new ValueUpdate(Value("wakeUpOnDemandSupported"), wakeUpOnDemandSupported, ValueMetadata.ReadOnlyBoolean("Wake Up on demand supported"));
    }

    internal static WakeUpIntervalCapabilitiesReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var min = r.ReadUInt24();
        var max = r.ReadUInt24();
        var def = r.ReadUInt24();
        var steps = r.ReadUInt24();
        var onDemand = r.TryReadByte() is { } b && (b & 1) != 0;
        return new WakeUpIntervalCapabilitiesReport(min, max, def, steps, onDemand);
    }
}
