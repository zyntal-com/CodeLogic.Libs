using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// From the Z-Wave specification (Release 2024A, section 2.2.5); zwave-js does not have this command class.

/// <summary>
/// All Switch CC (0x27, obsolete): "all on" and "all off", and which of them a device follows. Send
/// <see cref="AllSwitchOn"/> and <see cref="AllSwitchOff"/> to one node or to a group.
/// </summary>
public static class AllSwitchCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;
    /// <summary>On.</summary>
    public const byte On = 0x04;
    /// <summary>Off.</summary>
    public const byte Off = 0x05;

    /// <summary>Names of the modes.</summary>
    public static IReadOnlyDictionary<int, string> ModeNames { get; } = new Dictionary<int, string>
    {
        [0x00] = "Ignore all on and all off",
        [0x01] = "Follow all off only",
        [0x02] = "Follow all on only",
        [0xFF] = "Follow all on and all off",
    };

    /// <summary>"mode".</summary>
    public static ValueId Mode(byte endpoint = 0) => new(CommandClasses.AllSwitch, endpoint, "mode");

    /// <summary>Metadata of "mode".</summary>
    public static ValueMetadata ModeMetadata { get; } = ValueMetadata.Number("All on / all off", 0, 255) with { States = Sg2.States(ModeNames) };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.AllSwitch, 1, new Dictionary<byte, CcParser>
    {
        [Set] = (f, _) => new AllSwitchSet(f.Reader().ReadByte()),
        [Get] = (_, _) => new AllSwitchGet(),
        [Report] = (f, _) => new AllSwitchReport(f.Reader().ReadByte()),
        [On] = (_, _) => new AllSwitchOn(),
        [Off] = (_, _) => new AllSwitchOff(),
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            ctx.Log("querying All Switch mode...");
            return (await ctx.GetAsync(new AllSwitchGet(), ct).ConfigureAwait(false)).Ok();
        }),
        SetValue = (id, value, _) => id.Property == "mode" ? new AllSwitchSet(Sg2.Member(ModeNames, value, "All Switch mode")) : null,
        PollValue = id => id.Property == "mode" ? new AllSwitchGet() : null,
    };
}

/// <summary>Sets which of "all on" and "all off" the device follows.</summary>
/// <param name="mode">The mode (see <see cref="AllSwitchCc.ModeNames"/>).</param>
public sealed class AllSwitchSet(byte mode) : CommandClass
{
    /// <summary>The mode.</summary>
    public byte Mode => mode;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.AllSwitch;

    /// <inheritdoc/>
    public override byte Command => AllSwitchCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(mode);
}

/// <summary>Asks for the mode.</summary>
public sealed class AllSwitchGet : CcGet<AllSwitchReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.AllSwitch;

    /// <inheritdoc/>
    public override byte Command => AllSwitchCc.Get;
}

/// <summary>The mode.</summary>
/// <param name="mode">The mode (see <see cref="AllSwitchCc.ModeNames"/>).</param>
public sealed class AllSwitchReport(byte mode) : CommandClass
{
    /// <summary>The mode.</summary>
    public byte Mode => mode;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.AllSwitch;

    /// <inheritdoc/>
    public override byte Command => AllSwitchCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(mode);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        if (AllSwitchCc.ModeNames.ContainsKey(mode)) yield return new ValueUpdate(AllSwitchCc.Mode(EndpointIndex), (int)mode, AllSwitchCc.ModeMetadata);
    }
}

/// <summary>All on: the device goes back to its last level, unless its mode excludes it.</summary>
public sealed class AllSwitchOn : CommandClass
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.AllSwitch;

    /// <inheritdoc/>
    public override byte Command => AllSwitchCc.On;
}

/// <summary>All off, unless the mode of the device excludes it.</summary>
public sealed class AllSwitchOff : CommandClass
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.AllSwitch;

    /// <inheritdoc/>
    public override byte Command => AllSwitchCc.Off;
}
