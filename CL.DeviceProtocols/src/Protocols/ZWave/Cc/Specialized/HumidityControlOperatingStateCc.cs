using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/HumidityControlOperatingStateCC.ts (implemented version 1).

/// <summary>Humidity Control Operating State CC (0x6E): whether the device is humidifying or dehumidifying.</summary>
public static class HumidityControlOperatingStateCc
{
    /// <summary>Get.</summary>
    public const byte Get = 0x01;
    /// <summary>Report.</summary>
    public const byte Report = 0x02;

    /// <summary>State names as zwave-js <c>HumidityControlOperatingState</c>.</summary>
    public static IReadOnlyDictionary<int, string> StateNames { get; } = new Dictionary<int, string>
    {
        [0x00] = "Idle",
        [0x01] = "Humidifying",
        [0x02] = "De-humidifying",
    };

    /// <summary>"state".</summary>
    public static ValueId State(byte endpoint = 0) => new(CommandClasses.HumidityControlOperatingState, endpoint, "state");

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.HumidityControlOperatingState, 1, new Dictionary<byte, CcParser>
    {
        [Get] = (_, _) => new HumidityControlOperatingStateGet(),
        [Report] = HumidityControlOperatingStateReport.Parse,
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            ctx.Log("querying current humidity control operating state...");
            var report = await ctx.GetAsync(new HumidityControlOperatingStateGet(), ct);
            if (report.IsSuccess) ctx.Log("received current humidity control operating state: " + Sg2.Name(StateNames, report.Value!.State));
            return Result.Success();
        }),
        PollValue = id => id.Property == "state" ? new HumidityControlOperatingStateGet() : null,
    };
}

/// <summary>Asks for the operating state.</summary>
public sealed class HumidityControlOperatingStateGet : CcGet<HumidityControlOperatingStateReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlOperatingState;

    /// <inheritdoc/>
    public override byte Command => HumidityControlOperatingStateCc.Get;
}

/// <summary>The operating state.</summary>
/// <param name="state">The state (see <see cref="HumidityControlOperatingStateCc.StateNames"/>).</param>
public sealed class HumidityControlOperatingStateReport(byte state) : CommandClass
{
    /// <summary>The state.</summary>
    public byte State => state;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.HumidityControlOperatingState;

    /// <inheritdoc/>
    public override byte Command => HumidityControlOperatingStateCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(state & 0x0F));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("state"), (int)state,
            ValueMetadata.ReadOnlyNumber("Humidity control operating state", 0, 255) with { States = Sg2.States(HumidityControlOperatingStateCc.StateNames) });
    }

    internal static HumidityControlOperatingStateReport Parse(CcFrame frame, CcContext context) => new((byte)(frame.Reader().ReadByte() & 0x0F));
}
