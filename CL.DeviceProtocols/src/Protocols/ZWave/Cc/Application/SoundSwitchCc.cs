using System.Text;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/SoundSwitchCC.ts (implemented version 2).

/// <summary>Sound Switch CC (0x79): sirens, doorbells and other devices that play tones.</summary>
public static class SoundSwitchCc
{
    /// <summary>Tones Number Get.</summary>
    public const byte TonesNumberGet = 0x01;
    /// <summary>Tones Number Report.</summary>
    public const byte TonesNumberReport = 0x02;
    /// <summary>Tone Info Get.</summary>
    public const byte ToneInfoGet = 0x03;
    /// <summary>Tone Info Report.</summary>
    public const byte ToneInfoReport = 0x04;
    /// <summary>Configuration Set.</summary>
    public const byte ConfigurationSet = 0x05;
    /// <summary>Configuration Get.</summary>
    public const byte ConfigurationGet = 0x06;
    /// <summary>Configuration Report.</summary>
    public const byte ConfigurationReport = 0x07;
    /// <summary>Tone Play Set.</summary>
    public const byte TonePlaySet = 0x08;
    /// <summary>Tone Play Get.</summary>
    public const byte TonePlayGet = 0x09;
    /// <summary>Tone Play Report.</summary>
    public const byte TonePlayReport = 0x0A;

    /// <summary>Tone ID that stops playing.</summary>
    public const byte ToneOff = 0x00;
    /// <summary>Tone ID that plays the default tone.</summary>
    public const byte ToneDefault = 0xFF;

    /// <summary>"volume".</summary>
    public static ValueId VolumeValue(byte endpoint = 0) => new(CommandClasses.SoundSwitch, endpoint, "volume");
    /// <summary>"toneId".</summary>
    public static ValueId ToneIdValue(byte endpoint = 0) => new(CommandClasses.SoundSwitch, endpoint, "toneId");
    /// <summary>"defaultVolume".</summary>
    public static ValueId DefaultVolumeValue(byte endpoint = 0) => new(CommandClasses.SoundSwitch, endpoint, "defaultVolume");
    /// <summary>"defaultToneId".</summary>
    public static ValueId DefaultToneIdValue(byte endpoint = 0) => new(CommandClasses.SoundSwitch, endpoint, "defaultToneId");

    /// <summary>"toneCount" (internal): the number of tones, known once the interview read them.</summary>
    /// <remarks>
    /// The values "toneCount", "toneName" and "toneDuration" are specific to CL.DeviceProtocols: zwave-js keeps the tones in the
    /// metadata of "toneId".
    /// </remarks>
    public static ValueId ToneCountValue(byte endpoint = 0) => new(CommandClasses.SoundSwitch, endpoint, "toneCount");
    /// <summary>"toneName" of a tone (internal), zwave-js <c>getToneNameCached</c>.</summary>
    public static ValueId ToneNameValue(int toneId, byte endpoint = 0) => new(CommandClasses.SoundSwitch, endpoint, "toneName", Cch.Key(toneId));
    /// <summary>"toneDuration" of a tone in seconds (internal), zwave-js <c>getToneDurationCached</c>.</summary>
    public static ValueId ToneDurationValue(int toneId, byte endpoint = 0) => new(CommandClasses.SoundSwitch, endpoint, "toneDuration", Cch.Key(toneId));

    /// <summary>Metadata of "volume".</summary>
    public static ValueMetadata VolumeMetadata { get; } = ValueMetadata.Number("Volume", 0, 100, "%") with
    {
        AllowManualEntry = true,
        States = new Dictionary<long, string> { [0] = "default" },
    };

    /// <summary>Metadata of "toneId" (before the interview knows the tones).</summary>
    public static ValueMetadata ToneIdMetadata { get; } = ValueMetadata.Number("Play Tone", 0, 0xFF);

    /// <summary>Metadata of "defaultVolume".</summary>
    public static ValueMetadata DefaultVolumeMetadata { get; } = ValueMetadata.Number("Default volume", 0, 100, "%");

    /// <summary>Metadata of "defaultToneId" (before the interview knows the tones).</summary>
    public static ValueMetadata DefaultToneIdMetadata { get; } = ValueMetadata.Number("Default tone ID", 1, 254);

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.SoundSwitch, 2, new Dictionary<byte, CcParser>
    {
        [TonesNumberGet] = (_, _) => new SoundSwitchTonesNumberGet(),
        [TonesNumberReport] = SoundSwitchTonesNumberReport.Parse,
        [ToneInfoGet] = SoundSwitchToneInfoGet.Parse,
        [ToneInfoReport] = SoundSwitchToneInfoReport.Parse,
        [ConfigurationSet] = SoundSwitchConfigurationSet.Parse,
        [ConfigurationGet] = (_, _) => new SoundSwitchConfigurationGet(),
        [ConfigurationReport] = SoundSwitchConfigurationReport.Parse,
        [TonePlaySet] = SoundSwitchTonePlaySet.Parse,
        [TonePlayGet] = (_, _) => new SoundSwitchTonePlayGet(),
        [TonePlayReport] = SoundSwitchTonePlayReport.Parse,
    })
    {
        // Used for the next tone.
        StoreOnly = (id, _) => id.Property == "volume",
        Interviewer = new Interview(),
        SetValue = (id, value, options) => id.Property switch
        {
            // 0xFF keeps the current volume, 0x00 the current tone.
            "defaultToneId" => new SoundSwitchConfigurationSet(Group1Helpers.ToByte(value), 0xFF),
            "defaultVolume" => new SoundSwitchConfigurationSet(0x00, Group1Helpers.ToByte(value)),
            // The given volume, else the stored "volume" value, else the device default.
            "toneId" => Group1Helpers.ToByte(value) is var tone and > 0
                ? new SoundSwitchTonePlaySet(tone, (options.Volume ?? options.Stored(VolumeValue(id.Endpoint))) is { } volume ? Group1Helpers.ToByte(volume) : null)
                : new SoundSwitchTonePlaySet(ToneOff, 0x00),
            // zwave-js only stores "volume" for the next tone; nothing is sent (see the report).
            _ => null,
        },
        PollValue = id => id.Property switch
        {
            "defaultToneId" or "defaultVolume" => new SoundSwitchConfigurationGet(),
            "toneId" or "volume" => new SoundSwitchTonePlayGet(),
            _ => null,
        },
    };

    /// <summary>Drops the metadata of report values once the interview has stored better metadata.</summary>
    internal static IEnumerable<ValueUpdate> KeepToneMetadata(IEnumerable<ValueUpdate> values, Func<ValueId, object?> storedValue, byte endpoint)
    {
        ArgumentNullException.ThrowIfNull(storedValue);
        return storedValue(ToneCountValue(endpoint)) is null ? values : values.Select(v => v with { Metadata = null });
    }

    private sealed class Interview : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("requesting tone count...");
            var count = await ctx.GetAsync(new SoundSwitchTonesNumberGet(), ct).ConfigureAwait(false);
            if (count.IsFailure)
            {
                ctx.Log("Querying tone count timed out, skipping interview...");
                return Result.Success();
            }
            var toneCount = count.Value!.ToneCount;
            ctx.Log($"supports {toneCount} tones");

            ctx.Log("requesting current sound configuration...");
            var config = await ctx.GetAsync(new SoundSwitchConfigurationGet(), ct).ConfigureAwait(false);
            if (config.IsSuccess)
                ctx.Log($"received current sound configuration: default tone ID: {config.Value!.DefaultToneId}, default volume: {config.Value.DefaultVolume}");

            ctx.SetMetadata(VolumeValue(ctx.EndpointIndex), VolumeMetadata);
            ctx.SetMetadata(DefaultVolumeValue(ctx.EndpointIndex), DefaultVolumeMetadata);
            var states = new Dictionary<long, string>();
            for (var toneId = 1; toneId <= toneCount; toneId++)
            {
                ctx.Log($"requesting info for tone #{toneId}");
                var info = await ctx.GetAsync(new SoundSwitchToneInfoGet((byte)toneId), ct).ConfigureAwait(false);
                if (info.IsFailure) continue;
                ctx.Log($"received info for tone #{toneId}: name: {info.Value!.Name}, duration: {info.Value.Duration} seconds");
                states[toneId] = $"{info.Value.Name} ({info.Value.Duration} sec)";
                ctx.SetValue(ToneNameValue(toneId, ctx.EndpointIndex), info.Value.Name);
                ctx.SetValue(ToneDurationValue(toneId, ctx.EndpointIndex), (int)info.Value.Duration);
            }

            ctx.SetMetadata(DefaultToneIdValue(ctx.EndpointIndex), DefaultToneIdMetadata with { Min = 1, Max = toneCount, States = states });
            var toneStates = new Dictionary<long, string> { [0] = "off" };
            foreach (var (k, v) in states) toneStates[k] = v;
            toneStates[0xFF] = "default";
            ctx.SetMetadata(ToneIdValue(ctx.EndpointIndex), ToneIdMetadata with { Min = 0, Max = 0xFF, States = toneStates });
            ctx.SetValue(ToneCountValue(ctx.EndpointIndex), (int)toneCount);
            return Result.Success();
        }
    }
}

/// <summary>Asks for the number of tones.</summary>
public sealed class SoundSwitchTonesNumberGet : CcGet<SoundSwitchTonesNumberReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SoundSwitch;

    /// <inheritdoc/>
    public override byte Command => SoundSwitchCc.TonesNumberGet;
}

/// <summary>The number of tones.</summary>
/// <param name="toneCount">Number of tones.</param>
public sealed class SoundSwitchTonesNumberReport(byte toneCount) : CommandClass
{
    /// <summary>Number of tones.</summary>
    public byte ToneCount => toneCount;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SoundSwitch;

    /// <inheritdoc/>
    public override byte Command => SoundSwitchCc.TonesNumberReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(toneCount);

    internal static SoundSwitchTonesNumberReport Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>Asks for information about a tone.</summary>
/// <param name="toneId">The tone.</param>
public sealed class SoundSwitchToneInfoGet(byte toneId) : CcGet<SoundSwitchToneInfoReport>
{
    /// <summary>The tone.</summary>
    public byte ToneId => toneId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SoundSwitch;

    /// <inheritdoc/>
    public override byte Command => SoundSwitchCc.ToneInfoGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(toneId);

    /// <inheritdoc/>
    protected override bool Matches(SoundSwitchToneInfoReport report) => report.ToneId == toneId;

    internal static SoundSwitchToneInfoGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>Information about a tone.</summary>
/// <param name="toneId">The tone.</param>
/// <param name="duration">Length in seconds.</param>
/// <param name="name">Name.</param>
public sealed class SoundSwitchToneInfoReport(byte toneId, ushort duration, string name) : CommandClass
{
    /// <summary>The tone.</summary>
    public byte ToneId => toneId;

    /// <summary>Length in seconds.</summary>
    public ushort Duration => duration;

    /// <summary>Name.</summary>
    public string Name => name;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SoundSwitch;

    /// <inheritdoc/>
    public override byte Command => SoundSwitchCc.ToneInfoReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        writer.Byte(toneId).UInt16(duration).Byte((byte)bytes.Length).Bytes(bytes);
    }

    internal static SoundSwitchToneInfoReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var toneId = r.ReadByte();
        var duration = r.ReadUInt16();
        var nameLength = r.ReadByte();
        var name = Encoding.UTF8.GetString(r.ReadBytes(nameLength));
        return new SoundSwitchToneInfoReport(toneId, duration, Group2Text.StripControlCharacters(name));
    }
}

/// <summary>Sets the default tone and volume.</summary>
/// <param name="defaultToneId">Default tone (0 keeps the current one).</param>
/// <param name="defaultVolume">Default volume 0–100 (0xFF keeps the current one).</param>
public sealed class SoundSwitchConfigurationSet(byte defaultToneId, byte defaultVolume) : CommandClass
{
    /// <summary>Default tone (0 keeps the current one).</summary>
    public byte DefaultToneId => defaultToneId;

    /// <summary>Default volume (0xFF keeps the current one).</summary>
    public byte DefaultVolume => defaultVolume;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SoundSwitch;

    /// <inheritdoc/>
    public override byte Command => SoundSwitchCc.ConfigurationSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(defaultVolume).Byte(defaultToneId);

    internal static SoundSwitchConfigurationSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var volume = r.ReadByte();
        return new SoundSwitchConfigurationSet(r.ReadByte(), volume);
    }
}

/// <summary>Asks for the default tone and volume.</summary>
public sealed class SoundSwitchConfigurationGet : CcGet<SoundSwitchConfigurationReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SoundSwitch;

    /// <inheritdoc/>
    public override byte Command => SoundSwitchCc.ConfigurationGet;
}

/// <summary>The default tone and volume.</summary>
/// <param name="defaultToneId">Default tone.</param>
/// <param name="defaultVolume">Default volume (0–100).</param>
public sealed class SoundSwitchConfigurationReport(byte defaultToneId, byte defaultVolume) : CommandClass
{
    /// <summary>Default tone.</summary>
    public byte DefaultToneId => defaultToneId;

    /// <summary>Default volume.</summary>
    public byte DefaultVolume => defaultVolume;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SoundSwitch;

    /// <inheritdoc/>
    public override byte Command => SoundSwitchCc.ConfigurationReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(defaultVolume).Byte(defaultToneId);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("defaultVolume"), (int)defaultVolume, SoundSwitchCc.DefaultVolumeMetadata);
        yield return new ValueUpdate(Value("defaultToneId"), (int)defaultToneId, SoundSwitchCc.DefaultToneIdMetadata);
    }

    /// <summary>The values; metadata that already lists the node's tones (from the interview) is kept.</summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue) => SoundSwitchCc.KeepToneMetadata(GetValues(), storedValue, EndpointIndex);

    internal static SoundSwitchConfigurationReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var volume = Math.Min(r.ReadByte(), (byte)100);
        return new SoundSwitchConfigurationReport(r.ReadByte(), volume);
    }
}

/// <summary>Plays a tone (or stops playing with tone 0).</summary>
/// <param name="toneId">The tone; 0 stops, 0xFF plays the default tone.</param>
/// <param name="volume">Volume 0–100 (version 2; 0 or null: the default volume).</param>
public sealed class SoundSwitchTonePlaySet(byte toneId, byte? volume = null) : CommandClass
{
    /// <summary>The tone.</summary>
    public byte ToneId => toneId;

    /// <summary>Volume.</summary>
    public byte? Volume => volume;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SoundSwitch;

    /// <inheritdoc/>
    public override byte Command => SoundSwitchCc.TonePlaySet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(toneId).Byte(volume ?? 0);

    internal static SoundSwitchTonePlaySet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var tone = r.ReadByte();
        return new SoundSwitchTonePlaySet(tone, tone != 0 ? r.TryReadByte() : null);
    }
}

/// <summary>Asks which tone is playing.</summary>
public sealed class SoundSwitchTonePlayGet : CcGet<SoundSwitchTonePlayReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SoundSwitch;

    /// <inheritdoc/>
    public override byte Command => SoundSwitchCc.TonePlayGet;
}

/// <summary>The tone that is playing.</summary>
/// <param name="toneId">The tone (0: none).</param>
/// <param name="volume">Volume (version 2; not reported when nothing plays).</param>
public sealed class SoundSwitchTonePlayReport(byte toneId, byte? volume = null) : CommandClass
{
    /// <summary>The tone.</summary>
    public byte ToneId => toneId;

    /// <summary>Volume.</summary>
    public byte? Volume => volume;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.SoundSwitch;

    /// <inheritdoc/>
    public override byte Command => SoundSwitchCc.TonePlayReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(toneId).Byte(volume ?? 0);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("toneId"), (int)toneId, SoundSwitchCc.ToneIdMetadata);
        if (volume is { } v) yield return new ValueUpdate(Value("volume"), (int)v, SoundSwitchCc.VolumeMetadata);
    }

    /// <summary>The values; metadata that already lists the node's tones (from the interview) is kept.</summary>
    /// <param name="storedValue">Reads a stored value of the node.</param>
    public override IEnumerable<ValueUpdate> GetValues(Func<ValueId, object?> storedValue) => SoundSwitchCc.KeepToneMetadata(GetValues(), storedValue, EndpointIndex);

    internal static SoundSwitchTonePlayReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var tone = r.ReadByte();
        return new SoundSwitchTonePlayReport(tone, tone != 0 ? r.TryReadByte() : null);
    }
}
