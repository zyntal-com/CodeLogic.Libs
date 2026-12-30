using System.Globalization;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/NotificationCC.ts (implemented version 8), including the report handling of
// zwave-js/src/lib/node/CCHandlers/NotificationCC.ts (idle handling, door state values, lock status mapping).
// What a device means differently (alarmMapping, remapNotifications, forceNotificationIdleReset) is in ZWaveDriver.Quirks.cs. Left out:
// clearing cached user codes on "all user codes deleted" (User Code CC state), and the lifeline association.

/// <summary>Notification CC (0x71, formerly Alarm CC): alarms, notification states and events.</summary>
public static class NotificationCc
{
    /// <summary>Event Supported Get.</summary>
    public const byte EventSupportedGet = 0x01;
    /// <summary>Event Supported Report.</summary>
    public const byte EventSupportedReport = 0x02;
    /// <summary>Get.</summary>
    public const byte Get = 0x04;
    /// <summary>Report.</summary>
    public const byte Report = 0x05;
    /// <summary>Set.</summary>
    public const byte Set = 0x06;
    /// <summary>Supported Get.</summary>
    public const byte SupportedGet = 0x07;
    /// <summary>Supported Report.</summary>
    public const byte SupportedReport = 0x08;

    private const CommandClasses Id = CommandClasses.Notification;

    /// <summary>"supportsV1Alarm" (internal, bool).</summary>
    public static ValueId SupportsV1Alarm(byte endpoint = 0) => new(Id, endpoint, "supportsV1Alarm");
    /// <summary>"supportedNotificationTypes" (internal, list of types).</summary>
    public static ValueId SupportedNotificationTypes(byte endpoint = 0) => new(Id, endpoint, "supportedNotificationTypes");
    /// <summary>"supportedNotificationEvents"[type] (internal, list of events).</summary>
    public static ValueId SupportedNotificationEvents(int notificationType, byte endpoint = 0) =>
        new(Id, endpoint, "supportedNotificationEvents", Cch.Key(notificationType));
    /// <summary>"notificationMode" (internal, "push" or "pull").</summary>
    public static ValueId NotificationMode(byte endpoint = 0) => new(Id, endpoint, "notificationMode");
    /// <summary>"lastRefresh" (internal, Unix milliseconds).</summary>
    public static ValueId LastRefresh(byte endpoint = 0) => new(Id, endpoint, "lastRefresh");
    /// <summary>"alarmType" (V1 alarm).</summary>
    public static ValueId AlarmType(byte endpoint = 0) => new(Id, endpoint, "alarmType");
    /// <summary>"alarmLevel" (V1 alarm).</summary>
    public static ValueId AlarmLevel(byte endpoint = 0) => new(Id, endpoint, "alarmLevel");
    /// <summary>Synthetic "Access Control"/"Opening state" (0 closed, 1 open, 2 tilted).</summary>
    public static ValueId OpeningState(byte endpoint = 0) => new(Id, endpoint, "Access Control", "Opening state");
    /// <summary>Deprecated "Access Control"/"Door state (simple)" (0x16 open, 0x17 closed).</summary>
    public static ValueId DoorStateSimple(byte endpoint = 0) => new(Id, endpoint, "Access Control", "Door state (simple)");
    /// <summary>Deprecated "Access Control"/"Door tilt state".</summary>
    public static ValueId DoorTiltState(byte endpoint = 0) => new(Id, endpoint, "Access Control", "Door tilt state");
    /// <summary>"UNKNOWN_0x.." for a notification type that is not in the tables.</summary>
    public static ValueId UnknownNotificationType(int notificationType, byte endpoint = 0) =>
        new(Id, endpoint, "UNKNOWN_" + NotificationTables.Hex(notificationType));
    /// <summary>Notification name / "unknown" for unknown states of a known type.</summary>
    public static ValueId UnknownNotificationVariable(string notificationName, byte endpoint = 0) => new(Id, endpoint, notificationName, "unknown");
    /// <summary>A notification variable: notification name / variable name.</summary>
    public static ValueId NotificationVariable(string notificationName, string variableName, byte endpoint = 0) =>
        new(Id, endpoint, notificationName, variableName);
    /// <summary>A stateless notification event: notification name / event number.</summary>
    public static ValueId NotificationEvent(string notificationName, int notificationEvent, byte endpoint = 0) =>
        new(Id, endpoint, notificationName, Cch.Key(notificationEvent));

    internal static ValueMetadata UInt8(string label) => ValueMetadata.ReadOnlyNumber(label, 0, 255);

    /// <summary>Metadata of "alarmType".</summary>
    public static ValueMetadata AlarmTypeMetadata { get; } = UInt8("Alarm Type");
    /// <summary>Metadata of "alarmLevel".</summary>
    public static ValueMetadata AlarmLevelMetadata { get; } = UInt8("Alarm Level");
    /// <summary>Metadata of the synthetic opening state (without the tilted state).</summary>
    public static ValueMetadata OpeningStateMetadata { get; } = UInt8("Opening state") with
    {
        States = new Dictionary<long, string> { [0x00] = "Closed", [0x01] = "Open" },
    };
    /// <summary>Metadata of the synthetic opening state once a tilted state was seen.</summary>
    public static ValueMetadata OpeningStateTiltMetadata { get; } = UInt8("Opening state") with
    {
        States = new Dictionary<long, string> { [0x00] = "Closed", [0x01] = "Open", [0x02] = "Tilted" },
    };
    /// <summary>Metadata of the deprecated simple door state.</summary>
    public static ValueMetadata DoorStateSimpleMetadata { get; } = UInt8("Door state (simple)") with
    {
        States = new Dictionary<long, string> { [0x16] = "Window/door is open", [0x17] = "Window/door is closed" },
    };
    /// <summary>Metadata of the deprecated door tilt state.</summary>
    public static ValueMetadata DoorTiltStateMetadata { get; } = UInt8("Door tilt state") with
    {
        States = new Dictionary<long, string> { [0x00] = "Window/door is not tilted", [0x01] = "Window/door is tilted" },
    };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(Id, 8, new Dictionary<byte, CcParser>
    {
        [EventSupportedGet] = NotificationEventSupportedGet.Parse,
        [EventSupportedReport] = NotificationEventSupportedReport.Parse,
        [Get] = NotificationGet.Parse,
        [Report] = NotificationReport.Parse,
        [Set] = NotificationSet.Parse,
        [SupportedGet] = (_, _) => new NotificationSupportedGet(),
        [SupportedReport] = NotificationSupportedReport.Parse,
    })
    {
        Interviewer = new NotificationInterviewer(),
        PollValue = id => id.PropertyKey is not null && NotificationTables.GetByName(id.Property) is { } t
            ? new NotificationGet((byte)t.Type)
            : null,
    };

    /// <summary>Whether an endpoint uses push or pull mode, as stored in "notificationMode" (null: unknown).</summary>
    public static string? GetNotificationMode(object? storedMode) => storedMode is "push" or "pull" ? (string)storedMode : null;

    /// <summary>
    /// zwave-js <c>shouldRefreshValues</c>: pull-mode nodes must be polled when they were never refreshed or
    /// the last refresh is more than 6 hours ago.
    /// </summary>
    /// <param name="storedMode">The stored "notificationMode".</param>
    /// <param name="lastRefresh">The stored "lastRefresh" (Unix milliseconds).</param>
    /// <param name="now">The current time.</param>
    public static bool ShouldRefreshValues(object? storedMode, object? lastRefresh, DateTimeOffset now)
    {
        if (GetNotificationMode(storedMode) != "pull") return false;
        var last = ToLong(lastRefresh);
        return last is null || now.ToUnixTimeMilliseconds() - last.Value > (long)TimeSpan.FromHours(6).TotalMilliseconds;
    }

    /// <summary>
    /// Resets a notification variable to idle when it still has <paramref name="prevValue"/> (zwave-js
    /// <c>manuallyIdleNotificationValue</c>). Returns the updates to store; none when the state cannot be idled.
    /// </summary>
    public static IReadOnlyList<ValueUpdate> ManuallyIdleNotificationValue(INotificationValueView view, int notificationType, int prevValue,
        byte endpoint = 0)
    {
        var notification = NotificationTables.Get(notificationType);
        if (notification is null) return [];
        var updates = new List<ValueUpdate>();
        IdleState(updates, view, 0, notification, prevValue, endpoint);
        return updates;
    }

    /// <summary>Like <see cref="ManuallyIdleNotificationValue(INotificationValueView, int, int, byte)"/>, for a variable's value ID.</summary>
    public static IReadOnlyList<ValueUpdate> ManuallyIdleNotificationValue(INotificationValueView view, ValueId id)
    {
        if (id.CommandClass != Id || id.PropertyKey is null || NotificationTables.GetByName(id.Property) is not { } t) return [];
        return ToInt(view.GetValue(id)) is { } prev ? ManuallyIdleNotificationValue(view, t.Type, prev, id.Endpoint) : [];
    }

    // ---- shared logic of the report handler ----

    /// <summary>zwave-js <c>getNotificationEnumBehavior</c>.</summary>
    internal static EnumBehavior GetEnumBehavior(NotificationTypeInfo notification, NotificationValueInfo state)
    {
        var variable = notification.VariableOf(state.Value);
        if (variable is null) return EnumBehavior.None;
        var withEnums = variable.States.Values.Count(s => s.Parameter?.Kind == NotificationParameterKind.Enum);
        if (withEnums == 0) return EnumBehavior.None;
        return withEnums == 1 && variable.States.Count == 1 ? EnumBehavior.Replace : EnumBehavior.Extend;
    }

    /// <summary>zwave-js <c>getNotificationStateValueWithEnum</c>.</summary>
    public static int StateValueWithEnum(int stateValue, int enumValue) => (stateValue << 8) | enumValue;

    /// <summary>
    /// zwave-js <c>getNotificationValueMetadata</c>: the metadata of a notification variable, extending
    /// <paramref name="previous"/> with <paramref name="state"/>.
    /// </summary>
    public static ValueMetadata GetValueMetadata(ValueMetadata? previous, NotificationTypeInfo notification, NotificationValueInfo state)
    {
        var states = previous?.States is { } p ? new Dictionary<long, string>(p) : [];
        if (state.Idle) states[0] = "idle";
        var behavior = GetEnumBehavior(notification, state);
        if (behavior != EnumBehavior.Replace) states[state.Value] = state.Label;
        if (state.Parameter is { Kind: NotificationParameterKind.Enum, EnumValues: { } values })
            foreach (var (key, label) in values)
                states[behavior == EnumBehavior.Replace ? key : StateValueWithEnum(state.Value, key)] = label;
        return (previous ?? UInt8(state.VariableName ?? "")) with { States = states };
    }

    /// <summary>The metadata of a variable with all its states (used when the stored metadata is not known).</summary>
    internal static ValueMetadata FullVariableMetadata(NotificationTypeInfo notification, NotificationVariableInfo variable)
    {
        ValueMetadata? m = null;
        foreach (var state in variable.States.Values) m = GetValueMetadata(m, notification, state);
        return m!;
    }

    /// <summary>Extends a variable's metadata like zwave-js <c>extendNotificationValueMetadata</c>.</summary>
    internal static ValueMetadata? ExtendMetadata(INotificationValueView? view, byte ccVersion, ValueId id, NotificationTypeInfo notification,
        NotificationValueInfo state)
    {
        if (view is null) return FullVariableMetadata(notification, notification.VariableOf(state.Value)!);
        var previous = view.GetMetadata(id);
        return ccVersion == 2 || previous is null ? GetValueMetadata(previous, notification, state) : null;
    }

    /// <summary>zwave-js <c>manuallyIdleNotificationValueInternal</c>.</summary>
    internal static void IdleState(List<ValueUpdate> updates, INotificationValueView? view, byte ccVersion, NotificationTypeInfo notification,
        int prevValue, byte endpoint)
    {
        var state = notification.GetValue(prevValue);
        if (state is not { IsState: true, Idle: true }) return;
        var id = NotificationVariable(notification.Name, state.VariableName!, endpoint);
        if (view is not null && ToInt(view.GetValue(id)) != prevValue) return;
        updates.Add(new ValueUpdate(id, 0, ExtendMetadata(view, ccVersion, id, notification, state)));
    }

    internal static int? ToInt(object? value) => value switch
    {
        byte or sbyte or short or ushort or int or uint or long => Convert.ToInt32(value, CultureInfo.InvariantCulture),
        double d when d == Math.Floor(d) => (int)d,
        _ => null,
    };

    internal static long? ToLong(object? value) => value switch
    {
        byte or sbyte or short or ushort or int or uint or long or ulong => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        double d => (long)d,
        _ => null,
    };

    internal static List<int>? ToIntList(object? value)
    {
        if (value is IEnumerable<int> ints) return [.. ints];
        if (value is System.Collections.IEnumerable e and not string)
        {
            List<int> ret = [];
            foreach (var o in e)
                if (ToInt(o) is { } i) ret.Add(i);
            return ret;
        }
        return null;
    }

    internal enum EnumBehavior : byte { None, Extend, Replace }
}

/// <summary>
/// Read access to the stored values of a node, for the parts of Notification report handling that depend on the
/// current state (idle resets, metadata extension, V1 alarm re-interpretation).
/// </summary>
public interface INotificationValueView
{
    /// <summary>A stored value (null: none).</summary>
    object? GetValue(ValueId id);

    /// <summary>Stored metadata (null: none).</summary>
    ValueMetadata? GetMetadata(ValueId id);

    /// <summary>Whether the node supports a CC (e.g. Door Lock or Lock for the lock status mapping).</summary>
    bool SupportsCc(CommandClasses cc);
}

/// <summary>A stateless notification event, raised as the value of an event <see cref="ValueUpdate"/>.</summary>
/// <param name="NotificationType">The notification type.</param>
/// <param name="Event">The event.</param>
/// <param name="Label">The notification name.</param>
/// <param name="EventLabel">The event label.</param>
/// <param name="Parameters">The interpreted event parameters (see <see cref="NotificationReport.EventParameters"/>).</param>
public sealed record NotificationEventArgs(int NotificationType, int Event, string Label, string EventLabel, object? Parameters)
{
    /// <summary>
    /// The stored status of the user the event names; null when it is not known or not looked up (see
    /// <see cref="Driver.ZWaveDriverOptions.LookupUserIdInNotificationEvents"/>).
    /// </summary>
    public Specialized.UserIdStatus? UserIdStatus { get; init; }

    /// <summary>
    /// The stored code of the user the event names, a <see cref="string"/> or <c>byte[]</c>; null like
    /// <see cref="UserIdStatus"/>. A secret: <see cref="ToString"/> masks it.
    /// </summary>
    public object? UserCode { get; init; }

    /// <summary>The event, without the user code.</summary>
    public override string ToString() =>
        $"{Label}: {EventLabel}{(UserIdStatus is { } status ? $" (user {status}, code {Specialized.UserCodes.ToLogString(UserCode)})" : "")}";
}

/// <summary>Enables or disables reports of a notification type (version 2).</summary>
/// <param name="notificationType">The notification type.</param>
/// <param name="notificationStatus">Enabled or disabled.</param>
public sealed class NotificationSet(byte notificationType, bool notificationStatus) : CommandClass
{
    /// <summary>The notification type.</summary>
    public byte NotificationType => notificationType;

    /// <summary>Enabled or disabled.</summary>
    public bool NotificationStatus => notificationStatus;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Notification;

    /// <inheritdoc/>
    public override byte Command => NotificationCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(notificationType).Byte(notificationStatus ? (byte)0xFF : (byte)0x00);

    internal static NotificationSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new NotificationSet(r.ReadByte(), r.ReadByte() == 0xFF);
    }
}

/// <summary>Asks for the status of a notification type (or a V1 alarm type).</summary>
public sealed class NotificationGet : CcGet<NotificationReport>
{
    /// <summary>Asks for a notification type, optionally a specific event (version 2+).</summary>
    /// <param name="notificationType">The notification type (0xFF: the first pending one).</param>
    /// <param name="notificationEvent">The event (version 3+).</param>
    public NotificationGet(byte notificationType, byte? notificationEvent = null)
    {
        NotificationType = notificationType;
        NotificationEvent = notificationEvent;
    }

    private NotificationGet(byte alarmType, bool _) => AlarmType = alarmType;

    /// <summary>Asks for a proprietary V1/V2 alarm type.</summary>
    public static NotificationGet ForAlarmType(byte alarmType) => new(alarmType, true);

    /// <summary>Proprietary V1/V2 alarm type.</summary>
    public byte? AlarmType { get; }

    /// <summary>Notification type (V2+).</summary>
    public byte? NotificationType { get; }

    /// <summary>Notification event (V3+).</summary>
    public byte? NotificationEvent { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Notification;

    /// <inheritdoc/>
    public override byte Command => NotificationCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var ev = NotificationEvent == 0xFF ? (byte)0x00 : NotificationEvent;
        writer.Byte(AlarmType ?? 0x00).Byte(NotificationType ?? 0xFF).Byte(ev ?? 0x00);
    }

    internal static NotificationGet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) throw new PayloadTooShortException(1, 0);
        if (p.Length >= 2) return new NotificationGet(p[1], p.Length >= 3 && p[1] != 0xFF ? p[2] : null);
        return new NotificationGet(p[0], true);
    }
}

/// <summary>A notification (V2+) or a proprietary alarm (V1).</summary>
public sealed class NotificationReport : CommandClass
{
    /// <summary>Creates a report: give <paramref name="alarmType"/>/<paramref name="alarmLevel"/> for a V1 alarm, or a notification type and event.</summary>
    /// <param name="alarmType">V1 alarm type.</param>
    /// <param name="alarmLevel">V1 alarm level.</param>
    /// <param name="notificationType">Notification type.</param>
    /// <param name="notificationEvent">Notification event (required with a type).</param>
    /// <param name="notificationStatus">Notification status (0xFF enabled, 0x00 disabled, 0xFE no pending notification).</param>
    /// <param name="eventParameters">Raw event parameters (at most 31 bytes).</param>
    /// <param name="sequenceNumber">Sequence number.</param>
    public NotificationReport(byte? alarmType = null, byte? alarmLevel = null, byte? notificationType = null, byte? notificationEvent = null,
        byte? notificationStatus = null, byte[]? eventParameters = null, byte? sequenceNumber = null)
    {
        if (notificationType is not null && notificationEvent is null)
            throw new ArgumentException("Notification CC reports require the notification event to be set.", nameof(notificationEvent));
        AlarmType = alarmType;
        AlarmLevel = alarmLevel;
        if (notificationType is not null)
        {
            NotificationType = notificationType;
            NotificationEvent = notificationEvent;
            NotificationStatus = notificationStatus ?? 0xFF;
            RawEventParameters = eventParameters is { Length: > 0 } ? eventParameters : null;
            EventParameters = RawEventParameters;
            SequenceNumber = sequenceNumber;
        }
    }

    /// <summary>V1 alarm type.</summary>
    public byte? AlarmType { get; }

    /// <summary>V1 alarm level.</summary>
    public byte? AlarmLevel { get; }

    /// <summary>Notification type.</summary>
    public byte? NotificationType { get; }

    /// <summary>Notification status byte (0xFF enabled, 0x00 disabled, 0xFE no pending notification).</summary>
    public byte? NotificationStatus { get; }

    /// <summary>Notification event or state (0 = idle).</summary>
    public byte? NotificationEvent { get; }

    /// <summary>The event parameter bytes as received (null: none).</summary>
    public byte[]? RawEventParameters { get; }

    /// <summary>
    /// The event parameters interpreted per the notification tables: a <see cref="Duration"/>, an <c>int</c>
    /// enum value, a dictionary of named values (<c>IReadOnlyDictionary&lt;string, long&gt;</c>, e.g. "userId"),
    /// a parsed <see cref="CommandClass"/>, or the raw bytes when nothing better is known.
    /// </summary>
    public object? EventParameters { get; private set; }

    /// <summary>Sequence number.</summary>
    public byte? SequenceNumber { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Notification;

    /// <inheritdoc/>
    public override byte Command => NotificationCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        if (NotificationType is { } type)
        {
            var parameters = RawEventParameters ?? [];
            var control = (byte)((SequenceNumber is not null ? 0x80 : 0) | (parameters.Length & 0x1F));
            writer.Byte(0).Byte(0).Byte(0).Byte(0xFF).Byte(type).Byte(NotificationEvent!.Value).Byte(control).Bytes(parameters);
            if (SequenceNumber is { } seq) writer.Byte(seq);
        }
        else
        {
            writer.Byte(AlarmType ?? 0x00).Byte(AlarmLevel ?? 0x00);
        }
    }

    /// <summary>
    /// Values without access to the stored state: idle resets are applied unconditionally, notification
    /// variables carry metadata with all states of the variable, and the lock / tilt mappings that depend on
    /// stored state are skipped. Use <see cref="ResolveValues"/> with a view for the exact zwave-js behaviour.
    /// </summary>
    public override IEnumerable<ValueUpdate> GetValues() => ResolveValues(null, 0);

    /// <summary>
    /// The values this report sets, ported from zwave-js <c>NotificationCCReport.persistValues</c> and the node's
    /// <c>handleNotificationReport</c>. With a <paramref name="view"/> of the stored values the result matches
    /// zwave-js exactly (without device config); without one, see <see cref="GetValues"/>.
    /// </summary>
    /// <param name="view">The stored values of the node, or null.</param>
    /// <param name="ccVersion">The Notification CC version of the endpoint (0: unknown).</param>
    public IReadOnlyList<ValueUpdate> ResolveValues(INotificationValueView? view, byte ccVersion)
    {
        var updates = new List<ValueUpdate>();
        var ep = EndpointIndex;
        if (ccVersion == 0) ccVersion = NotificationCc.Definition.ImplementedVersion; // unknown: zwave-js getEffectiveCCVersion
        int? alarmType = AlarmType, alarmLevel = AlarmLevel, type = NotificationType, ev = NotificationEvent;
        var parameters = EventParameters;

        // Devices that support Notification CC but send Alarm frames instead (GH#1034)
        if (!_isTranslated && alarmType is { } at && alarmLevel is { } al && at != 0 && ccVersion >= 2 && view is not null
            && NotificationCc.ToIntList(view.GetValue(NotificationCc.SupportedNotificationTypes(ep))) is { } types && types.Contains(at)
            && NotificationCc.ToIntList(view.GetValue(NotificationCc.SupportedNotificationEvents(at, ep))) is { } events && events.Contains(al))
        {
            type = at;
            ev = al;
            alarmType = alarmLevel = null;
            parameters = InterpretParameters(at, al, null, NodeId, null);
        }

        if (alarmType is not null) updates.Add(new ValueUpdate(NotificationCc.AlarmType(ep), alarmType, NotificationCc.AlarmTypeMetadata));
        if (alarmLevel is not null) updates.Add(new ValueUpdate(NotificationCc.AlarmLevel(ep), alarmLevel, NotificationCc.AlarmLevelMetadata));
        if (type is null) return updates;

        var value = ev!.Value;
        var notification = NotificationTables.Get(type.Value);
        if (notification is null)
        {
            var unknownId = NotificationCc.UnknownNotificationType(type.Value, ep);
            var meta = (ccVersion >= 2 || view is null) && view?.GetMetadata(unknownId) is null
                ? NotificationCc.UInt8($"Unknown notification ({NotificationTables.Hex(type.Value)})")
                : null;
            updates.Add(new ValueUpdate(unknownId, value, meta));
            return updates;
        }

        var unknownVariable = NotificationCc.UnknownNotificationVariable(notification.Name, ep);
        if (value == 0)
        {
            // Generic idle notification
            if (RawEventParameters is { Length: > 0 } raw)
            {
                NotificationCc.IdleState(updates, view, ccVersion, notification, raw[0], ep);
                IdleUnknown(raw[0]);
            }
            else
            {
                foreach (var variable in notification.Variables)
                {
                    var id = NotificationCc.NotificationVariable(notification.Name, variable.Name, ep);
                    if (view is null)
                    {
                        if (variable.Idle)
                            updates.Add(new ValueUpdate(id, 0, NotificationCc.FullVariableMetadata(notification, variable)));
                    }
                    else if (NotificationCc.ToInt(view.GetValue(id)) is { } current && current != 0)
                    {
                        NotificationCc.IdleState(updates, view, ccVersion, notification, current, ep);
                    }
                }
                IdleUnknown(null);
            }
            return updates;
        }

        var config = notification.GetValue(value);
        if (config is { IsState: true, Parameter: { Kind: NotificationParameterKind.Enum, EnumValues: { } known } }
            && parameters is int reported && !known.ContainsKey(reported))
        {
            // An undefined enum value: where it stands for the state itself the report says nothing, else the state is still valid.
            if (NotificationCc.GetEnumBehavior(notification, config) == NotificationCc.EnumBehavior.Replace) return updates;
            parameters = null;
        }
        HandleKnownNotification(updates, view, type.Value, value, parameters);

        if (config is { IsState: false })
        {
            var args = new NotificationEventArgs(type.Value, value, notification.Name, config.Label, parameters);
            updates.Add(new ValueUpdate(NotificationCc.NotificationEvent(notification.Name, value, ep), args,
                new ValueMetadata { Label = config.Label, Stateless = true }, IsEvent: true));
            foreach (var idle in config.IdleVariables) NotificationCc.IdleState(updates, view, ccVersion, notification, idle, ep);
            return updates;
        }

        ValueId valueId;
        ValueMetadata? metadata;
        if (config is not null)
        {
            valueId = NotificationCc.NotificationVariable(notification.Name, config.VariableName!, ep);
            metadata = NotificationCc.ExtendMetadata(view, ccVersion, valueId, notification, config);
        }
        else
        {
            valueId = unknownVariable;
            metadata = (ccVersion >= 2 || view is null) && view?.GetMetadata(valueId) is null
                ? NotificationCc.UInt8($"{notification.Name}: Unknown value")
                : null;
        }
        if (parameters is int enumValue)
        {
            var behavior = config is not null ? NotificationCc.GetEnumBehavior(notification, config) : NotificationCc.EnumBehavior.Extend;
            updates.Add(new ValueUpdate(valueId,
                behavior == NotificationCc.EnumBehavior.Replace ? enumValue : NotificationCc.StateValueWithEnum(value, enumValue), metadata));
        }
        else
        {
            updates.Add(new ValueUpdate(valueId, value, metadata));
        }
        return updates;

        void IdleUnknown(int? prev)
        {
            if (view is null) return;
            var current = view.GetValue(unknownVariable);
            if (current is null) return;
            if (prev is null || NotificationCc.ToInt(current) == prev) updates.Add(new ValueUpdate(unknownVariable, 0));
        }
    }

    /// <summary>
    /// This report as the answer to a <see cref="NotificationGet"/>: there the event 0xFE ("unknown event") means that the
    /// type is idle, so an idle report is returned (zwave-js <c>getInternal</c>). Any other report is returned as it is.
    /// </summary>
    public NotificationReport AsGetResponse() => NotificationEvent != 0xFE
        ? this
        : AddressedLike(new NotificationReport(AlarmType, AlarmLevel, NotificationType, 0, NotificationStatus, null, SequenceNumber));

    // The alarm type and level stand for something else (see AsNotification).
    private bool _isTranslated;

    /// <summary>This report as another notification: for devices that mean something else than they send.</summary>
    /// <param name="to">What it means.</param>
    /// <param name="parameters">Raw event parameters, or null for those of this report.</param>
    /// <param name="named">An event parameter with its name, or null.</param>
    internal NotificationReport AsNotification(Devices.NotificationRef to, byte[]? parameters, KeyValuePair<string, long>? named)
    {
        var raw = parameters ?? RawEventParameters;
        var report = AddressedLike(new NotificationReport(AlarmType, AlarmLevel, to.Type, to.Event, NotificationStatus, raw, SequenceNumber));
        report._isTranslated = true;
        report.EventParameters = named is { } one ? new Dictionary<string, long> { [one.Key] = one.Value } : InterpretParameters(to.Type, to.Event, raw, NodeId, null);
        return report;
    }

    private void HandleKnownNotification(List<ValueUpdate> updates, INotificationValueView? view, int type, int value, object? parameters)
    {
        if (type != 0x06) return;
        var ep = EndpointIndex;
        var isLock = value is 0x01 or 0x03 or 0x05 or 0x09;
        var isUnlock = value is 0x02 or 0x04 or 0x06;
        if (isLock || isUnlock)
        {
            // The Door Lock CC is limited to the S2 Access Control key; the notification may use another key.
            if (view is null) return;
            if (view.SupportsCc(CommandClasses.DoorLock))
                updates.Add(new ValueUpdate(new ValueId(CommandClasses.DoorLock, ep, "currentMode"), isLock ? 0xFF : 0x00));
            if (view.SupportsCc(CommandClasses.Lock))
                updates.Add(new ValueUpdate(new ValueId(CommandClasses.Lock, ep, "locked"), isLock));
        }
        else if (value is 0x16 or 0x17)
        {
            var isTilted = value == 0x16 && parameters is 0x01;
            var opening = NotificationCc.OpeningState(ep);
            ValueMetadata? openingMeta = null;
            if (isTilted && (view is null || view.GetMetadata(opening)?.States?.ContainsKey(2) != true))
                openingMeta = NotificationCc.OpeningStateTiltMetadata;
            updates.Add(new ValueUpdate(opening, value == 0x17 ? 0x00 : isTilted ? 0x02 : 0x01, openingMeta));
            updates.Add(new ValueUpdate(NotificationCc.DoorStateSimple(ep), value == 0x17 ? 0x17 : 0x16));

            var tilt = NotificationCc.DoorTiltState(ep);
            var tiltCreated = view?.GetMetadata(tilt) is not null;
            if (isTilted && !tiltCreated)
                updates.Add(new ValueUpdate(tilt, 0x01, NotificationCc.DoorTiltStateMetadata));
            else if (tiltCreated)
                updates.Add(new ValueUpdate(tilt, isTilted ? 0x01 : 0x00));
        }
    }

    /// <summary>zwave-js <c>parseEventParameters</c>: interprets raw event parameters per the notification tables.</summary>
    internal static object? InterpretParameters(int type, int ev, byte[]? raw, ushort nodeId, CcContext? context)
    {
        var notification = NotificationTables.Get(type);
        var config = notification?.GetValue(ev);
        if (config?.Parameter is not { } parameter) return raw;
        switch (parameter.Kind)
        {
            case NotificationParameterKind.Duration:
                return raw is null ? null : Duration.ParseReport(raw[0]);
            case NotificationParameterKind.CommandClass:
                if (raw is null) return null;
                if (raw.Length == 1 && type == 0x06 && ev is 0x05 or 0x06 or 0x0D or 0x0E or 0x0F)
                    return UserId(raw[0]);
                // Some devices send (truncated) User Code reports; the user ID is the first payload byte.
                if (raw.Length >= 3 && raw[0] == (byte)CommandClasses.UserCode && raw[1] == 0x03) return UserId(raw[2]);
                if (context is null) return raw;
                // The notification was already decrypted, so the nested command must not use any keys.
                var cc = CcRegistry.Parse(raw, nodeId, new CcContext
                {
                    HomeId = context.HomeId,
                    OwnNodeId = context.OwnNodeId,
                    NodeIdType = context.NodeIdType,
                    GetSupportedVersion = context.GetSupportedVersion,
                    GetDefinition = context.GetDefinition,
                });
                return cc is UnknownCommand ? raw : cc;
            case NotificationParameterKind.Value:
                if (raw is null) return null;
                if (raw.Length is < 1 or > 6) throw new ArgumentException("A notification value parameter must have 1 to 6 bytes.");
                long v = 0;
                foreach (var b in raw) v = (v << 8) | b;
                return new Dictionary<string, long> { [parameter.PropertyName!] = v };
            case NotificationParameterKind.Enum:
                return raw is { Length: 1 } ? raw[0] : parameter.Default;
            default:
                return raw;
        }

        static Dictionary<string, long> UserId(byte id) => new() { ["userId"] = id };
    }

    internal static NotificationReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        if (p.Length < 7) return new NotificationReport(p[0], p[1]);

        var status = p[3];
        var type = p[4];
        var ev = p[5];
        var hasSequence = (p[6] & 0x80) != 0;
        var count = p[6] & 0x1F;
        byte[]? parameters = null;
        if (count > 0)
        {
            if (p.Length < 7 + count) throw new PayloadTooShortException(7 + count, p.Length);
            parameters = p.Slice(7, count).ToArray();
        }
        byte? sequence = null;
        if (hasSequence)
        {
            if (p.Length < 8 + count) throw new PayloadTooShortException(8 + count, p.Length);
            sequence = p[7 + count];
        }
        var report = new NotificationReport(p[0], p[1], type, ev, status, parameters, sequence);
        report.EventParameters = InterpretParameters(type, ev, parameters, frame.NodeId, context);
        return report;
    }
}

/// <summary>Asks which notification types are supported (version 2).</summary>
public sealed class NotificationSupportedGet : CcGet<NotificationSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Notification;

    /// <inheritdoc/>
    public override byte Command => NotificationCc.SupportedGet;
}

/// <summary>The supported notification types.</summary>
/// <param name="supportsV1Alarm">Whether proprietary V1 alarms are also sent.</param>
/// <param name="supportedNotificationTypes">The supported notification types.</param>
public sealed class NotificationSupportedReport(bool supportsV1Alarm, IReadOnlyList<int> supportedNotificationTypes) : CommandClass
{
    /// <summary>Whether proprietary V1 alarms are also sent.</summary>
    public bool SupportsV1Alarm => supportsV1Alarm;

    /// <summary>The supported notification types.</summary>
    public IReadOnlyList<int> SupportedNotificationTypes => supportedNotificationTypes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Notification;

    /// <inheritdoc/>
    public override byte Command => NotificationCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var mask = BitMask.Encode(supportedNotificationTypes, supportedNotificationTypes.Count == 0 ? 0 : supportedNotificationTypes.Max(), 0);
        writer.Byte((byte)((supportsV1Alarm ? 0x80 : 0) | mask.Length)).Bytes(mask);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(NotificationCc.SupportsV1Alarm(EndpointIndex), supportsV1Alarm);
        yield return new ValueUpdate(NotificationCc.SupportedNotificationTypes(EndpointIndex), supportedNotificationTypes);
    }

    internal static NotificationSupportedReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var first = r.ReadByte();
        var count = first & 0x1F;
        if (count == 0) throw new ArgumentException("The notification type bitmask is empty.");
        // Bit 0 is ignored, but counting still starts at 0.
        return new NotificationSupportedReport((first & 0x80) != 0, BitMask.Parse(r.ReadBytes(count), 0));
    }
}

/// <summary>Asks which events of a notification type are supported (version 3).</summary>
/// <param name="notificationType">The notification type.</param>
public sealed class NotificationEventSupportedGet(byte notificationType) : CcGet<NotificationEventSupportedReport>
{
    /// <summary>The notification type.</summary>
    public byte NotificationType => notificationType;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Notification;

    /// <inheritdoc/>
    public override byte Command => NotificationCc.EventSupportedGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(notificationType);

    internal static NotificationEventSupportedGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>The supported events of a notification type.</summary>
/// <param name="notificationType">The notification type.</param>
/// <param name="supportedEvents">The supported events and states (empty: the type is not supported).</param>
public sealed class NotificationEventSupportedReport(byte notificationType, IReadOnlyList<int> supportedEvents) : CommandClass
{
    /// <summary>The notification type.</summary>
    public byte NotificationType => notificationType;

    /// <summary>The supported events and states.</summary>
    public IReadOnlyList<int> SupportedEvents => supportedEvents;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Notification;

    /// <inheritdoc/>
    public override byte Command => NotificationCc.EventSupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(notificationType);
        if (supportedEvents.Count == 0)
        {
            writer.Byte(0);
            return;
        }
        var mask = BitMask.Encode(supportedEvents, supportedEvents.Max(), 0);
        writer.Byte((byte)mask.Length).Bytes(mask);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(NotificationCc.SupportedNotificationEvents(notificationType, EndpointIndex), supportedEvents);
    }

    /// <summary>
    /// The metadata zwave-js predefines for the supported events: one entry per notification variable with
    /// the supported states, or the "UNKNOWN_0x.." value for an unknown type. Metadata only, no values.
    /// </summary>
    public IReadOnlyList<(ValueId Id, ValueMetadata Metadata)> GetMetadata()
    {
        var notification = NotificationTables.Get(notificationType);
        if (notification is null)
            return [(NotificationCc.UnknownNotificationType(notificationType, EndpointIndex),
                NotificationCc.UInt8($"Unknown notification ({NotificationTables.Hex(notificationType)})"))];
        var result = new Dictionary<ValueId, ValueMetadata>();
        var order = new List<ValueId>();
        foreach (var ev in supportedEvents)
        {
            if (notification.GetValue(ev) is not { IsState: true } state) continue;
            var id = NotificationCc.NotificationVariable(notification.Name, state.VariableName!, EndpointIndex);
            if (!result.TryGetValue(id, out var previous)) order.Add(id);
            result[id] = NotificationCc.GetValueMetadata(previous, notification, state);
        }
        return [.. order.Select(id => (id, result[id]))];
    }

    internal static NotificationEventSupportedReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var type = r.ReadByte();
        var count = (r.TryReadByte() ?? 0) & 0x1F;
        if (count == 0) return new NotificationEventSupportedReport(type, []);
        return new NotificationEventSupportedReport(type, BitMask.Parse(r.ReadBytes(count), 0));
    }
}

/// <summary>Interview and refresh of the Notification CC (zwave-js <c>interview</c> / <c>refreshValues</c>).</summary>
internal sealed class NotificationInterviewer : ICcInterviewer
{
    public IReadOnlyList<CommandClasses> DependsOn { get; } =
        [CommandClasses.Association, CommandClasses.MultiChannelAssociation, CommandClasses.AssociationGroupInformation];

    public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
    {
        var ep = ctx.EndpointIndex;
        ctx.Log("Interviewing Notification...");
        // zwave-js first assigns the lifeline for groups that issue Notification Reports; that is the
        // association logic's job here.
        var supportsV1Alarm = false;
        if (ctx.Version >= 2)
        {
            ctx.Log("querying supported notification types...");
            var supported = await ctx.GetAsync(new NotificationSupportedGet(), ct).ConfigureAwait(false);
            if (supported.IsFailure)
            {
                ctx.Log("Querying supported notification types timed out, skipping interview...");
                return Result.Success();
            }
            supportsV1Alarm = supported.Value!.SupportsV1Alarm;
            var types = supported.Value.SupportedNotificationTypes;
            ctx.Log("received supported notification types: " + string.Join(", ", types.Select(t => NotificationTables.GetName(t))));

            var supportedEvents = new List<(int Type, IReadOnlyList<int> Events)>();
            if (ctx.Version >= 3)
            {
                foreach (var type in types)
                {
                    var name = NotificationTables.GetName(type);
                    ctx.Log($"querying supported notification events for {name}...");
                    var events = await ctx.GetAsync(new NotificationEventSupportedGet((byte)type), ct).ConfigureAwait(false);
                    if (events.IsFailure) continue;
                    supportedEvents.Add((type, events.Value!.SupportedEvents));
                    foreach (var (id, metadata) in events.Value.GetMetadata()) ctx.SetMetadata(id, metadata);
                    ctx.Log($"received supported notification events for {name}: {string.Join(", ", events.Value.SupportedEvents)}");
                }
            }

            // The mode belongs to the node: zwave-js stores it for the root device only, and endpoints use that.
            var mode = NotificationCc.GetNotificationMode(ctx.GetValue(NotificationCc.NotificationMode(ep)))
                ?? NotificationCc.GetNotificationMode(ctx.GetValue(NotificationCc.NotificationMode()));
            if (mode is null)
            {
                mode = await DetermineNotificationModeAsync(ctx, supportedEvents, ct).ConfigureAwait(false);
            }
            ctx.SetValue(NotificationCc.NotificationMode(ep), mode);

            await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
            if (mode == "push")
            {
                foreach (var type in types)
                {
                    ctx.Log($"enabling notifications for {NotificationTables.GetName(type)}...");
                    await ctx.SendAsync(new NotificationSet((byte)type, true), ct).ConfigureAwait(false);
                }
            }
        }

        if (ctx.Version == 1 || supportsV1Alarm)
        {
            ctx.SetMetadata(NotificationCc.AlarmType(ep), NotificationCc.AlarmTypeMetadata);
            ctx.SetMetadata(NotificationCc.AlarmLevel(ep), NotificationCc.AlarmLevelMetadata);
        }

        InitIdleValues(ctx);
        return Result.Success();
    }

    public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
    {
        var ep = ctx.EndpointIndex;
        foreach (var type in NotificationCc.ToIntList(ctx.GetValue(NotificationCc.SupportedNotificationTypes(ep))) ?? [])
        {
            ctx.Log($"querying notification status for {NotificationTables.GetName(type)}...");
            await GetInternalAsync(ctx, new NotificationGet((byte)type), ct).ConfigureAwait(false);
        }
        ctx.SetValue(NotificationCc.LastRefresh(ep), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return Result.Success();
    }

    /// <summary>zwave-js <c>getInternal</c>: a 0xFE event ("unknown event") in a Get response means the type is idle.</summary>
    private static async Task<NotificationReport?> GetInternalAsync(ICcInterviewContext ctx, NotificationGet get, CancellationToken ct)
    {
        // The driver stores the response's values before we see it; remember the "unknown" bucket so a 0xFE
        // answer does not leave an unknown value behind.
        ValueId? bucket = get.NotificationType is { } t && NotificationTables.Get(t) is { } n
            ? NotificationCc.UnknownNotificationVariable(n.Name, ctx.EndpointIndex)
            : null;
        var previous = bucket is { } b ? ctx.GetValue(b) : null;

        var response = await ctx.GetAsync(get, ct).ConfigureAwait(false);
        if (response.IsFailure) return null;
        var report = response.Value!;
        if (report.NotificationEvent == 0xFE && report.NotificationType is { } type)
        {
            if (bucket is { } id && NotificationTables.Get(type) is not null) ctx.SetValue(id, previous);
            foreach (var update in report.AsGetResponse().ResolveValues(new InterviewView(ctx), ctx.Version)) ctx.SetValue(update.Id, update.Value);
        }
        return report;
    }

    private static async Task<string> DetermineNotificationModeAsync(ICcInterviewContext ctx, List<(int Type, IReadOnlyList<int> Events)> supportedEvents,
        CancellationToken ct)
    {
        // SDS14223: without Association CC, the node implements pull mode.
        // (An endpoint without it still belongs to a node that may have it.)
        if (!ctx.Supports(CommandClasses.Association) && ctx.GetValue(Management.AssociationCc.GroupCount()) is null) return "pull";
        // The association groups tell whether the node sends Notification Reports by itself.
        if (IssuesNotifications(ctx) is { } issues) return issues ? "push" : "pull";
        ctx.Log("determining whether this node is pull or push...");
        foreach (var (type, events) in supportedEvents)
        {
            if (events.Count == 0) continue;
            await ctx.SendAsync(new NotificationSet((byte)type, true), ct).ConfigureAwait(false);
            var response = await GetInternalAsync(ctx, new NotificationGet((byte)type, (byte)events[0]), ct).ConfigureAwait(false);
            switch (response?.NotificationStatus)
            {
                case 0xFF:
                    return "push";
                case 0xFE or 0x00:
                    return "pull";
            }
        }
        // Assume push when everything failed (e.g. V1/V2): pull would make the node repeat old notifications.
        return "push";
    }

    /// <summary>
    /// Whether an association group of the root device issues Notification Reports; null when no group's command list is
    /// known (no AGI CC, or its interview got no answer), so the mode has to be tested.
    /// </summary>
    private static bool? IssuesNotifications(ICcInterviewContext ctx)
    {
        var groups = Math.Max(Management.MultiChannelAssociationCc.GroupCountCached(ctx.GetValue), Management.AssociationCc.GroupCountCached(ctx.GetValue));
        bool? result = null;
        for (var group = 1; group <= groups; group++)
        {
            if (ctx.GetValue(Management.AssociationGroupInfoCc.IssuedCommands(group)) is not IReadOnlyDictionary<CommandClasses, IReadOnlyList<byte>> issued) continue;
            if (issued.TryGetValue(CommandClasses.Notification, out var commands) && commands.Contains(NotificationCc.Report)) return true;
            result = false;
        }
        return result;
    }

    /// <summary>zwave-js <c>initNotificationIdleValues</c>, plus the synthetic door values' metadata (auto-created there).</summary>
    private static void InitIdleValues(ICcInterviewContext ctx)
    {
        var ep = ctx.EndpointIndex;
        foreach (var type in NotificationCc.ToIntList(ctx.GetValue(NotificationCc.SupportedNotificationTypes(ep))) ?? [])
        {
            var notification = NotificationTables.Get(type);
            if (notification is null) continue;
            var events = NotificationCc.ToIntList(ctx.GetValue(NotificationCc.SupportedNotificationEvents(type, ep)));
            if (events is null) continue;
            if (type == 0x06 && events.Contains(0x16) && events.Contains(0x17))
            {
                ctx.SetMetadata(NotificationCc.OpeningState(ep), NotificationCc.OpeningStateMetadata);
                ctx.SetMetadata(NotificationCc.DoorStateSimple(ep), NotificationCc.DoorStateSimpleMetadata);
            }
            foreach (var variable in notification.Variables)
            {
                if (!variable.Idle || !variable.States.Keys.Any(events.Contains)) continue;
                var id = NotificationCc.NotificationVariable(notification.Name, variable.Name, ep);
                if (ctx.GetValue(id) is null) ctx.SetValue(id, 0);
            }
        }
    }

    private sealed class InterviewView(ICcInterviewContext ctx) : INotificationValueView
    {
        public object? GetValue(ValueId id) => ctx.GetValue(id);

        // The interview context cannot read metadata; the caller only uses the values.
        public ValueMetadata? GetMetadata(ValueId id) => null;

        public bool SupportsCc(CommandClasses cc) => ctx.Supports(cc);
    }
}
