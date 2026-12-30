namespace CL.DeviceProtocols.Protocols.ZWave.Core;

/// <summary>Details of a transmission that the controller reports in a SendData callback (when TX status reports are on).</summary>
/// <remarks>Ported from zwave-js <c>TXReport</c> and <c>parseTXReport</c> (<c>serialapi/transport/SendDataShared.ts</c>).</remarks>
public sealed record TxReport
{
    /// <summary>Transmission time in 10 ms ticks.</summary>
    public required ushort TxTicks { get; init; }
    /// <summary>RSSI of the ACK frame in dBm, when available.</summary>
    public sbyte? AckRssi { get; init; }
    /// <summary>RSSI of the ACK measured by each repeater (only as many as there were repeaters).</summary>
    public IReadOnlyList<sbyte> AckRepeaterRssi { get; init; } = [];
    /// <summary>Channel the ACK was received on.</summary>
    public byte? AckChannelNo { get; init; }
    /// <summary>Channel used to transmit (3 and up are Long Range).</summary>
    public required byte TxChannelNo { get; init; }
    /// <summary>How the route was chosen.</summary>
    public required RoutingScheme RouteSchemeState { get; init; }
    /// <summary>Repeaters in the route.</summary>
    public IReadOnlyList<byte> RepeaterNodeIds { get; init; } = [];
    /// <summary>The destination needs a 1000 ms beam.</summary>
    public bool Beam1000Ms { get; init; }
    /// <summary>The destination needs a 250 ms beam.</summary>
    public bool Beam250Ms { get; init; }
    /// <summary>Data rate of the route (1 = 9.6k, 2 = 40k, 3 = 100k, 4 = LR).</summary>
    public byte RouteSpeed { get; init; }
    /// <summary>Routing attempts made.</summary>
    public byte RoutingAttempts { get; init; }
    /// <summary>Last working node of a failed route.</summary>
    public byte? FailedRouteLastFunctionalNodeId { get; init; }
    /// <summary>First failing node of a failed route.</summary>
    public byte? FailedRouteFirstNonFunctionalNodeId { get; init; }
    /// <summary>TX power in dBm (Long Range).</summary>
    public sbyte? TxPower { get; init; }
    /// <summary>Noise floor during the transmission (Long Range).</summary>
    public sbyte? MeasuredNoiseFloor { get; init; }
    /// <summary>TX power the destination used for its ACK (Long Range).</summary>
    public sbyte? DestinationAckTxPower { get; init; }
    /// <summary>RSSI of the destination's ACK (Long Range).</summary>
    public sbyte? DestinationAckMeasuredRssi { get; init; }
    /// <summary>Noise floor at the destination during the ACK (Long Range).</summary>
    public sbyte? DestinationAckMeasuredNoiseFloor { get; init; }

    /// <summary>Parses the report that follows callback ID and status. Returns null when it is shorter than 17 bytes.</summary>
    /// <param name="data">The bytes after callback ID and status.</param>
    /// <param name="includeAck">False when the status is NoAck: the ACK fields mean nothing then.</param>
    public static TxReport? Parse(ReadOnlySpan<byte> data, bool includeAck)
    {
        if (data.Length < 17) return null;
        var numRepeaters = Math.Min((int)data[2], 4);
        var ackRssi = (sbyte)data[3];
        var lr = data[9] >= 3;
        var ackAvailable = includeAck && ackRssi != (sbyte)RssiError.NotAvailable;
        var routeSpeedByte = data[15];
        return new TxReport
        {
            TxTicks = (ushort)((data[0] << 8) | data[1]),
            AckRssi = ackAvailable ? ackRssi : null,
            AckRepeaterRssi = includeAck ? [.. data.Slice(4, numRepeaters).ToArray().Select(b => (sbyte)b)] : [],
            AckChannelNo = ackAvailable ? data[8] : null,
            TxChannelNo = data[9],
            RouteSchemeState = (RoutingScheme)data[10],
            RepeaterNodeIds = data.Slice(11, numRepeaters).ToArray(),
            Beam1000Ms = (routeSpeedByte & 0x40) != 0,
            Beam250Ms = (routeSpeedByte & 0x20) != 0,
            RouteSpeed = (byte)(routeSpeedByte & 0x07),
            RoutingAttempts = data[16],
            FailedRouteLastFunctionalNodeId = data.Length > 17 ? data[17] : null,
            FailedRouteFirstNonFunctionalNodeId = data.Length > 18 ? data[18] : null,
            TxPower = lr && data.Length > 19 && (sbyte)data[19] is >= -127 and <= 126 ? (sbyte)data[19] : null,
            MeasuredNoiseFloor = lr && data.Length > 20 ? (sbyte)data[20] : null,
            DestinationAckTxPower = lr && includeAck && data.Length > 21 ? (sbyte)data[21] : null,
            DestinationAckMeasuredRssi = lr && includeAck && data.Length > 22 ? (sbyte)data[22] : null,
            DestinationAckMeasuredNoiseFloor = lr && includeAck && data.Length > 23 ? (sbyte)data[23] : null,
        };
    }
}
