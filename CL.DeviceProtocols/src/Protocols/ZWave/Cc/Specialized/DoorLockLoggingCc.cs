using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/DoorLockLoggingCC.ts (implemented version 1).

/// <summary>Door Lock Logging event types.</summary>
public enum DoorLockLoggingEventType : byte
{
    /// <summary>Locked via access code.</summary>
    LockCode = 0x01,
    /// <summary>Unlocked via access code.</summary>
    UnlockCode = 0x02,
    /// <summary>Locked via lock button.</summary>
    LockButton = 0x03,
    /// <summary>Unlocked via unlock button.</summary>
    UnlockButton = 0x04,
    /// <summary>Out of schedule lock attempt via access code.</summary>
    LockCodeOutOfSchedule = 0x05,
    /// <summary>Out of schedule unlock attempt via access code.</summary>
    UnlockCodeOutOfSchedule = 0x06,
    /// <summary>Illegal access code entered.</summary>
    IllegalCode = 0x07,
    /// <summary>Manually locked.</summary>
    LockManual = 0x08,
    /// <summary>Manually unlocked.</summary>
    UnlockManual = 0x09,
    /// <summary>Auto locked.</summary>
    LockAuto = 0x0A,
    /// <summary>Auto unlocked.</summary>
    UnlockAuto = 0x0B,
    /// <summary>Locked via remote access code.</summary>
    LockRemoteCode = 0x0C,
    /// <summary>Unlocked via remote access code.</summary>
    UnlockRemoteCode = 0x0D,
    /// <summary>Locked via remote.</summary>
    LockRemote = 0x0E,
    /// <summary>Unlocked via remote.</summary>
    UnlockRemote = 0x0F,
    /// <summary>Out of schedule lock attempt via remote access code.</summary>
    LockRemoteCodeOutOfSchedule = 0x10,
    /// <summary>Out of schedule unlock attempt via remote access code.</summary>
    UnlockRemoteCodeOutOfSchedule = 0x11,
    /// <summary>Illegal remote access code.</summary>
    RemoteIllegalCode = 0x12,
    /// <summary>Manually locked (2).</summary>
    LockManual2 = 0x13,
    /// <summary>Manually unlocked (2).</summary>
    UnlockManual2 = 0x14,
    /// <summary>Lock secured.</summary>
    LockSecured = 0x15,
    /// <summary>Lock unsecured.</summary>
    LockUnsecured = 0x16,
    /// <summary>User code added.</summary>
    UserCodeAdded = 0x17,
    /// <summary>User code deleted.</summary>
    UserCodeDeleted = 0x18,
    /// <summary>All user codes deleted.</summary>
    AllUserCodesDeleted = 0x19,
    /// <summary>Admin code changed.</summary>
    AdminCodeChanged = 0x1A,
    /// <summary>User code changed.</summary>
    UserCodeChanged = 0x1B,
    /// <summary>Lock reset.</summary>
    LockReset = 0x1C,
    /// <summary>Configuration changed.</summary>
    ConfigurationChanged = 0x1D,
    /// <summary>Low battery.</summary>
    LowBattery = 0x1E,
    /// <summary>New battery installed.</summary>
    NewBattery = 0x1F,
    /// <summary>Unknown.</summary>
    Unknown = 0x20,
}

/// <summary>One audit record of a lock.</summary>
/// <remarks>The user code is a secret: <see cref="ToString"/> masks it.</remarks>
public sealed class DoorLockLoggingRecord
{
    /// <summary>When the event happened (the lock's local time).</summary>
    public required DateTime Timestamp { get; init; }

    /// <summary>The event.</summary>
    public required DoorLockLoggingEventType EventType { get; init; }

    /// <summary>A label for the event.</summary>
    public string Label => DoorLockLoggingCc.EventTypeLabel(EventType);

    /// <summary>The user ID (0: none).</summary>
    public byte UserId { get; init; }

    /// <summary>The user code: a <see cref="string"/> when it is printable ASCII, else the raw bytes (<c>byte[]</c>); null when empty.</summary>
    public object? UserCode { get; init; }

    /// <inheritdoc/>
    public override string ToString() =>
        $"{Label} at {Timestamp:yyyy-MM-dd HH:mm:ss}{(UserId != 0 ? $", user {UserId}" : "")}{(UserCode is null ? "" : $", user code {UserCodes.ToLogString(UserCode)}")}";
}

/// <summary>Door Lock Logging CC (0x4C): the audit log of a lock.</summary>
public static class DoorLockLoggingCc
{
    /// <summary>Records Supported Get.</summary>
    public const byte RecordsSupportedGet = 0x01;
    /// <summary>Records Supported Report.</summary>
    public const byte RecordsSupportedReport = 0x02;
    /// <summary>Record Get.</summary>
    public const byte RecordGet = 0x03;
    /// <summary>Record Report.</summary>
    public const byte RecordReport = 0x04;

    /// <summary>The record number that asks for the latest record.</summary>
    public const byte LatestRecordNumber = 0;

    /// <summary>"recordsCount" (internal).</summary>
    public static ValueId RecordsCount(byte endpoint = 0) => new(CommandClasses.DoorLockLogging, endpoint, "recordsCount");

    private static readonly Dictionary<DoorLockLoggingEventType, string> Labels = new()
    {
        [DoorLockLoggingEventType.LockCode] = "Locked via Access Code",
        [DoorLockLoggingEventType.UnlockCode] = "Unlocked via Access Code",
        [DoorLockLoggingEventType.LockButton] = "Locked via Lock Button",
        [DoorLockLoggingEventType.UnlockButton] = "Unlocked via Unlock Button",
        [DoorLockLoggingEventType.LockCodeOutOfSchedule] = "Out of Schedule Lock Attempt via Access Code",
        [DoorLockLoggingEventType.UnlockCodeOutOfSchedule] = "Out of Schedule Unlock Attempt via Access Code",
        [DoorLockLoggingEventType.IllegalCode] = "Illegal Access Code Entered",
        [DoorLockLoggingEventType.LockManual] = "Manually Locked",
        [DoorLockLoggingEventType.UnlockManual] = "Manually Unlocked",
        [DoorLockLoggingEventType.LockAuto] = "Auto Locked",
        [DoorLockLoggingEventType.UnlockAuto] = "Auto Unlocked",
        [DoorLockLoggingEventType.LockRemoteCode] = "Locked via Remote Access Code",
        [DoorLockLoggingEventType.UnlockRemoteCode] = "Unlocked via Remote Access Code",
        [DoorLockLoggingEventType.LockRemote] = "Locked via Remote",
        [DoorLockLoggingEventType.UnlockRemote] = "Unlocked via Remote",
        [DoorLockLoggingEventType.LockRemoteCodeOutOfSchedule] = "Out of Schedule Lock Attempt via Remote Access Code",
        [DoorLockLoggingEventType.UnlockRemoteCodeOutOfSchedule] = "Out of Schedule Unlock Attempt via Remote Access Code",
        [DoorLockLoggingEventType.RemoteIllegalCode] = "Illegal Remote Access Code",
        [DoorLockLoggingEventType.LockManual2] = "Manually Locked (2)",
        [DoorLockLoggingEventType.UnlockManual2] = "Manually Unlocked (2)",
        [DoorLockLoggingEventType.LockSecured] = "Lock Secured",
        [DoorLockLoggingEventType.LockUnsecured] = "Lock Unsecured",
        [DoorLockLoggingEventType.UserCodeAdded] = "User Code Added",
        [DoorLockLoggingEventType.UserCodeDeleted] = "User Code Deleted",
        [DoorLockLoggingEventType.AllUserCodesDeleted] = "All User Codes Deleted",
        [DoorLockLoggingEventType.AdminCodeChanged] = "Admin Code Changed",
        [DoorLockLoggingEventType.UserCodeChanged] = "User Code Changed",
        [DoorLockLoggingEventType.LockReset] = "Lock Reset",
        [DoorLockLoggingEventType.ConfigurationChanged] = "Configuration Changed",
        [DoorLockLoggingEventType.LowBattery] = "Low Battery",
        [DoorLockLoggingEventType.NewBattery] = "New Battery Installed",
        [DoorLockLoggingEventType.Unknown] = "Unknown",
    };

    /// <summary>The label of an event type.</summary>
    public static string EventTypeLabel(DoorLockLoggingEventType type) =>
        Labels.TryGetValue(type, out var label) ? label : $"Unknown 0x{(byte)type:x2}";

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.DoorLockLogging, 1, new Dictionary<byte, CcParser>
    {
        [RecordsSupportedGet] = (_, _) => new DoorLockLoggingRecordsSupportedGet(),
        [RecordsSupportedReport] = DoorLockLoggingRecordsSupportedReport.Parse,
        [RecordGet] = DoorLockLoggingRecordGet.Parse,
        [RecordReport] = DoorLockLoggingRecordReport.Parse,
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            ctx.Log("querying supported number of records...");
            var report = await ctx.GetAsync(new DoorLockLoggingRecordsSupportedGet(), ct).ConfigureAwait(false);
            if (report.IsFailure || report.Value!.RecordsCount == 0)
            {
                ctx.Log("Door Lock Logging records count query timed out, skipping interview...");
                return Result.Success();
            }
            var count = report.Value.RecordsCount;
            ctx.Log($"supports {count} record{(count == 1 ? "" : "s")}");
            return Result.Success();
        }),
    };
}

/// <summary>Asks for the number of records the lock keeps.</summary>
public sealed class DoorLockLoggingRecordsSupportedGet : CcGet<DoorLockLoggingRecordsSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.DoorLockLogging;

    /// <inheritdoc/>
    public override byte Command => DoorLockLoggingCc.RecordsSupportedGet;
}

/// <summary>The number of records the lock keeps.</summary>
/// <param name="recordsCount">The number of records.</param>
public sealed class DoorLockLoggingRecordsSupportedReport(byte recordsCount) : CommandClass
{
    /// <summary>The number of records.</summary>
    public byte RecordsCount => recordsCount;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.DoorLockLogging;

    /// <inheritdoc/>
    public override byte Command => DoorLockLoggingCc.RecordsSupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(recordsCount);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("recordsCount"), (int)recordsCount);
    }

    internal static DoorLockLoggingRecordsSupportedReport Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>Asks for one record.</summary>
/// <param name="recordNumber">The record (0: the latest).</param>
public sealed class DoorLockLoggingRecordGet(byte recordNumber = DoorLockLoggingCc.LatestRecordNumber) : CcGet<DoorLockLoggingRecordReport>
{
    /// <summary>The record (0: the latest).</summary>
    public byte RecordNumber => recordNumber;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.DoorLockLogging;

    /// <inheritdoc/>
    public override byte Command => DoorLockLoggingCc.RecordGet;

    /// <inheritdoc/>
    protected override bool Matches(DoorLockLoggingRecordReport report) =>
        recordNumber == DoorLockLoggingCc.LatestRecordNumber || report.RecordNumber == recordNumber;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(recordNumber);

    internal static DoorLockLoggingRecordGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>One record (or an empty slot).</summary>
/// <param name="recordNumber">The record number.</param>
/// <param name="record">The record; null when the slot is empty.</param>
public sealed class DoorLockLoggingRecordReport(byte recordNumber, DoorLockLoggingRecord? record) : CommandClass
{
    /// <summary>The record number.</summary>
    public byte RecordNumber => recordNumber;

    /// <summary>The record (null: empty).</summary>
    public DoorLockLoggingRecord? Record => record;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.DoorLockLogging;

    /// <inheritdoc/>
    public override byte Command => DoorLockLoggingCc.RecordReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var code = UserCodes.ToBytes(record?.UserCode);
        if (code.Length > 10) throw new ArgumentException("User code must not exceed 10 bytes");
        writer.Byte(recordNumber);
        if (record is null)
        {
            writer.Bytes(new byte[10]);
            return;
        }
        var t = record.Timestamp;
        writer.UInt16((ushort)t.Year).Byte((byte)t.Month).Byte((byte)t.Day)
            .Byte((byte)((1 << 5) | t.Hour)) // record status "holds legal data"
            .Byte((byte)t.Minute).Byte((byte)t.Second)
            .Byte((byte)record.EventType).Byte(record.UserId)
            .Byte((byte)code.Length).Bytes(code);
    }

    /// <inheritdoc/>
    public override string ToString() => $"{base.ToString()}: record #{recordNumber}{(record is null ? " (empty)" : $" {record}")}";

    /// <summary>
    /// The date of a record, with out-of-range fields carried over like a JavaScript <c>Date</c> (zwave-js
    /// <c>segmentsToDate</c>): a lock whose clock was never set sends zeros, and its records are still readable.
    /// </summary>
    private static DateTime ToTimestamp(int year, int month, int day, int hour, int minute, int second)
    {
        if (year < 100) year += 1900;
        if (year > 9998) return DateTime.MaxValue; // DateTime ends at 9999; no lock clock is meant to be there
        return new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Unspecified)
            .AddMonths(month - 1).AddDays(day - 1).AddHours(hour).AddMinutes(minute).AddSeconds(second);
    }

    internal static DoorLockLoggingRecordReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 11) throw new PayloadTooShortException(11, p.Length);
        var recordNumber = p[0];
        if (p[5] >> 5 == 0) return new DoorLockLoggingRecordReport(recordNumber, null);

        var r = frame.Reader();
        r.ReadByte();
        var year = r.ReadUInt16();
        var month = r.ReadByte();
        var day = r.ReadByte();
        var hour = r.ReadByte() & 0b11111;
        var minute = r.ReadByte();
        var second = r.ReadByte();
        var eventType = (DoorLockLoggingEventType)r.ReadByte();
        var userId = r.ReadByte();
        var codeLength = r.ReadByte();
        if (codeLength > 10) throw new ArgumentException("The user code of a Door Lock Logging record must not exceed 10 bytes.");
        var code = r.ReadBytes(codeLength);
        return new DoorLockLoggingRecordReport(recordNumber, new DoorLockLoggingRecord
        {
            Timestamp = ToTimestamp(year, month, day, hour, minute, second),
            EventType = eventType,
            UserId = userId,
            UserCode = code.IsEmpty ? null : UserCodes.Decode(code),
        });
    }
}
