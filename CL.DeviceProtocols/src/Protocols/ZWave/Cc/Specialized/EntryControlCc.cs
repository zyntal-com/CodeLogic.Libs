using System.Text;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/EntryControlCC.ts (implemented version 1).

/// <summary>Entry Control CC (0x6F): keypads and other entry devices that send entered codes and actions.</summary>
public static class EntryControlCc
{
    /// <summary>Notification.</summary>
    public const byte Notification = 0x01;
    /// <summary>Key Supported Get.</summary>
    public const byte KeySupportedGet = 0x02;
    /// <summary>Key Supported Report.</summary>
    public const byte KeySupportedReport = 0x03;
    /// <summary>Event Supported Get.</summary>
    public const byte EventSupportedGet = 0x04;
    /// <summary>Event Supported Report.</summary>
    public const byte EventSupportedReport = 0x05;
    /// <summary>Configuration Set.</summary>
    public const byte ConfigurationSet = 0x06;
    /// <summary>Configuration Get.</summary>
    public const byte ConfigurationGet = 0x07;
    /// <summary>Configuration Report.</summary>
    public const byte ConfigurationReport = 0x08;

    /// <summary>"keyCacheSize".</summary>
    public static ValueId KeyCacheSize(byte endpoint = 0) => new(CommandClasses.EntryControl, endpoint, "keyCacheSize");
    /// <summary>"keyCacheTimeout".</summary>
    public static ValueId KeyCacheTimeout(byte endpoint = 0) => new(CommandClasses.EntryControl, endpoint, "keyCacheTimeout");
    /// <summary>"supportedDataTypes" (internal, int[] of <see cref="EntryControlDataType"/>).</summary>
    public static ValueId SupportedDataTypes(byte endpoint = 0) => new(CommandClasses.EntryControl, endpoint, "supportedDataTypes");
    /// <summary>"supportedEventTypes" (internal, int[] of <see cref="EntryControlEventType"/>).</summary>
    public static ValueId SupportedEventTypes(byte endpoint = 0) => new(CommandClasses.EntryControl, endpoint, "supportedEventTypes");
    /// <summary>"supportedKeys" (internal).</summary>
    public static ValueId SupportedKeys(byte endpoint = 0) => new(CommandClasses.EntryControl, endpoint, "supportedKeys");

    /// <summary>
    /// The event raised for an Entry Control Notification. zwave-js emits it as the node's "notification" event
    /// rather than a value; here it is a stateless value with this property.
    /// </summary>
    public static ValueId NotificationEvent(byte endpoint = 0) => new(CommandClasses.EntryControl, endpoint, "notification");

    /// <summary>Metadata of "keyCacheSize" (min/max updated from the Event Supported Report).</summary>
    public static ValueMetadata KeyCacheSizeMetadata(double min = 1, double max = 32) => ValueMetadata.Number("Key cache size", min, max) with
    {
        Description = "Number of character that must be stored before sending",
    };

    /// <summary>Metadata of "keyCacheTimeout" (min/max updated from the Event Supported Report).</summary>
    public static ValueMetadata KeyCacheTimeoutMetadata(double min = 1, double max = 10) => ValueMetadata.Number("Key cache timeout", min, max, "seconds") with
    {
        Description = "How long the key cache must wait for additional characters",
    };

    /// <summary>Labels of the event types (zwave-js <c>entryControlEventTypeLabels</c>).</summary>
    public static IReadOnlyDictionary<EntryControlEventType, string> EventTypeLabels { get; } = new Dictionary<EntryControlEventType, string>
    {
        [EntryControlEventType.Caching] = "Caching",
        [EntryControlEventType.CachedKeys] = "Cached keys",
        [EntryControlEventType.Enter] = "Enter",
        [EntryControlEventType.DisarmAll] = "Disarm all",
        [EntryControlEventType.ArmAll] = "Arm all",
        [EntryControlEventType.ArmAway] = "Away",
        [EntryControlEventType.ArmHome] = "Home",
        [EntryControlEventType.ExitDelay] = "Arm delay",
        [EntryControlEventType.Arm1] = "Arm zone 1",
        [EntryControlEventType.Arm2] = "Arm zone 2",
        [EntryControlEventType.Arm3] = "Arm zone 3",
        [EntryControlEventType.Arm4] = "Arm zone 4",
        [EntryControlEventType.Arm5] = "Arm zone 5",
        [EntryControlEventType.Arm6] = "Arm zone 6",
        [EntryControlEventType.Rfid] = "RFID",
        [EntryControlEventType.Bell] = "Bell",
        [EntryControlEventType.Fire] = "Fire",
        [EntryControlEventType.Police] = "Police",
        [EntryControlEventType.AlertPanic] = "Panic alert",
        [EntryControlEventType.AlertMedical] = "Medical alert",
        [EntryControlEventType.GateOpen] = "Open gate",
        [EntryControlEventType.GateClose] = "Close gate",
        [EntryControlEventType.Lock] = "Lock",
        [EntryControlEventType.Unlock] = "Unlock",
        [EntryControlEventType.Test] = "Test",
        [EntryControlEventType.Cancel] = "Cancel",
    };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.EntryControl, 1, new Dictionary<byte, CcParser>
    {
        [Notification] = EntryControlNotification.Parse,
        [KeySupportedGet] = (_, _) => new EntryControlKeySupportedGet(),
        [KeySupportedReport] = EntryControlKeySupportedReport.Parse,
        [EventSupportedGet] = (_, _) => new EntryControlEventSupportedGet(),
        [EventSupportedReport] = EntryControlEventSupportedReport.Parse,
        [ConfigurationSet] = EntryControlConfigurationSet.Parse,
        [ConfigurationGet] = (_, _) => new EntryControlConfigurationGet(),
        [ConfigurationReport] = EntryControlConfigurationReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = (id, value, options) =>
        {
            // Both settings go out together. As in zwave-js, a new size resets the timeout to its default of 2 s.
            if (id.Property == "keyCacheSize") return new EntryControlConfigurationSet(Sg1.ToByte(value, "The key cache size", 1, 32), 2);
            if (id.Property == "keyCacheTimeout")
            {
                var timeout = Sg1.ToByte(value, "The key cache timeout");
                if (Sg1.Stored(options)(KeyCacheSize(id.Endpoint)) is not { } size)
                    throw new ArgumentException("The \"keyCacheTimeout\" property cannot be changed before the key cache size is known!");
                return new EntryControlConfigurationSet(Sg1.ToByte(size, "The key cache size", 1, 32), timeout);
            }
            return null;
        },
        PollValue = id => id.Property is "keyCacheSize" or "keyCacheTimeout" ? new EntryControlConfigurationGet() : null,
    };

    private sealed class Interviewer : ICcInterviewer
    {
        public IReadOnlyList<CommandClasses> DependsOn { get; } =
            [CommandClasses.Association, CommandClasses.MultiChannelAssociation, CommandClasses.AssociationGroupInformation];

        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("Interviewing Entry Control...");
            await Management.AssociationLifeline.AssignGroupSendingAsync(ctx, CommandClasses.EntryControl, Notification, ct).ConfigureAwait(false);

            ctx.Log("requesting entry control supported keys...");
            var keys = await ctx.GetAsync(new EntryControlKeySupportedGet(), ct).ConfigureAwait(false);
            if (keys.IsSuccess)
                ctx.Log($"received entry control supported keys: {string.Join(",", keys.Value!.SupportedKeys)}");

            ctx.SetMetadata(KeyCacheSize(ctx.EndpointIndex), KeyCacheSizeMetadata());
            ctx.SetMetadata(KeyCacheTimeout(ctx.EndpointIndex), KeyCacheTimeoutMetadata());

            ctx.Log("requesting entry control supported events...");
            var events = await ctx.GetAsync(new EntryControlEventSupportedGet(), ct).ConfigureAwait(false);
            if (events.IsSuccess)
            {
                var e = events.Value!;
                ctx.SetMetadata(KeyCacheSize(ctx.EndpointIndex), KeyCacheSizeMetadata(e.MinKeyCacheSize, e.MaxKeyCacheSize));
                ctx.SetMetadata(KeyCacheTimeout(ctx.EndpointIndex), KeyCacheTimeoutMetadata(e.MinKeyCacheTimeout, e.MaxKeyCacheTimeout));
                ctx.Log($"""
                    received entry control supported keys:
                    data types:            {string.Join(",", e.SupportedDataTypes)}
                    event types:           {string.Join(",", e.SupportedEventTypes)}
                    min key cache size:    {e.MinKeyCacheSize}
                    max key cache size:    {e.MaxKeyCacheSize}
                    min key cache timeout: {e.MinKeyCacheTimeout} seconds
                    max key cache timeout: {e.MaxKeyCacheTimeout} seconds
                    """);
            }

            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("requesting entry control configuration...");
            var conf = await ctx.GetAsync(new EntryControlConfigurationGet(), ct).ConfigureAwait(false);
            if (conf.IsSuccess)
                ctx.Log($"received entry control configuration:\nkey cache size:    {conf.Value!.KeyCacheSize}\nkey cache timeout: {conf.Value.KeyCacheTimeout} seconds");
            return Result.Success();
        }
    }
}

/// <summary>Entry Control data types.</summary>
public enum EntryControlDataType : byte
{
    /// <summary>No data.</summary>
    None = 0x00,
    /// <summary>1 to 32 bytes of binary data.</summary>
    Raw = 0x01,
    /// <summary>1 to 32 ASCII characters.</summary>
    Ascii = 0x02,
    /// <summary>A 16-byte MD5 hash.</summary>
    Md5 = 0x03,
}

/// <summary>Entry Control event types.</summary>
public enum EntryControlEventType : byte
{
    /// <summary>Caching.</summary>
    Caching = 0x00,
    /// <summary>Cached keys.</summary>
    CachedKeys = 0x01,
    /// <summary>Enter.</summary>
    Enter = 0x02,
    /// <summary>Disarm all.</summary>
    DisarmAll = 0x03,
    /// <summary>Arm all.</summary>
    ArmAll = 0x04,
    /// <summary>Arm away.</summary>
    ArmAway = 0x05,
    /// <summary>Arm home.</summary>
    ArmHome = 0x06,
    /// <summary>Exit delay.</summary>
    ExitDelay = 0x07,
    /// <summary>Arm zone 1.</summary>
    Arm1 = 0x08,
    /// <summary>Arm zone 2.</summary>
    Arm2 = 0x09,
    /// <summary>Arm zone 3.</summary>
    Arm3 = 0x0A,
    /// <summary>Arm zone 4.</summary>
    Arm4 = 0x0B,
    /// <summary>Arm zone 5.</summary>
    Arm5 = 0x0C,
    /// <summary>Arm zone 6.</summary>
    Arm6 = 0x0D,
    /// <summary>RFID.</summary>
    Rfid = 0x0E,
    /// <summary>Bell.</summary>
    Bell = 0x0F,
    /// <summary>Fire.</summary>
    Fire = 0x10,
    /// <summary>Police.</summary>
    Police = 0x11,
    /// <summary>Panic alert.</summary>
    AlertPanic = 0x12,
    /// <summary>Medical alert.</summary>
    AlertMedical = 0x13,
    /// <summary>Open gate.</summary>
    GateOpen = 0x14,
    /// <summary>Close gate.</summary>
    GateClose = 0x15,
    /// <summary>Lock.</summary>
    Lock = 0x16,
    /// <summary>Unlock.</summary>
    Unlock = 0x17,
    /// <summary>Test.</summary>
    Test = 0x18,
    /// <summary>Cancel.</summary>
    Cancel = 0x19,
}

/// <summary>
/// The arguments of an Entry Control notification event (zwave-js <c>ZWaveNotificationCallbackArgs_EntryControlCC</c>).
/// The event data of <see cref="EntryControlEventType.CachedKeys"/> and <see cref="EntryControlEventType.Enter"/> is
/// likely a PIN and is masked in <see cref="ToString"/>.
/// </summary>
/// <param name="EventType">The event.</param>
/// <param name="DataType">The kind of <paramref name="EventData"/>.</param>
/// <param name="EventData">A string (ASCII) or byte array (raw, MD5), or null.</param>
public sealed record EntryControlNotificationArgs(EntryControlEventType EventType, EntryControlDataType DataType, object? EventData)
{
    /// <summary>The event label.</summary>
    public string EventTypeLabel => EntryControlCc.EventTypeLabels.GetValueOrDefault(EventType, $"Unknown (0x{(byte)EventType:X2})");

    /// <summary>The data type label.</summary>
    public string DataTypeLabel => DataType.ToString();

    /// <inheritdoc/>
    public override string ToString() =>
        $"{EventTypeLabel} ({DataTypeLabel}{(EventData is null ? "" : $", {EntryControlNotification.FormatEventData(EventType, EventData)}")})";
}

/// <summary>A key or event from the entry device.</summary>
/// <param name="sequenceNumber">Sequence number.</param>
/// <param name="dataType">The kind of <paramref name="eventData"/>.</param>
/// <param name="eventType">The event.</param>
/// <param name="eventData">A string (ASCII) or byte array (raw, MD5), or null.</param>
public sealed class EntryControlNotification(byte sequenceNumber, EntryControlDataType dataType, EntryControlEventType eventType, object? eventData = null)
    : CommandClass
{
    /// <summary>Sequence number.</summary>
    public byte SequenceNumber => sequenceNumber;

    /// <summary>The kind of event data.</summary>
    public EntryControlDataType DataType => dataType;

    /// <summary>The event.</summary>
    public EntryControlEventType EventType => eventType;

    /// <summary>A string (ASCII) or byte array (raw, MD5), or null. May be a user's PIN: do not log.</summary>
    public object? EventData => eventData;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.EntryControl;

    /// <inheritdoc/>
    public override byte Command => EntryControlCc.Notification;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        byte[] data = eventData switch
        {
            string s => Encoding.ASCII.GetBytes(s),
            byte[] b => b,
            null => [],
            _ => throw new ArgumentException("The event data must be a string or a byte array."),
        };
        if (data.Length > 32 || (dataType == EntryControlDataType.Md5 && data.Length != 16))
            throw new ArgumentException("Invalid event data length");
        if (dataType == EntryControlDataType.Ascii && data.Length > 0)
        {
            var padded = new byte[(data.Length + 15) / 16 * 16];
            Array.Fill(padded, (byte)0xFF);
            data.CopyTo(padded, 0);
            data = padded;
        }
        writer.Byte(sequenceNumber).Byte((byte)((byte)dataType & 0b11)).Byte((byte)eventType).Byte((byte)data.Length).Bytes(data);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("notification"), new EntryControlNotificationArgs(eventType, dataType, eventData),
            new ValueMetadata { Label = "Entry Control notification", Stateless = true }, IsEvent: true);
    }

    /// <inheritdoc/>
    public override string ToString() =>
        $"{base.ToString()}: sequence {sequenceNumber}, {dataType}, {eventType}{(eventData is null ? "" : $", data {FormatEventData(eventType, eventData)}")}";

    /// <summary>Event data for logs: masked for cached keys and enter, which likely carry a PIN.</summary>
    internal static string FormatEventData(EntryControlEventType eventType, object eventData)
    {
        var length = eventData switch { string s => s.Length, byte[] b => b.Length, _ => 0 };
        if (eventType is EntryControlEventType.CachedKeys or EntryControlEventType.Enter) return new string('*', length);
        return eventData switch { string s => s, byte[] b => "0x" + Convert.ToHexStringLower(b), _ => "" };
    }

    internal static EntryControlNotification Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var sequenceNumber = r.ReadByte();
        var dataType = (EntryControlDataType)(r.ReadByte() & 0b11);
        var eventType = (EntryControlEventType)r.ReadByte();
        var length = r.ReadByte();
        if (length > 32) throw new ArgumentException("Invalid event data length.");
        var data = r.ReadBytes(length);
        object? eventData = null;
        if (length > 0)
        {
            eventData = data.ToArray();
            var loose = context.GetQuirks(frame.NodeId).LooseKeypadData;
            switch (dataType)
            {
                case EntryControlDataType.Raw:
                    break;
                case EntryControlDataType.Ascii:
                    var end = data.Length;
                    while (end > 0 && data[end - 1] == 0xFF) end--;
                    if (end == 0 && !loose) throw new ArgumentException("The ASCII event data contains only padding.");
                    var chars = new char[end];
                    for (var i = 0; i < end; i++)
                    {
                        if (data[i] > 0x7F && !loose) throw new ArgumentException("The ASCII event data contains non-ASCII characters.");
                        chars[i] = (char)(data[i] & 0x7F);
                    }
                    eventData = StripControlCharacters(new string(chars));
                    break;
                case EntryControlDataType.Md5:
                    if (length != 16 && !loose) throw new ArgumentException("MD5 event data must be 16 bytes long.");
                    break;
                case EntryControlDataType.None:
                    break;
            }
        }
        else
        {
            dataType = EntryControlDataType.None;
        }
        return new EntryControlNotification(sequenceNumber, dataType, eventType, eventData);
    }

    // zwave-js stripControlCharacters: cut at the first NUL, drop C0/DEL/C1 control characters.
    private static string StripControlCharacters(string s)
    {
        var nul = s.IndexOf('\0');
        if (nul >= 0) s = s[..nul];
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            if (!(c < 0x20 || (c >= 0x7F && c <= 0x9F))) sb.Append(c);
        return sb.ToString();
    }
}

/// <summary>Asks for the supported keys.</summary>
public sealed class EntryControlKeySupportedGet : CcGet<EntryControlKeySupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.EntryControl;

    /// <inheritdoc/>
    public override byte Command => EntryControlCc.KeySupportedGet;
}

/// <summary>The supported keys (ASCII codes).</summary>
/// <param name="supportedKeys">Supported ASCII key codes.</param>
public sealed class EntryControlKeySupportedReport(IReadOnlyList<int> supportedKeys) : CommandClass
{
    /// <summary>Supported ASCII key codes.</summary>
    public IReadOnlyList<int> SupportedKeys => supportedKeys;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.EntryControl;

    /// <inheritdoc/>
    public override byte Command => EntryControlCc.KeySupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var mask = BitMask.Encode(supportedKeys, supportedKeys.DefaultIfEmpty().Max(), 0);
        writer.Byte((byte)mask.Length).Bytes(mask);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportedKeys"), supportedKeys);
    }

    internal static EntryControlKeySupportedReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var length = r.ReadByte();
        return new EntryControlKeySupportedReport(BitMask.Parse(r.ReadBytes(length), 0));
    }
}

/// <summary>Asks for the supported data types, events and key cache limits.</summary>
public sealed class EntryControlEventSupportedGet : CcGet<EntryControlEventSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.EntryControl;

    /// <inheritdoc/>
    public override byte Command => EntryControlCc.EventSupportedGet;
}

/// <summary>The supported data types, events and key cache limits.</summary>
/// <param name="supportedDataTypes">Supported data types.</param>
/// <param name="supportedEventTypes">Supported event types.</param>
/// <param name="minKeyCacheSize">Minimum key cache size (1–32).</param>
/// <param name="maxKeyCacheSize">Maximum key cache size (up to 32).</param>
/// <param name="minKeyCacheTimeout">Minimum key cache timeout in seconds.</param>
/// <param name="maxKeyCacheTimeout">Maximum key cache timeout in seconds.</param>
public sealed class EntryControlEventSupportedReport(
    IReadOnlyList<EntryControlDataType> supportedDataTypes,
    IReadOnlyList<EntryControlEventType> supportedEventTypes,
    byte minKeyCacheSize, byte maxKeyCacheSize, byte minKeyCacheTimeout, byte maxKeyCacheTimeout) : CommandClass
{
    /// <summary>Supported data types.</summary>
    public IReadOnlyList<EntryControlDataType> SupportedDataTypes => supportedDataTypes;

    /// <summary>Supported event types.</summary>
    public IReadOnlyList<EntryControlEventType> SupportedEventTypes => supportedEventTypes;

    /// <summary>Minimum key cache size.</summary>
    public byte MinKeyCacheSize => minKeyCacheSize;

    /// <summary>Maximum key cache size.</summary>
    public byte MaxKeyCacheSize => maxKeyCacheSize;

    /// <summary>Minimum key cache timeout in seconds.</summary>
    public byte MinKeyCacheTimeout => minKeyCacheTimeout;

    /// <summary>Maximum key cache timeout in seconds.</summary>
    public byte MaxKeyCacheTimeout => maxKeyCacheTimeout;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.EntryControl;

    /// <inheritdoc/>
    public override byte Command => EntryControlCc.EventSupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var dataTypes = supportedDataTypes.Select(t => (int)t).ToList();
        var eventTypes = supportedEventTypes.Select(t => (int)t).ToList();
        var dt = BitMask.Encode(dataTypes, dataTypes.DefaultIfEmpty().Max(), 0);
        var et = BitMask.Encode(eventTypes, eventTypes.DefaultIfEmpty().Max(), 0);
        writer.Byte((byte)dt.Length).Bytes(dt).Byte((byte)et.Length).Bytes(et)
            .Byte(minKeyCacheSize).Byte(maxKeyCacheSize).Byte(minKeyCacheTimeout).Byte(maxKeyCacheTimeout);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("supportedDataTypes"), Sg1.Ints(supportedDataTypes));
        yield return new ValueUpdate(Value("supportedEventTypes"), Sg1.Ints(supportedEventTypes));
    }

    internal static EntryControlEventSupportedReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var dataTypeLength = r.ReadByte() & 0b11;
        var dataTypes = BitMask.Parse(r.ReadBytes(dataTypeLength), 0).Select(v => (EntryControlDataType)v).ToList();
        var eventTypeLength = r.ReadByte() & 0b11111;
        var eventTypes = BitMask.Parse(r.ReadBytes(eventTypeLength), 0).Select(v => (EntryControlEventType)v).ToList();
        var minSize = r.ReadByte();
        var maxSize = r.ReadByte();
        var minTimeout = r.ReadByte();
        var maxTimeout = r.ReadByte();
        if (minSize is < 1 or > 32) throw new ArgumentException("Invalid minimum key cache size.");
        if (maxSize < minSize || maxSize > 32) throw new ArgumentException("Invalid maximum key cache size.");
        return new EntryControlEventSupportedReport(dataTypes, eventTypes, minSize, maxSize, minTimeout, maxTimeout);
    }
}

/// <summary>Configures the key cache.</summary>
/// <param name="keyCacheSize">Characters to collect before sending (1–32).</param>
/// <param name="keyCacheTimeout">Seconds to wait for more characters.</param>
public sealed class EntryControlConfigurationSet(byte keyCacheSize, byte keyCacheTimeout) : CommandClass
{
    /// <summary>Key cache size.</summary>
    public byte KeyCacheSize => keyCacheSize;

    /// <summary>Key cache timeout in seconds.</summary>
    public byte KeyCacheTimeout => keyCacheTimeout;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.EntryControl;

    /// <inheritdoc/>
    public override byte Command => EntryControlCc.ConfigurationSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(keyCacheSize).Byte(keyCacheTimeout);

    internal static EntryControlConfigurationSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var size = r.ReadByte();
        var timeout = r.ReadByte();
        if (size is < 1 or > 32) throw new ArgumentException("Invalid key cache size.");
        return new EntryControlConfigurationSet(size, timeout);
    }
}

/// <summary>Asks for the key cache configuration.</summary>
public sealed class EntryControlConfigurationGet : CcGet<EntryControlConfigurationReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.EntryControl;

    /// <inheritdoc/>
    public override byte Command => EntryControlCc.ConfigurationGet;
}

/// <summary>The key cache configuration.</summary>
/// <param name="keyCacheSize">Key cache size (1–32).</param>
/// <param name="keyCacheTimeout">Key cache timeout in seconds.</param>
public sealed class EntryControlConfigurationReport(byte keyCacheSize, byte keyCacheTimeout) : CommandClass
{
    /// <summary>Key cache size.</summary>
    public byte KeyCacheSize => keyCacheSize;

    /// <summary>Key cache timeout in seconds.</summary>
    public byte KeyCacheTimeout => keyCacheTimeout;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.EntryControl;

    /// <inheritdoc/>
    public override byte Command => EntryControlCc.ConfigurationReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(keyCacheSize).Byte(keyCacheTimeout);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        // Metadata (with the device's limits) is set during the interview; storing defaults here would undo that.
        yield return new ValueUpdate(Value("keyCacheSize"), (int)keyCacheSize);
        yield return new ValueUpdate(Value("keyCacheTimeout"), (int)keyCacheTimeout);
    }

    internal static EntryControlConfigurationReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var size = r.ReadByte();
        var timeout = r.ReadByte();
        if (size is < 1 or > 32) throw new ArgumentException("Invalid key cache size.");
        return new EntryControlConfigurationReport(size, timeout);
    }
}
