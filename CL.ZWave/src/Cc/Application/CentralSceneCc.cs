using CL.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/CentralSceneCC.ts (implemented version 3).

/// <summary>Central Scene CC (0x5B): button presses of scene controllers.</summary>
public static class CentralSceneCc
{
    /// <summary>Supported Get.</summary>
    public const byte SupportedGet = 0x01;
    /// <summary>Supported Report.</summary>
    public const byte SupportedReport = 0x02;
    /// <summary>Notification.</summary>
    public const byte Notification = 0x03;
    /// <summary>Configuration Set (version 3).</summary>
    public const byte ConfigurationSet = 0x04;
    /// <summary>Configuration Get (version 3).</summary>
    public const byte ConfigurationGet = 0x05;
    /// <summary>Configuration Report (version 3).</summary>
    public const byte ConfigurationReport = 0x06;

    /// <summary>"sceneCount" (internal).</summary>
    public static ValueId SceneCount(byte endpoint = 0) => new(CommandClasses.CentralScene, endpoint, "sceneCount");
    /// <summary>"supportsSlowRefresh" (internal).</summary>
    public static ValueId SupportsSlowRefresh(byte endpoint = 0) => new(CommandClasses.CentralScene, endpoint, "supportsSlowRefresh");
    /// <summary>"supportedKeyAttributes" (internal): scene number → key attributes.</summary>
    public static ValueId SupportedKeyAttributes(byte endpoint = 0) => new(CommandClasses.CentralScene, endpoint, "supportedKeyAttributes");
    /// <summary>"slowRefresh".</summary>
    public static ValueId SlowRefresh(byte endpoint = 0) => new(CommandClasses.CentralScene, endpoint, "slowRefresh");

    /// <summary>"scene" of a scene number (stateless); the key is the number padded to 3 digits, e.g. "001".</summary>
    public static ValueId Scene(int sceneNumber, byte endpoint = 0) => new(CommandClasses.CentralScene, endpoint, "scene", SceneKey(sceneNumber));

    /// <summary>Metadata of "slowRefresh".</summary>
    public static ValueMetadata SlowRefreshMetadata { get; } = ValueMetadata.Boolean("Send held down notifications at a slow rate") with
    {
        Description = "When this is true, KeyHeldDown notifications are sent every 55s. When this is false, the notifications are sent every 200ms.",
    };

    /// <summary>Metadata of a scene value, optionally with the key attributes it supports as states.</summary>
    public static ValueMetadata SceneMetadata(int sceneNumber, IEnumerable<CentralSceneKey>? states = null) => new()
    {
        Kind = ValueKind.Number,
        Label = $"Scene {SceneKey(sceneNumber)}",
        Min = 0,
        Max = 255,
        Stateless = true,
        States = states?.ToDictionary(k => (long)k, k => k.ToString()),
    };

    private static string SceneKey(int sceneNumber) => sceneNumber.ToString("000", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.CentralScene, 3, new Dictionary<byte, CcParser>
    {
        [SupportedGet] = (_, _) => new CentralSceneSupportedGet(),
        [SupportedReport] = CentralSceneSupportedReport.Parse,
        [Notification] = CentralSceneNotification.Parse,
        [ConfigurationSet] = CentralSceneConfigurationSet.Parse,
        [ConfigurationGet] = (_, _) => new CentralSceneConfigurationGet(),
        [ConfigurationReport] = CentralSceneConfigurationReport.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = (id, value, _) => id.Property == "slowRefresh" ? new CentralSceneConfigurationSet(Cch.ToBool(value)) : null,
        PollValue = id => id.Property == "slowRefresh" ? new CentralSceneConfigurationGet() : null,
    };

    private sealed class Interviewer : ICcInterviewer
    {
        // zwave-js also requires these interviews first so it can set up the lifeline.
        public IReadOnlyList<CommandClasses> DependsOn { get; } =
            [CommandClasses.Association, CommandClasses.MultiChannelAssociation, CommandClasses.AssociationGroupInformation];

        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            // Central Scene notifications are issued by the root device (zwave-js skipEndpointInterview).
            if (ctx.EndpointIndex != 0) return Result.Success();
            ctx.Log($"Interviewing {ctx.CommandClass}...");
            // zwave-js first assigns the lifeline that issues Central Scene notifications (ccUtils.assignLifelineIssueingCommand);
            // that is association management, which the driver does outside this CC.
            ctx.Log("Querying supported scenes...");
            var supported = await ctx.GetAsync(new CentralSceneSupportedGet(), ct).ConfigureAwait(false);
            if (supported.IsFailure)
            {
                ctx.Log("Querying supported scenes timed out, skipping interview...");
                return supported.Ok();
            }
            var s = supported.Value!;
            ctx.Log($"received supported scenes: # of scenes {s.SceneCount}, supports slow refresh {s.SupportsSlowRefresh}");
            // zwave-js stores the scene metadata when it stores the Supported Report.
            for (var i = 1; i <= s.SceneCount; i++)
                ctx.SetMetadata(Scene(i, ctx.EndpointIndex), SceneMetadata(i,
                    s.SupportedKeyAttributes.GetValueOrDefault(i) ?? Enum.GetValues<CentralSceneKey>()));
            if (ctx.Version >= 3 && s.SupportsSlowRefresh)
            {
                ctx.SetMetadata(SlowRefresh(ctx.EndpointIndex), SlowRefreshMetadata);
                ctx.Log("Enabling slow refresh capability...");
                await ctx.SendAsync(new CentralSceneConfigurationSet(true), ct).ConfigureAwait(false);
            }
            return Result.Success();
        }
    }
}

/// <summary>Key attributes of a Central Scene notification.</summary>
public enum CentralSceneKey : byte
{
    /// <summary>Pressed once.</summary>
    KeyPressed = 0x00,
    /// <summary>Released after being held.</summary>
    KeyReleased = 0x01,
    /// <summary>Held down.</summary>
    KeyHeldDown = 0x02,
    /// <summary>Pressed twice.</summary>
    KeyPressed2x = 0x03,
    /// <summary>Pressed 3 times.</summary>
    KeyPressed3x = 0x04,
    /// <summary>Pressed 4 times.</summary>
    KeyPressed4x = 0x05,
    /// <summary>Pressed 5 times.</summary>
    KeyPressed5x = 0x06,
}

/// <summary>A scene button event.</summary>
/// <param name="sequenceNumber">Sequence number (for duplicate detection).</param>
/// <param name="keyAttribute">What happened.</param>
/// <param name="sceneNumber">The scene (button).</param>
/// <param name="slowRefresh">For <see cref="CentralSceneKey.KeyHeldDown"/>: whether held-down notifications are sent slowly.</param>
public sealed class CentralSceneNotification(byte sequenceNumber, CentralSceneKey keyAttribute, byte sceneNumber, bool? slowRefresh = null)
    : CommandClass
{
    /// <summary>Sequence number.</summary>
    public byte SequenceNumber => sequenceNumber;

    /// <summary>Key attribute.</summary>
    public CentralSceneKey KeyAttribute => keyAttribute;

    /// <summary>Scene number.</summary>
    public byte SceneNumber => sceneNumber;

    /// <summary>Slow refresh (only for held down).</summary>
    public bool? SlowRefresh => slowRefresh;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.CentralScene;

    /// <inheritdoc/>
    public override byte Command => CentralSceneCc.Notification;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(sequenceNumber).Byte((byte)(((byte)keyAttribute & 0b111) | (slowRefresh == true ? 0x80 : 0))).Byte(sceneNumber);

    /// <inheritdoc/>
    /// <remarks>
    /// zwave-js raises the scene value from the node (with duplicate detection by sequence number and a key-held-down
    /// timeout); here the notification reports it as an event.
    /// </remarks>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(CentralSceneCc.Scene(sceneNumber, EndpointIndex), (int)keyAttribute,
            CentralSceneCc.SceneMetadata(sceneNumber), IsEvent: true);
    }

    /// <summary>
    /// The values, with access to stored values: the metadata of a scene the interview found (with the key attributes it
    /// supports) is kept; basic metadata is only reported for other scenes (zwave-js <c>ensureMetadata</c>).
    /// </summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue)
    {
        ArgumentNullException.ThrowIfNull(storedValue);
        var isKnown = storedValue(CentralSceneCc.SceneCount(EndpointIndex)) is { } count && sceneNumber <= Cch.ToInt(count);
        return isKnown ? GetValues().Select(v => v with { Metadata = null }) : GetValues();
    }

    internal static CentralSceneNotification Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var sequence = r.ReadByte();
        var attributes = r.ReadByte();
        var scene = r.ReadByte();
        var key = (CentralSceneKey)(attributes & 0b111);
        return new CentralSceneNotification(sequence, key, scene, key == CentralSceneKey.KeyHeldDown ? (attributes & 0x80) != 0 : null);
    }
}

/// <summary>Asks for the supported scenes.</summary>
public sealed class CentralSceneSupportedGet : CcGet<CentralSceneSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.CentralScene;

    /// <inheritdoc/>
    public override byte Command => CentralSceneCc.SupportedGet;
}

/// <summary>The supported scenes and key attributes.</summary>
/// <param name="sceneCount">Number of scenes.</param>
/// <param name="supportsSlowRefresh">Whether slow refresh is supported (version 3).</param>
/// <param name="supportedKeyAttributes">Key attributes per scene number (version 2).</param>
public sealed class CentralSceneSupportedReport(byte sceneCount, bool supportsSlowRefresh,
    IReadOnlyDictionary<int, IReadOnlyList<CentralSceneKey>> supportedKeyAttributes) : CommandClass
{
    /// <summary>Number of scenes.</summary>
    public byte SceneCount => sceneCount;

    /// <summary>Whether slow refresh is supported.</summary>
    public bool SupportsSlowRefresh => supportsSlowRefresh;

    /// <summary>Key attributes per scene number.</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<CentralSceneKey>> SupportedKeyAttributes => supportedKeyAttributes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.CentralScene;

    /// <inheritdoc/>
    public override byte Command => CentralSceneCc.SupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var masks = new List<byte[]>();
        for (var i = 1; i <= sceneCount; i++)
            masks.Add(BitMask.Encode((supportedKeyAttributes.GetValueOrDefault(i) ?? []).Select(k => (int)k), 7, 0));
        var bitMaskBytes = masks.Count > 0 ? masks[0].Length : 1;
        writer.Byte(sceneCount).Byte((byte)((bitMaskBytes << 1) | (supportsSlowRefresh ? 0x80 : 0)));
        foreach (var m in masks) writer.Bytes(m);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("sceneCount"), (int)sceneCount);
        yield return new ValueUpdate(Value("supportsSlowRefresh"), supportsSlowRefresh);
        yield return new ValueUpdate(Value("supportedKeyAttributes"), supportedKeyAttributes);
    }

    internal static CentralSceneSupportedReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        var sceneCount = p[0];
        var slowRefresh = (p[1] & 0x80) != 0;
        var bitMaskBytes = (p[1] & 0b110) >> 1;
        var identical = (p[1] & 0b1) != 0;
        var entries = identical ? 1 : sceneCount;
        if (p.Length < 2 + bitMaskBytes * entries) throw new PayloadTooShortException(2 + bitMaskBytes * entries, p.Length);
        var keys = new Dictionary<int, IReadOnlyList<CentralSceneKey>>();
        for (var i = 0; i < entries; i++)
            keys[i + 1] = BitMask.Parse(p.Slice(2 + i * bitMaskBytes, bitMaskBytes), 0).Select(k => (CentralSceneKey)k).ToList();
        if (identical)
            for (var i = 2; i <= sceneCount; i++) keys[i] = keys[1];
        return new CentralSceneSupportedReport(sceneCount, slowRefresh, keys);
    }
}

/// <summary>Asks for the configuration (version 3).</summary>
public sealed class CentralSceneConfigurationGet : CcGet<CentralSceneConfigurationReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.CentralScene;

    /// <inheritdoc/>
    public override byte Command => CentralSceneCc.ConfigurationGet;
}

/// <summary>Sets the configuration (version 3).</summary>
/// <param name="slowRefresh">Send held-down notifications every 55 s instead of every 200 ms.</param>
public sealed class CentralSceneConfigurationSet(bool slowRefresh) : CommandClass
{
    /// <summary>Slow refresh.</summary>
    public bool SlowRefresh => slowRefresh;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.CentralScene;

    /// <inheritdoc/>
    public override byte Command => CentralSceneCc.ConfigurationSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(slowRefresh ? (byte)0x80 : (byte)0);

    internal static CentralSceneConfigurationSet Parse(CcFrame frame, CcContext context) => new((frame.Reader().ReadByte() & 0x80) != 0);
}

/// <summary>The configuration (version 3).</summary>
/// <param name="slowRefresh">Slow refresh.</param>
public sealed class CentralSceneConfigurationReport(bool slowRefresh) : CommandClass
{
    /// <summary>Slow refresh.</summary>
    public bool SlowRefresh => slowRefresh;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.CentralScene;

    /// <inheritdoc/>
    public override byte Command => CentralSceneCc.ConfigurationReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(slowRefresh ? (byte)0x80 : (byte)0);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("slowRefresh"), slowRefresh, CentralSceneCc.SlowRefreshMetadata);
    }

    internal static CentralSceneConfigurationReport Parse(CcFrame frame, CcContext context) => new((frame.Reader().ReadByte() & 0x80) != 0);
}
