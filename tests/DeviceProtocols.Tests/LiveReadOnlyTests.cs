using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CL.DeviceProtocols.Transport;
using Xunit.Abstractions;

namespace DeviceProtocols.Tests;

/// <summary>
/// Talks to a real stick, read-only: only questions to the controller about itself and what it has stored. Nothing
/// goes over the air and no setting changes. Skips unless CL_ZWAVE_TEST_PORT is set (e.g. COM3).
/// </summary>
public class LiveReadOnlyTests(ITestOutputHelper output)
{
    private static readonly string? Port = Environment.GetEnvironmentVariable("CL_ZWAVE_TEST_PORT");

    [Fact]
    public async Task Reads_controller_identity_and_stored_node_info()
    {
        if (string.IsNullOrEmpty(Port))
        {
            output.WriteLine("CL_ZWAVE_TEST_PORT not set; skipped.");
            return;
        }

        await using var host = new SerialApiHost(new SerialPortTransport(Port));
        (await host.StartAsync()).ThrowIfFailure();

        var id = (await ControllerIdentity.QueryAsync(host)).ValueOrThrow();
        output.WriteLine($"library \"{id.LibraryVersion}\" ({id.LibraryType}), protocol {id.ProtocolVersion}, SDK {id.SdkVersion}");
        output.WriteLine($"firmware {id.FirmwareVersion}, manufacturer 0x{id.ManufacturerId:X4}, product type 0x{id.ProductType:X4}, product 0x{id.ProductId:X4}");
        output.WriteLine($"chip {id.InitData.ChipName}, API version {id.InitData.ApiVersion}, {id.SupportedFunctions.Count} functions");
        output.WriteLine($"SerialApiSetup: {string.Join(", ", id.SupportedSetupCommands.Order())}");
        output.WriteLine($"region {id.RfRegion?.ToString() ?? "-"}, max payload {id.MaxPayloadSize?.ToString() ?? "-"}, LR max payload {id.MaxLongRangePayloadSize?.ToString() ?? "-"}");
        output.WriteLine($"home ID {id.HomeId:X8}, own node {id.OwnNodeId}, SUC {id.SucNodeId}, primary {id.InitData.IsPrimary}, SIS {id.InitData.IsSis}");
        output.WriteLine($"nodes: {string.Join(", ", id.AllNodeIds)}");

        Assert.Contains(id.OwnNodeId, id.AllNodeIds);

        foreach (var nodeId in id.AllNodeIds)
        {
            // Both are answered from the controller's own memory; the node is not contacted.
            var info = (await host.SendAsync(new GetNodeProtocolInfoRequest(nodeId))).ValueOrThrow();
            var failed = host.Context.Supports(FunctionType.IsFailedNode) && nodeId != id.OwnNodeId
                ? (await host.SendAsync(new IsFailedNodeRequest(nodeId))).ValueOrThrow().IsFailed
                : false;
            var p = info.Protocol;
            output.WriteLine($"  node {nodeId,3}: class {info.DeviceClass.Basic:X2}/{info.DeviceClass.Generic:X2}/{info.DeviceClass.Specific:X2}, " +
                $"{p.NodeType}, listening {p.IsListening}, FLiRS {p.FrequentListening}, routing {p.IsRouting}, " +
                $"security {p.SupportsSecurity}, rates {p.SupportedDataRates}, protocol v{p.ProtocolVersion}{(failed ? ", FAILED" : "")}");
        }

        // Anything the network sent meanwhile (the host ACKed it; nothing was sent to nodes).
        while (host.Unsolicited.TryRead(out var msg))
        {
            var parsed = MessageRegistry.ParseUnsolicited(msg, host.Context);
            output.WriteLine($"unsolicited: {(parsed.IsSuccess ? parsed.Value!.ToString() : parsed.Error!.Message)}");
        }
    }
}
