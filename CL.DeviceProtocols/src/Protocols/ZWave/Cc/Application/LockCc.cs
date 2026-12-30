using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/LockCC.ts (implemented version 1).

/// <summary>Lock CC (0x76): simple locks.</summary>
public static class LockCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;

    /// <summary>"locked".</summary>
    public static ValueId Locked(byte endpoint = 0) => new(CommandClasses.Lock, endpoint, "locked");

    /// <summary>Metadata of "locked".</summary>
    public static ValueMetadata LockedMetadata { get; } = ValueMetadata.Boolean("Locked") with { Description = "Whether the lock is locked" };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Lock, 1, new Dictionary<byte, CcParser>
    {
        [Set] = LockSet.Parse,
        [Get] = (_, _) => new LockGet(),
        [Report] = LockReport.Parse,
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            ctx.Log("requesting current lock state...");
            var resp = await ctx.GetAsync(new LockGet(), ct);
            ctx.Log($"the lock is {(resp.IsSuccess && resp.Value!.Locked ? "locked" : "unlocked")}");
            return CodeLogic.Core.Results.Result.Success();
        }),
        SetValue = (id, value, _) => id.Property == "locked" ? new LockSet(Cch.ToBool(value)) : null,
        PollValue = id => id.Property == "locked" ? new LockGet() : null,
    };
}

/// <summary>Locks or unlocks.</summary>
/// <param name="locked">Whether to lock.</param>
public sealed class LockSet(bool locked) : CommandClass
{
    /// <summary>Whether to lock.</summary>
    public bool Locked => locked;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Lock;

    /// <inheritdoc/>
    public override byte Command => LockCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(locked ? (byte)1 : (byte)0);

    internal static LockSet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte() == 1);
}

/// <summary>Asks for the lock state.</summary>
public sealed class LockGet : CcGet<LockReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Lock;

    /// <inheritdoc/>
    public override byte Command => LockCc.Get;
}

/// <summary>The lock state.</summary>
/// <param name="locked">Whether it is locked.</param>
public sealed class LockReport(bool locked) : CommandClass
{
    /// <summary>Whether it is locked.</summary>
    public bool Locked => locked;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Lock;

    /// <inheritdoc/>
    public override byte Command => LockCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(locked ? (byte)1 : (byte)0);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("locked"), locked, LockCc.LockedMetadata);
    }

    internal static LockReport Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte() == 1);
}
