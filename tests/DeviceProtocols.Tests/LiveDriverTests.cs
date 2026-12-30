using System.Globalization;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CL.DeviceProtocols.Transport;
using Xunit.Abstractions;

namespace DeviceProtocols.Tests;

/// <summary>
/// Drives a real network through <see cref="ZWaveDriver"/>. For every reachable node it reads the node information,
/// finds out whether S0/S2 works with the given keys, queries CC versions and reads Battery, Multilevel Sensor, Meter,
/// Binary Switch and Thermostat Setpoint. Sleeping nodes are handled when they send a Wake Up Notification (if
/// CL_ZWAVE_TEST_WAKE_MINUTES is set), and are sent back to sleep afterwards.
/// <para>
/// It only reads, unless CL_ZWAVE_TEST_SETPOINT is set (e.g. "23"): then the heating setpoint of every thermostat is
/// set to that value in °C. Skips unless CL_ZWAVE_TEST_PORT is set. Keys come from CL_ZWAVE_TEST_S2_KEYS (hex, comma
/// separated: Unauthenticated, Authenticated, Access Control) and CL_ZWAVE_TEST_S0_KEY. Never commit real keys.
/// </para>
/// </summary>
public class LiveDriverTests(ITestOutputHelper output)
{
    private static readonly string? Port = Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_PORT");
    private static readonly string? S2Keys = Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_S2_KEYS");
    private static readonly string? S0Key = Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_S0_KEY");
    private static readonly string? Setpoint = Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_SETPOINT");
    private static readonly string? WakeMinutes = Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_WAKE_MINUTES");
    private static readonly string? OnlyNodes = Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_NODES");
    private static readonly bool Trace = Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_TRACE") == "1";

    private static readonly SendCommandOptions Quick = new() { ReportTimeout = TimeSpan.FromSeconds(5) };

    private void Log(string line) => output.WriteLine($"{DateTime.Now:HH:mm:ss} {line}");

    [Fact]
    public async Task Reads_the_network_through_the_driver()
    {
        if (string.IsNullOrEmpty(Port))
        {
            output.WriteLine("CL_ZWAVE_TEST_PORT not set; skipped.");
            return;
        }

        var keys = new Dictionary<SecurityClass, byte[]>();
        SecurityClass[] s2Classes = [SecurityClass.S2Unauthenticated, SecurityClass.S2Authenticated, SecurityClass.S2AccessControl];
        var s2List = (S2Keys ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < Math.Min(s2List.Length, 3); i++) keys[s2Classes[i]] = Convert.FromHexString(s2List[i]);
        if (!string.IsNullOrEmpty(S0Key)) keys[SecurityClass.S0Legacy] = Convert.FromHexString(S0Key);
        double? setpoint = string.IsNullOrEmpty(Setpoint) ? null : double.Parse(Setpoint, CultureInfo.InvariantCulture);

        await using var host = new SerialApiHost(new SerialPortTransport(Port));
        (await host.StartAsync()).ThrowIfFailure();
        await using var driver = new ZWaveDriver(host, new ZWaveDriverOptions { NetworkKeys = keys });
        (await driver.StartAsync()).ThrowIfFailure();
        var id = driver.Identity!;
        Log($"controller node {id.OwnNodeId}, nodes {string.Join(", ", id.AllNodeIds)}; setpoint {(setpoint is null ? "read only" : $"{setpoint} °C")}");

        if (Trace)
        {
            driver.FrameReceived += (n, b) => Log($"  <- node {n} raw {Convert.ToHexString(b.Span)}");
            driver.CommandDropped += (n, u) => Log($"  dropped from node {n}: {u.Reason} {u.Error?.Message}");
            driver.CommandReceived += r =>
            {
                if (r.Received is SecurityCommandEncapsulation { DecryptedCcBytes: { } d }) Log($"  <- node {r.NodeId} S0 decrypted {Convert.ToHexString(d)}");
                Log($"  <- node {r.NodeId}: {Describe(r.Command)}");
            };
        }
        var only = (OnlyNodes ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(ushort.Parse).ToHashSet();

        var sleeping = new List<ushort>();
        foreach (var nodeId in id.AllNodeIds.Where(n => n != id.OwnNodeId && (only.Count == 0 || only.Contains(n))))
        {
            var node = driver.GetOrAddNode(nodeId);
            var info = (await host.SendAsync(new GetNodeProtocolInfoRequest(nodeId))).ValueOrThrow();
            node.Protocol = info.Protocol;
            node.DeviceClass = info.DeviceClass;
            if (!node.CanBeReached)
            {
                sleeping.Add(nodeId);
                Log($"node {nodeId}: sleeping, handled at wake-up");
                continue;
            }
            if ((await host.SendAsync(new IsFailedNodeRequest(nodeId))).ValueOrThrow().IsFailed)
            {
                Log($"node {nodeId}: marked failed by the controller; skipped");
                continue;
            }
            await HandleNodeAsync(driver, node, setpoint);
        }

        if (sleeping.Count == 0 || string.IsNullOrEmpty(WakeMinutes)) return;

        var minutes = double.Parse(WakeMinutes, CultureInfo.InvariantCulture);
        Log($"waiting up to {minutes} min for wake-ups of {string.Join(", ", sleeping)}");
        var pending = new HashSet<ushort>(sleeping);
        var end = DateTime.UtcNow.AddMinutes(minutes);
        while (pending.Count > 0 && DateTime.UtcNow < end)
        {
            var woke = await driver.WaitForAsync((inner, _) => inner is WakeUpNotification && pending.Contains(inner.NodeId), end - DateTime.UtcNow);
            if (woke.IsFailure) break;
            var nodeId = woke.Value!.NodeId;
            Log($"node {nodeId}: woke up");
            pending.Remove(nodeId);
            await HandleNodeAsync(driver, driver.GetOrAddNode(nodeId), setpoint);
            // The node may already have gone back to sleep on its own; that is not an error.
            var sleep = await driver.SendCommandAsync(new WakeUpNoMoreInformation { NodeId = nodeId }, new SendCommandOptions { MaxSendAttempts = 1 });
            Log(sleep.IsSuccess ? $"node {nodeId}: sent back to sleep" : $"node {nodeId}: already asleep ({sleep.Error!.Message})");
        }
        if (pending.Count > 0) Log($"no wake-up from {string.Join(", ", pending)} in time");
    }

    private async Task HandleNodeAsync(ZWaveDriver driver, ZWaveNode node, double? setpoint)
    {
        var nif = await driver.Host.SendAsync(new RequestNodeInfoRequest(node.Id));
        if (nif.IsFailure || nif.Value is not ApplicationUpdateNodeInfo upd)
        {
            Log($"node {node.Id}: no node information ({nif.Error?.Message ?? nif.Value?.GetType().Name})");
            return;
        }
        var ccs = upd.Node.CommandClasses.Supported;
        foreach (var cc in ccs) node.SetCc(cc, new CcSupport(true));
        Log($"node {node.Id}: {upd.Node.DeviceClass}; CCs {string.Join(" ", ccs.Select(c => $"{(ushort)c:X2}"))}");

        await DetectSecurityAsync(driver, node, ccs);

        CommandClasses[] wanted = [CommandClasses.Battery, CommandClasses.MultilevelSensor, CommandClasses.Meter, CommandClasses.BinarySwitch,
            CommandClasses.ThermostatSetpoint, CommandClasses.WakeUp, CommandClasses.MultiChannel];
        if (node.Supports(CommandClasses.Version))
        {
            foreach (var cc in wanted.Where(c => node.Supports(c)))
            {
                var v = await driver.GetAsync(new VersionCommandClassGet(cc) { NodeId = node.Id }, Quick);
                if (v.IsSuccess) node.UpdateCc(cc, s => s with { Version = v.Value!.CcVersion });
            }
            Log($"  versions: {string.Join(", ", wanted.Where(c => node.Supports(c)).Select(c => $"{c} v{node.GetVersion(c)}"))}");
        }

        // A sleeping node stays awake only for a few seconds: do the setpoint first and skip the optional reads.
        var awakeOnly = !node.CanBeReached;
        if (awakeOnly && setpoint is { } early && node.Supports(CommandClasses.ThermostatSetpoint))
        {
            await SetSetpointAsync(driver, node, early);
            if (node.Supports(CommandClasses.Battery)) await ReadAsync(driver, new BatteryGet { NodeId = node.Id });
            return;
        }

        if (node.Supports(CommandClasses.Battery)) await ReadAsync(driver, new BatteryGet { NodeId = node.Id });
        if (node.Supports(CommandClasses.WakeUp) && !awakeOnly) await ReadAsync(driver, new WakeUpIntervalGet { NodeId = node.Id });
        if (node.Supports(CommandClasses.BinarySwitch)) await ReadAsync(driver, new BinarySwitchGet { NodeId = node.Id });

        if (node.Supports(CommandClasses.MultilevelSensor))
        {
            if (node.GetVersion(CommandClasses.MultilevelSensor) >= 5)
            {
                var types = await driver.GetAsync(new MultilevelSensorGetSupportedSensor { NodeId = node.Id }, Quick);
                foreach (var t in types.IsSuccess ? types.Value!.SupportedSensorTypes : [])
                    await ReadAsync(driver, new MultilevelSensorGet((byte)t, 0) { NodeId = node.Id });
            }
            else
            {
                await ReadAsync(driver, new MultilevelSensorGet { NodeId = node.Id });
            }
        }

        if (node.Supports(CommandClasses.Meter))
        {
            if (node.GetVersion(CommandClasses.Meter) >= 2)
            {
                var supported = await driver.GetAsync(new MeterSupportedGet { NodeId = node.Id }, Quick);
                foreach (var s in supported.IsSuccess ? supported.Value!.SupportedScales : [])
                    await ReadAsync(driver, new MeterGet(s) { NodeId = node.Id });
            }
            else
            {
                await ReadAsync(driver, new MeterGet { NodeId = node.Id });
            }
        }

        if (node.Supports(CommandClasses.ThermostatSetpoint))
        {
            const byte heating = 1;
            await ReadAsync(driver, new ThermostatSetpointGet(heating) { NodeId = node.Id });
            if (node.Supports(CommandClasses.ThermostatMode)) await ReadAsync(driver, new ThermostatModeGet { NodeId = node.Id });
            if (node.Supports(CommandClasses.Protection)) await ReadAsync(driver, new ProtectionGet { NodeId = node.Id });
            await ReadAsync(driver, new ThermostatSetpointCapabilitiesGet(heating) { NodeId = node.Id });
            if (setpoint is { } value) await SetSetpointAsync(driver, node, value);
        }
    }

    private async Task SetSetpointAsync(ZWaveDriver driver, ZWaveNode node, double value)
    {
        const byte heating = 1;
        var options = new SendCommandOptions { UseSupervision = true, ReportTimeout = TimeSpan.FromSeconds(5) };
        // Minimal encoding first (as zwave-js); if the device rejects it, retry with one decimal, the format most
        // thermostats report in.
        foreach (int? precision in new int?[] { null, 1 })
        {
            var cmd = new ThermostatSetpointSet(heating, value, 0, precision) { NodeId = node.Id };
            if (Trace) Log($"  -> set bytes {Convert.ToHexString(cmd.Serialize(driver.Context))}");
            var set = await driver.SendCommandAsync(cmd, options);
            var status = set.Value is SupervisionReport sr ? $" (supervision: {sr.Status})" : "";
            Log(set.IsSuccess ? $"  set heating setpoint to {value} °C{status}" : $"  setting the setpoint failed: {set.Error!.Message}");
            if (set.IsSuccess) break;
        }
        await ReadAsync(driver, new ThermostatSetpointGet(heating) { NodeId = node.Id });
    }

    private async Task DetectSecurityAsync(ZWaveDriver driver, ZWaveNode node, IReadOnlyCollection<CommandClasses> ccs)
    {
        // Classes stay unknown while probing (the reply is decrypted with any class not known to be missing), and are
        // marked as not granted once a probe fails, as the zwave-js Security 2 interview does.
        if (ccs.Contains(CommandClasses.Security2) && driver.Context.SecurityManager2 is { } m)
        {
            foreach (var c in SecurityClasses.Order.Where(c => SecurityClasses.IsS2(c) && m.HasKeysFor(c)))
            {
                m.DeleteNonce(node.Id);
                var r = await driver.SendCommandAsync(new Security2CommandsSupportedGet { NodeId = node.Id },
                    Quick with { SecurityClass = c });
                if (r.IsSuccess && r.Value is Security2CommandsSupportedReport report)
                {
                    node.SetSecurityClass(c, true);
                    foreach (var cc in report.SupportedCommandClasses) node.SetCc(cc, new CcSupport(true, Secure: true));
                    Log($"  S2 works with {c}; secure CCs {string.Join(" ", report.SupportedCommandClasses.Select(x => $"{(ushort)x:X2}"))}");
                    foreach (var other in SecurityClasses.Order.Where(o => o != c)) node.SetSecurityClass(other, false);
                    return;
                }
                node.SetSecurityClass(c, false);
            }
            m.DeleteNonce(node.Id);
        }

        if (ccs.Contains(CommandClasses.Security) && driver.Context.SecurityManagerS0 is not null)
        {
            var r = await driver.SendCommandAsync(new SecurityCommandsSupportedGet { NodeId = node.Id },
                Quick with { SecurityClass = SecurityClass.S0Legacy, ReportTimeout = TimeSpan.FromSeconds(5) });
            if (r.IsSuccess && r.Value is SecurityCommandsSupportedReport report)
            {
                node.SetSecurityClass(SecurityClass.S0Legacy, true);
                foreach (var cc in report.CommandClasses.Supported) node.SetCc(cc, new CcSupport(true, Secure: true));
                foreach (var other in SecurityClasses.Order.Where(o => o != SecurityClass.S0Legacy)) node.SetSecurityClass(other, false);
                Log($"  S0 works; secure CCs {string.Join(" ", report.CommandClasses.Supported.Select(x => $"{(ushort)x:X2}"))}");
                return;
            }
        }
        foreach (var c in SecurityClasses.Order) node.SetSecurityClass(c, false);
        Log("  not securely included (or no matching key)");
    }

    private async Task ReadAsync(ZWaveDriver driver, CommandClass get)
    {
        var r = await driver.SendCommandAsync(get, Quick);
        Log(r.IsSuccess ? $"  {Describe(r.Value!)}" : $"  {get.GetType().Name}: {r.Error!.Message}");
    }

    private static string Describe(CommandClass cc)
    {
        var sec = cc.SecurityClass is { } s && s != SecurityClass.None ? $" [{s}]" : "";
        return cc switch
        {
            BatteryReport b => $"battery {b.Level} %{(b.IsLow ? " (low)" : "")}{sec}",
            MultilevelSensorReport m => $"{MultilevelSensorTypes.GetName(m.SensorType)}: {m.Reading.ToString(CultureInfo.InvariantCulture)} {m.ScaleInfo.Unit ?? m.ScaleInfo.Label}{sec}",
            MeterReport m => $"{MeterTypes.GetName(m.MeterType)} meter: {m.Reading.ToString(CultureInfo.InvariantCulture)} {(MeterTypes.GetScale(m.MeterType, m.ValueScale)?.Unit ?? $"scale {m.ValueScale}")}{sec}",
            BinarySwitchReport b => $"switch {(b.CurrentValue is { } v ? v ? "on" : "off" : "unknown")}{sec}",
            ThermostatSetpointReport t => $"setpoint type {t.Type}: {t.SetpointValue.ToString(CultureInfo.InvariantCulture)} {(t.Scale == 0 ? "°C" : "°F")}{sec}",
            ProtectionReport p => $"protection local {p.Local}, rf {p.Rf?.ToString() ?? "-"}{sec}",
            ThermostatSetpointCapabilitiesReport c => $"setpoint range {c.MinValue.ToString(CultureInfo.InvariantCulture)}..{c.MaxValue.ToString(CultureInfo.InvariantCulture)}{sec}",
            ThermostatModeReport m => $"thermostat mode {m.Mode}{sec}",
            WakeUpIntervalReport w => $"wake-up interval {w.WakeUpInterval} s → node {w.ControllerNodeId}{sec}",
            _ => $"{cc.GetType().Name}{sec}",
        };
    }
}
