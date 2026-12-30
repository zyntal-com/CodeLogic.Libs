using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/BasicWindowCoveringCC.ts (implemented version 1).

/// <summary>Direction of a level change.</summary>
public enum LevelChangeDirection : byte
{
    /// <summary>Up (towards a higher level).</summary>
    Up,
    /// <summary>Down (towards a lower level).</summary>
    Down,
}

/// <summary>Basic Window Covering CC (0x50, obsolete): open/close a window covering without positions.</summary>
public static class BasicWindowCoveringCc
{
    /// <summary>Start Level Change.</summary>
    public const byte StartLevelChange = 0x01;
    /// <summary>Stop Level Change.</summary>
    public const byte StopLevelChange = 0x02;

    /// <summary>"levelChangeUp" (write-only: true starts opening, false stops).</summary>
    public static ValueId LevelChangeUp(byte endpoint = 0) => new(CommandClasses.BasicWindowCovering, endpoint, "levelChangeUp");
    /// <summary>"levelChangeDown" (write-only: true starts closing, false stops).</summary>
    public static ValueId LevelChangeDown(byte endpoint = 0) => new(CommandClasses.BasicWindowCovering, endpoint, "levelChangeDown");

    private static readonly IReadOnlyDictionary<long, string> StartStop = new Dictionary<long, string> { [1] = "Start", [0] = "Stop" };

    /// <summary>Metadata of "levelChangeUp".</summary>
    public static ValueMetadata LevelChangeUpMetadata { get; } = ValueMetadata.WriteOnly(ValueKind.Boolean, "Open") with { States = StartStop };
    /// <summary>Metadata of "levelChangeDown".</summary>
    public static ValueMetadata LevelChangeDownMetadata { get; } = ValueMetadata.WriteOnly(ValueKind.Boolean, "Close") with { States = StartStop };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.BasicWindowCovering, 1, new Dictionary<byte, CcParser>
    {
        [StartLevelChange] = BasicWindowCoveringStartLevelChange.Parse,
        [StopLevelChange] = BasicWindowCoveringStopLevelChange.Parse,
    })
    {
        // zwave-js has no interview for this CC; its static values get their metadata when the CC is added. There is no
        // such hook here, so the interview only defines the metadata of the two write-only values.
        Interviewer = new RefreshOnlyInterviewer((ctx, _) =>
        {
            ctx.SetMetadata(LevelChangeUp(ctx.EndpointIndex), LevelChangeUpMetadata);
            ctx.SetMetadata(LevelChangeDown(ctx.EndpointIndex), LevelChangeDownMetadata);
            return Task.FromResult(Result.Success());
        }),
        SetValue = (id, value, _) => id.Property switch
        {
            "levelChangeUp" or "levelChangeDown" => Cch.ToBool(value)
                ? new BasicWindowCoveringStartLevelChange(id.Property == "levelChangeUp" ? LevelChangeDirection.Up : LevelChangeDirection.Down)
                : new BasicWindowCoveringStopLevelChange(),
            _ => null,
        },
    };
}

/// <summary>Starts opening or closing.</summary>
/// <param name="direction">Up opens, down closes.</param>
public sealed class BasicWindowCoveringStartLevelChange(LevelChangeDirection direction) : CommandClass
{
    /// <summary>The direction.</summary>
    public LevelChangeDirection Direction => direction;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BasicWindowCovering;

    /// <inheritdoc/>
    public override byte Command => BasicWindowCoveringCc.StartLevelChange;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(direction == LevelChangeDirection.Down ? (byte)0b0100_0000 : (byte)0);

    internal static BasicWindowCoveringStartLevelChange Parse(CcFrame frame, CcContext context)
    {
        // The CC is obsolete and will never be extended: the length must be exact.
        if (frame.Payload.Length != 1) throw new ArgumentException("Basic Window Covering Start Level Change must have exactly 1 payload byte.");
        return new BasicWindowCoveringStartLevelChange((frame.Payload.Span[0] & 0b0100_0000) != 0 ? LevelChangeDirection.Down : LevelChangeDirection.Up);
    }
}

/// <summary>Stops a level change.</summary>
public sealed class BasicWindowCoveringStopLevelChange : CommandClass
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.BasicWindowCovering;

    /// <inheritdoc/>
    public override byte Command => BasicWindowCoveringCc.StopLevelChange;

    internal static BasicWindowCoveringStopLevelChange Parse(CcFrame frame, CcContext context) => new();
}
