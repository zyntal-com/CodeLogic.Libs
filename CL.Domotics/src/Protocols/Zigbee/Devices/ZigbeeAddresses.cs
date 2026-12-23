using System.Globalization;
using CL.Domotics.Protocols.Zigbee.Driver;
using CL.Domotics.Protocols.Zigbee.Zcl;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.Zigbee.Devices;

/// <summary>Where a value of a Zigbee device is: an attribute of a cluster, or a data point of Tuya. Settings, states and functions are all made of them.</summary>
public abstract record ZigbeeAddress() : SettingAddress(ProtocolNames.Zigbee)
{
    /// <summary>What it is among the values of a device, or null when this device does not have it.</summary>
    internal abstract ValueKey? KeyOf(ZigbeeNode node);

    internal abstract Task<Result> WriteAsync(ZigbeeDriver driver, ZigbeeNode node, object value, CancellationToken ct);

    internal abstract Task<Result> RefreshAsync(ZigbeeDriver driver, ZigbeeNode node, CancellationToken ct);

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

    internal override ValueKey? KeyOf(ZigbeeNode node) => EndpointOf(node) is { } e ? ValueKey.Of(e, Cluster, Id, Manufacturer) : null;

    private static Error NotThere() => Error.Validation(DomoticsErrors.NotSupported, "This version of the device does not have it.");

    internal override async Task<Result> WriteAsync(ZigbeeDriver driver, ZigbeeNode node, object value, CancellationToken ct)
    {
        if (EndpointOf(node) is not { } endpoint) return NotThere();
        // Yes and no are true and false among the values, and numbers everywhere else.
        var good = Type == ZclType.Boolean && ToNumber(value) is { } n ? n != 0 : value;
        return await driver.WriteAsync(node, endpoint, Cluster, [new(Id, Type, good)], new ZigbeeSendOptions { Manufacturer = Manufacturer }, ct).ConfigureAwait(false);
    }

    internal override async Task<Result> RefreshAsync(ZigbeeDriver driver, ZigbeeNode node, CancellationToken ct)
    {
        if (EndpointOf(node) is not { } endpoint) return NotThere();
        var read = await driver.ReadAsync(node, endpoint, Cluster, [Id], new ZigbeeSendOptions { Manufacturer = Manufacturer }, ct).ConfigureAwait(false);
        return read.IsFailure ? read.Error! : read.Value!.Any(a => a.Id == Id && a.Status == ZclStatus.Success) ? Result.Success() : NotThere();
    }
}

/// <summary>A data point of a Tuya device.</summary>
/// <param name="Datapoint">Its number.</param>
/// <param name="Type">Its type.</param>
public sealed record TuyaDatapoint(byte Datapoint, TuyaType Type) : ZigbeeAddress
{
    /// <inheritdoc/>
    public override object Key => Datapoint;

    /// <inheritdoc/>
    public override (long Min, long Max)? Range => Type switch
    {
        TuyaType.Bool => (0, 1), TuyaType.Enum => (0, 255), TuyaType.Number => (int.MinValue, int.MaxValue), TuyaType.Bitmap => (0, uint.MaxValue), _ => null,
    };

    internal override ValueKey? KeyOf(ZigbeeNode node) => ValueKey.Tuya(Datapoint, node.EndpointWith(ValueKey.TuyaCluster)?.Id ?? 1);

    internal override Task<Result> WriteAsync(ZigbeeDriver driver, ZigbeeNode node, object value, CancellationToken ct) => driver.SetDatapointAsync(node, Datapoint, Type, value, ct);

    // Single ones cannot be asked for: the device tells all of them.
    internal override Task<Result> RefreshAsync(ZigbeeDriver driver, ZigbeeNode node, CancellationToken ct) => driver.QueryDatapointsAsync(node, ct);
}
