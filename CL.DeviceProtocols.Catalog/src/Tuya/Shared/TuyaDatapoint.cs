using System.Globalization;
using System.Text;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Protocols.Zigbee.Devices;
using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Catalog.Tuya;

/// <summary>The types of data points.</summary>
public enum TuyaType : byte
{
    /// <summary>Bytes.</summary>
    Raw = 0,
    /// <summary>Yes or no.</summary>
    Bool = 1,
    /// <summary>A number of four bytes, with a sign.</summary>
    Number = 2,
    /// <summary>Text.</summary>
    Text = 3,
    /// <summary>One of several, as a number of one byte.</summary>
    Enum = 4,
    /// <summary>Bits.</summary>
    Bitmap = 5,
}

/// <summary>
/// A data point. Tuya uses the same chip in very different devices, and has one cluster for everything they can do, with numbered data points in it. What a number stands for
/// is another thing in every product.
/// </summary>
/// <param name="Datapoint">Its number.</param>
/// <param name="Type">Its type.</param>
/// <remarks>Ported from zigbee-herdsman-converters <c>lib/tuya.ts</c>.</remarks>
public sealed record TuyaDatapoint(byte Datapoint, TuyaType Type) : ZigbeeAddress
{
    /// <summary>The cluster with the data points.</summary>
    public const ushort Cluster = 0xEF00;

    /// <inheritdoc/>
    public override object Key => Datapoint;

    /// <inheritdoc/>
    public override (long Min, long Max)? Range => Type switch
    {
        TuyaType.Bool => (0, 1), TuyaType.Enum => (0, 255), TuyaType.Number => (int.MinValue, int.MaxValue), TuyaType.Bitmap => (0, uint.MaxValue), _ => null,
    };

    /// <inheritdoc/>
    public override ValueKey? KeyOf(ZigbeeNode node) => new ValueKey(EndpointOf(node), Cluster, Datapoint);

    internal static byte EndpointOf(ZigbeeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.EndpointWith(Cluster)?.Id ?? 1;
    }

    /// <inheritdoc/>
    public override async Task<Result> WriteAsync(ZigbeeDriver driver, ZigbeeNode node, object value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(driver);
        ArgumentNullException.ThrowIfNull(value);
        byte[] data;
        try { data = ToBytes(value); }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException) { return Error.Validation(DeviceProtocolsErrors.Invalid, $"\"{value}\" does not fit data point {Datapoint}."); }
        var payload = new ZigbeeWriter().UInt16(TuyaManufacturer.NextSequence()).Byte(Datapoint).Byte((byte)Type).UIntBigEndian((ulong)data.Length, 2).Bytes(data).ToArray();
        // It never says whether it took it; it reports the new value later, or not at all. What was sent for this data point before does not matter any more.
        var options = new ZigbeeSendOptions { NoAnswer = true, Replaces = $"{Datapoint}" };
        var endpoint = EndpointOf(node);
        var sent = await driver.CommandAsync(node, endpoint, Cluster, TuyaManufacturer.SetData, new Dictionary<string, object?> { ["data"] = payload }, options, cancellationToken).ConfigureAwait(false);
        if (sent.IsFailure) return sent.Error!;
        driver.Note(node, [(new ValueKey(endpoint, Cluster, Datapoint), FromBytes(Type, data))], false);
        return Result.Success();
    }

    /// <inheritdoc/>
    /// <remarks>Single ones cannot be asked for: the device tells all of them.</remarks>
    public override Task<Result> RefreshAsync(ZigbeeDriver driver, ZigbeeNode node, CancellationToken cancellationToken) => TuyaManufacturer.QueryAsync(driver, node, cancellationToken);

    private byte[] ToBytes(object value)
    {
        long Whole() => Convert.ToInt64(value, CultureInfo.InvariantCulture);
        return Type switch
        {
            TuyaType.Bool => [Whole() != 0 ? (byte)1 : (byte)0],
            TuyaType.Number => new ZigbeeWriter().UIntBigEndian((ulong)checked((int)Whole()), 4).ToArray(),
            TuyaType.Enum => [checked((byte)Whole())],
            TuyaType.Bitmap => Whole() switch { > 0xFFFF and var n => new ZigbeeWriter().UIntBigEndian((ulong)n, 4).ToArray(), > 0xFF and var n => new ZigbeeWriter().UIntBigEndian((ulong)n, 2).ToArray(), var n => [checked((byte)n)] },
            TuyaType.Text => Encoding.UTF8.GetBytes((string)value),
            _ => (byte[])value,
        };
    }

    internal static object? FromBytes(TuyaType type, byte[] data)
    {
        var number = 0L;
        if (data.Length <= 4) foreach (var b in data) number = number << 8 | b;
        return type switch
        {
            TuyaType.Bool => data.Length > 0 && data[0] != 0,
            TuyaType.Number => data.Length == 4 ? (long)(int)number : number,
            TuyaType.Enum or TuyaType.Bitmap => number,
            TuyaType.Text => Encoding.UTF8.GetString(data).TrimEnd('\0'),
            _ => data,
        };
    }
}
