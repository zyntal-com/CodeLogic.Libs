using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/SceneActuatorConfigurationCC.ts (implemented version 1).

/// <summary>Scene Actuator Configuration CC (0x2C): the level and dimming duration an actuator uses per scene.</summary>
public static class SceneActuatorConfigurationCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;

    /// <summary>"level" of a scene.</summary>
    public static ValueId Level(int sceneId, byte endpoint = 0) =>
        new(CommandClasses.SceneActuatorConfiguration, endpoint, "level", Cch.Key(sceneId));

    /// <summary>"dimmingDuration" of a scene.</summary>
    public static ValueId DimmingDuration(int sceneId, byte endpoint = 0) =>
        new(CommandClasses.SceneActuatorConfiguration, endpoint, "dimmingDuration", Cch.Key(sceneId));

    /// <summary>Metadata of "level".</summary>
    public static ValueMetadata LevelMetadata(int sceneId) => ValueMetadata.Number($"Level ({sceneId})", 0, 255);

    /// <summary>Metadata of "dimmingDuration".</summary>
    public static ValueMetadata DimmingDurationMetadata(int sceneId) =>
        new() { Kind = ValueKind.Duration, Label = $"Dimming duration ({sceneId})", Writeable = true };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.SceneActuatorConfiguration, 1, new Dictionary<byte, CcParser>
    {
        [Set] = SceneActuatorConfigurationSet.Parse,
        [Get] = SceneActuatorConfigurationGet.Parse,
        [Report] = SceneActuatorConfigurationReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = SetValueFor,
        PollValue = id => id.Property is "level" or "dimmingDuration" ? new SceneActuatorConfigurationGet((byte)SceneKey(id)) : null,
    };

    // zwave-js rejects scene 0 here: it stands for the active scene, whose report would not answer for this value.
    private static int SceneKey(ValueId id)
    {
        if (id.PropertyKey is null) throw new ArgumentException($"The property key is missing for {id.Property}.");
        return id.KeyAsInt() is { } sceneId and >= 1 and <= 255
            ? sceneId
            : throw new ArgumentException($"Unsupported property key {id.PropertyKey} for {id.Property}: the scene ID must be between 1 and 255.");
    }

    private static CommandClass? SetValueFor(ValueId id, object? value, ValueSetOptions options)
    {
        if (id.Property is not ("level" or "dimmingDuration")) return null;
        var sceneId = SceneKey(id);
        if (id.Property == "level")
        {
            // The duration is set along with the level: the given one, else the stored one, else 0 seconds.
            var dimmingDuration = options.TransitionDuration
                ?? Group1Helpers.SettableDuration(options.Stored(DimmingDuration(sceneId, id.Endpoint)))
                ?? Duration.FromTime(TimeSpan.Zero);
            return new SceneActuatorConfigurationSet((byte)sceneId, dimmingDuration, Group1Helpers.ToByte(value));
        }
        if (value is not (string or Duration)) throw new ArgumentException($"Expected a duration, got {value?.GetType().Name ?? "null"}.");
        var duration = Group1Helpers.DurationFrom(value)
            ?? throw new ArgumentException($"Scene Actuator Configuration: \"dimmingDuration\" could not be set. {value} is not a valid duration.");
        // The level is set along with the duration: the stored one, or none (the actuator then uses its current level).
        return new SceneActuatorConfigurationSet((byte)sceneId, duration,
            options.Stored(Level(sceneId, id.Endpoint)) is { } level ? Group1Helpers.ToByte(level) : null);
    }

    private sealed class Interviewer : ICcInterviewer
    {
        public Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("setting metadata");
            for (var sceneId = 1; sceneId <= 255; sceneId++)
            {
                ctx.SetMetadata(Level(sceneId, ctx.EndpointIndex), LevelMetadata(sceneId));
                ctx.SetMetadata(DimmingDuration(sceneId, ctx.EndpointIndex), DimmingDurationMetadata(sceneId));
            }
            return Task.FromResult(Result.Success());
        }
    }
}

/// <summary>Configures a scene.</summary>
public sealed class SceneActuatorConfigurationSet : CommandClass
{
    /// <summary>Configures a scene.</summary>
    /// <param name="sceneId">The scene (1–255).</param>
    /// <param name="dimmingDuration">How fast to reach the level.</param>
    /// <param name="level">The level; null keeps the current level as the scene level.</param>
    public SceneActuatorConfigurationSet(byte sceneId, Duration dimmingDuration, byte? level = null)
    {
        if (sceneId < 1) throw new ArgumentException($"The scene id {sceneId} must be between 1 and 255!", nameof(sceneId));
        SceneId = sceneId;
        DimmingDuration = dimmingDuration;
        Level = level;
    }

    /// <summary>The scene.</summary>
    public byte SceneId { get; }

    /// <summary>The dimming duration.</summary>
    public Duration DimmingDuration { get; }

    /// <summary>The level (null: use the current level).</summary>
    public byte? Level { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SceneActuatorConfiguration;

    /// <inheritdoc/>
    public override byte Command => SceneActuatorConfigurationCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(SceneId).Byte(DimmingDuration.Encode()).Byte(Level is null ? (byte)0 : (byte)0b1000_0000).Byte(Level ?? 0xFF);

    internal static SceneActuatorConfigurationSet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 4) throw new PayloadTooShortException(4, p.Length);
        return new SceneActuatorConfigurationSet(p[0], global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseSet(p[1]), (p[2] & 0b1000_0000) != 0 ? p[3] : null);
    }
}

/// <summary>Asks for a scene configuration; scene 0 asks for the active scene.</summary>
/// <param name="sceneId">The scene.</param>
public sealed class SceneActuatorConfigurationGet(byte sceneId) : CcGet<SceneActuatorConfigurationReport>
{
    /// <summary>The scene.</summary>
    public byte SceneId => sceneId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SceneActuatorConfiguration;

    /// <inheritdoc/>
    public override byte Command => SceneActuatorConfigurationCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(sceneId);

    /// <inheritdoc/>
    protected override bool Matches(SceneActuatorConfigurationReport report) => sceneId == 0 || report.SceneId == sceneId;

    internal static SceneActuatorConfigurationGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>A scene configuration (scene 0: no scene active).</summary>
/// <param name="sceneId">The scene.</param>
/// <param name="level">The level (not for scene 0).</param>
/// <param name="dimmingDuration">The dimming duration (not for scene 0).</param>
public sealed class SceneActuatorConfigurationReport(byte sceneId, byte? level = null, Duration? dimmingDuration = null) : CommandClass
{
    /// <summary>The scene.</summary>
    public byte SceneId => sceneId;

    /// <summary>The level.</summary>
    public byte? Level => level;

    /// <summary>The dimming duration.</summary>
    public Duration? DimmingDuration => dimmingDuration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SceneActuatorConfiguration;

    /// <inheritdoc/>
    public override byte Command => SceneActuatorConfigurationCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        if (sceneId == 0) writer.Byte(0).Byte(0).Byte(0);
        else writer.Byte(sceneId).Byte(level ?? 0xFF).Byte(Group1Helpers.EncodeReport(dimmingDuration ?? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.Unknown));
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        if (sceneId == 0 || level is null || dimmingDuration is null) yield break;
        yield return new ValueUpdate(SceneActuatorConfigurationCc.Level(sceneId, EndpointIndex), (int)level.Value,
            SceneActuatorConfigurationCc.LevelMetadata(sceneId));
        yield return new ValueUpdate(SceneActuatorConfigurationCc.DimmingDuration(sceneId, EndpointIndex), dimmingDuration,
            SceneActuatorConfigurationCc.DimmingDurationMetadata(sceneId));
    }

    internal static SceneActuatorConfigurationReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 3) throw new PayloadTooShortException(3, p.Length);
        return p[0] == 0
            ? new SceneActuatorConfigurationReport(0)
            : new SceneActuatorConfigurationReport(p[0], p[1], global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseReport(p[2]));
    }
}
