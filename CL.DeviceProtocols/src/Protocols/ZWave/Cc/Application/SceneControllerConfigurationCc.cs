using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/SceneControllerConfigurationCC.ts (implemented version 1).

/// <summary>Scene Controller Configuration CC (0x2D): which scene a controller's association group activates.</summary>
public static class SceneControllerConfigurationCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;

    /// <summary>"sceneId" of a group.</summary>
    public static ValueId SceneId(int groupId, byte endpoint = 0) =>
        new(CommandClasses.SceneControllerConfiguration, endpoint, "sceneId", Cch.Key(groupId));

    /// <summary>"dimmingDuration" of a group.</summary>
    public static ValueId DimmingDuration(int groupId, byte endpoint = 0) =>
        new(CommandClasses.SceneControllerConfiguration, endpoint, "dimmingDuration", Cch.Key(groupId));

    /// <summary>Metadata of "sceneId".</summary>
    public static ValueMetadata SceneIdMetadata(int groupId) => ValueMetadata.Number($"Associated Scene ID ({groupId})", 0, 255);

    /// <summary>Metadata of "dimmingDuration".</summary>
    public static ValueMetadata DimmingDurationMetadata(int groupId) =>
        new() { Kind = ValueKind.Duration, Label = $"Dimming duration ({groupId})", Writeable = true };

    /// <summary>The Association CC group count value this CC uses as its group count.</summary>
    public static ValueId AssociationGroupCount(byte endpoint = 0) => new(CommandClasses.Association, endpoint, "groupCount");

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.SceneControllerConfiguration, 1, new Dictionary<byte, CcParser>
    {
        [Set] = SceneControllerConfigurationSet.Parse,
        [Get] = SceneControllerConfigurationGet.Parse,
        [Report] = SceneControllerConfigurationReport.Parse,
    })
    {
        // The duration goes out together with a scene; without one it is kept until a scene is set.
        StoreOnly = (id, stored) => id.Property == "dimmingDuration" && id.KeyAsInt() is { } group
            && (stored(SceneId(group, id.Endpoint)) is not { } scene || Cch.ToInt(scene) == 0),
        Interviewer = new Interviewer(),
        SetValue = SetValueFor,
        PollValue = id => id.Property is "sceneId" or "dimmingDuration" ? new SceneControllerConfigurationGet((byte)GroupKey(id)) : null,
    };

    private static int GroupKey(ValueId id)
    {
        if (id.PropertyKey is null) throw new ArgumentException($"The property key is missing for {id.Property}.");
        var groupId = id.KeyAsInt() ?? throw new ArgumentException($"Unsupported property key {id.PropertyKey} for {id.Property}.");
        return groupId is >= 1 and <= 255 ? groupId : throw new ArgumentException("The group ID must be between 1 and 255.");
    }

    private static CommandClass? SetValueFor(ValueId id, object? value, ValueSetOptions options)
    {
        if (id.Property is not ("sceneId" or "dimmingDuration")) return null;
        var groupId = GroupKey(id);
        if (options.StoredValues is not null)
        {
            var groupCount = options.Stored(AssociationGroupCount(id.Endpoint)) is { } count ? Cch.ToInt(count) : 0;
            if (groupId > (options.Quirks.SceneGroups ?? groupCount))
                throw new ArgumentException($"The group ID must be between 1 and the number of supported groups {groupCount}.");
        }
        if (id.Property == "sceneId")
        {
            var sceneId = Group1Helpers.ToByte(value);
            if (sceneId == 0) return new SceneControllerConfigurationSet((byte)groupId, 0, Duration.FromTime(TimeSpan.Zero));
            // The duration is set along with the scene: the given one, else the stored one, else the device default.
            return new SceneControllerConfigurationSet((byte)groupId, sceneId, options.TransitionDuration
                ?? Group1Helpers.SettableDuration(options.Stored(DimmingDuration(groupId, id.Endpoint)))
                ?? Duration.Default);
        }
        // The duration can only be sent together with a scene. Without a stored one zwave-js just stores the duration
        // locally; there is no command for that (null).
        if (value is not (string or Duration)) throw new ArgumentException($"Expected a duration, got {value?.GetType().Name ?? "null"}.");
        var duration = Group1Helpers.DurationFrom(value)
            ?? throw new ArgumentException($"Scene Controller Configuration: \"dimmingDuration\" could not be set. {value} is not a valid duration.");
        return CreateDimmingDurationSet(groupId, options.Stored(SceneId(groupId, id.Endpoint)) is { } stored ? Cch.ToInt(stored) : null, duration);
    }

    /// <summary>
    /// Builds the Set for a new dimming duration of a group, given the group's stored scene ID (zwave-js sets the
    /// dimming duration together with the scene). Returns null when the scene ID is unknown or 0: then zwave-js only
    /// stores the duration locally.
    /// </summary>
    public static SceneControllerConfigurationSet? CreateDimmingDurationSet(int groupId, int? storedSceneId, Duration dimmingDuration) =>
        storedSceneId is null or 0 ? null : new SceneControllerConfigurationSet((byte)groupId, (byte)storedSceneId.Value, dimmingDuration);

    private sealed class Interviewer : ICcInterviewer
    {
        public IReadOnlyList<CommandClasses> DependsOn { get; } = [CommandClasses.Association];

        private static int GroupCount(ICcInterviewContext ctx) =>
            ctx.CcContext.GetQuirks(ctx.NodeId).SceneGroups ?? (ctx.GetValue(AssociationGroupCount(ctx.EndpointIndex)) is { } v ? Cch.ToInt(v) : 0);

        public Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log($"Interviewing {ctx.CommandClass}...");
            var groupCount = GroupCount(ctx);
            if (groupCount == 0)
            {
                ctx.Log("skipping Scene Controller Configuration interview because Association group count is unknown");
                return Task.FromResult(Result.Success());
            }
            for (var groupId = 1; groupId <= groupCount; groupId++)
            {
                ctx.SetMetadata(SceneId(groupId, ctx.EndpointIndex), SceneIdMetadata(groupId));
                ctx.SetMetadata(DimmingDuration(groupId, ctx.EndpointIndex), DimmingDurationMetadata(groupId));
            }
            // zwave-js does not query values during this interview.
            return Task.FromResult(Result.Success());
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            var groupCount = GroupCount(ctx);
            ctx.Log("querying all scene controller configurations...");
            for (var groupId = 1; groupId <= groupCount; groupId++)
            {
                ctx.Log($"querying scene configuration for group #{groupId}...");
                var r = await ctx.GetAsync(new SceneControllerConfigurationGet((byte)groupId), ct).ConfigureAwait(false);
                if (r.IsSuccess)
                    ctx.Log($"received scene configuration for group #{groupId}: scene ID {r.Value!.SceneId}, dimming duration {r.Value.DimmingDuration}");
            }
            return Result.Success();
        }
    }
}

/// <summary>Sets the scene a group activates (scene 0 disables the group).</summary>
/// <param name="groupId">The association group.</param>
/// <param name="sceneId">The scene.</param>
/// <param name="dimmingDuration">The dimming duration; the device default when omitted.</param>
public sealed class SceneControllerConfigurationSet(byte groupId, byte sceneId, Duration? dimmingDuration = null) : CommandClass
{
    /// <summary>The group.</summary>
    public byte GroupId => groupId;

    /// <summary>The scene.</summary>
    public byte SceneId => sceneId;

    /// <summary>The dimming duration.</summary>
    public Duration DimmingDuration => dimmingDuration ?? global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.Default;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SceneControllerConfiguration;

    /// <inheritdoc/>
    public override byte Command => SceneControllerConfigurationCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(groupId).Byte(sceneId).Byte(DimmingDuration.Encode());

    internal static SceneControllerConfigurationSet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 3) throw new PayloadTooShortException(3, p.Length);
        return new SceneControllerConfigurationSet(p[0], p[1], global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseSet(p[2]));
    }
}

/// <summary>Asks for the scene of a group; group 0 asks for the last activated group.</summary>
/// <param name="groupId">The group.</param>
public sealed class SceneControllerConfigurationGet(byte groupId) : CcGet<SceneControllerConfigurationReport>
{
    /// <summary>The group.</summary>
    public byte GroupId => groupId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SceneControllerConfiguration;

    /// <inheritdoc/>
    public override byte Command => SceneControllerConfigurationCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(groupId);

    /// <inheritdoc/>
    protected override bool Matches(SceneControllerConfigurationReport report) => groupId == 0 || report.GroupId == groupId;

    internal static SceneControllerConfigurationGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>The scene of a group.</summary>
/// <param name="groupId">The group.</param>
/// <param name="sceneId">The scene (0: disabled).</param>
/// <param name="dimmingDuration">The dimming duration.</param>
public sealed class SceneControllerConfigurationReport(byte groupId, byte sceneId, Duration dimmingDuration) : CommandClass
{
    /// <summary>The group.</summary>
    public byte GroupId => groupId;

    /// <summary>The scene.</summary>
    public byte SceneId => sceneId;

    /// <summary>The dimming duration.</summary>
    public Duration DimmingDuration => dimmingDuration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SceneControllerConfiguration;

    /// <inheritdoc/>
    public override byte Command => SceneControllerConfigurationCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(groupId).Byte(sceneId).Byte(Group1Helpers.EncodeReport(dimmingDuration));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        if (groupId == 0) yield break;
        yield return new ValueUpdate(SceneControllerConfigurationCc.SceneId(groupId, EndpointIndex), (int)sceneId,
            SceneControllerConfigurationCc.SceneIdMetadata(groupId));
        yield return new ValueUpdate(SceneControllerConfigurationCc.DimmingDuration(groupId, EndpointIndex), dimmingDuration,
            SceneControllerConfigurationCc.DimmingDurationMetadata(groupId));
    }

    internal static SceneControllerConfigurationReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 3) throw new PayloadTooShortException(3, p.Length);
        return new SceneControllerConfigurationReport(p[0], p[1], global::CL.DeviceProtocols.Protocols.ZWave.Cc.Duration.ParseReport(p[2]));
    }
}
