using CL.DeviceProtocols.Protocols.Zigbee.Adapters;
using CL.DeviceProtocols.Protocols.Zigbee.Adapters.Ember;
using CL.DeviceProtocols.Protocols.Zigbee.Adapters.ZStack;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Library;

/// <summary>How to talk to a stick.</summary>
/// <param name="Kind">Its language.</param>
/// <param name="BaudRate">The speed of the serial port.</param>
/// <param name="FlowControl">Whether it uses RTS and CTS.</param>
internal sealed record ZigbeeStickWay(ZigbeeStickKind Kind, int BaudRate, bool FlowControl);

/// <summary>Opens a stick, and finds out which language it speaks when nobody said it.</summary>
/// <remarks>The speeds are those of zigbee-herdsman <c>adapter/adapterDiscovery.ts</c>.</remarks>
internal static class ZigbeeSticks
{
    /// <summary>What to try, the most frequent first. A wrong question does nothing: neither firmware understands the other one's.</summary>
    internal static IReadOnlyList<ZigbeeStickWay> Ways(NetworkConfig config)
    {
        var o = config.Zigbee;
        var isTcp = string.IsNullOrWhiteSpace(config.Port);
        IEnumerable<ZigbeeStickWay> all = [new(ZigbeeStickKind.ZStack, 115200, false), new(ZigbeeStickKind.Ember, 115200, false), new(ZigbeeStickKind.Ember, 115200, true), new(ZigbeeStickKind.Ember, 460800, true)];
        if (o.BaudRate > 0) all = all.Select(w => w with { BaudRate = o.BaudRate, FlowControl = o.HardwareFlowControl });
        // A bridge has its own settings for the port.
        if (isTcp) all = all.Select(w => w with { BaudRate = 115200, FlowControl = false });
        return [.. all.Where(w => o.Stick == ZigbeeStickKind.Automatic || o.Stick == w.Kind).Distinct()];
    }

    /// <summary>Opens the stick of a network. The adapter that comes back is open, and must be disposed.</summary>
    /// <param name="config">Where it is.</param>
    /// <param name="ways">What to try.</param>
    /// <param name="log">The log.</param>
    /// <param name="make">Makes another transport in tests, or null.</param>
    /// <param name="ct">Stops trying.</param>
    public static async Task<Result<(ZigbeeAdapter Adapter, AdapterInfo Info, ZigbeeStickWay Way)>> OpenAsync(NetworkConfig config, IReadOnlyList<ZigbeeStickWay> ways, ILogger log, Func<NetworkConfig, IByteTransport>? make, CancellationToken ct)
    {
        Error? first = null;
        foreach (var way in ways)
        {
            var transport = make is not null ? make(config) : string.IsNullOrWhiteSpace(config.Port) ? new TcpTransport(config.TcpHost.Trim(), config.TcpPort) : (IByteTransport)new SerialPortTransport(config.Port.Trim(), way.BaudRate, way.FlowControl);
            // While trying, a stick of the other kind never answers: do not wait as long for it as for the right one.
            ZigbeeAdapter adapter = way.Kind == ZigbeeStickKind.ZStack ? new ZStackAdapter(transport, log) : ways.Count > 1 ? new EmberAdapter(transport, log, new EmberTimings { Reset = TimeSpan.FromSeconds(3), ResetAttempts = 1 }) : new EmberAdapter(transport, log);
            var opened = await adapter.OpenAsync(ct).ConfigureAwait(false);
            if (opened.IsSuccess) return (adapter, opened.Value!, way);
            await adapter.DisposeAsync().ConfigureAwait(false);
            // Nobody else will get in when the port is taken; and a firmware that is too old has been recognised.
            if (opened.Error!.Code is DeviceProtocolsErrors.OpenFailed or DeviceProtocolsErrors.Cancelled or ZigbeeErrors.FirmwareNotSupported) return opened.Error;
            first ??= opened.Error;
        }
        return ways.Count > 1 ? Error.Unavailable(DeviceProtocolsErrors.Unreachable, "It is there, but it does not answer like a Zigbee stick. Unplug it, wait ten seconds, plug it in again, and try once more. Only sticks with a chip of Silicon Labs (EmberZNet) or Texas Instruments (Z-Stack) work.", first?.Message) : first!;
    }
}
