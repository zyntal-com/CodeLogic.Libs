using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/SceneActivationCC.ts (implemented version 1).

/// <summary>Scene Activation CC (0x2B): activates a scene configured with Scene Actuator Configuration.</summary>
public static class SceneActivationCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;

    /// <summary>"sceneId" (stateless).</summary>
    public static ValueId SceneId(byte endpoint = 0) => new(CommandClasses.SceneActivation, endpoint, "sceneId");

    /// <summary>"dimmingDuration".</summary>
    public static ValueId DimmingDuration(byte endpoint = 0) => new(CommandClasses.SceneActivation, endpoint, "dimmingDuration");

    /// <summary>Metadata of "sceneId".</summary>
    public static ValueMetadata SceneIdMetadata { get; } = ValueMetadata.Number("Scene ID", 1, 255) with { Stateless = true };

    /// <summary>Metadata of "dimmingDuration".</summary>
    public static ValueMetadata DimmingDurationMetadata { get; } = new() { Kind = ValueKind.Duration, Label = "Dimming duration", Writeable = true };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.SceneActivation, 1, new Dictionary<byte, CcParser>
    {
        [Set] = SceneActivationSet.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = (id, value, options) => id.Property == "sceneId"
            ? new SceneActivationSet(Group1Helpers.ToByte(value, min: 1), options.TransitionDuration)
            : null,
    };

    private sealed class Interviewer : ICcInterviewer
    {
        // The CC is write-only, so nothing is asked; zwave-js creates the writeable values automatically.
        public Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.SetMetadata(SceneId(ctx.EndpointIndex), SceneIdMetadata);
            ctx.SetMetadata(DimmingDuration(ctx.EndpointIndex), DimmingDurationMetadata);
            return Task.FromResult(Result.Success());
        }
    }
}

/// <summary>Activates a scene.</summary>
/// <param name="sceneId">The scene (1–255).</param>
/// <param name="dimmingDuration">How fast to get there; the device default when omitted.</param>
public sealed class SceneActivationSet(byte sceneId, Duration? dimmingDuration = null) : CommandClass
{
    /// <summary>The scene.</summary>
    public byte SceneId => sceneId;

    /// <summary>The dimming duration.</summary>
    public Duration? DimmingDuration => dimmingDuration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SceneActivation;

    /// <inheritdoc/>
    public override byte Command => SceneActivationCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(sceneId).Byte(dimmingDuration?.Encode() ?? 0xFF);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("sceneId"), (int)sceneId, SceneActivationCc.SceneIdMetadata, IsEvent: true);
        if (dimmingDuration is not null)
            yield return new ValueUpdate(Value("dimmingDuration"), dimmingDuration, SceneActivationCc.DimmingDurationMetadata);
    }

    internal static SceneActivationSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var sceneId = r.ReadByte();
        if (sceneId < 1) throw new ArgumentException("Scene ID 0 is invalid.");
        return new SceneActivationSet(sceneId, r.TryReadByte() is { } d ? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseSet(d) : null);
    }
}
