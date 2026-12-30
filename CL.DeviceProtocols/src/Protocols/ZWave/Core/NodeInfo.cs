namespace CL.DeviceProtocols.Protocols.ZWave.Core;

/// <summary>Whether a node is a controller or an end node.</summary>
public enum NodeType : byte
{
    /// <summary>A controller.</summary>
    Controller = 0,
    /// <summary>An end node (formerly "slave").</summary>
    EndNode = 1,
}

/// <summary>Frequently listening (FLiRS) wake-up interval of a battery node.</summary>
public enum FrequentListening : byte
{
    /// <summary>Not frequently listening.</summary>
    No = 0,
    /// <summary>Wakes up every 250 ms.</summary>
    Every250Ms,
    /// <summary>Wakes up every 1000 ms.</summary>
    Every1000Ms,
}

/// <summary>Supported data rates, as flags.</summary>
[Flags]
public enum DataRates : byte
{
    /// <summary>None known.</summary>
    None = 0,
    /// <summary>9.6 kbit/s.</summary>
    Rate9600 = 1,
    /// <summary>40 kbit/s.</summary>
    Rate40k = 2,
    /// <summary>100 kbit/s (also the Long Range rate).</summary>
    Rate100k = 4,
}

/// <summary>The three protocol bytes of a node: listening, routing, speed, FLiRS, type, security, beaming.</summary>
/// <remarks>Ported from zwave-js <c>NodeProtocolInfo</c> / <c>parseNodeProtocolInfo</c> (<c>core/src/definitions/NodeInfo.ts</c>).</remarks>
public sealed record NodeProtocolInfo
{
    /// <summary>Always listening (mains powered).</summary>
    public bool IsListening { get; init; }
    /// <summary>Frequently listening (FLiRS).</summary>
    public FrequentListening FrequentListening { get; init; }
    /// <summary>Can route frames for other nodes.</summary>
    public bool IsRouting { get; init; }
    /// <summary>Supported data rates.</summary>
    public DataRates SupportedDataRates { get; init; }
    /// <summary>Protocol version field (3 bits).</summary>
    public byte ProtocolVersion { get; init; }
    /// <summary>Has optional functionality.</summary>
    public bool OptionalFunctionality { get; init; }
    /// <summary>Controller or end node.</summary>
    public NodeType NodeType { get; init; }
    /// <summary>Supports security (legacy flag).</summary>
    public bool SupportsSecurity { get; init; }
    /// <summary>Supports beaming (can wake FLiRS nodes).</summary>
    public bool SupportsBeaming { get; init; }
    /// <summary>A specific device class byte follows.</summary>
    public bool HasSpecificDeviceClass { get; init; }

    /// <summary>Parses the three protocol bytes. Long Range uses a different speed encoding.</summary>
    public static NodeProtocolInfo Parse(ReadOnlySpan<byte> data, bool isLongRange = false)
    {
        if (data.Length < 3) throw new PayloadTooShortException(3, data.Length);
        var b0 = data[0];
        var capability = data[1];
        var speedExt = data[2] & 0b111;
        var rates = DataRates.None;
        if (isLongRange)
        {
            if ((speedExt & 0b010) != 0) rates |= DataRates.Rate100k;
        }
        else
        {
            if ((b0 & 0b0001_0000) != 0) rates |= DataRates.Rate40k;
            if ((b0 & 0b0000_1000) != 0) rates |= DataRates.Rate9600;
            if ((speedExt & 0b001) != 0) rates |= DataRates.Rate100k;
            if (rates == DataRates.None) rates = DataRates.Rate9600;
        }
        return new NodeProtocolInfo
        {
            IsListening = (b0 & 0x80) != 0,
            IsRouting = (b0 & 0x40) != 0,
            SupportedDataRates = rates,
            ProtocolVersion = (byte)(b0 & 0b111),
            OptionalFunctionality = (capability & 0x80) != 0,
            FrequentListening = (capability & 0b0110_0000) switch
            {
                0b0100_0000 => FrequentListening.Every1000Ms,
                0b0010_0000 => FrequentListening.Every250Ms,
                _ => FrequentListening.No,
            },
            SupportsBeaming = (capability & 0x10) != 0,
            NodeType = (capability & 0b1010) == 0b0010 ? NodeType.Controller : NodeType.EndNode,
            HasSpecificDeviceClass = (capability & 0b100) != 0,
            SupportsSecurity = (capability & 0b1) != 0,
        };
    }

    /// <summary>Encodes the three protocol bytes.</summary>
    public byte[] Encode(bool isLongRange = false)
    {
        var ret = new byte[3];
        if (IsListening) ret[0] |= 0x80;
        if (IsRouting) ret[0] |= 0x40;
        if (isLongRange)
        {
            if (SupportedDataRates.HasFlag(DataRates.Rate100k)) ret[2] |= 0b010;
        }
        else
        {
            if (SupportedDataRates.HasFlag(DataRates.Rate40k)) ret[0] |= 0b0001_0000;
            if (SupportedDataRates.HasFlag(DataRates.Rate9600)) ret[0] |= 0b0000_1000;
            if (SupportedDataRates.HasFlag(DataRates.Rate100k)) ret[2] |= 0b001;
        }
        ret[0] |= (byte)(ProtocolVersion & 0b111);
        if (OptionalFunctionality) ret[1] |= 0x80;
        ret[1] |= FrequentListening switch
        {
            FrequentListening.Every1000Ms => 0b0100_0000,
            FrequentListening.Every250Ms => 0b0010_0000,
            _ => 0,
        };
        if (SupportsBeaming) ret[1] |= 0x10;
        if (SupportsSecurity) ret[1] |= 0x01;
        ret[1] |= NodeType == NodeType.EndNode ? (byte)0b1000 : (byte)0b0010;
        if (HasSpecificDeviceClass) ret[1] |= 0b100;
        return ret;
    }
}

/// <summary>The basic, generic and specific device class of a node.</summary>
/// <param name="Basic">Basic device class (1 controller, 2 static controller, 3 end node, 4 routing end node).</param>
/// <param name="Generic">Generic device class.</param>
/// <param name="Specific">Specific device class (0 when none).</param>
public readonly record struct DeviceClass(byte Basic, byte Generic, byte Specific)
{
    /// <inheritdoc/>
    public override string ToString() => $"basic 0x{Basic:X2}, generic 0x{Generic:X2}, specific 0x{Specific:X2}";
}

/// <summary>Supported (before the 0xEF mark) and controlled (after it) command classes of a node or endpoint.</summary>
/// <param name="Supported">Command classes the node supports.</param>
/// <param name="Controlled">Command classes the node controls.</param>
public sealed record CommandClassList(IReadOnlyList<CommandClasses> Supported, IReadOnlyList<CommandClasses> Controlled)
{
    /// <summary>An empty list.</summary>
    public static CommandClassList Empty { get; } = new([], []);

    /// <summary>Parses a CC list, extended IDs included.</summary>
    public static CommandClassList Parse(ReadOnlySpan<byte> data)
    {
        List<CommandClasses> supported = [];
        List<CommandClasses> controlled = [];
        var afterMark = false;
        var reader = new PayloadReader(data);
        while (reader.HasMore)
        {
            var first = reader.ReadByte();
            var cc = first >= 0xF1 ? (CommandClasses)((first << 8) | reader.ReadByte()) : (CommandClasses)first;
            if (cc == CommandClasses.SupportControlMark)
            {
                afterMark = true;
                continue;
            }
            (afterMark ? controlled : supported).Add(cc);
        }
        return new CommandClassList(supported, controlled);
    }

    /// <summary>Encodes the list; the mark is written only when there are controlled CCs.</summary>
    public byte[] Encode()
    {
        var writer = new PayloadWriter();
        foreach (var cc in Supported) WriteCc(writer, cc);
        if (Controlled.Count > 0)
        {
            writer.Byte((byte)CommandClasses.SupportControlMark);
            foreach (var cc in Controlled) WriteCc(writer, cc);
        }
        return writer.ToArray();
    }

    internal static void WriteCc(PayloadWriter writer, CommandClasses cc)
    {
        if ((ushort)cc >= 0xF100) writer.UInt16((ushort)cc);
        else writer.Byte((byte)cc);
    }
}

/// <summary>Protocol info and device class, as <c>GetNodeProtocolInfo</c> returns them.</summary>
/// <param name="Protocol">The protocol bytes.</param>
/// <param name="DeviceClass">The device class.</param>
public sealed record NodeProtocolInfoAndDeviceClass(NodeProtocolInfo Protocol, DeviceClass DeviceClass)
{
    /// <summary>Parses protocol bytes, basic, generic and (when flagged) specific class. Returns the bytes read.</summary>
    public static (NodeProtocolInfoAndDeviceClass Info, int BytesRead) Parse(ReadOnlySpan<byte> data, bool isLongRange = false)
    {
        if (data.Length < 5) throw new PayloadTooShortException(5, data.Length);
        var protocol = NodeProtocolInfo.Parse(data, isLongRange);
        var offset = 5;
        byte specific = 0;
        if (protocol.HasSpecificDeviceClass)
        {
            if (data.Length < 6) throw new PayloadTooShortException(6, data.Length);
            specific = data[offset++];
        }
        return (new NodeProtocolInfoAndDeviceClass(protocol, new DeviceClass(data[3], data[4], specific)), offset);
    }
}

/// <summary>A node information frame (NIF): protocol info, device class and command classes.</summary>
/// <param name="Protocol">The protocol bytes.</param>
/// <param name="DeviceClass">The device class.</param>
/// <param name="CommandClasses">Supported and controlled CCs.</param>
public sealed record NodeInformationFrame(NodeProtocolInfo Protocol, DeviceClass DeviceClass, CommandClassList CommandClasses)
{
    /// <summary>Parses a NIF. Long Range NIFs carry a length byte before the CC list.</summary>
    public static NodeInformationFrame Parse(ReadOnlySpan<byte> data, bool isLongRange = false)
    {
        var (info, offset) = NodeProtocolInfoAndDeviceClass.Parse(data, isLongRange);
        ReadOnlySpan<byte> ccList;
        if (isLongRange)
        {
            if (data.Length <= offset) throw new PayloadTooShortException(offset + 1, data.Length);
            var length = data[offset++];
            if (data.Length < offset + length) throw new PayloadTooShortException(offset + length, data.Length);
            ccList = data.Slice(offset, length);
        }
        else
        {
            ccList = data[offset..];
        }
        return new NodeInformationFrame(info.Protocol, info.DeviceClass, CommandClassList.Parse(ccList));
    }
}

/// <summary>The node information in <c>ApplicationUpdateRequest</c> (node info received, node added).</summary>
/// <param name="NodeId">The node.</param>
/// <param name="DeviceClass">Its device class.</param>
/// <param name="CommandClasses">Its command classes.</param>
public sealed record NodeUpdatePayload(ushort NodeId, DeviceClass DeviceClass, CommandClassList CommandClasses)
{
    /// <summary>Parses <c>nodeId, length, basic, generic, specific, CC list</c>.</summary>
    /// <remarks>Ported from zwave-js <c>parseNodeUpdatePayload</c>.</remarks>
    public static NodeUpdatePayload Parse(ReadOnlySpan<byte> data, NodeIdType nodeIdType)
    {
        var reader = new PayloadReader(data);
        var nodeId = reader.ReadNodeId(nodeIdType);
        var length = reader.ReadByte();
        var rest = reader.ReadBytes(length);
        if (rest.Length < 3) throw new PayloadTooShortException(3, rest.Length);
        return new NodeUpdatePayload(nodeId, new DeviceClass(rest[0], rest[1], rest[2]), CommandClassList.Parse(rest[3..]));
    }

    /// <summary>Encodes the payload (for the mock controller).</summary>
    public byte[] Encode(NodeIdType nodeIdType)
    {
        var ccs = CommandClasses.Encode();
        return new PayloadWriter().NodeId(NodeId, nodeIdType).Byte((byte)(3 + ccs.Length))
            .Byte(DeviceClass.Basic).Byte(DeviceClass.Generic).Byte(DeviceClass.Specific).Bytes(ccs).ToArray();
    }
}
