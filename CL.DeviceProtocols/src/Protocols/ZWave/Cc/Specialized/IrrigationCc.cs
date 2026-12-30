using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Ported from zwave-js cc/src/cc/IrrigationCC.ts (implemented version 1).

/// <summary>Irrigation CC (0x6B): irrigation controllers with a master valve, zone valves and valve tables.</summary>
public static class IrrigationCc
{
    /// <summary>System Info Get.</summary>
    public const byte SystemInfoGet = 0x01;
    /// <summary>System Info Report.</summary>
    public const byte SystemInfoReport = 0x02;
    /// <summary>System Status Get.</summary>
    public const byte SystemStatusGet = 0x03;
    /// <summary>System Status Report.</summary>
    public const byte SystemStatusReport = 0x04;
    /// <summary>System Config Set.</summary>
    public const byte SystemConfigSet = 0x05;
    /// <summary>System Config Get.</summary>
    public const byte SystemConfigGet = 0x06;
    /// <summary>System Config Report.</summary>
    public const byte SystemConfigReport = 0x07;
    /// <summary>Valve Info Get.</summary>
    public const byte ValveInfoGet = 0x08;
    /// <summary>Valve Info Report.</summary>
    public const byte ValveInfoReport = 0x09;
    /// <summary>Valve Config Set.</summary>
    public const byte ValveConfigSet = 0x0A;
    /// <summary>Valve Config Get.</summary>
    public const byte ValveConfigGet = 0x0B;
    /// <summary>Valve Config Report.</summary>
    public const byte ValveConfigReport = 0x0C;
    /// <summary>Valve Run.</summary>
    public const byte ValveRun = 0x0D;
    /// <summary>Valve Table Set.</summary>
    public const byte ValveTableSet = 0x0E;
    /// <summary>Valve Table Get.</summary>
    public const byte ValveTableGet = 0x0F;
    /// <summary>Valve Table Report.</summary>
    public const byte ValveTableReport = 0x10;
    /// <summary>Valve Table Run.</summary>
    public const byte ValveTableRun = 0x11;
    /// <summary>System Shutoff.</summary>
    public const byte SystemShutoff = 0x12;

    /// <summary>Sensor polarity names as zwave-js <c>IrrigationSensorPolarity</c>.</summary>
    public static IReadOnlyDictionary<int, string> PolarityNames { get; } = new Dictionary<int, string>
    {
        [0] = "Low",
        [1] = "High",
    };

    // System status properties (polled with System Status Get).
    private static readonly HashSet<string> StatusProperties =
    [
        "systemVoltage", "flowSensorActive", "pressureSensorActive", "rainSensorActive", "moistureSensorActive", "flow", "pressure",
        "shutoffDuration", "errorNotProgrammed", "errorEmergencyShutdown", "errorHighPressure", "errorLowPressure", "errorValve",
        "masterValveOpen", "firstOpenZoneId",
    ];

    // System config properties (set together with System Config Set).
    private static readonly HashSet<string> SystemConfigProperties =
        ["masterValveDelay", "highPressureThreshold", "lowPressureThreshold", "rainSensorPolarity", "moistureSensorPolarity"];

    // Valve info keys (polled with Valve Info Get); zwave-js polls "connected" while storing "valveConnected".
    private static readonly HashSet<string> ValveInfoKeys =
        ["connected", "valveConnected", "nominalCurrent", "errorShortCircuit", "errorHighCurrent", "errorLowCurrent", "errorMaximumFlow", "errorHighFlow", "errorLowFlow"];

    // Valve config keys (set together with Valve Config Set).
    private static readonly HashSet<string> ValveConfigKeys =
        ["nominalCurrentHighThreshold", "nominalCurrentLowThreshold", "maximumFlow", "highFlowThreshold", "lowFlowThreshold", "useRainSensor", "useMoistureSensor"];

    /// <summary>A system value ID (e.g. "systemVoltage", "masterValveDelay", "shutoff").</summary>
    public static ValueId SystemValue(string property, byte endpoint = 0) => new(CommandClasses.Irrigation, endpoint, property);

    /// <summary>A valve value ID: property is the valve ("master" or its number), key the value (e.g. "valveConnected", "duration").</summary>
    public static ValueId ValveValue(IrrigationValveId valve, string key, byte endpoint = 0) => new(CommandClasses.Irrigation, endpoint, valve.ToString(), key);

    /// <summary>"numValves" (internal).</summary>
    public static ValueId NumValves(byte endpoint = 0) => SystemValue("numValves", endpoint);
    /// <summary>"supportsMasterValve" (internal).</summary>
    public static ValueId SupportsMasterValve(byte endpoint = 0) => SystemValue("supportsMasterValve", endpoint);
    /// <summary>"maxValveTableSize" (internal).</summary>
    public static ValueId MaxValveTableSize(byte endpoint = 0) => SystemValue("maxValveTableSize", endpoint);
    /// <summary>"shutoff": write-only, shuts the system off.</summary>
    public static ValueId ShutoffSystem(byte endpoint = 0) => SystemValue("shutoff", endpoint);

    /// <summary>"Master valve" or "Valve 001" (zwave-js irrigationValveIdToMetadataPrefix).</summary>
    public static string ValvePrefix(IrrigationValveId valve) => valve.IsMaster ? "Master valve" : $"Valve {valve.Zone:000}";

    /// <summary>Metadata of the run duration value of a valve.</summary>
    public static ValueMetadata ValveRunDurationMetadata(IrrigationValveId valve) =>
        ValueMetadata.Number($"{ValvePrefix(valve)}: Run duration", 1, 65535, "s");

    /// <summary>Metadata of the start/stop value of a valve.</summary>
    public static ValueMetadata ValveRunStartStopMetadata(IrrigationValveId valve) =>
        ValueMetadata.Boolean($"{ValvePrefix(valve)}: Start/Stop") with { States = new Dictionary<long, string> { [1] = "Start", [0] = "Stop" } };

    /// <summary>Metadata of the "shutoff" value.</summary>
    public static ValueMetadata ShutoffSystemMetadata { get; } =
        ValueMetadata.WriteOnly(ValueKind.Boolean, "Shutoff system") with { States = new Dictionary<long, string> { [1] = "Shutoff" } };

    /// <summary>The definition.</summary>
    /// <remarks>
    /// A System Config Set and a Valve Config Set carry the whole configuration, so setting one value fills the others from
    /// the stored values and throws <see cref="ArgumentException"/> when one is not known yet, as zwave-js does. An
    /// <see cref="IrrigationSystemConfig"/> or <see cref="IrrigationValveConfig"/> sets everything at once. "startStop"
    /// takes true (run for the stored "duration"), false (stop) or, only here, a run duration in seconds. "duration" is
    /// only stored, never sent.
    /// </remarks>
    public static CcDefinition Definition { get; } = new(CommandClasses.Irrigation, 1, new Dictionary<byte, CcParser>
    {
        [SystemInfoGet] = (_, _) => new IrrigationSystemInfoGet(),
        [SystemInfoReport] = IrrigationSystemInfoReport.Parse,
        [SystemStatusGet] = (_, _) => new IrrigationSystemStatusGet(),
        [SystemStatusReport] = IrrigationSystemStatusReport.Parse,
        [SystemConfigSet] = IrrigationSystemConfigSet.Parse,
        [SystemConfigGet] = (_, _) => new IrrigationSystemConfigGet(),
        [SystemConfigReport] = IrrigationSystemConfigReport.Parse,
        [ValveInfoGet] = IrrigationValveInfoGet.Parse,
        [ValveInfoReport] = IrrigationValveInfoReport.Parse,
        [ValveConfigSet] = IrrigationValveConfigSet.Parse,
        [ValveConfigGet] = IrrigationValveConfigGet.Parse,
        [ValveConfigReport] = IrrigationValveConfigReport.Parse,
        [ValveRun] = IrrigationValveRun.Parse,
        [ValveTableSet] = IrrigationValveTableSet.Parse,
        [ValveTableGet] = IrrigationValveTableGet.Parse,
        [ValveTableReport] = IrrigationValveTableReport.Parse,
        [ValveTableRun] = IrrigationValveTableRun.Parse,
        [SystemShutoff] = IrrigationSystemShutoff.Parse,
    })
    {
        Interviewer = new Interviewer(),
        SetValue = SetValueFor,
        PollValue = PollValueFor,
        StoreOnly = (id, stored) => id.PropertyKey == "duration" && IrrigationValveId.TryParse(id.Property, out _),
    };

    private static CommandClass? SetValueFor(ValueId id, object? value, ValueSetOptions options)
    {
        if (SystemConfigProperties.Contains(id.Property))
        {
            return new IrrigationSystemConfigSet(value as IrrigationSystemConfig ?? SystemConfigWith(id, value, options));
        }
        if (id.Property == "shutoff") return new IrrigationSystemShutoff(0);
        if (!IrrigationValveId.TryParse(id.Property, out var valve)) return null;
        if (id.PropertyKey is null) throw new ArgumentException($"\"{id.Property}\" must be further specified by a property key");
        if (ValveConfigKeys.Contains(id.PropertyKey))
        {
            return new IrrigationValveConfigSet(valve, value as IrrigationValveConfig ?? ValveConfigWith(id, id.PropertyKey, value, options));
        }
        if (id.PropertyKey == "startStop")
        {
            if (value is bool start)
            {
                if (!start) return new IrrigationValveRun(valve, 0);
                var duration = Sg2.Stored(options, id with { PropertyKey = "duration" })
                    ?? throw new ArgumentException("Cannot start a valve run without specifying a duration first!");
                return new IrrigationValveRun(valve, (ushort)Sg2.InRange(duration, 0, ushort.MaxValue, "The run duration"));
            }
            return new IrrigationValveRun(valve, (ushort)Math.Clamp(Cch.ToInt(value), 0, ushort.MaxValue));
        }
        return null;
    }

    // The stored system configuration with one value replaced.
    private static IrrigationSystemConfig SystemConfigWith(ValueId id, object? value, ValueSetOptions options)
    {
        object? Known(string property) => property == id.Property ? value : Sg2.Stored(options, id with { Property = property });
        object Get(string property) => Known(property)
            ?? throw new ArgumentException($"The \"{id.Property}\" property cannot be changed before {property} is known!");

        var delay = (byte)Sg2.InRange(Get("masterValveDelay"), 0, 255, "The master valve delay");
        var high = Cch.ToNumber(Get("highPressureThreshold"));
        var low = Cch.ToNumber(Get("lowPressureThreshold"));
        // A device that reports its polarities as not valid stores neither. zwave-js then refuses every change; here the
        // other values can still be set, and the command marks the polarities as not valid too.
        if (Known("rainSensorPolarity") is null && Known("moistureSensorPolarity") is null)
            return new IrrigationSystemConfig(delay, high, low);
        return new IrrigationSystemConfig(delay, high, low, Sg2.Member(PolarityNames, Get("rainSensorPolarity"), "sensor polarity"),
            Sg2.Member(PolarityNames, Get("moistureSensorPolarity"), "sensor polarity"));
    }

    // The stored configuration of a valve with one value replaced.
    private static IrrigationValveConfig ValveConfigWith(ValueId id, string key, object? value, ValueSetOptions options)
    {
        object Get(string property) => (property == key ? value : Sg2.Stored(options, id with { PropertyKey = property }))
            ?? throw new ArgumentException($"The \"{id.Property}_{key}\" property cannot be changed before {id.Property}_{property} is known!");

        return new IrrigationValveConfig(
            Sg2.InRange(Get("nominalCurrentHighThreshold"), 0, 2550, "The high current threshold"),
            Sg2.InRange(Get("nominalCurrentLowThreshold"), 0, 2550, "The low current threshold"),
            Cch.ToNumber(Get("maximumFlow")), Cch.ToNumber(Get("highFlowThreshold")), Cch.ToNumber(Get("lowFlowThreshold")),
            Cch.ToBool(Get("useRainSensor")), Cch.ToBool(Get("useMoistureSensor")));
    }

    private static CommandClass? PollValueFor(ValueId id)
    {
        if (StatusProperties.Contains(id.Property)) return new IrrigationSystemStatusGet();
        if (SystemConfigProperties.Contains(id.Property)) return new IrrigationSystemConfigGet();
        if (!IrrigationValveId.TryParse(id.Property, out var valve)) return null;
        if (id.PropertyKey is null) throw new ArgumentException($"\"{id.Property}\" must be further specified by a property key");
        if (ValveInfoKeys.Contains(id.PropertyKey)) return new IrrigationValveInfoGet(valve);
        if (ValveConfigKeys.Contains(id.PropertyKey)) return new IrrigationValveConfigGet(valve);
        return null;
    }

    private sealed class Interviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("Querying irrigation system info...");
            var info = await ctx.GetAsync(new IrrigationSystemInfoGet(), ct).ConfigureAwait(false);
            if (info.IsFailure)
            {
                ctx.Log("Time out while querying irrigation system info, skipping interview...");
                return info.Ok();
            }
            var i = info.Value!;
            ctx.Log($"received irrigation system info: supports master valve: {i.SupportsMasterValve}, no. of valves: {i.NumValves}, no. of valve tables: {i.NumValveTables}, max. valve table size: {i.MaxValveTableSize}");

            // For each valve, create the values to start/stop a run, and a shutoff value.
            for (var v = 1; v <= i.NumValves; v++)
            {
                var valve = IrrigationValveId.ForZone((byte)v);
                ctx.SetMetadata(ValveValue(valve, "duration", ctx.EndpointIndex), ValveRunDurationMetadata(valve));
                ctx.SetMetadata(ValveValue(valve, "startStop", ctx.EndpointIndex), ValveRunStartStopMetadata(valve));
            }
            ctx.SetMetadata(ShutoffSystem(ctx.EndpointIndex), ShutoffSystemMetadata);

            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log("Querying irrigation system configuration...");
            var config = await ctx.GetAsync(new IrrigationSystemConfigGet(), ct).ConfigureAwait(false);
            if (config.IsSuccess)
            {
                var c = config.Value!;
                ctx.Log($"received irrigation system configuration: master valve delay: {c.MasterValveDelay} seconds, high pressure threshold: {c.HighPressureThreshold} kPa, low pressure threshold: {c.LowPressureThreshold} kPa");
            }

            ctx.Log("Querying irrigation system status...");
            await ctx.GetAsync(new IrrigationSystemStatusGet(), ct).ConfigureAwait(false);

            if (ctx.GetValue(SupportsMasterValve(ctx.EndpointIndex)) is true)
            {
                ctx.Log("Querying master valve configuration...");
                await ctx.GetAsync(new IrrigationValveConfigGet(IrrigationValveId.Master), ct).ConfigureAwait(false);
                ctx.Log("Querying master valve status...");
                await ctx.GetAsync(new IrrigationValveInfoGet(IrrigationValveId.Master), ct).ConfigureAwait(false);
            }

            var numValves = ctx.GetValue(NumValves(ctx.EndpointIndex)) is int n ? n : 0;
            for (var v = 1; v <= numValves; v++)
            {
                var valve = IrrigationValveId.ForZone((byte)v);
                ctx.Log($"Querying configuration for valve {v:000}...");
                await ctx.GetAsync(new IrrigationValveConfigGet(valve), ct).ConfigureAwait(false);
                ctx.Log($"Querying status for valve {v:000}...");
                await ctx.GetAsync(new IrrigationValveInfoGet(valve), ct).ConfigureAwait(false);
            }
            return Result.Success();
        }
    }

    // Reads a flow/pressure value whose scale must be 0.
    internal static double ReadScale0(ReadOnlySpan<byte> payload, ref int offset)
    {
        var (value, scale, read) = CcEncoding.ReadFloatWithScale(payload[offset..]);
        if (scale != 0) throw new ArgumentException($"Unexpected scale {scale}.");
        offset += read;
        return value;
    }

    // Reads the valve ID of byte 0 (bit 0: master) and byte 1 (zone number).
    internal static IrrigationValveId ReadValveId(ReadOnlySpan<byte> payload, int minLength)
    {
        if (payload.Length < minLength) throw new PayloadTooShortException(minLength, payload.Length);
        return (payload[0] & 0x01) != 0 ? IrrigationValveId.Master : IrrigationValveId.ForZone(payload[1]);
    }

    // Writes the valve type and ID bytes of a request (a zone of 0 is sent as 1, like zwave-js).
    internal static PayloadWriter WriteValveId(PayloadWriter writer, IrrigationValveId valve) =>
        writer.Byte(valve.IsMaster ? (byte)1 : (byte)0).Byte(valve.IsMaster ? (byte)1 : valve.Zone == 0 ? (byte)1 : valve.Zone);
}

/// <summary>A valve: the master valve or a zone valve (1-255).</summary>
/// <remarks>As a value property it is "master" or the zone number (zwave-js <c>ValveId</c>).</remarks>
public readonly record struct IrrigationValveId
{
    private IrrigationValveId(bool isMaster, byte zone)
    {
        IsMaster = isMaster;
        Zone = zone;
    }

    /// <summary>The master valve.</summary>
    public static IrrigationValveId Master => new(true, 0);

    /// <summary>A zone valve.</summary>
    public static IrrigationValveId ForZone(byte zone) => new(false, zone);

    /// <summary>Whether this is the master valve.</summary>
    public bool IsMaster { get; }

    /// <summary>The zone valve number (0 for the master valve).</summary>
    public byte Zone { get; }

    /// <summary>Parses a value property ("master" or a zone number of at least 1).</summary>
    public static bool TryParse(string property, out IrrigationValveId valve)
    {
        if (property == "master")
        {
            valve = Master;
            return true;
        }
        if (byte.TryParse(property, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var zone) && zone >= 1)
        {
            valve = ForZone(zone);
            return true;
        }
        valve = default;
        return false;
    }

    /// <summary>"master" or the zone number.</summary>
    public override string ToString() => IsMaster ? "master" : Cch.Key(Zone);
}

/// <summary>The system configuration, for System Config Set and for setting a system config value.</summary>
/// <param name="MasterValveDelay">Delay between opening the master valve and a zone valve, in seconds.</param>
/// <param name="HighPressureThreshold">High pressure threshold in kPa.</param>
/// <param name="LowPressureThreshold">Low pressure threshold in kPa.</param>
/// <param name="RainSensorPolarity">Rain sensor polarity (0 low, 1 high), when set.</param>
/// <param name="MoistureSensorPolarity">Moisture sensor polarity (0 low, 1 high), when set.</param>
public sealed record IrrigationSystemConfig(byte MasterValveDelay, double HighPressureThreshold, double LowPressureThreshold,
    byte? RainSensorPolarity = null, byte? MoistureSensorPolarity = null)
{
    internal void Write(PayloadWriter writer)
    {
        var polarity = (RainSensorPolarity ?? 0) | ((MoistureSensorPolarity ?? 0) << 1);
        if (RainSensorPolarity is not null || MoistureSensorPolarity is not null) polarity |= 0x80; // valid bit
        writer.Byte(MasterValveDelay).WriteFloatWithScale(HighPressureThreshold, 0).WriteFloatWithScale(LowPressureThreshold, 0).Byte((byte)polarity);
    }

    internal static IrrigationSystemConfig Read(ReadOnlySpan<byte> p)
    {
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        var offset = 1;
        var high = IrrigationCc.ReadScale0(p, ref offset);
        var low = IrrigationCc.ReadScale0(p, ref offset);
        if (p.Length < offset + 1) throw new PayloadTooShortException(offset + 1, p.Length);
        var polarity = p[offset];
        return (polarity & 0x80) != 0
            ? new IrrigationSystemConfig(p[0], high, low, (byte)(polarity & 0x01), (byte)((polarity & 0x02) >> 1))
            : new IrrigationSystemConfig(p[0], high, low);
    }
}

/// <summary>The configuration of a valve, for Valve Config Set and for setting a valve config value.</summary>
/// <param name="NominalCurrentHighThreshold">High current threshold in mA (steps of 10).</param>
/// <param name="NominalCurrentLowThreshold">Low current threshold in mA (steps of 10).</param>
/// <param name="MaximumFlow">Maximum flow in l/h.</param>
/// <param name="HighFlowThreshold">High flow threshold in l/h.</param>
/// <param name="LowFlowThreshold">Low flow threshold in l/h.</param>
/// <param name="UseRainSensor">Whether the valve uses the rain sensor.</param>
/// <param name="UseMoistureSensor">Whether the valve uses the moisture sensor.</param>
public sealed record IrrigationValveConfig(int NominalCurrentHighThreshold, int NominalCurrentLowThreshold, double MaximumFlow,
    double HighFlowThreshold, double LowFlowThreshold, bool UseRainSensor, bool UseMoistureSensor)
{
    internal void Write(PayloadWriter writer) => writer
        .Byte((byte)(NominalCurrentHighThreshold / 10)).Byte((byte)(NominalCurrentLowThreshold / 10))
        .WriteFloatWithScale(MaximumFlow, 0).WriteFloatWithScale(HighFlowThreshold, 0).WriteFloatWithScale(LowFlowThreshold, 0)
        .Byte((byte)((UseRainSensor ? 0x01 : 0) | (UseMoistureSensor ? 0x02 : 0)));

    internal static IrrigationValveConfig Read(ReadOnlySpan<byte> p)
    {
        if (p.Length < 4) throw new PayloadTooShortException(4, p.Length);
        var offset = 4;
        var max = IrrigationCc.ReadScale0(p, ref offset);
        var high = IrrigationCc.ReadScale0(p, ref offset);
        var low = IrrigationCc.ReadScale0(p, ref offset);
        if (p.Length < offset + 1) throw new PayloadTooShortException(offset + 1, p.Length);
        return new IrrigationValveConfig(10 * p[2], 10 * p[3], max, high, low, (p[offset] & 0x01) != 0, (p[offset] & 0x02) != 0);
    }
}

/// <summary>One entry of a valve table.</summary>
/// <param name="ValveId">The zone valve.</param>
/// <param name="Duration">Run time in seconds (0 turns the valve off).</param>
public readonly record struct IrrigationValveTableEntry(byte ValveId, ushort Duration);

/// <summary>Asks for the system info.</summary>
public sealed class IrrigationSystemInfoGet : CcGet<IrrigationSystemInfoReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.SystemInfoGet;
}

/// <summary>The system info.</summary>
/// <param name="supportsMasterValve">Whether there is a master valve.</param>
/// <param name="numValves">Number of zone valves.</param>
/// <param name="numValveTables">Number of valve tables.</param>
/// <param name="maxValveTableSize">Maximum entries per valve table.</param>
public sealed class IrrigationSystemInfoReport(bool supportsMasterValve, byte numValves, byte numValveTables, byte maxValveTableSize) : CommandClass
{
    /// <summary>Whether there is a master valve.</summary>
    public bool SupportsMasterValve => supportsMasterValve;

    /// <summary>Number of zone valves.</summary>
    public byte NumValves => numValves;

    /// <summary>Number of valve tables.</summary>
    public byte NumValveTables => numValveTables;

    /// <summary>Maximum entries per valve table.</summary>
    public byte MaxValveTableSize => maxValveTableSize;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.SystemInfoReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(supportsMasterValve ? (byte)1 : (byte)0).Byte(numValves).Byte(numValveTables).Byte((byte)(maxValveTableSize & 0x0F));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("numValves"), (int)numValves);
        yield return new ValueUpdate(Value("numValveTables"), (int)numValveTables);
        yield return new ValueUpdate(Value("supportsMasterValve"), supportsMasterValve);
        yield return new ValueUpdate(Value("maxValveTableSize"), (int)maxValveTableSize);
    }

    internal static IrrigationSystemInfoReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new IrrigationSystemInfoReport((r.ReadByte() & 0x01) != 0, r.ReadByte(), r.ReadByte(), (byte)(r.ReadByte() & 0x0F));
    }
}

/// <summary>Asks for the system status.</summary>
public sealed class IrrigationSystemStatusGet : CcGet<IrrigationSystemStatusReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.SystemStatusGet;
}

/// <summary>The system status.</summary>
public sealed class IrrigationSystemStatusReport : CommandClass
{
    /// <summary>System voltage in V.</summary>
    public byte SystemVoltage { get; init; }
    /// <summary>Flow sensor active.</summary>
    public bool FlowSensorActive { get; init; }
    /// <summary>Pressure sensor active.</summary>
    public bool PressureSensorActive { get; init; }
    /// <summary>Rain sensor attached and active.</summary>
    public bool RainSensorActive { get; init; }
    /// <summary>Moisture sensor attached and active.</summary>
    public bool MoistureSensorActive { get; init; }
    /// <summary>Flow in l/h (only when the flow sensor is active).</summary>
    public double? Flow { get; init; }
    /// <summary>Pressure in kPa (only when the pressure sensor is active).</summary>
    public double? Pressure { get; init; }
    /// <summary>Remaining shutoff duration in hours.</summary>
    public byte ShutoffDuration { get; init; }
    /// <summary>Error: device not programmed.</summary>
    public bool ErrorNotProgrammed { get; init; }
    /// <summary>Error: emergency shutdown.</summary>
    public bool ErrorEmergencyShutdown { get; init; }
    /// <summary>Error: high pressure.</summary>
    public bool ErrorHighPressure { get; init; }
    /// <summary>Error: low pressure.</summary>
    public bool ErrorLowPressure { get; init; }
    /// <summary>Error: a valve reports an error.</summary>
    public bool ErrorValve { get; init; }
    /// <summary>Master valve is open.</summary>
    public bool MasterValveOpen { get; init; }
    /// <summary>First open zone valve (null: none).</summary>
    public byte? FirstOpenZoneId { get; init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.SystemStatusReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var sensors = (FlowSensorActive ? 0x01 : 0) | (PressureSensorActive ? 0x02 : 0) | (RainSensorActive ? 0x04 : 0) | (MoistureSensorActive ? 0x08 : 0);
        var errors = (ErrorNotProgrammed ? 0x01 : 0) | (ErrorEmergencyShutdown ? 0x02 : 0) | (ErrorHighPressure ? 0x04 : 0)
            | (ErrorLowPressure ? 0x08 : 0) | (ErrorValve ? 0x10 : 0);
        writer.Byte(SystemVoltage).Byte((byte)sensors)
            .WriteFloatWithScale(Flow ?? 0, 0).WriteFloatWithScale(Pressure ?? 0, 0)
            .Byte(ShutoffDuration).Byte((byte)errors).Byte(MasterValveOpen ? (byte)1 : (byte)0).Byte(FirstOpenZoneId ?? 0);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("systemVoltage"), (int)SystemVoltage, ValueMetadata.ReadOnlyNumber("System voltage", 0, 255, "V"));
        yield return new ValueUpdate(Value("flowSensorActive"), FlowSensorActive, ValueMetadata.ReadOnlyBoolean("Flow sensor active"));
        yield return new ValueUpdate(Value("pressureSensorActive"), PressureSensorActive, ValueMetadata.ReadOnlyBoolean("Pressure sensor active"));
        yield return new ValueUpdate(Value("rainSensorActive"), RainSensorActive, ValueMetadata.ReadOnlyBoolean("Rain sensor attached and active"));
        yield return new ValueUpdate(Value("moistureSensorActive"), MoistureSensorActive, ValueMetadata.ReadOnlyBoolean("Moisture sensor attached and active"));
        if (Flow is { } flow) yield return new ValueUpdate(Value("flow"), flow, ValueMetadata.ReadOnlyNumber("Flow", unit: "l/h"));
        if (Pressure is { } pressure) yield return new ValueUpdate(Value("pressure"), pressure, ValueMetadata.ReadOnlyNumber("Pressure", unit: "kPa"));
        yield return new ValueUpdate(Value("shutoffDuration"), (int)ShutoffDuration, ValueMetadata.ReadOnlyNumber("Remaining shutoff duration", 0, 255, "hours"));
        yield return new ValueUpdate(Value("errorNotProgrammed"), ErrorNotProgrammed, ValueMetadata.ReadOnlyBoolean("Error: device not programmed"));
        yield return new ValueUpdate(Value("errorEmergencyShutdown"), ErrorEmergencyShutdown, ValueMetadata.ReadOnlyBoolean("Error: emergency shutdown"));
        yield return new ValueUpdate(Value("errorHighPressure"), ErrorHighPressure, ValueMetadata.ReadOnlyBoolean("Error: high pressure"));
        yield return new ValueUpdate(Value("errorLowPressure"), ErrorLowPressure, ValueMetadata.ReadOnlyBoolean("Error: low pressure"));
        yield return new ValueUpdate(Value("errorValve"), ErrorValve, ValueMetadata.ReadOnlyBoolean("Error: valve reporting error"));
        yield return new ValueUpdate(Value("masterValveOpen"), MasterValveOpen, ValueMetadata.ReadOnlyBoolean("Master valve is open"));
        if (FirstOpenZoneId is { } zone) yield return new ValueUpdate(Value("firstOpenZoneId"), (int)zone, ValueMetadata.ReadOnlyNumber("First open zone valve ID"));
    }

    internal static IrrigationSystemStatusReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        var offset = 2;
        var flow = IrrigationCc.ReadScale0(p, ref offset);
        var pressure = IrrigationCc.ReadScale0(p, ref offset);
        if (p.Length < offset + 4) throw new PayloadTooShortException(offset + 4, p.Length);
        var errors = p[offset + 1];
        return new IrrigationSystemStatusReport
        {
            SystemVoltage = p[0],
            FlowSensorActive = (p[1] & 0x01) != 0,
            PressureSensorActive = (p[1] & 0x02) != 0,
            RainSensorActive = (p[1] & 0x04) != 0,
            MoistureSensorActive = (p[1] & 0x08) != 0,
            Flow = (p[1] & 0x01) != 0 ? flow : null,
            Pressure = (p[1] & 0x02) != 0 ? pressure : null,
            ShutoffDuration = p[offset],
            ErrorNotProgrammed = (errors & 0x01) != 0,
            ErrorEmergencyShutdown = (errors & 0x02) != 0,
            ErrorHighPressure = (errors & 0x04) != 0,
            ErrorLowPressure = (errors & 0x08) != 0,
            ErrorValve = (errors & 0x10) != 0,
            MasterValveOpen = (p[offset + 2] & 0x01) != 0,
            FirstOpenZoneId = p[offset + 3] != 0 ? p[offset + 3] : null,
        };
    }
}

/// <summary>Sets the system configuration.</summary>
/// <param name="config">The configuration.</param>
public sealed class IrrigationSystemConfigSet(IrrigationSystemConfig config) : CommandClass
{
    /// <summary>The configuration.</summary>
    public IrrigationSystemConfig Config => config;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.SystemConfigSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => config.Write(writer);

    internal static IrrigationSystemConfigSet Parse(CcFrame frame, CcContext context) => new(IrrigationSystemConfig.Read(frame.Payload.Span));
}

/// <summary>Asks for the system configuration.</summary>
public sealed class IrrigationSystemConfigGet : CcGet<IrrigationSystemConfigReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.SystemConfigGet;
}

/// <summary>The system configuration.</summary>
/// <param name="config">The configuration.</param>
public sealed class IrrigationSystemConfigReport(IrrigationSystemConfig config) : CommandClass
{
    /// <summary>The configuration.</summary>
    public IrrigationSystemConfig Config => config;

    /// <summary>Master valve delay in seconds.</summary>
    public byte MasterValveDelay => config.MasterValveDelay;

    /// <summary>High pressure threshold in kPa.</summary>
    public double HighPressureThreshold => config.HighPressureThreshold;

    /// <summary>Low pressure threshold in kPa.</summary>
    public double LowPressureThreshold => config.LowPressureThreshold;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.SystemConfigReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => config.Write(writer);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        var polarityStates = Sg2.States(IrrigationCc.PolarityNames);
        yield return new ValueUpdate(Value("masterValveDelay"), (int)config.MasterValveDelay,
            ValueMetadata.Number("Master valve delay", 0, 255, "seconds") with
            {
                Description = "The delay between turning on the master valve and turning on any zone valve",
            });
        yield return new ValueUpdate(Value("highPressureThreshold"), config.HighPressureThreshold, ValueMetadata.Number("High pressure threshold", unit: "kPa"));
        yield return new ValueUpdate(Value("lowPressureThreshold"), config.LowPressureThreshold, ValueMetadata.Number("Low pressure threshold", unit: "kPa"));
        if (config.RainSensorPolarity is { } rain)
            yield return new ValueUpdate(Value("rainSensorPolarity"), (int)rain, ValueMetadata.Number("Rain sensor polarity", 0, 1) with { States = polarityStates });
        if (config.MoistureSensorPolarity is { } moisture)
            yield return new ValueUpdate(Value("moistureSensorPolarity"), (int)moisture, ValueMetadata.Number("Moisture sensor polarity", 0, 1) with { States = polarityStates });
    }

    internal static IrrigationSystemConfigReport Parse(CcFrame frame, CcContext context) => new(IrrigationSystemConfig.Read(frame.Payload.Span));
}

/// <summary>Asks for the info of a valve.</summary>
/// <param name="valveId">The valve.</param>
public sealed class IrrigationValveInfoGet(IrrigationValveId valveId) : CcGet<IrrigationValveInfoReport>
{
    /// <summary>The valve.</summary>
    public IrrigationValveId ValveId => valveId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.ValveInfoGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => IrrigationCc.WriteValveId(writer, valveId);

    /// <inheritdoc/>
    protected override bool Matches(IrrigationValveInfoReport report) => report.ValveId == valveId;

    internal static IrrigationValveInfoGet Parse(CcFrame frame, CcContext context) => new(IrrigationCc.ReadValveId(frame.Payload.Span, 2));
}

/// <summary>The info of a valve.</summary>
public sealed class IrrigationValveInfoReport : CommandClass
{
    /// <summary>The valve.</summary>
    public IrrigationValveId ValveId { get; init; }
    /// <summary>Whether the valve is connected.</summary>
    public bool Connected { get; init; }
    /// <summary>Nominal current in mA.</summary>
    public int NominalCurrent { get; init; }
    /// <summary>Short circuit detected.</summary>
    public bool ErrorShortCircuit { get; init; }
    /// <summary>Current above the high threshold.</summary>
    public bool ErrorHighCurrent { get; init; }
    /// <summary>Current below the low threshold.</summary>
    public bool ErrorLowCurrent { get; init; }
    /// <summary>Maximum flow detected (master valve only).</summary>
    public bool? ErrorMaximumFlow { get; init; }
    /// <summary>Flow above the high threshold (master valve only).</summary>
    public bool? ErrorHighFlow { get; init; }
    /// <summary>Flow below the low threshold (master valve only).</summary>
    public bool? ErrorLowFlow { get; init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.ValveInfoReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var errors = (ErrorShortCircuit ? 0x01 : 0) | (ErrorHighCurrent ? 0x02 : 0) | (ErrorLowCurrent ? 0x04 : 0);
        if (ValveId.IsMaster)
            errors |= (ErrorMaximumFlow == true ? 0x08 : 0) | (ErrorHighFlow == true ? 0x10 : 0) | (ErrorLowFlow == true ? 0x20 : 0);
        writer.Byte((byte)((ValveId.IsMaster ? 0x01 : 0) | (Connected ? 0x02 : 0)))
            .Byte(ValveId.IsMaster ? (byte)1 : ValveId.Zone)
            .Byte((byte)(NominalCurrent / 10))
            .Byte((byte)errors);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        var prefix = IrrigationCc.ValvePrefix(ValveId);
        var valve = ValveId.ToString();
        yield return new ValueUpdate(Value(valve, "valveConnected"), Connected, ValueMetadata.ReadOnlyBoolean($"{prefix}: Connected"));
        yield return new ValueUpdate(Value(valve, "nominalCurrent"), NominalCurrent, ValueMetadata.ReadOnlyNumber($"{prefix}: Nominal current", unit: "mA"));
        yield return new ValueUpdate(Value(valve, "errorShortCircuit"), ErrorShortCircuit, ValueMetadata.ReadOnlyBoolean($"{prefix}: Error - Short circuit detected"));
        yield return new ValueUpdate(Value(valve, "errorHighCurrent"), ErrorHighCurrent, ValueMetadata.ReadOnlyBoolean($"{prefix}: Error - Current above high threshold"));
        yield return new ValueUpdate(Value(valve, "errorLowCurrent"), ErrorLowCurrent, ValueMetadata.ReadOnlyBoolean($"{prefix}: Error - Current below low threshold"));
        if (ErrorMaximumFlow is { } max)
            yield return new ValueUpdate(Value(valve, "errorMaximumFlow"), max, ValueMetadata.ReadOnlyBoolean($"{prefix}: Error - Maximum flow detected"));
        if (ErrorHighFlow is { } high)
            yield return new ValueUpdate(Value(valve, "errorHighFlow"), high, ValueMetadata.ReadOnlyBoolean($"{prefix}: Error - Flow above high threshold"));
        if (ErrorLowFlow is { } low)
            yield return new ValueUpdate(Value(valve, "errorLowFlow"), low, ValueMetadata.ReadOnlyBoolean($"{prefix}: Error - Flow below low threshold"));
    }

    internal static IrrigationValveInfoReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        var valve = IrrigationCc.ReadValveId(p, 4);
        return new IrrigationValveInfoReport
        {
            ValveId = valve,
            Connected = (p[0] & 0x02) != 0,
            NominalCurrent = 10 * p[2],
            ErrorShortCircuit = (p[3] & 0x01) != 0,
            ErrorHighCurrent = (p[3] & 0x02) != 0,
            ErrorLowCurrent = (p[3] & 0x04) != 0,
            ErrorMaximumFlow = valve.IsMaster ? (p[3] & 0x08) != 0 : null,
            ErrorHighFlow = valve.IsMaster ? (p[3] & 0x10) != 0 : null,
            ErrorLowFlow = valve.IsMaster ? (p[3] & 0x20) != 0 : null,
        };
    }
}

/// <summary>Sets the configuration of a valve.</summary>
/// <param name="valveId">The valve.</param>
/// <param name="config">The configuration.</param>
public sealed class IrrigationValveConfigSet(IrrigationValveId valveId, IrrigationValveConfig config) : CommandClass
{
    /// <summary>The valve.</summary>
    public IrrigationValveId ValveId => valveId;

    /// <summary>The configuration.</summary>
    public IrrigationValveConfig Config => config;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.ValveConfigSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => config.Write(IrrigationCc.WriteValveId(writer, valveId));

    internal static IrrigationValveConfigSet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        return new IrrigationValveConfigSet(IrrigationCc.ReadValveId(p, 4), IrrigationValveConfig.Read(p));
    }
}

/// <summary>Asks for the configuration of a valve.</summary>
/// <param name="valveId">The valve.</param>
public sealed class IrrigationValveConfigGet(IrrigationValveId valveId) : CcGet<IrrigationValveConfigReport>
{
    /// <summary>The valve.</summary>
    public IrrigationValveId ValveId => valveId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.ValveConfigGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => IrrigationCc.WriteValveId(writer, valveId);

    /// <inheritdoc/>
    protected override bool Matches(IrrigationValveConfigReport report) => report.ValveId == valveId;

    internal static IrrigationValveConfigGet Parse(CcFrame frame, CcContext context) => new(IrrigationCc.ReadValveId(frame.Payload.Span, 2));
}

/// <summary>The configuration of a valve.</summary>
/// <param name="valveId">The valve.</param>
/// <param name="config">The configuration.</param>
public sealed class IrrigationValveConfigReport(IrrigationValveId valveId, IrrigationValveConfig config) : CommandClass
{
    /// <summary>The valve.</summary>
    public IrrigationValveId ValveId => valveId;

    /// <summary>The configuration.</summary>
    public IrrigationValveConfig Config => config;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.ValveConfigReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        config.Write(writer.Byte(valveId.IsMaster ? (byte)1 : (byte)0).Byte(valveId.IsMaster ? (byte)1 : valveId.Zone));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        var prefix = IrrigationCc.ValvePrefix(valveId);
        var valve = valveId.ToString();
        yield return new ValueUpdate(Value(valve, "nominalCurrentHighThreshold"), config.NominalCurrentHighThreshold,
            ValueMetadata.Number($"{prefix}: Nominal current - high threshold", 0, 2550, "mA"));
        yield return new ValueUpdate(Value(valve, "nominalCurrentLowThreshold"), config.NominalCurrentLowThreshold,
            ValueMetadata.Number($"{prefix}: Nominal current - low threshold", 0, 2550, "mA"));
        yield return new ValueUpdate(Value(valve, "maximumFlow"), config.MaximumFlow, ValueMetadata.Number($"{prefix}: Maximum flow", 0, unit: "l/h"));
        yield return new ValueUpdate(Value(valve, "highFlowThreshold"), config.HighFlowThreshold, ValueMetadata.Number($"{prefix}: High flow threshold", 0, unit: "l/h"));
        yield return new ValueUpdate(Value(valve, "lowFlowThreshold"), config.LowFlowThreshold, ValueMetadata.Number($"{prefix}: Low flow threshold", 0, unit: "l/h"));
        yield return new ValueUpdate(Value(valve, "useRainSensor"), config.UseRainSensor, ValueMetadata.Boolean($"{prefix}: Use rain sensor"));
        yield return new ValueUpdate(Value(valve, "useMoistureSensor"), config.UseMoistureSensor, ValueMetadata.Boolean($"{prefix}: Use moisture sensor"));
    }

    internal static IrrigationValveConfigReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        return new IrrigationValveConfigReport(IrrigationCc.ReadValveId(p, 4), IrrigationValveConfig.Read(p));
    }
}

/// <summary>Runs a valve for a time, or turns it off (duration 0).</summary>
/// <param name="valveId">The valve.</param>
/// <param name="duration">Run time in seconds; 0 turns the valve off.</param>
public sealed class IrrigationValveRun(IrrigationValveId valveId, ushort duration) : CommandClass
{
    /// <summary>The valve.</summary>
    public IrrigationValveId ValveId => valveId;

    /// <summary>Run time in seconds.</summary>
    public ushort Duration => duration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.ValveRun;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => IrrigationCc.WriteValveId(writer, valveId).UInt16(duration);

    internal static IrrigationValveRun Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        var valve = IrrigationCc.ReadValveId(p, 4);
        return new IrrigationValveRun(valve, (ushort)((p[2] << 8) | p[3]));
    }
}

/// <summary>Sets a valve table.</summary>
/// <param name="tableId">The table.</param>
/// <param name="entries">The entries (zwave-js checks them against the cached maximum table size; that is up to the caller here).</param>
public sealed class IrrigationValveTableSet(byte tableId, IReadOnlyList<IrrigationValveTableEntry> entries) : CommandClass
{
    /// <summary>The table.</summary>
    public byte TableId => tableId;

    /// <summary>The entries.</summary>
    public IReadOnlyList<IrrigationValveTableEntry> Entries => entries;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.ValveTableSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => IrrigationValveTableReport.WriteTable(writer, tableId, entries);

    internal static IrrigationValveTableSet Parse(CcFrame frame, CcContext context)
    {
        var (id, entries) = IrrigationValveTableReport.ReadTable(frame.Payload.Span);
        return new IrrigationValveTableSet(id, entries);
    }
}

/// <summary>Asks for a valve table.</summary>
/// <param name="tableId">The table.</param>
public sealed class IrrigationValveTableGet(byte tableId) : CcGet<IrrigationValveTableReport>
{
    /// <summary>The table.</summary>
    public byte TableId => tableId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.ValveTableGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(tableId);

    /// <inheritdoc/>
    protected override bool Matches(IrrigationValveTableReport report) => report.TableId == tableId;

    internal static IrrigationValveTableGet Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}

/// <summary>A valve table.</summary>
/// <param name="tableId">The table.</param>
/// <param name="entries">The entries.</param>
public sealed class IrrigationValveTableReport(byte tableId, IReadOnlyList<IrrigationValveTableEntry> entries) : CommandClass
{
    /// <summary>The table.</summary>
    public byte TableId => tableId;

    /// <summary>The entries.</summary>
    public IReadOnlyList<IrrigationValveTableEntry> Entries => entries;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.ValveTableReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => WriteTable(writer, tableId, entries);

    internal static void WriteTable(PayloadWriter writer, byte tableId, IReadOnlyList<IrrigationValveTableEntry> entries)
    {
        writer.Byte(tableId);
        foreach (var e in entries) writer.Byte(e.ValveId).UInt16(e.Duration);
    }

    internal static (byte TableId, List<IrrigationValveTableEntry> Entries) ReadTable(ReadOnlySpan<byte> p)
    {
        if (p.Length < 1) throw new PayloadTooShortException(1, 0);
        if ((p.Length - 1) % 3 != 0) throw new ArgumentException("Valve table entries must be 3 bytes each.");
        List<IrrigationValveTableEntry> entries = [];
        for (var offset = 1; offset < p.Length; offset += 3)
            entries.Add(new IrrigationValveTableEntry(p[offset], (ushort)((p[offset + 1] << 8) | p[offset + 2])));
        return (p[0], entries);
    }

    internal static IrrigationValveTableReport Parse(CcFrame frame, CcContext context)
    {
        var (id, entries) = ReadTable(frame.Payload.Span);
        return new IrrigationValveTableReport(id, entries);
    }
}

/// <summary>Runs valve tables one after another.</summary>
public sealed class IrrigationValveTableRun : CommandClass
{
    /// <summary>Creates the command.</summary>
    /// <param name="tableIds">At least one table.</param>
    public IrrigationValveTableRun(IReadOnlyList<byte> tableIds)
    {
        if (tableIds.Count < 1) throw new ArgumentException("At least one table ID must be specified.");
        TableIds = tableIds;
    }

    /// <summary>The tables.</summary>
    public IReadOnlyList<byte> TableIds { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.ValveTableRun;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        foreach (var id in TableIds) writer.Byte(id);
    }

    internal static IrrigationValveTableRun Parse(CcFrame frame, CcContext context)
    {
        if (frame.Payload.Length < 1) throw new PayloadTooShortException(1, 0);
        return new IrrigationValveTableRun(frame.Payload.ToArray());
    }
}

/// <summary>Shuts the system off.</summary>
/// <param name="duration">Hours to stay off; 0 turns it off temporarily, 255 (or null) permanently, blocking schedules.</param>
public sealed class IrrigationSystemShutoff(byte? duration = null) : CommandClass
{
    /// <summary>Hours to stay off (null: permanently).</summary>
    public byte? Duration => duration;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Irrigation;

    /// <inheritdoc/>
    public override byte Command => IrrigationCc.SystemShutoff;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(duration ?? 255);

    internal static IrrigationSystemShutoff Parse(CcFrame frame, CcContext context) => new(frame.Reader().ReadByte());
}
