using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Transport;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CL.DeviceProtocols.Transport;
using Xunit.Abstractions;

namespace DeviceProtocols.Tests;

/// <summary>
/// Talks S2 to a real device, read-only. It asks for node information to find an S2 node (unless CL_ZWAVE_TEST_NODE
/// names it), then sends S2 Nonce Get and an encrypted Commands Supported Get. Nothing is set or changed.
/// Skips unless CL_ZWAVE_TEST_PORT and CL_ZWAVE_TEST_S2_KEYS are set. Keys are hex, comma separated, in the order
/// S2 Unauthenticated, S2 Authenticated, S2 Access Control. Never commit real keys.
/// </summary>
public class LiveS2Tests(ITestOutputHelper output)
{
    private static readonly string? Port = Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_PORT");
    private static readonly string? Keys = Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_S2_KEYS");
    private static readonly string? Node = Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_NODE");

    [Fact]
    public async Task Reads_secure_commands_from_an_s2_node()
    {
        if (string.IsNullOrEmpty(Port) || string.IsNullOrEmpty(Keys))
        {
            output.WriteLine("CL_ZWAVE_TEST_PORT or CL_ZWAVE_TEST_S2_KEYS not set; skipped.");
            return;
        }

        var keyList = Keys.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(Convert.FromHexString).ToArray();
        SecurityClass[] classes = [SecurityClass.S2Unauthenticated, SecurityClass.S2Authenticated, SecurityClass.S2AccessControl];

        await using var host = new SerialApiHost(new SerialPortTransport(Port));
        (await host.StartAsync()).ThrowIfFailure();
        var id = (await ControllerIdentity.QueryAsync(host)).ValueOrThrow();

        var manager = new SecurityManager2();
        for (var i = 0; i < Math.Min(keyList.Length, classes.Length); i++) manager.SetKey(classes[i], keyList[i]);

        SecurityClass? trying = null;
        var context = new CcContext
        {
            HomeId = id.HomeId,
            OwnNodeId = id.OwnNodeId,
            NodeIdType = host.Context.NodeIdType,
            SecurityManager2 = manager,
            GetSupportedVersion = (_, _, _) => 1,
            GetHighestSecurityClass = _ => trying,
        };

        var nodeId = string.IsNullOrEmpty(Node) ? await FindS2NodeAsync(host, id) : ushort.Parse(Node, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(nodeId != 0, "No S2 node answered with a node information frame listing Security 2.");
        output.WriteLine($"S2 node: {nodeId}");

        using var sub = host.Subscribe(m => m.Type == MessageType.Request && m.Function is FunctionType.ApplicationCommand or FunctionType.BridgeApplicationCommand);

        foreach (var cls in classes.Reverse().Where(manager.HasKeysFor))
        {
            trying = cls;
            manager.DeleteNonce(nodeId);
            output.WriteLine($"trying {cls}");

            (await SendAsync(host, context, nodeId, new Security2NonceGet())).ThrowIfFailure();
            var nonce = await ReceiveAsync(host, sub, context, nodeId, c => c is Security2NonceReport);
            Assert.True(nonce is Security2NonceReport { Sos: true }, $"no Nonce Report (got {nonce?.GetType().Name ?? "nothing"})");
            output.WriteLine("  nonce report received");

            (await SendAsync(host, context, nodeId, new Security2MessageEncapsulation(new Security2CommandsSupportedGet(), cls))).ThrowIfFailure();
            var reply = await ReceiveAsync(host, sub, context, nodeId, c => c is Security2MessageEncapsulation or Security2NonceReport);
            switch (reply)
            {
                case Security2MessageEncapsulation { Encapsulated: Security2CommandsSupportedReport report } encap:
                    output.WriteLine($"  decrypted with {encap.SecurityClass}: secure CCs {string.Join(", ", report.SupportedCommandClasses)}");
                    await ReadVersionAsync(host, sub, context, nodeId);
                    return;
                case Security2NonceReport:
                    output.WriteLine("  the node asked for a resync: not this class");
                    break;
                default:
                    output.WriteLine($"  reply: {reply?.GetType().Name ?? "none"}{(reply is UnknownCommand u ? $" ({u.Reason})" : "")}");
                    break;
            }
        }
        Assert.Fail("No granted S2 class worked.");
    }

    /// <summary>S0 check (CL_ZWAVE_TEST_S0_KEY): Nonce Get, encrypted Commands Supported Get, answering the node's Nonce Get.</summary>
    [Fact]
    public async Task Reads_secure_commands_from_an_s0_node()
    {
        var s0Key = Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_S0_KEY");
        if (string.IsNullOrEmpty(Port) || string.IsNullOrEmpty(s0Key) || string.IsNullOrEmpty(Node))
        {
            output.WriteLine("CL_ZWAVE_TEST_PORT, CL_ZWAVE_TEST_S0_KEY or CL_ZWAVE_TEST_NODE not set; skipped.");
            return;
        }
        var nodeId = ushort.Parse(Node, System.Globalization.CultureInfo.InvariantCulture);
        await using var host = new SerialApiHost(new SerialPortTransport(Port));
        (await host.StartAsync()).ThrowIfFailure();
        var id = (await ControllerIdentity.QueryAsync(host)).ValueOrThrow();
        var s0 = new SecurityManagerS0(Convert.FromHexString(s0Key), id.OwnNodeId, TimeSpan.FromSeconds(10));
        var context = new CcContext { HomeId = id.HomeId, OwnNodeId = id.OwnNodeId, SecurityManagerS0 = s0, GetSupportedVersion = (_, _, _) => 1 };
        using var sub = host.Subscribe(m => m.Type == MessageType.Request && m.Function is FunctionType.ApplicationCommand or FunctionType.BridgeApplicationCommand);

        (await SendAsync(host, context, nodeId, new SecurityNonceGet())).ThrowIfFailure();
        var nonce = await ReceiveAsync(host, sub, context, nodeId, c => c is SecurityNonceReport);
        Assert.True(nonce is SecurityNonceReport, "no S0 Nonce Report");
        s0.StoreNonceFrom(nodeId, ((SecurityNonceReport)nonce!).Nonce);
        output.WriteLine("S0 nonce received");

        (await SendAsync(host, context, nodeId, new SecurityCommandEncapsulation(new SecurityCommandsSupportedGet()))).ThrowIfFailure();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var cc = await ReceiveAsync(host, sub, context, nodeId, c => c is SecurityNonceGet or SecurityCommandEncapsulation);
            switch (cc)
            {
                case SecurityNonceGet:
                    var ours = s0.GenerateNonce(nodeId)!;
                    (await SendAsync(host, context, nodeId, new SecurityNonceReport(ours))).ThrowIfFailure();
                    output.WriteLine("answered the node's nonce get");
                    break;
                case SecurityCommandEncapsulation { Encapsulated: SecurityCommandsSupportedReport r }:
                    output.WriteLine($"S0 decrypted: secure CCs {string.Join(", ", r.CommandClasses.Supported)}");
                    return;
                case null:
                    Assert.Fail("no S0 reply");
                    break;
                default:
                    output.WriteLine($"other: {cc.GetType().Name} {(cc is SecurityCommandEncapsulation e ? e.Encapsulated?.GetType().Name : "")}");
                    break;
            }
        }
        Assert.Fail("no S0 Commands Supported Report");
    }

    /// <summary>
    /// Read-only probe (CL_ZWAVE_TEST_PROBE=1): plain (unencrypted) Thermostat Setpoint Get and Manufacturer Specific Get.
    /// A securely included node ignores the plain setpoint Get.
    /// </summary>
    [Fact]
    public async Task Probes_whether_the_node_answers_unencrypted()
    {
        if (string.IsNullOrEmpty(Port) || string.IsNullOrEmpty(Node) || Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_PROBE") != "1")
        {
            output.WriteLine("CL_ZWAVE_TEST_PORT, CL_ZWAVE_TEST_NODE or CL_ZWAVE_TEST_PROBE not set; skipped.");
            return;
        }
        var nodeId = ushort.Parse(Node, System.Globalization.CultureInfo.InvariantCulture);
        await using var host = new SerialApiHost(new SerialPortTransport(Port));
        (await host.StartAsync()).ThrowIfFailure();
        var id = (await ControllerIdentity.QueryAsync(host)).ValueOrThrow();
        var context = new CcContext { HomeId = id.HomeId, OwnNodeId = id.OwnNodeId, GetSupportedVersion = (_, _, _) => 1 };
        using var sub = host.Subscribe(m => m.Type == MessageType.Request && m.Function is FunctionType.ApplicationCommand or FunctionType.BridgeApplicationCommand);

        CommandClass[] probes = [new CL.DeviceProtocols.Protocols.ZWave.Cc.Management.ManufacturerSpecificGet(), new CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized.ThermostatSetpointGet(1)];
        foreach (var probe in probes)
        {
            var name = probe.GetType().Name;
            (await SendAsync(host, context, nodeId, probe)).ThrowIfFailure();
            var reply = await ReceiveAsync(host, sub, context, nodeId, probe.IsExpectedReport);
            output.WriteLine($"{name} (plain): {(reply is null ? "no answer" : reply.GetType().Name)}");
        }
    }

    private async Task ReadVersionAsync(SerialApiHost host, MessageSubscription sub, CcContext context, ushort nodeId)
    {
        var get = new CL.DeviceProtocols.Protocols.ZWave.Cc.Management.VersionGet();
        (await SendAsync(host, context, nodeId, new Security2MessageEncapsulation(get))).ThrowIfFailure();
        var reply = await ReceiveAsync(host, sub, context, nodeId, c => c is Security2MessageEncapsulation);
        if (reply is Security2MessageEncapsulation { Encapsulated: CL.DeviceProtocols.Protocols.ZWave.Cc.Management.VersionReport v })
            output.WriteLine($"  version (encrypted): protocol {v.ProtocolVersion}, firmware {string.Join("/", v.FirmwareVersions)}");
        else
            output.WriteLine($"  version: {reply?.GetType().Name ?? "no reply"}");
    }

    private async Task<ushort> FindS2NodeAsync(SerialApiHost host, ControllerIdentity id)
    {
        foreach (var n in id.AllNodeIds.Where(n => n != id.OwnNodeId))
        {
            var info = (await host.SendAsync(new GetNodeProtocolInfoRequest(n))).ValueOrThrow();
            if (!info.Protocol.IsListening && info.Protocol.FrequentListening == FrequentListening.No) continue;
            if (host.Context.Supports(FunctionType.IsFailedNode) && (await host.SendAsync(new IsFailedNodeRequest(n))).ValueOrThrow().IsFailed) continue;
            var nif = await host.SendAsync(new RequestNodeInfoRequest(n));
            if (nif.IsSuccess && nif.Value is ApplicationUpdateNodeInfo upd)
            {
                output.WriteLine($"  node {n}: {string.Join(" ", upd.Node.CommandClasses.Supported.Select(c => ((ushort)c).ToString("X2", System.Globalization.CultureInfo.InvariantCulture)))}");
                if (upd.Node.CommandClasses.Supported.Contains(CommandClasses.Security2)) return n;
            }
            else
            {
                output.WriteLine($"  node {n}: no node info ({nif.Error?.Message ?? nif.Value?.GetType().Name})");
            }
        }
        return 0;
    }

    private static async Task<CodeLogic.Core.Results.Result> SendAsync(SerialApiHost host, CcContext context, ushort nodeId, CommandClass cc)
    {
        cc.NodeId = nodeId;
        var bytes = cc.Serialize(context);
        // Like the driver: a node that did not ACK gets up to 3 attempts.
        CodeLogic.Core.Results.Error? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var result = await host.SendAsync(new SendDataRequest(nodeId, bytes));
            if (result.IsSuccess) return CodeLogic.Core.Results.Result.Success();
            last = result.Error;
            await Task.Delay(500);
        }
        return last!;
    }

    private async Task<CommandClass?> ReceiveAsync(SerialApiHost host, MessageSubscription sub, CcContext context, ushort nodeId, Func<CommandClass, bool> accept)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var msg = await sub.ReadAsync(deadline - DateTime.UtcNow);
            if (msg is null) return null;
            var parsed = MessageRegistry.ParseUnsolicited(msg, host.Context);
            if (!parsed.IsSuccess || parsed.Value is not IReceivedCommand rc || rc.SourceNodeId != nodeId) continue;
            var cc = CcRegistry.Parse(rc.CommandBytes, nodeId, context);
            if (accept(cc)) return cc;
            output.WriteLine($"  (ignored {cc.GetType().Name}{(cc is UnknownCommand u ? $": {u.Reason}" : "")})");
        }
        return null;
    }
}
