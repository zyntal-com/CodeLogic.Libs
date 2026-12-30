using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/ThermostatFanStateCC.ts (implemented version 2).

/// <summary>Thermostat Fan State CC (0x45): what the fan is doing.</summary>
public static class ThermostatFanStateCc
{
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;

    /// <summary>State names as zwave-js <c>ThermostatFanState</c>.</summary>
    public static IReadOnlyDictionary<int, string> StateNames { get; } = new Dictionary<int, string>
    {
        [0x00] = "Idle / off",
        [0x01] = "Running / running low",
        [0x02] = "Running high",
        [0x03] = "Running medium",
        [0x04] = "Circulation mode",
        [0x05] = "Humidity circulation mode",
        [0x06] = "Right - left circulation mode",
        [0x07] = "Up - down circulation mode",
        [0x08] = "Quiet circulation mode",
    };

    /// <summary>"state".</summary>
    public static ValueId FanState(byte endpoint = 0) => new(CommandClasses.ThermostatFanState, endpoint, "state");

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.ThermostatFanState, 2, new Dictionary<byte, CcParser>
    {
        [Get] = (_, _) => new ThermostatFanStateGet(),
        [Report] = ThermostatFanStateReport.Parse,
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            ctx.Log("querying current thermostat fan state...");
            var report = await ctx.GetAsync(new ThermostatFanStateGet(), ct);
            if (report.IsSuccess) ctx.Log("received current thermostat fan state: " + Sg2.Name(StateNames, report.Value!.State));
            return Result.Success();
        }),
        PollValue = id => id.Property == "state" ? new ThermostatFanStateGet() : null,
    };
}

/// <summary>Asks for the fan state.</summary>
public sealed class ThermostatFanStateGet : CcGet<ThermostatFanStateReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatFanState;

    /// <inheritdoc/>
    public override byte Command => ThermostatFanStateCc.Get;
}

/// <summary>The fan state.</summary>
/// <param name="state">The state (see <see cref="ThermostatFanStateCc.StateNames"/>).</param>
public sealed class ThermostatFanStateReport(byte state) : CommandClass
{
    /// <summary>The state.</summary>
    public byte State => state;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatFanState;

    /// <inheritdoc/>
    public override byte Command => ThermostatFanStateCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(state & 0x0F));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("state"), (int)state,
            ValueMetadata.ReadOnlyNumber("Thermostat fan state", 0, 255) with { States = Sg2.States(ThermostatFanStateCc.StateNames) });
    }

    internal static ThermostatFanStateReport Parse(CcFrame frame, CcContext context)
    {
        // zwave-js requires exactly one byte.
        if (frame.Payload.Length != 1) throw new ArgumentException($"Expected 1 byte, got {frame.Payload.Length}.");
        return new ThermostatFanStateReport((byte)(frame.Payload.Span[0] & 0x0F));
    }
}
