using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Controller;

/// <summary>What the controller reports about itself and its network.</summary>
/// <remarks>Ported from zwave-js <c>ZWaveNetwork.queryCapabilities</c> and <c>identify</c> (Controller.ts).</remarks>
public sealed record ControllerIdentity
{
    /// <summary>Library version string, e.g. "Z-Wave 6.09".</summary>
    public required string LibraryVersion { get; init; }

    /// <summary>Library type.</summary>
    public required ZWaveLibraryType LibraryType { get; init; }

    /// <summary>Protocol version ("major.minor.patch" from GetProtocolVersion, else the library version).</summary>
    public required string ProtocolVersion { get; init; }

    /// <summary>The SDK version the protocol version maps to.</summary>
    public required Version SdkVersion { get; init; }

    /// <summary>Serial API firmware version, "major.minor".</summary>
    public required string FirmwareVersion { get; init; }

    /// <summary>Manufacturer ID.</summary>
    public required ushort ManufacturerId { get; init; }

    /// <summary>Product type.</summary>
    public required ushort ProductType { get; init; }

    /// <summary>Product ID.</summary>
    public required ushort ProductId { get; init; }

    /// <summary>Function IDs the firmware implements.</summary>
    public required IReadOnlySet<FunctionType> SupportedFunctions { get; init; }

    /// <summary>Supported SerialApiSetup sub-commands (empty when SerialApiSetup is not supported).</summary>
    public required IReadOnlySet<SerialApiSetupCommand> SupportedSetupCommands { get; init; }

    /// <summary>RF region, when the controller reports it.</summary>
    public RFRegion? RfRegion { get; init; }

    /// <summary>Largest classic payload, when reported.</summary>
    public byte? MaxPayloadSize { get; init; }

    /// <summary>Largest Long Range payload, when reported.</summary>
    public byte? MaxLongRangePayloadSize { get; init; }

    /// <summary>The network's home ID.</summary>
    public required uint HomeId { get; init; }

    /// <summary>The controller's node ID.</summary>
    public required ushort OwnNodeId { get; init; }

    /// <summary>Role flags.</summary>
    public required GetControllerCapabilitiesResponse Capabilities { get; init; }

    /// <summary>Serial API init data (API version, chip, classic node list).</summary>
    public required GetSerialApiInitDataResponse InitData { get; init; }

    /// <summary>SUC node ID, 0 when there is none.</summary>
    public required ushort SucNodeId { get; init; }

    /// <summary>Long Range node IDs (empty when Long Range is not supported).</summary>
    public required IReadOnlyList<ushort> LongRangeNodeIds { get; init; }

    /// <summary>Classic and Long Range node IDs, the controller included.</summary>
    public IEnumerable<ushort> AllNodeIds => InitData.NodeIds.Concat(LongRangeNodeIds);

    /// <summary>
    /// Runs the identification queries, sets the width of node IDs (16 bits for Long Range) and stores the results in <see cref="SerialApiHost.Context"/>
    /// (supported functions, SDK version, home ID, own node ID).
    /// </summary>
    /// <remarks>
    /// Read-only: every message here only asks the controller about itself. Nothing is sent over the air and no
    /// setting changes, so it is safe on a stick with a live network. The node ID type is left as it is.
    /// </remarks>
    public static async Task<Result<ControllerIdentity>> QueryAsync(SerialApiHost host, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        var ct = cancellationToken;
        var ctx = host.Context;

        var caps = await host.SendAsync(new GetSerialApiCapabilitiesRequest(), ct).ConfigureAwait(false);
        if (caps.IsFailure) return caps.Error!;
        ctx.SupportedFunctions = caps.Value!.SupportedFunctions;

        var version = await host.SendAsync(new GetControllerVersionRequest(), ct).ConfigureAwait(false);
        if (version.IsFailure) return version.Error!;
        var protocolVersion = version.Value!.LibraryVersion;
        if (ctx.Supports(FunctionType.GetProtocolVersion))
        {
            var protocol = await host.SendAsync(new GetProtocolVersionRequest(), ct).ConfigureAwait(false);
            if (protocol.IsFailure) return protocol.Error!;
            protocolVersion = protocol.Value!.ProtocolVersion;
        }
        ctx.SdkVersion = ZWaveSdkVersions.ToSdkVersion(protocolVersion);

        IReadOnlySet<SerialApiSetupCommand> setupCommands = new HashSet<SerialApiSetupCommand>();
        RFRegion? region = null;
        byte? maxPayload = null, maxLrPayload = null;
        if (ctx.Supports(FunctionType.SerialApiSetup))
        {
            var setup = await host.SendAsync(new SerialApiSetupGetSupportedCommandsRequest(), ct).ConfigureAwait(false);
            if (setup.IsFailure) return setup.Error!;
            setupCommands = setup.Value!.SupportedCommands;

            // Optional gets: a controller that refuses one simply has no value for it.
            if (setupCommands.Contains(SerialApiSetupCommand.GetRFRegion))
                region = (await host.SendAsync(new SerialApiSetupGetRFRegionRequest(), ct).ConfigureAwait(false)).Value?.Region;
            if (setupCommands.Contains(SerialApiSetupCommand.GetMaximumPayloadSize))
                maxPayload = (await host.SendAsync(new SerialApiSetupGetMaximumPayloadSizeRequest(), ct).ConfigureAwait(false)).Value?.MaxPayloadSize;
            if (setupCommands.Contains(SerialApiSetupCommand.GetLongRangeMaximumPayloadSize))
                maxLrPayload = (await host.SendAsync(new SerialApiSetupGetMaximumPayloadSizeRequest(longRange: true), ct).ConfigureAwait(false)).Value?.MaxPayloadSize;
        }
        ct.ThrowIfCancellationRequested();

        // Long Range nodes have IDs above 255. The controller keeps the width until it restarts, so it is set in any case: an
        // earlier program may have changed it (zwave-js does this before it reads the controller's ID, too).
        if (setupCommands.Contains(SerialApiSetupCommand.SetNodeIdType))
        {
            var width = region is RFRegion.UsaLongRange or RFRegion.EuropeLongRange
                || (region is null && (ctx.NodeIdType == NodeIdType.Long || ctx.Supports(FunctionType.GetLongRangeNodes))) ? NodeIdType.Long : NodeIdType.Short;
            if ((await host.SendAsync(new SerialApiSetupSetNodeIdTypeRequest(width), ct).ConfigureAwait(false)).IsSuccess) ctx.NodeIdType = width;
            ct.ThrowIfCancellationRequested();
        }

        var id = await host.SendAsync(new GetControllerIdRequest(), ct).ConfigureAwait(false);
        if (id.IsFailure) return id.Error!;
        ctx.HomeId = id.Value!.HomeId;
        ctx.OwnNodeId = id.Value.OwnNodeId;

        var roles = await host.SendAsync(new GetControllerCapabilitiesRequest(), ct).ConfigureAwait(false);
        if (roles.IsFailure) return roles.Error!;

        var init = await host.SendAsync(new GetSerialApiInitDataRequest(), ct).ConfigureAwait(false);
        if (init.IsFailure) return init.Error!;

        ushort suc = 0;
        if (ctx.Supports(FunctionType.GetSucNodeId))
        {
            var sucResult = await host.SendAsync(new GetSucNodeIdRequest(), ct).ConfigureAwait(false);
            if (sucResult.IsFailure) return sucResult.Error!;
            suc = sucResult.Value!.SucNodeId;
        }

        List<ushort> lrNodes = [];
        if (ctx.Supports(FunctionType.GetLongRangeNodes))
        {
            for (byte segment = 0; ; segment++)
            {
                var lr = await host.SendAsync(new GetLongRangeNodesRequest(segment), ct).ConfigureAwait(false);
                if (lr.IsFailure) return lr.Error!;
                lrNodes.AddRange(lr.Value!.NodeIds);
                if (!lr.Value.MoreNodes || segment == byte.MaxValue) break;
            }
        }

        return new ControllerIdentity
        {
            LibraryVersion = version.Value.LibraryVersion,
            LibraryType = version.Value.LibraryType,
            ProtocolVersion = protocolVersion,
            SdkVersion = ctx.SdkVersion,
            FirmwareVersion = caps.Value.FirmwareVersion,
            ManufacturerId = caps.Value.ManufacturerId,
            ProductType = caps.Value.ProductType,
            ProductId = caps.Value.ProductId,
            SupportedFunctions = caps.Value.SupportedFunctions,
            SupportedSetupCommands = setupCommands,
            RfRegion = region,
            MaxPayloadSize = maxPayload,
            MaxLongRangePayloadSize = maxLrPayload,
            HomeId = id.Value.HomeId,
            OwnNodeId = id.Value.OwnNodeId,
            Capabilities = roles.Value!,
            InitData = init.Value!,
            SucNodeId = suc,
            LongRangeNodeIds = lrNodes,
        };
    }
}
