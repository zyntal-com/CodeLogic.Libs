using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/DoorLockCC.ts (implemented version 4).

/// <summary>Lock modes.</summary>
public enum DoorLockMode : byte
{
    /// <summary>Unsecured.</summary>
    Unsecured = 0x00,
    /// <summary>Unsecured with timeout.</summary>
    UnsecuredWithTimeout = 0x01,
    /// <summary>Inside handles unsecured.</summary>
    InsideUnsecured = 0x10,
    /// <summary>Inside handles unsecured with timeout.</summary>
    InsideUnsecuredWithTimeout = 0x11,
    /// <summary>Outside handles unsecured.</summary>
    OutsideUnsecured = 0x20,
    /// <summary>Outside handles unsecured with timeout.</summary>
    OutsideUnsecuredWithTimeout = 0x21,
    /// <summary>Unknown (reports only).</summary>
    Unknown = 0xFE,
    /// <summary>Secured.</summary>
    Secured = 0xFF,
}

/// <summary>Lock operation types.</summary>
public enum DoorLockOperationType : byte
{
    /// <summary>Constant operation.</summary>
    Constant = 0x01,
    /// <summary>Timed operation.</summary>
    Timed = 0x02,
}

/// <summary>Door Lock CC (0x62): lock mode, configuration and capabilities of door locks.</summary>
public static class DoorLockCc
{
    /// <summary>Operation Set.</summary>
    public const byte OperationSet = 0x01;
    /// <summary>Operation Get.</summary>
    public const byte OperationGet = 0x02;
    /// <summary>Operation Report.</summary>
    public const byte OperationReport = 0x03;
    /// <summary>Configuration Set.</summary>
    public const byte ConfigurationSet = 0x04;
    /// <summary>Configuration Get.</summary>
    public const byte ConfigurationGet = 0x05;
    /// <summary>Configuration Report.</summary>
    public const byte ConfigurationReport = 0x06;
    /// <summary>Capabilities Get (version 4).</summary>
    public const byte CapabilitiesGet = 0x07;
    /// <summary>Capabilities Report (version 4).</summary>
    public const byte CapabilitiesReport = 0x08;

    /// <summary>A value ID of this CC.</summary>
    public static ValueId Value(string property, byte endpoint = 0) => new(CommandClasses.DoorLock, endpoint, property);

    /// <summary>"targetMode".</summary>
    public static ValueId TargetMode(byte endpoint = 0) => Value("targetMode", endpoint);
    /// <summary>"currentMode".</summary>
    public static ValueId CurrentMode(byte endpoint = 0) => Value("currentMode", endpoint);
    /// <summary>"duration".</summary>
    public static ValueId DurationValue(byte endpoint = 0) => Value("duration", endpoint);
    /// <summary>"doorSupported" (internal).</summary>
    public static ValueId DoorSupported(byte endpoint = 0) => Value("doorSupported", endpoint);
    /// <summary>"boltSupported" (internal).</summary>
    public static ValueId BoltSupported(byte endpoint = 0) => Value("boltSupported", endpoint);
    /// <summary>"latchSupported" (internal).</summary>
    public static ValueId LatchSupported(byte endpoint = 0) => Value("latchSupported", endpoint);
    /// <summary>
    /// "supportedDoorLockModes" (internal, int[] of <see cref="DoorLockMode"/>, version 4). zwave-js keeps these only in the
    /// metadata; they are stored here so that later reports offer the same states.
    /// </summary>
    public static ValueId SupportedDoorLockModes(byte endpoint = 0) => Value("supportedDoorLockModes", endpoint);
    /// <summary>"supportedOperationTypes" (internal, int[] of <see cref="DoorLockOperationType"/>, version 4).</summary>
    public static ValueId SupportedOperationTypes(byte endpoint = 0) => Value("supportedOperationTypes", endpoint);
    /// <summary>"doorStatus".</summary>
    public static ValueId DoorStatus(byte endpoint = 0) => Value("doorStatus", endpoint);
    /// <summary>"boltStatus".</summary>
    public static ValueId BoltStatus(byte endpoint = 0) => Value("boltStatus", endpoint);
    /// <summary>"latchStatus".</summary>
    public static ValueId LatchStatus(byte endpoint = 0) => Value("latchStatus", endpoint);

    /// <summary>The writeable configuration properties, which are all sent together in one Configuration Set.</summary>
    public static IReadOnlyList<string> ConfigurationSetParameters { get; } =
    [
        "operationType", "outsideHandlesCanOpenDoorConfiguration", "insideHandlesCanOpenDoorConfiguration", "lockTimeoutConfiguration",
        "autoRelockTime", "holdAndReleaseTime", "twistAssist", "blockToBlock",
    ];

    // 253 minutes and 59 seconds: the largest value the minutes and seconds fields can carry.
    private const int MaxLockTimeout = 253 * 60 + 59;

    /// <summary>States of a set of lock modes (all modes when null).</summary>
    public static IReadOnlyDictionary<long, string> ModeStates(IEnumerable<DoorLockMode>? modes = null) =>
        (modes ?? Enum.GetValues<DoorLockMode>()).Distinct().ToDictionary(m => (long)m, m => Enum.IsDefined(m) ? m.ToString() : $"unknown ({(byte)m})");

    /// <summary>States of a set of operation types (all when null).</summary>
    public static IReadOnlyDictionary<long, string> OperationTypeStates(IEnumerable<DoorLockOperationType>? types = null) =>
        (types ?? Enum.GetValues<DoorLockOperationType>()).Distinct().ToDictionary(t => (long)t, t => Enum.IsDefined(t) ? t.ToString() : $"unknown ({(byte)t})");

    /// <summary>Metadata of the values of this CC by property (internal values have none).</summary>
    public static IReadOnlyDictionary<string, ValueMetadata> Metadata { get; } = new Dictionary<string, ValueMetadata>
    {
        ["targetMode"] = ValueMetadata.Number("Target lock mode", 0, 255) with { States = ModeStates() },
        ["currentMode"] = ValueMetadata.ReadOnlyNumber("Current lock mode", 0, 255) with { States = ModeStates() },
        ["duration"] = new() { Kind = ValueKind.Duration, Label = "Remaining duration until target lock mode" },
        ["outsideHandlesCanOpenDoorConfiguration"] = new() { Writeable = true, Label = "Which outside handles can open the door (configuration)" },
        ["outsideHandlesCanOpenDoor"] = new() { Label = "Which outside handles can open the door (actual status)" },
        ["insideHandlesCanOpenDoorConfiguration"] = new() { Writeable = true, Label = "Which inside handles can open the door (configuration)" },
        ["insideHandlesCanOpenDoor"] = new() { Label = "Which inside handles can open the door (actual status)" },
        ["operationType"] = ValueMetadata.Number("Lock operation type", 0, 255) with { States = OperationTypeStates() },
        ["lockTimeoutConfiguration"] = ValueMetadata.Number("Duration of timed mode in seconds", 0, 65535),
        ["lockTimeout"] = ValueMetadata.ReadOnlyNumber("Seconds until lock mode times out", 0, 65535),
        ["autoRelockTime"] = ValueMetadata.Number("Duration in seconds until lock returns to secure state", 0, 65535),
        ["holdAndReleaseTime"] = ValueMetadata.Number("Duration in seconds the latch stays retracted", 0, 65535),
        ["twistAssist"] = ValueMetadata.Boolean("Twist Assist enabled"),
        ["blockToBlock"] = ValueMetadata.Boolean("Block-to-block functionality enabled"),
        ["latchStatus"] = new() { Label = "Current status of the latch" },
        ["boltStatus"] = new() { Label = "Current status of the bolt" },
        ["doorStatus"] = new() { Label = "Current status of the door" },
    };

    /// <summary>
    /// Builds the Configuration Set for changing one configuration property (zwave-js SET_VALUE): the other parameters are
    /// read from the stored values with <paramref name="getStoredValue"/>; missing handle configurations default to "all handles".
    /// </summary>
    /// <param name="id">One of <see cref="ConfigurationSetParameters"/>.</param>
    /// <param name="value">The new value.</param>
    /// <param name="getStoredValue">Reads a stored value of the node.</param>
    public static DoorLockConfigurationSet CreateConfigurationSet(ValueId id, object? value, Func<ValueId, object?> getStoredValue)
    {
        if (!ConfigurationSetParameters.Contains(id.Property)) throw new ArgumentException($"{id.Property} is not a Door Lock configuration parameter.");
        object? Get(string property) => property == id.Property ? value : getStoredValue(Value(property, id.Endpoint));

        static bool[]? Handles(object? v) => v switch
        {
            null => null,
            IEnumerable<bool> b when b.Count() == 4 => [.. b],
            _ => throw new ArgumentException("Door handle configurations must be 4 booleans."),
        };
        static int? Num(object? v, string name, int max) => v is null ? null : Sg1.InRange(Cch.ToNumber(v), name, 0, max);
        static bool? Bool(object? v) => v is null ? null : Cch.ToBool(v);

        bool[] allTrue = [true, true, true, true];
        var operationType = Get("operationType") is { } type ? Sg1.ToEnum<DoorLockOperationType>(type, "door lock operation type") : 0;
        return new DoorLockConfigurationSet(
            operationType,
            Handles(Get("outsideHandlesCanOpenDoorConfiguration")) is { Length: > 0 } o ? o : allTrue,
            Handles(Get("insideHandlesCanOpenDoorConfiguration")) is { Length: > 0 } i ? i : allTrue,
            Num(Get("lockTimeoutConfiguration"), "lockTimeoutConfiguration", MaxLockTimeout),
            Num(Get("autoRelockTime"), "autoRelockTime", ushort.MaxValue),
            Num(Get("holdAndReleaseTime"), "holdAndReleaseTime", ushort.MaxValue),
            Bool(Get("twistAssist")),
            Bool(Get("blockToBlock")));
    }

    // zwave-js fills in unknown parameters (operation type 0, every handle enabled). That is a setting nobody asked for on
    // a lock, so here the configuration must have been read once. A lock that never reported one can still be set by
    // starting with the operation type.
    private static DoorLockConfigurationSet SetConfiguration(ValueId id, object? value, Func<ValueId, object?> storedValue)
    {
        bool Unknown(string property) => id.Property != property && storedValue(Value(property, id.Endpoint)) is null;
        if (Unknown("operationType")
            || (storedValue(Value("operationType", id.Endpoint)) is not null
                && (Unknown("outsideHandlesCanOpenDoorConfiguration") || Unknown("insideHandlesCanOpenDoorConfiguration"))))
            throw new ArgumentException($"{id.Property} cannot be changed before the lock configuration is known; poll it first.");
        return CreateConfigurationSet(id, value, storedValue);
    }

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.DoorLock, 4, new Dictionary<byte, CcParser>
    {
        [OperationSet] = DoorLockOperationSet.Parse,
        [OperationGet] = (_, _) => new DoorLockOperationGet(),
        [OperationReport] = DoorLockOperationReport.Parse,
        [ConfigurationSet] = DoorLockConfigurationSet.Parse,
        [ConfigurationGet] = (_, _) => new DoorLockConfigurationGet(),
        [ConfigurationReport] = DoorLockConfigurationReport.Parse,
        [CapabilitiesGet] = (_, _) => new DoorLockCapabilitiesGet(),
        [CapabilitiesReport] = DoorLockCapabilitiesReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = (id, value, options) => id.Property == "targetMode" ? new DoorLockOperationSet(Sg1.ToEnum<DoorLockMode>(value, "door lock mode"))
            : ConfigurationSetParameters.Contains(id.Property) ? SetConfiguration(id, value, Sg1.Stored(options))
            : null,
        PollValue = id => id.Property switch
        {
            "currentMode" or "targetMode" or "duration" or "outsideHandlesCanOpenDoor" or "insideHandlesCanOpenDoor" or "latchStatus"
                or "boltStatus" or "doorStatus" or "lockTimeout" => new DoorLockOperationGet(),
            "operationType" or "outsideHandlesCanOpenDoorConfiguration" or "insideHandlesCanOpenDoorConfiguration" or "lockTimeoutConfiguration"
                or "autoRelockTime" or "holdAndReleaseTime" or "twistAssist" or "blockToBlock" => new DoorLockConfigurationGet(),
            _ => null,
        },
        CurrentValueFor = id => id.Property == "targetMode" ? CurrentMode(id.Endpoint) : null,
    };

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            var ep = ctx.EndpointIndex;
            var hadCriticalTimeout = false;
            bool doorSupported = true, boltSupported = true, latchSupported = true;
            ctx.SetMetadata(TargetMode(ep), Metadata["targetMode"]);

            if (ctx.Version >= 4)
            {
                ctx.Log("requesting lock capabilities...");
                var caps = await ctx.GetAsync(new DoorLockCapabilitiesGet(), ct).ConfigureAwait(false);
                if (caps.IsSuccess)
                {
                    var c = caps.Value!;
                    ctx.Log($"received lock capabilities: operation types {string.Join(", ", c.SupportedOperationTypes)}; "
                        + $"modes {string.Join(", ", c.SupportedDoorLockModes)}; door {c.DoorSupported}, bolt {c.BoltSupported}, latch {c.LatchSupported}, "
                        + $"auto-relock {c.AutoRelockSupported}, hold-and-release {c.HoldAndReleaseSupported}, twist assist {c.TwistAssistSupported}, "
                        + $"block to block {c.BlockToBlockSupported}");
                    doorSupported = c.DoorSupported;
                    boltSupported = c.BoltSupported;
                    latchSupported = c.LatchSupported;

                    // Only offer the supported modes and operation types.
                    ctx.SetMetadata(TargetMode(ep), Metadata["targetMode"] with { States = ModeStates(c.SupportedDoorLockModes) });
                    ctx.SetMetadata(Value("operationType", ep), Metadata["operationType"] with { States = OperationTypeStates(c.SupportedOperationTypes) });

                    // zwave-js auto-creates these configuration values when the feature is supported.
                    if (c.AutoRelockSupported) ctx.SetMetadata(Value("autoRelockTime", ep), Metadata["autoRelockTime"]);
                    if (c.HoldAndReleaseSupported) ctx.SetMetadata(Value("holdAndReleaseTime", ep), Metadata["holdAndReleaseTime"]);
                    if (c.TwistAssistSupported) ctx.SetMetadata(Value("twistAssist", ep), Metadata["twistAssist"]);
                    if (c.BlockToBlockSupported) ctx.SetMetadata(Value("blockToBlock", ep), Metadata["blockToBlock"]);
                }
                else
                {
                    hadCriticalTimeout = true;
                }
            }

            if (!hadCriticalTimeout)
            {
                if (doorSupported) ctx.SetMetadata(DoorStatus(ep), Metadata["doorStatus"]);
                ctx.SetValue(DoorSupported(ep), doorSupported);
                if (latchSupported) ctx.SetMetadata(LatchStatus(ep), Metadata["latchStatus"]);
                ctx.SetValue(LatchSupported(ep), latchSupported);
                if (boltSupported) ctx.SetMetadata(BoltStatus(ep), Metadata["boltStatus"]);
                ctx.SetValue(BoltSupported(ep), boltSupported);
            }

            await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
            // zwave-js leaves the interview incomplete (to be retried later) when the capabilities did not arrive, but does
            // not fail it; the interview context has no "incomplete" state, so this only logs.
            if (hadCriticalTimeout) ctx.Log("the lock did not report its capabilities, the interview is incomplete");
            return Result.Success();
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("requesting lock configuration...");
            var config = await ctx.GetAsync(new DoorLockConfigurationGet(), ct).ConfigureAwait(false);
            if (config.IsSuccess)
            {
                var c = config.Value!;
                ctx.Log($"received lock configuration: operation type {c.OperationType}"
                    + (c.OperationType == DoorLockOperationType.Timed ? $", lock timeout {c.LockTimeoutConfiguration} seconds" : ""));
            }

            ctx.Log("requesting current lock status...");
            var status = await ctx.GetAsync(new DoorLockOperationGet(), ct).ConfigureAwait(false);
            if (status.IsSuccess)
            {
                var s = status.Value!;
                ctx.Log($"received lock status: current mode {s.CurrentMode}"
                    + (s.TargetMode is { } t ? $", target mode {t}, remaining duration {s.Duration?.ToString() ?? "undefined"}" : "")
                    + (s.LockTimeout is { } lt ? $", lock timeout {lt} seconds" : "")
                    + $", door {s.DoorStatus}, bolt {s.BoltStatus}, latch {s.LatchStatus}");
            }
            return Result.Success();
        }
    }
}

/// <summary>Encodes and decodes the handle bitmask (inside handles in the low nibble, outside in the high one).</summary>
internal static class DoorHandles
{
    public static bool[] Outside(byte b) => [(b & 0x10) != 0, (b & 0x20) != 0, (b & 0x40) != 0, (b & 0x80) != 0];

    public static bool[] Inside(byte b) => [(b & 0x01) != 0, (b & 0x02) != 0, (b & 0x04) != 0, (b & 0x08) != 0];

    public static byte Encode(IReadOnlyList<bool> inside, IReadOnlyList<bool> outside)
    {
        var v = 0;
        var i = 0;
        foreach (var h in inside.Concat(outside))
        {
            if (h) v |= 1 << i;
            i++;
        }
        return (byte)v;
    }

    /// <summary>Seconds from minutes and seconds bytes, or null when invalid.</summary>
    public static int? Timeout(byte minutes, byte seconds, byte maxMinutes) =>
        minutes <= maxMinutes && seconds <= 59 ? seconds + minutes * 60 : null;
}

/// <summary>Sets the lock mode.</summary>
public sealed class DoorLockOperationSet : CommandClass
{
    /// <summary>Creates the command.</summary>
    /// <param name="mode">The target mode (not <see cref="DoorLockMode.Unknown"/>).</param>
    public DoorLockOperationSet(DoorLockMode mode)
    {
        if (mode == DoorLockMode.Unknown) throw new ArgumentException("Unknown is not a valid door lock target state!", nameof(mode));
        Mode = mode;
    }

    /// <summary>The target mode.</summary>
    public DoorLockMode Mode { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.DoorLock;

    /// <inheritdoc/>
    public override byte Command => DoorLockCc.OperationSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)Mode);

    internal static DoorLockOperationSet Parse(CcFrame frame, CcContext context) => new((DoorLockMode)frame.Reader().ReadByte());
}

/// <summary>Asks for the lock status.</summary>
public sealed class DoorLockOperationGet : CcGet<DoorLockOperationReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.DoorLock;

    /// <inheritdoc/>
    public override byte Command => DoorLockCc.OperationGet;
}

/// <summary>The lock status.</summary>
/// <param name="currentMode">Current mode.</param>
/// <param name="outsideHandlesCanOpenDoor">Which of the 4 outside handles can open the door.</param>
/// <param name="insideHandlesCanOpenDoor">Which of the 4 inside handles can open the door.</param>
/// <param name="doorStatus">"open" or "closed".</param>
/// <param name="boltStatus">"locked" or "unlocked".</param>
/// <param name="latchStatus">"open" or "closed".</param>
/// <param name="lockTimeout">Seconds until the mode times out (null: none).</param>
/// <param name="targetMode">Target mode (version 3).</param>
/// <param name="duration">Remaining duration (version 3).</param>
public sealed class DoorLockOperationReport(DoorLockMode currentMode, IReadOnlyList<bool> outsideHandlesCanOpenDoor, IReadOnlyList<bool> insideHandlesCanOpenDoor,
    string? doorStatus = null, string? boltStatus = null, string? latchStatus = null, int? lockTimeout = null, DoorLockMode? targetMode = null,
    Duration? duration = null) : CommandClass
{
    /// <summary>Current mode.</summary>
    public DoorLockMode CurrentMode => currentMode;

    /// <summary>Which outside handles can open the door.</summary>
    public IReadOnlyList<bool> OutsideHandlesCanOpenDoor => outsideHandlesCanOpenDoor;

    /// <summary>Which inside handles can open the door.</summary>
    public IReadOnlyList<bool> InsideHandlesCanOpenDoor => insideHandlesCanOpenDoor;

    /// <summary>"open" or "closed".</summary>
    public string? DoorStatus => doorStatus;

    /// <summary>"locked" or "unlocked".</summary>
    public string? BoltStatus => boltStatus;

    /// <summary>"open" or "closed".</summary>
    public string? LatchStatus => latchStatus;

    /// <summary>Seconds until the mode times out.</summary>
    public int? LockTimeout => lockTimeout;

    /// <summary>Target mode.</summary>
    public DoorLockMode? TargetMode => targetMode;

    /// <summary>Remaining duration.</summary>
    public Duration? Duration => duration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.DoorLock;

    /// <inheritdoc/>
    public override byte Command => DoorLockCc.OperationReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var condition = (doorStatus == "closed" ? 0b1 : 0) | (boltStatus == "unlocked" ? 0b10 : 0) | (latchStatus == "closed" ? 0b100 : 0);
        writer.Byte((byte)currentMode).Byte(DoorHandles.Encode(insideHandlesCanOpenDoor, outsideHandlesCanOpenDoor)).Byte((byte)condition);
        if (lockTimeout is { } t) writer.Byte((byte)(t / 60)).Byte((byte)(t % 60));
        else writer.Byte(0xFE).Byte(0xFE);
        if (targetMode is { } m) writer.Byte((byte)m).Byte(Sg1.EncodeReport(duration));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Without stored values the door, bolt and latch status are always returned (without metadata; the interview creates
    /// the metadata of supported ones). See <see cref="GetValues(Func{ValueId, object?})"/>.
    /// </remarks>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        var m = DoorLockCc.Metadata;
        yield return new ValueUpdate(Value("currentMode"), (int)currentMode, m["currentMode"]);
        if (targetMode is { } t) yield return new ValueUpdate(Value("targetMode"), (int)t, m["targetMode"]);
        if (duration is { } d) yield return new ValueUpdate(Value("duration"), d, m["duration"]);
        yield return new ValueUpdate(Value("outsideHandlesCanOpenDoor"), outsideHandlesCanOpenDoor, m["outsideHandlesCanOpenDoor"]);
        yield return new ValueUpdate(Value("insideHandlesCanOpenDoor"), insideHandlesCanOpenDoor, m["insideHandlesCanOpenDoor"]);
        if (lockTimeout is { } lt) yield return new ValueUpdate(Value("lockTimeout"), lt, m["lockTimeout"]);
        if (doorStatus is not null) yield return new ValueUpdate(Value("doorStatus"), doorStatus);
        if (boltStatus is not null) yield return new ValueUpdate(Value("boltStatus"), boltStatus);
        if (latchStatus is not null) yield return new ValueUpdate(Value("latchStatus"), latchStatus);
    }

    /// <summary>
    /// The values as zwave-js <c>persistValues</c> stores them: door, bolt and latch status only when the lock supports
    /// them, and the target mode with the states the lock supports.
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        foreach (var update in GetValues())
        {
            switch (update.Id.Property)
            {
                case "doorStatus" or "boltStatus" or "latchStatus":
                    if (storedValue(Value(update.Id.Property.Replace("Status", "Supported", StringComparison.Ordinal))) is true)
                        yield return update with { Metadata = DoorLockCc.Metadata[update.Id.Property] };
                    break;
                case "targetMode" when Sg1.Enums<DoorLockMode>(storedValue(Value("supportedDoorLockModes"))) is { } modes:
                    yield return update with { Metadata = update.Metadata! with { States = DoorLockCc.ModeStates(modes) } };
                    break;
                default:
                    yield return update;
                    break;
            }
        }
    }

    internal static DoorLockOperationReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var mode = (DoorLockMode)r.ReadByte();
        var handles = r.ReadByte();
        var condition = r.ReadByte();
        var timeout = DoorHandles.Timeout(r.ReadByte(), r.ReadByte(), 253);
        DoorLockMode? target = null;
        Duration? duration = null;
        if (r.Remaining >= 2)
        {
            target = (DoorLockMode)r.ReadByte();
            duration = global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseReport(r.ReadByte());
        }
        return new DoorLockOperationReport(mode, DoorHandles.Outside(handles), DoorHandles.Inside(handles),
            (condition & 0b1) != 0 ? "closed" : "open",
            (condition & 0b10) != 0 ? "unlocked" : "locked",
            (condition & 0b100) != 0 ? "closed" : "open",
            timeout, target, duration);
    }
}

/// <summary>Asks for the lock configuration.</summary>
public sealed class DoorLockConfigurationGet : CcGet<DoorLockConfigurationReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.DoorLock;

    /// <inheritdoc/>
    public override byte Command => DoorLockCc.ConfigurationGet;
}

/// <summary>Shared fields of Configuration Set and Report.</summary>
/// <param name="operationType">Constant or timed.</param>
/// <param name="outsideHandlesCanOpenDoorConfiguration">Which of the 4 outside handles can open the door.</param>
/// <param name="insideHandlesCanOpenDoorConfiguration">Which of the 4 inside handles can open the door.</param>
/// <param name="lockTimeoutConfiguration">Timed mode duration in seconds.</param>
/// <param name="autoRelockTime">Auto-relock time in seconds (version 4).</param>
/// <param name="holdAndReleaseTime">Hold-and-release time in seconds (version 4).</param>
/// <param name="twistAssist">Twist assist (version 4).</param>
/// <param name="blockToBlock">Block-to-block (version 4).</param>
public abstract class DoorLockConfigurationBase(DoorLockOperationType operationType, IReadOnlyList<bool> outsideHandlesCanOpenDoorConfiguration,
    IReadOnlyList<bool> insideHandlesCanOpenDoorConfiguration, int? lockTimeoutConfiguration, int? autoRelockTime, int? holdAndReleaseTime,
    bool? twistAssist, bool? blockToBlock) : CommandClass
{
    /// <summary>Constant or timed.</summary>
    public DoorLockOperationType OperationType => operationType;

    /// <summary>Which outside handles can open the door.</summary>
    public IReadOnlyList<bool> OutsideHandlesCanOpenDoorConfiguration => outsideHandlesCanOpenDoorConfiguration;

    /// <summary>Which inside handles can open the door.</summary>
    public IReadOnlyList<bool> InsideHandlesCanOpenDoorConfiguration => insideHandlesCanOpenDoorConfiguration;

    /// <summary>Timed mode duration in seconds.</summary>
    public int? LockTimeoutConfiguration => lockTimeoutConfiguration;

    /// <summary>Auto-relock time in seconds.</summary>
    public int? AutoRelockTime => autoRelockTime;

    /// <summary>Hold-and-release time in seconds.</summary>
    public int? HoldAndReleaseTime => holdAndReleaseTime;

    /// <summary>Twist assist.</summary>
    public bool? TwistAssist => twistAssist;

    /// <summary>Block-to-block.</summary>
    public bool? BlockToBlock => blockToBlock;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.DoorLock;

    /// <summary>The flags byte.</summary>
    protected byte Flags => (byte)((twistAssist == true ? 0b1 : 0) | (blockToBlock == true ? 0b10 : 0));

    /// <summary>The handles byte.</summary>
    protected byte Handles => DoorHandles.Encode(insideHandlesCanOpenDoorConfiguration, outsideHandlesCanOpenDoorConfiguration);

    internal readonly record struct Fields(DoorLockOperationType OperationType, bool[] Outside, bool[] Inside, int? LockTimeout, int? AutoRelock,
        int? HoldAndRelease, bool? TwistAssist, bool? BlockToBlock);

    internal static Fields ParseFields(CcFrame frame)
    {
        var r = frame.Reader();
        var type = (DoorLockOperationType)r.ReadByte();
        var handles = r.ReadByte();
        var minutes = r.ReadByte();
        var seconds = r.ReadByte();
        var timeout = type == DoorLockOperationType.Timed ? DoorHandles.Timeout(minutes, seconds, 0xFD) : null;
        if (r.Remaining >= 5)
        {
            var autoRelock = r.ReadUInt16();
            var holdAndRelease = r.ReadUInt16();
            var flags = r.ReadByte();
            return new Fields(type, DoorHandles.Outside(handles), DoorHandles.Inside(handles), timeout, autoRelock, holdAndRelease,
                (flags & 0b1) != 0, (flags & 0b10) != 0);
        }
        return new Fields(type, DoorHandles.Outside(handles), DoorHandles.Inside(handles), timeout, null, null, null, null);
    }
}

/// <summary>The lock configuration.</summary>
/// <param name="operationType">Constant or timed.</param>
/// <param name="outsideHandlesCanOpenDoorConfiguration">Which of the 4 outside handles can open the door.</param>
/// <param name="insideHandlesCanOpenDoorConfiguration">Which of the 4 inside handles can open the door.</param>
/// <param name="lockTimeoutConfiguration">Timed mode duration in seconds.</param>
/// <param name="autoRelockTime">Auto-relock time in seconds (version 4).</param>
/// <param name="holdAndReleaseTime">Hold-and-release time in seconds (version 4).</param>
/// <param name="twistAssist">Twist assist (version 4).</param>
/// <param name="blockToBlock">Block-to-block (version 4).</param>
public sealed class DoorLockConfigurationReport(DoorLockOperationType operationType, IReadOnlyList<bool> outsideHandlesCanOpenDoorConfiguration,
    IReadOnlyList<bool> insideHandlesCanOpenDoorConfiguration, int? lockTimeoutConfiguration = null, int? autoRelockTime = null,
    int? holdAndReleaseTime = null, bool? twistAssist = null, bool? blockToBlock = null)
    : DoorLockConfigurationBase(operationType, outsideHandlesCanOpenDoorConfiguration, insideHandlesCanOpenDoorConfiguration, lockTimeoutConfiguration,
        autoRelockTime, holdAndReleaseTime, twistAssist, blockToBlock)
{
    /// <inheritdoc/>
    public override byte Command => DoorLockCc.ConfigurationReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)OperationType).Byte(Handles);
        if (OperationType == DoorLockOperationType.Timed && LockTimeoutConfiguration is { } t) writer.Byte((byte)(t / 60)).Byte((byte)(t % 60));
        else writer.Byte(0xFE).Byte(0xFE);
        if (AutoRelockTime is not null || HoldAndReleaseTime is not null || TwistAssist is not null || BlockToBlock is not null)
            writer.UInt16((ushort)(AutoRelockTime ?? 0)).UInt16((ushort)(HoldAndReleaseTime ?? 0)).Byte(Flags);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Without stored values the version 4 settings are returned whenever the report carries them. See
    /// <see cref="GetValues(Func{ValueId, object?})"/>.
    /// </remarks>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        var m = DoorLockCc.Metadata;
        yield return new ValueUpdate(Value("operationType"), (int)OperationType, m["operationType"]);
        yield return new ValueUpdate(Value("outsideHandlesCanOpenDoorConfiguration"), OutsideHandlesCanOpenDoorConfiguration, m["outsideHandlesCanOpenDoorConfiguration"]);
        yield return new ValueUpdate(Value("insideHandlesCanOpenDoorConfiguration"), InsideHandlesCanOpenDoorConfiguration, m["insideHandlesCanOpenDoorConfiguration"]);
        if (LockTimeoutConfiguration is { } t) yield return new ValueUpdate(Value("lockTimeoutConfiguration"), t, m["lockTimeoutConfiguration"]);
        if (AutoRelockTime is { } a) yield return new ValueUpdate(Value("autoRelockTime"), a, m["autoRelockTime"]);
        if (HoldAndReleaseTime is { } h) yield return new ValueUpdate(Value("holdAndReleaseTime"), h, m["holdAndReleaseTime"]);
        if (TwistAssist is { } tw) yield return new ValueUpdate(Value("twistAssist"), tw, m["twistAssist"]);
        if (BlockToBlock is { } b) yield return new ValueUpdate(Value("blockToBlock"), b, m["blockToBlock"]);
    }

    /// <summary>
    /// The values as zwave-js <c>persistValues</c> stores them: the version 4 settings only when the lock supports the
    /// feature, and the operation type with the states the lock supports.
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        foreach (var update in GetValues())
        {
            var feature = update.Id.Property switch
            {
                "autoRelockTime" => "autoRelockSupported",
                "holdAndReleaseTime" => "holdAndReleaseSupported",
                "twistAssist" => "twistAssistSupported",
                "blockToBlock" => "blockToBlockSupported",
                _ => null,
            };
            if (feature is not null && storedValue(Value(feature)) is not true) continue;
            yield return update.Id.Property == "operationType" && Sg1.Enums<DoorLockOperationType>(storedValue(Value("supportedOperationTypes"))) is { } types
                ? update with { Metadata = update.Metadata! with { States = DoorLockCc.OperationTypeStates(types) } }
                : update;
        }
    }

    internal static DoorLockConfigurationReport Parse(CcFrame frame, CcContext context)
    {
        var f = ParseFields(frame);
        return new DoorLockConfigurationReport(f.OperationType, f.Outside, f.Inside, f.LockTimeout, f.AutoRelock, f.HoldAndRelease, f.TwistAssist, f.BlockToBlock);
    }
}

/// <summary>Sets the lock configuration (always with the version 4 fields, as zwave-js does).</summary>
/// <param name="operationType">Constant or timed.</param>
/// <param name="outsideHandlesCanOpenDoorConfiguration">Which of the 4 outside handles can open the door.</param>
/// <param name="insideHandlesCanOpenDoorConfiguration">Which of the 4 inside handles can open the door.</param>
/// <param name="lockTimeoutConfiguration">Timed mode duration in seconds (required for timed operation).</param>
/// <param name="autoRelockTime">Auto-relock time in seconds.</param>
/// <param name="holdAndReleaseTime">Hold-and-release time in seconds.</param>
/// <param name="twistAssist">Twist assist.</param>
/// <param name="blockToBlock">Block-to-block.</param>
public sealed class DoorLockConfigurationSet(DoorLockOperationType operationType, IReadOnlyList<bool> outsideHandlesCanOpenDoorConfiguration,
    IReadOnlyList<bool> insideHandlesCanOpenDoorConfiguration, int? lockTimeoutConfiguration = null, int? autoRelockTime = null,
    int? holdAndReleaseTime = null, bool? twistAssist = null, bool? blockToBlock = null)
    : DoorLockConfigurationBase(operationType, outsideHandlesCanOpenDoorConfiguration, insideHandlesCanOpenDoorConfiguration, lockTimeoutConfiguration,
        autoRelockTime, holdAndReleaseTime, twistAssist, blockToBlock)
{
    /// <inheritdoc/>
    public override byte Command => DoorLockCc.ConfigurationSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)OperationType).Byte(Handles);
        if (OperationType == DoorLockOperationType.Constant) writer.Byte(0xFE).Byte(0xFE);
        else
        {
            var t = LockTimeoutConfiguration ?? 0;
            writer.Byte((byte)(t / 60)).Byte((byte)(t % 60));
        }
        writer.UInt16((ushort)(AutoRelockTime ?? 0)).UInt16((ushort)(HoldAndReleaseTime ?? 0)).Byte(Flags);
    }

    internal static DoorLockConfigurationSet Parse(CcFrame frame, CcContext context)
    {
        var f = ParseFields(frame);
        return new DoorLockConfigurationSet(f.OperationType, f.Outside, f.Inside, f.LockTimeout, f.AutoRelock, f.HoldAndRelease, f.TwistAssist, f.BlockToBlock);
    }
}

/// <summary>Asks for the lock capabilities (version 4).</summary>
public sealed class DoorLockCapabilitiesGet : CcGet<DoorLockCapabilitiesReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.DoorLock;

    /// <inheritdoc/>
    public override byte Command => DoorLockCc.CapabilitiesGet;
}

/// <summary>The lock capabilities (version 4).</summary>
public sealed class DoorLockCapabilitiesReport : CommandClass
{
    /// <summary>Supported operation types.</summary>
    public required IReadOnlyList<DoorLockOperationType> SupportedOperationTypes { get; init; }

    /// <summary>Supported lock modes.</summary>
    public required IReadOnlyList<DoorLockMode> SupportedDoorLockModes { get; init; }

    /// <summary>Which of the 4 outside handles exist.</summary>
    public required IReadOnlyList<bool> SupportedOutsideHandles { get; init; }

    /// <summary>Which of the 4 inside handles exist.</summary>
    public required IReadOnlyList<bool> SupportedInsideHandles { get; init; }

    /// <summary>Reports the door status.</summary>
    public bool DoorSupported { get; init; }

    /// <summary>Reports the bolt status.</summary>
    public bool BoltSupported { get; init; }

    /// <summary>Reports the latch status.</summary>
    public bool LatchSupported { get; init; }

    /// <summary>Supports block-to-block.</summary>
    public bool BlockToBlockSupported { get; init; }

    /// <summary>Supports twist assist.</summary>
    public bool TwistAssistSupported { get; init; }

    /// <summary>Supports hold-and-release.</summary>
    public bool HoldAndReleaseSupported { get; init; }

    /// <summary>Supports auto-relock.</summary>
    public bool AutoRelockSupported { get; init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.DoorLock;

    /// <inheritdoc/>
    public override byte Command => DoorLockCc.CapabilitiesReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var types = SupportedOperationTypes.Select(t => (int)t).ToList();
        var mask = BitMask.Encode(types, types.Count == 0 ? 0 : types.Max(), 0);
        writer.Byte((byte)(mask.Length & 0b11111)).Bytes(mask);
        writer.Byte((byte)SupportedDoorLockModes.Count);
        foreach (var m in SupportedDoorLockModes) writer.Byte((byte)m);
        writer.Byte(DoorHandles.Encode(SupportedInsideHandles, SupportedOutsideHandles))
            .Byte((byte)((DoorSupported ? 0b1 : 0) | (BoltSupported ? 0b10 : 0) | (LatchSupported ? 0b100 : 0)))
            .Byte((byte)((BlockToBlockSupported ? 0b1 : 0) | (TwistAssistSupported ? 0b10 : 0) | (HoldAndReleaseSupported ? 0b100 : 0)
                | (AutoRelockSupported ? 0b1000 : 0)));
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportedDoorLockModes"), Sg1.Ints(SupportedDoorLockModes));
        yield return new ValueUpdate(Value("supportedOperationTypes"), Sg1.Ints(SupportedOperationTypes));
        yield return new ValueUpdate(Value("supportedOutsideHandles"), SupportedOutsideHandles);
        yield return new ValueUpdate(Value("supportedInsideHandles"), SupportedInsideHandles);
        yield return new ValueUpdate(Value("autoRelockSupported"), AutoRelockSupported);
        yield return new ValueUpdate(Value("holdAndReleaseSupported"), HoldAndReleaseSupported);
        yield return new ValueUpdate(Value("twistAssistSupported"), TwistAssistSupported);
        yield return new ValueUpdate(Value("blockToBlockSupported"), BlockToBlockSupported);
    }

    internal static DoorLockCapabilitiesReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var maskLength = r.ReadByte() & 0b11111;
        var types = BitMask.Parse(r.ReadBytes(maskLength), 0).Select(t => (DoorLockOperationType)t).ToList();
        var listLength = r.ReadByte();
        var modes = r.ReadBytes(listLength).ToArray().Select(m => (DoorLockMode)m).ToList();
        var handles = r.ReadByte();
        var components = r.ReadByte();
        var features = r.ReadByte();
        return new DoorLockCapabilitiesReport
        {
            SupportedOperationTypes = types,
            SupportedDoorLockModes = modes,
            SupportedOutsideHandles = DoorHandles.Outside(handles),
            SupportedInsideHandles = DoorHandles.Inside(handles),
            DoorSupported = (components & 0b1) != 0,
            BoltSupported = (components & 0b10) != 0,
            LatchSupported = (components & 0b100) != 0,
            BlockToBlockSupported = (features & 0b1) != 0,
            TwistAssistSupported = (features & 0b10) != 0,
            HoldAndReleaseSupported = (features & 0b100) != 0,
            AutoRelockSupported = (features & 0b1000) != 0,
        };
    }
}
