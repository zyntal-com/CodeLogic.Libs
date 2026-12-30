using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// From the Z-Wave specification (Release 2024A, section 2.2.99); zwave-js does not have this command class.

/// <summary>The common AV keys (1 to 40). The other numbers of the specification can be sent as well.</summary>
public enum SimpleAVKey : ushort
{
    /// <summary>Mute.</summary>
    Mute = 1,
    /// <summary>Volume Down.</summary>
    VolumeDown = 2,
    /// <summary>Volume Up.</summary>
    VolumeUp = 3,
    /// <summary>Channel Up.</summary>
    ChannelUp = 4,
    /// <summary>Channel Down.</summary>
    ChannelDown = 5,
    /// <summary>Digit 0.</summary>
    Digit0 = 6,
    /// <summary>Digit 1.</summary>
    Digit1 = 7,
    /// <summary>Digit 2.</summary>
    Digit2 = 8,
    /// <summary>Digit 3.</summary>
    Digit3 = 9,
    /// <summary>Digit 4.</summary>
    Digit4 = 10,
    /// <summary>Digit 5.</summary>
    Digit5 = 11,
    /// <summary>Digit 6.</summary>
    Digit6 = 12,
    /// <summary>Digit 7.</summary>
    Digit7 = 13,
    /// <summary>Digit 8.</summary>
    Digit8 = 14,
    /// <summary>Digit 9.</summary>
    Digit9 = 15,
    /// <summary>Last Channel.</summary>
    LastChannel = 16,
    /// <summary>Display.</summary>
    Display = 17,
    /// <summary>Favorite Channel.</summary>
    FavoriteChannel = 18,
    /// <summary>Play.</summary>
    Play = 19,
    /// <summary>Stop.</summary>
    Stop = 20,
    /// <summary>Pause.</summary>
    Pause = 21,
    /// <summary>Fast Forward.</summary>
    FastForward = 22,
    /// <summary>Rewind.</summary>
    Rewind = 23,
    /// <summary>Instant Replay.</summary>
    InstantReplay = 24,
    /// <summary>Record.</summary>
    Record = 25,
    /// <summary>Ac 3.</summary>
    Ac3 = 26,
    /// <summary>Pvr Menu.</summary>
    PvrMenu = 27,
    /// <summary>Guide.</summary>
    Guide = 28,
    /// <summary>Menu.</summary>
    Menu = 29,
    /// <summary>Menu Up.</summary>
    MenuUp = 30,
    /// <summary>Menu Down.</summary>
    MenuDown = 31,
    /// <summary>Menu Left.</summary>
    MenuLeft = 32,
    /// <summary>Menu Right.</summary>
    MenuRight = 33,
    /// <summary>Page Up.</summary>
    PageUp = 34,
    /// <summary>Page Down.</summary>
    PageDown = 35,
    /// <summary>Select.</summary>
    Select = 36,
    /// <summary>Exit.</summary>
    Exit = 37,
    /// <summary>Input.</summary>
    Input = 38,
    /// <summary>Power.</summary>
    Power = 39,
    /// <summary>Enter Channel.</summary>
    EnterChannel = 40,
}

/// <summary>What happens to a key.</summary>
public enum SimpleAVKeyAction : byte
{
    /// <summary>It is pressed.</summary>
    KeyDown = 0x00,
    /// <summary>It is released.</summary>
    KeyUp = 0x01,
    /// <summary>It is still held; sent every 100–200 ms.</summary>
    KeepAlive = 0x02,
}

/// <summary>Simple AV Control CC (0x94): the keys of a remote control, for TVs, amplifiers and similar.</summary>
public static class SimpleAVControlCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;
    /// <summary>Supported Get.</summary>
    public const byte SupportedGet = 0x04;
    /// <summary>Supported Report.</summary>
    public const byte SupportedReport = 0x05;

    private static int _sequence = Random.Shared.Next(256);

    /// <summary>"supportedKeys": the numbers of the keys the device knows.</summary>
    public static ValueId SupportedKeys(byte endpoint = 0) => new(CommandClasses.SimpleAVControl, endpoint, "supportedKeys");
    /// <summary>"key" (write-only): presses a key, by number.</summary>
    public static ValueId Key(byte endpoint = 0) => new(CommandClasses.SimpleAVControl, endpoint, "key");

    /// <summary>The name of a key; its number for those that are not in <see cref="SimpleAVKey"/>.</summary>
    public static string KeyName(int key) =>
        key is >= 0 and <= ushort.MaxValue && Enum.IsDefined((SimpleAVKey)key) ? ((SimpleAVKey)key).ToString() : $"Key {Cch.Key(key)}";

    /// <summary>Metadata of "key".</summary>
    /// <param name="supportedKeys">The keys of the device.</param>
    public static ValueMetadata KeyMetadata(IEnumerable<int> supportedKeys) => ValueMetadata.WriteOnly(ValueKind.Number, "Press key") with
    {
        Min = 1,
        Max = ushort.MaxValue,
        States = supportedKeys.ToDictionary(k => (long)k, KeyName),
    };

    /// <summary>The next sequence number. Devices ignore a command with the number of the one before.</summary>
    public static byte NextSequenceNumber() => (byte)Interlocked.Increment(ref _sequence);

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.SimpleAVControl, 4, new Dictionary<byte, CcParser>
    {
        [Set] = SimpleAVControlSet.Parse,
        [Get] = (_, _) => new SimpleAVControlGet(),
        [Report] = (f, _) => new SimpleAVControlReport(f.Reader().ReadByte()),
        [SupportedGet] = (f, _) => new SimpleAVControlSupportedGet(f.Reader().ReadByte()),
        [SupportedReport] = SimpleAVControlSupportedReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = (id, value, _) => id.Property == "key"
            ? new SimpleAVControlSet(SimpleAVKeyAction.KeyDown, [(ushort)Sg2.InRange(value, 1, ushort.MaxValue, "Key")])
            : null,
    };

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("querying supported AV keys...");
            var count = await ctx.GetAsync(new SimpleAVControlGet(), ct).ConfigureAwait(false);
            if (count.IsFailure) return count.Ok();
            var mask = new List<byte>();
            for (var i = 1; i <= count.Value!.ReportCount; i++)
            {
                var report = await ctx.GetAsync(new SimpleAVControlSupportedGet((byte)i), ct).ConfigureAwait(false);
                if (report.IsFailure) return report.Ok(); // the keys of later reports are counted from the end of this one
                mask.AddRange(report.Value!.BitMask);
            }
            IReadOnlyList<int> keys = [.. Sg2.FromBitMask([.. mask]).Select(bit => bit + 1)];
            ctx.SetValue(SupportedKeys(ctx.EndpointIndex), keys);
            ctx.SetMetadata(Key(ctx.EndpointIndex), KeyMetadata(keys));
            ctx.Log($"received {keys.Count} supported AV keys");
            return Result.Success();
        }
    }
}

/// <summary>Presses, holds or releases keys.</summary>
/// <param name="action">What happens to the keys.</param>
/// <param name="keys">The keys, in order (see <see cref="SimpleAVKey"/>).</param>
/// <param name="sequenceNumber">The sequence number, or null for the next one.</param>
public sealed class SimpleAVControlSet(SimpleAVKeyAction action, IReadOnlyList<ushort> keys, byte? sequenceNumber = null) : CommandClass
{
    /// <summary>Creates a command for one key.</summary>
    /// <param name="key">The key.</param>
    /// <param name="action">What happens to it.</param>
    public SimpleAVControlSet(SimpleAVKey key, SimpleAVKeyAction action = SimpleAVKeyAction.KeyDown) : this(action, [(ushort)key]) { }

    /// <summary>What happens to the keys.</summary>
    public SimpleAVKeyAction Action => action;

    /// <summary>The keys.</summary>
    public IReadOnlyList<ushort> Keys => keys;

    /// <summary>The sequence number. It stays the same when the command is sent again.</summary>
    public byte SequenceNumber { get; } = sequenceNumber ?? SimpleAVControlCc.NextSequenceNumber();

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SimpleAVControl;

    /// <inheritdoc/>
    public override byte Command => SimpleAVControlCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(SequenceNumber).Byte((byte)((byte)action & 0x07)).UInt16(0); // two reserved bytes
        foreach (var key in keys) writer.UInt16(key);
    }

    internal static SimpleAVControlSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var sequence = r.ReadByte();
        var action = (SimpleAVKeyAction)(r.ReadByte() & 0x07);
        r.ReadUInt16();
        var keys = new List<ushort>();
        while (r.Remaining >= 2) keys.Add(r.ReadUInt16());
        return new SimpleAVControlSet(action, keys, sequence);
    }
}

/// <summary>Asks how many reports the list of supported keys needs.</summary>
public sealed class SimpleAVControlGet : CcGet<SimpleAVControlReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SimpleAVControl;

    /// <inheritdoc/>
    public override byte Command => SimpleAVControlCc.Get;
}

/// <summary>How many reports the list of supported keys needs.</summary>
/// <param name="reportCount">The number of reports.</param>
public sealed class SimpleAVControlReport(byte reportCount) : CommandClass
{
    /// <summary>The number of reports.</summary>
    public byte ReportCount => reportCount;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SimpleAVControl;

    /// <inheritdoc/>
    public override byte Command => SimpleAVControlCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(reportCount);
}

/// <summary>Asks for one report of the supported keys.</summary>
/// <param name="reportNumber">The report, from 1.</param>
public sealed class SimpleAVControlSupportedGet(byte reportNumber) : CcGet<SimpleAVControlSupportedReport>
{
    /// <summary>The report, from 1.</summary>
    public byte ReportNumber => reportNumber;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SimpleAVControl;

    /// <inheritdoc/>
    public override byte Command => SimpleAVControlCc.SupportedGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(reportNumber);

    /// <inheritdoc/>
    protected override bool Matches(SimpleAVControlSupportedReport report) => report.ReportNumber == reportNumber;
}

/// <summary>A part of the supported keys.</summary>
/// <param name="reportNumber">The report, from 1.</param>
/// <param name="bitMask">One bit per key. The first bit of report 1 is key 1; later reports go on where the one before ended.</param>
public sealed class SimpleAVControlSupportedReport(byte reportNumber, byte[] bitMask) : CommandClass
{
    /// <summary>The report, from 1.</summary>
    public byte ReportNumber => reportNumber;

    /// <summary>One bit per key.</summary>
    public byte[] BitMask => bitMask;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SimpleAVControl;

    /// <inheritdoc/>
    public override byte Command => SimpleAVControlCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(reportNumber).Bytes(bitMask);

    internal static SimpleAVControlSupportedReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new SimpleAVControlSupportedReport(r.ReadByte(), r.ReadRest().ToArray());
    }
}
