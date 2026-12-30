using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/ThermostatOperatingStateCC.ts (implemented version 2).

/// <summary>Thermostat Operating State CC (0x42): what the thermostat is doing (heating, cooling, ...), plus usage logs.</summary>
public static class ThermostatOperatingStateCc
{
    /// <summary>Logging Supported Get (version 2).</summary>
    public const byte LoggingSupportedGet = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;
    /// <summary>Logging Supported Report (version 2).</summary>
    public const byte LoggingSupportedReport = 0x04;
    /// <summary>Logging Get (version 2).</summary>
    public const byte LoggingGet = 0x05;
    /// <summary>Logging Report (version 2).</summary>
    public const byte LoggingReport = 0x06;

    /// <summary>Highest defined state ("3rd Stage Aux Heat").</summary>
    public const byte MaxState = 0x0B;

    /// <summary>State names as zwave-js <c>ThermostatOperatingState</c>.</summary>
    public static IReadOnlyDictionary<int, string> StateNames { get; } = new Dictionary<int, string>
    {
        [0x00] = "Idle",
        [0x01] = "Heating",
        [0x02] = "Cooling",
        [0x03] = "Fan Only",
        [0x04] = "Pending Heat",
        [0x05] = "Pending Cool",
        [0x06] = "Vent/Economizer",
        [0x07] = "Aux Heating",
        [0x08] = "2nd Stage Heating",
        [0x09] = "2nd Stage Cooling",
        [0x0A] = "2nd Stage Aux Heat",
        [0x0B] = "3rd Stage Aux Heat",
    };

    /// <summary>"state".</summary>
    public static ValueId State(byte endpoint = 0) => new(CommandClasses.ThermostatOperatingState, endpoint, "state");

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.ThermostatOperatingState, 2, new Dictionary<byte, CcParser>
    {
        [LoggingSupportedGet] = (_, _) => new ThermostatOperatingStateLoggingSupportedGet(),
        [Get] = (_, _) => new ThermostatOperatingStateGet(),
        [Report] = ThermostatOperatingStateReport.Parse,
        [LoggingSupportedReport] = ThermostatOperatingStateLoggingSupportedReport.Parse,
        [LoggingGet] = ThermostatOperatingStateLoggingGet.Parse,
        [LoggingReport] = ThermostatOperatingStateLoggingReport.Parse,
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            ctx.Log("querying thermostat operating state...");
            var report = await ctx.GetAsync(new ThermostatOperatingStateGet(), ct);
            if (report.IsSuccess) ctx.Log("received current thermostat operating state: " + Sg2.Name(StateNames, report.Value!.State));
            return Result.Success();
        }),
        PollValue = id => id.Property == "state" ? new ThermostatOperatingStateGet() : null,
    };
}

/// <summary>Asks for the operating state.</summary>
public sealed class ThermostatOperatingStateGet : CcGet<ThermostatOperatingStateReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatOperatingState;

    /// <inheritdoc/>
    public override byte Command => ThermostatOperatingStateCc.Get;
}

/// <summary>The operating state.</summary>
/// <param name="state">The state (see <see cref="ThermostatOperatingStateCc.StateNames"/>).</param>
public sealed class ThermostatOperatingStateReport(byte state) : CommandClass
{
    /// <summary>The state.</summary>
    public byte State => state;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatOperatingState;

    /// <inheritdoc/>
    public override byte Command => ThermostatOperatingStateCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(state);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("state"), (int)state,
            ValueMetadata.ReadOnlyNumber("Operating state", 0, 255) with { States = Sg2.States(ThermostatOperatingStateCc.StateNames) });
    }

    internal static ThermostatOperatingStateReport Parse(CcFrame frame, CcContext context)
    {
        var state = frame.Reader().ReadByte();
        if (state > ThermostatOperatingStateCc.MaxState) throw new ArgumentException($"Invalid operating state {state}.");
        return new ThermostatOperatingStateReport(state);
    }
}

/// <summary>Asks which states have usage logs (version 2).</summary>
public sealed class ThermostatOperatingStateLoggingSupportedGet : CcGet<ThermostatOperatingStateLoggingSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatOperatingState;

    /// <inheritdoc/>
    public override byte Command => ThermostatOperatingStateCc.LoggingSupportedGet;
}

/// <summary>The states that have usage logs (version 2).</summary>
/// <param name="supportedLoggingTypes">The states (Idle is never included).</param>
public sealed class ThermostatOperatingStateLoggingSupportedReport(IReadOnlyList<int> supportedLoggingTypes) : CommandClass
{
    /// <summary>The states.</summary>
    public IReadOnlyList<int> SupportedLoggingTypes => supportedLoggingTypes;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatOperatingState;

    /// <inheritdoc/>
    public override byte Command => ThermostatOperatingStateCc.LoggingSupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var types = supportedLoggingTypes.Where(t => t != 0).ToList();
        writer.Bytes(BitMask.Encode(types, types.Count == 0 ? 0 : types.Max(), 0));
    }

    internal static ThermostatOperatingStateLoggingSupportedReport Parse(CcFrame frame, CcContext context) =>
        new(BitMask.Parse(frame.Payload.Span, 0).Where(s => s != 0).ToList()); // bit 0 must be zero; ignored when set
}

/// <summary>Asks for the usage logs of some states (version 2).</summary>
/// <param name="requestedStates">The states.</param>
public sealed class ThermostatOperatingStateLoggingGet(IReadOnlyList<int> requestedStates) : CcGet<ThermostatOperatingStateLoggingReport>
{
    /// <summary>The states.</summary>
    public IReadOnlyList<int> RequestedStates => requestedStates;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatOperatingState;

    /// <inheritdoc/>
    public override byte Command => ThermostatOperatingStateCc.LoggingGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Bytes(BitMask.Encode(requestedStates, requestedStates.Count == 0 ? 0 : requestedStates.Max(), 0));

    internal static ThermostatOperatingStateLoggingGet Parse(CcFrame frame, CcContext context) => new(BitMask.Parse(frame.Payload.Span, 0));
}

/// <summary>Usage of one operating state today and yesterday.</summary>
/// <param name="UsageTodayHours">Hours today.</param>
/// <param name="UsageTodayMinutes">Minutes today.</param>
/// <param name="UsageYesterdayHours">Hours yesterday.</param>
/// <param name="UsageYesterdayMinutes">Minutes yesterday.</param>
public readonly record struct ThermostatOperatingStateLoggingData(byte UsageTodayHours, byte UsageTodayMinutes, byte UsageYesterdayHours,
    byte UsageYesterdayMinutes);

/// <summary>Usage logs (version 2). Can be split over several reports; see <see cref="ReportsToFollow"/>.</summary>
/// <param name="reportsToFollow">How many more reports follow.</param>
/// <param name="loggingData">Usage per state.</param>
public sealed class ThermostatOperatingStateLoggingReport(byte reportsToFollow, IReadOnlyDictionary<int, ThermostatOperatingStateLoggingData> loggingData)
    : CommandClass, IPartialReport
{
    int IPartialReport.PartialSession => 0;

    CommandClass IPartialReport.Merge(IReadOnlyList<CommandClass> segments) =>
        MergePartials(segments.Take(segments.Count - 1).Cast<ThermostatOperatingStateLoggingReport>());

    /// <summary>How many more reports follow.</summary>
    public byte ReportsToFollow => reportsToFollow;

    /// <summary>Usage per state.</summary>
    public IReadOnlyDictionary<int, ThermostatOperatingStateLoggingData> LoggingData => loggingData;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.ThermostatOperatingState;

    /// <inheritdoc/>
    public override byte Command => ThermostatOperatingStateCc.LoggingReport;

    /// <summary>
    /// Merges earlier partial reports into this (the last) one, like zwave-js <c>mergePartialCCs</c>: later entries win.
    /// </summary>
    public ThermostatOperatingStateLoggingReport MergePartials(IEnumerable<ThermostatOperatingStateLoggingReport> partials)
    {
        var merged = new Dictionary<int, ThermostatOperatingStateLoggingData>();
        foreach (var partial in partials)
            foreach (var (k, v) in partial.LoggingData) merged[k] = v;
        foreach (var (k, v) in loggingData) merged[k] = v;
        return AddressedLike(new ThermostatOperatingStateLoggingReport(0, merged));
    }

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte(reportsToFollow);
        foreach (var (state, e) in loggingData)
            writer.Byte((byte)(state & 0x0F)).Byte(e.UsageTodayHours).Byte(e.UsageTodayMinutes).Byte(e.UsageYesterdayHours).Byte(e.UsageYesterdayMinutes);
    }

    internal static ThermostatOperatingStateLoggingReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var toFollow = r.ReadByte();
        var data = new Dictionary<int, ThermostatOperatingStateLoggingData>();
        while (r.Remaining >= 5)
        {
            var state = r.ReadByte() & 0x0F;
            data[state] = new ThermostatOperatingStateLoggingData(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte());
        }
        return new ThermostatOperatingStateLoggingReport(toFollow, data);
    }
}
