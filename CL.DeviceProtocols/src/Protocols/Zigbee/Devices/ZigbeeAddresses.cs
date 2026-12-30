using System.Globalization;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Devices;

/// <summary>
/// Where a value of a Zigbee device is: an attribute of a cluster (<see cref="ZigbeeAttribute"/>), or a place that a manufacturer has invented, for which there is a class
/// of its own. Settings, states and functions are all made of them.
/// </summary>
public abstract record ZigbeeAddress() : SettingAddress(ProtocolNames.Zigbee)
{
    /// <summary>What it is among the values of a device, or null when this device does not have it.</summary>
    /// <param name="node">The device.</param>
    public abstract ValueKey? KeyOf(ZigbeeNode node);

    /// <summary>Sends a value to the device, and notes it when it took it.</summary>
    /// <param name="driver">The driver.</param>
    /// <param name="node">The device.</param>
    /// <param name="value">The value.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public abstract Task<Result> WriteAsync(ZigbeeDriver driver, ZigbeeNode node, object value, CancellationToken cancellationToken);

    /// <summary>Asks the device for the value. It is noted when it comes.</summary>
    /// <param name="driver">The driver.</param>
    /// <param name="node">The device.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public abstract Task<Result> RefreshAsync(ZigbeeDriver driver, ZigbeeNode node, CancellationToken cancellationToken);

    /// <summary>The value as it was last reported or set, or null.</summary>
    internal object? ValueOf(ZigbeeNode node) => KeyOf(node) is { } key ? node.Value(key)?.Value : null;

    /// <summary>The value as a number; yes is 1.</summary>
    internal double? NumberOf(ZigbeeNode node) => ToNumber(ValueOf(node));

    internal static double? ToNumber(object? value) => value switch
    {
        null or string or byte[] => null,
        bool b => b ? 1 : 0,
        IConvertible c => c.ToDouble(CultureInfo.InvariantCulture),
        _ => null,
    };
}

/// <summary>An attribute of a cluster.</summary>
/// <param name="Cluster">The number of the cluster.</param>
/// <param name="Id">The number of the attribute.</param>
/// <param name="Type">Its type.</param>
/// <param name="Endpoint">The endpoint that has it, or 0 for the first one with the cluster.</param>
public sealed record ZigbeeAttribute(ushort Cluster, ushort Id, ZclType Type, byte Endpoint = 0) : ZigbeeAddress
{
    /// <summary>The number of the manufacturer whose own attribute it is, or null.</summary>
    public ushort? Manufacturer { get; init; }

    /// <inheritdoc/>
    public override object Key => (Cluster, Id, Endpoint, Manufacturer);

    /// <inheritdoc/>
    public override (long Min, long Max)? Range => ZclTypes.RangeOf(Type);

    private byte? EndpointOf(ZigbeeNode node) => Endpoint != 0 ? Endpoint : node.EndpointWith(Cluster)?.Id
        // Not every device names the clusters of its manufacturer.
        ?? (Cluster >= 0xFC00 ? node.Endpoints.FirstOrDefault()?.Id : null);

    /// <inheritdoc/>
    public override ValueKey? KeyOf(ZigbeeNode node) => EndpointOf(node) is { } e ? ValueKey.Of(e, Cluster, Id, Manufacturer) : null;

    private static Error NotThere() => Error.Validation(DeviceProtocolsErrors.NotSupported, "This version of the device does not have it.");

    /// <inheritdoc/>
    public override async Task<Result> WriteAsync(ZigbeeDriver driver, ZigbeeNode node, object value, CancellationToken cancellationToken)
    {
        if (EndpointOf(node) is not { } endpoint) return NotThere();
        // Yes and no are true and false among the values, and numbers everywhere else.
        var good = Type == ZclType.Boolean && ToNumber(value) is { } n ? n != 0 : value;
        return await driver.WriteAsync(node, endpoint, Cluster, [new(Id, Type, good)], new ZigbeeSendOptions { Manufacturer = Manufacturer }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public override async Task<Result> RefreshAsync(ZigbeeDriver driver, ZigbeeNode node, CancellationToken cancellationToken)
    {
        if (EndpointOf(node) is not { } endpoint) return NotThere();
        var read = await driver.ReadAsync(node, endpoint, Cluster, [Id], new ZigbeeSendOptions { Manufacturer = Manufacturer }, cancellationToken).ConfigureAwait(false);
        return read.IsFailure ? read.Error! : read.Value!.Any(a => a.Id == Id && a.Status == ZclStatus.Success) ? Result.Success() : NotThere();
    }
}
