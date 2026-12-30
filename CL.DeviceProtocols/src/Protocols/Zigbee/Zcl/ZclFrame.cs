using CL.DeviceProtocols.Protocols.Zigbee.Core;

namespace CL.DeviceProtocols.Protocols.Zigbee.Zcl;

/// <summary>What a device says about a request.</summary>
public enum ZclStatus : byte
{
#pragma warning disable CS1591 // the names say it
    Success = 0x00, Failure = 0x01, NotAuthorized = 0x7E, ReservedFieldNotZero = 0x7F, MalformedCommand = 0x80, UnsupportedCommand = 0x81, UnsupportedGeneralCommand = 0x82,
    UnsupportedManufacturerCommand = 0x83, UnsupportedManufacturerGeneralCommand = 0x84, InvalidField = 0x85, UnsupportedAttribute = 0x86, InvalidValue = 0x87, ReadOnly = 0x88,
    InsufficientSpace = 0x89, DuplicateExists = 0x8A, NotFound = 0x8B, UnreportableAttribute = 0x8C, InvalidDataType = 0x8D, InvalidSelector = 0x8E, WriteOnly = 0x8F,
    InconsistentStartupState = 0x90, DefinedOutOfBand = 0x91, Inconsistent = 0x92, ActionDenied = 0x93, Timeout = 0x94, Abort = 0x95, InvalidImage = 0x96, WaitForData = 0x97,
    NoImageAvailable = 0x98, RequireMoreImage = 0x99, NotificationPending = 0x9A, HardwareFailure = 0xC0, SoftwareFailure = 0xC1, CalibrationError = 0xC2, UnsupportedCluster = 0xC3,
#pragma warning restore CS1591
}

/// <summary>The commands that every cluster has.</summary>
public enum ZclGeneral : byte
{
#pragma warning disable CS1591 // the names say it
    ReadAttributes = 0x00, ReadAttributesResponse = 0x01, WriteAttributes = 0x02, WriteAttributesUndivided = 0x03, WriteAttributesResponse = 0x04, WriteAttributesNoResponse = 0x05,
    ConfigureReporting = 0x06, ConfigureReportingResponse = 0x07, ReadReportingConfiguration = 0x08, ReadReportingConfigurationResponse = 0x09, ReportAttributes = 0x0A,
    DefaultResponse = 0x0B, DiscoverAttributes = 0x0C, DiscoverAttributesResponse = 0x0D,
#pragma warning restore CS1591
}

/// <summary>The beginning of every frame.</summary>
/// <param name="IsGeneral">Whether it is one of the commands of <see cref="ZclGeneral"/>, and not one of its cluster.</param>
/// <param name="Command">The number of the command.</param>
/// <param name="Sequence">What an answer has in common with its request.</param>
public sealed record ZclHeader(bool IsGeneral, byte Command, byte Sequence)
{
    /// <summary>Whether the side that has the cluster sends it.</summary>
    public bool FromServer { get; init; }

    /// <summary>Whether nothing has to be said when all went well.</summary>
    public bool NoDefaultResponse { get; init; }

    /// <summary>The number of the manufacturer whose own command or value it is, or null.</summary>
    public ushort? Manufacturer { get; init; }
}

/// <summary>A frame of the Zigbee Cluster Library.</summary>
/// <param name="Header">Its beginning.</param>
/// <param name="Payload">The rest.</param>
/// <remarks>Ported from zigbee-herdsman <c>zspec/zcl/zclHeader.ts</c> and <c>zspec/zcl/definition/foundation.ts</c>.</remarks>
public sealed record ZclFrame(ZclHeader Header, byte[] Payload)
{
    /// <summary>Its bytes.</summary>
    public byte[] ToArray()
    {
        var writer = new ZigbeeWriter().Byte((byte)((Header.IsGeneral ? 0 : 1) | (Header.Manufacturer is null ? 0 : 4) | (Header.FromServer ? 8 : 0) | (Header.NoDefaultResponse ? 0x10 : 0)));
        if (Header.Manufacturer is { } m) writer.UInt16(m);
        return writer.Byte(Header.Sequence).Byte(Header.Command).Bytes(Payload).ToArray();
    }

    /// <summary>Reads a frame, or gives null when it is none.</summary>
    public static ZclFrame? Read(ReadOnlyMemory<byte> data)
    {
        if (data.Length < 3) return null;
        var control = data.Span[0];
        if ((control & 3) > 1 || ((control & 4) != 0 && data.Length < 5)) return null;
        var reader = new ZigbeeReader(data);
        reader.Skip(1);
        ushort? manufacturer = (control & 4) != 0 ? reader.ReadUInt16() : null;
        var sequence = reader.ReadByte();
        return new ZclFrame(new ZclHeader((control & 3) == 0, reader.ReadByte(), sequence) { FromServer = (control & 8) != 0, NoDefaultResponse = (control & 0x10) != 0, Manufacturer = manufacturer }, reader.ReadRest());
    }
}

/// <summary>An attribute in a frame.</summary>
/// <param name="Id">Its number.</param>
/// <param name="Type">Its type.</param>
/// <param name="Value">Its value, or null for "no value".</param>
/// <param name="Status">What the device said when it was asked for it.</param>
public sealed record AttributeRecord(ushort Id, ZclType Type, object? Value, ZclStatus Status = ZclStatus.Success);

/// <summary>When a device reports an attribute by itself.</summary>
/// <param name="Id">The attribute.</param>
/// <param name="Type">Its type.</param>
/// <param name="MinSeconds">At least so long between two reports.</param>
/// <param name="MaxSeconds">At most so long without one.</param>
/// <param name="Change">How big a change must be; only for amounts.</param>
public sealed record ReportingRecord(ushort Id, ZclType Type, ushort MinSeconds, ushort MaxSeconds, object? Change);

/// <summary>The payloads of <see cref="ZclGeneral"/>.</summary>
public static class ZclPayloads
{
    /// <summary>Read Attributes.</summary>
    public static byte[] Read(IEnumerable<ushort> ids) => new ZigbeeWriter().UInt16List(ids).ToArray();

    /// <summary>Write Attributes, and Report Attributes too.</summary>
    public static byte[] Write(IEnumerable<AttributeRecord> attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        var writer = new ZigbeeWriter();
        foreach (var a in attributes) ZclCodec.Write(writer.UInt16(a.Id).Byte((byte)a.Type), a.Type, a.Value);
        return writer.ToArray();
    }

    /// <summary>Read Attributes Response.</summary>
    public static byte[] ReadResponse(IEnumerable<AttributeRecord> attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        var writer = new ZigbeeWriter();
        foreach (var a in attributes)
        {
            writer.UInt16(a.Id).Byte((byte)a.Status);
            if (a.Status == ZclStatus.Success) ZclCodec.Write(writer.Byte((byte)a.Type), a.Type, a.Value);
        }
        return writer.ToArray();
    }

    /// <summary>Configure Reporting.</summary>
    public static byte[] ConfigureReporting(IEnumerable<ReportingRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var writer = new ZigbeeWriter();
        foreach (var r in records)
        {
            writer.Byte(0).UInt16(r.Id).Byte((byte)r.Type).UInt16(r.MinSeconds).UInt16(r.MaxSeconds);
            if (ZclTypes.IsAnalog(r.Type)) ZclCodec.Write(writer, r.Type, r.Change ?? 0);
        }
        return writer.ToArray();
    }

    /// <summary>Default Response.</summary>
    public static byte[] DefaultResponse(byte command, ZclStatus status) => [command, (byte)status];

    /// <summary>The attributes of a report, of an answer to reading, or of a request to write. A frame that ends too early gives those before.</summary>
    /// <param name="payload">The payload.</param>
    /// <param name="command">Which of them it is.</param>
    /// <param name="cluster">The cluster, to know which numbers mean "no value".</param>
    /// <param name="manufacturer">The number of the manufacturer in the frame.</param>
    /// <param name="problem">What was wrong with it, or null.</param>
    /// <param name="own">Reads values that have another form than their type says, or null.</param>
    public static IReadOnlyList<AttributeRecord> ReadAttributes(ReadOnlyMemory<byte> payload, ZclGeneral command, ZclCluster cluster, ushort? manufacturer, out string? problem, Func<ushort, ZclType, ZigbeeReader, (bool Done, object? Value)>? own = null)
    {
        ArgumentNullException.ThrowIfNull(cluster);
        var reader = new ZigbeeReader(payload);
        List<AttributeRecord> all = [];
        problem = null;
        try
        {
            while (reader.HasMore)
            {
                var id = reader.ReadUInt16();
                if (command == ZclGeneral.ReadAttributesResponse && (ZclStatus)reader.ReadByte() is var status and not ZclStatus.Success)
                {
                    all.Add(new(id, ZclType.None, null, status));
                    continue;
                }
                var type = (ZclType)reader.ReadByte();
                all.Add(new(id, type, own?.Invoke(id, type, reader) is (true, var value) ? value : ZclCodec.Read(reader, type, cluster.Attribute(id, manufacturer)?.HasNoInvalid == true)));
            }
        }
        catch (ZigbeeFormatException ex) { problem = ex.Message; }
        return all;
    }

    /// <summary>What a device says about each attribute that was written or whose reports were configured: only the ones that failed are in it.</summary>
    /// <param name="payload">The payload.</param>
    /// <param name="hasDirection">Whether it is an answer to Configure Reporting.</param>
    public static IReadOnlyList<(ushort Id, ZclStatus Status)> ReadStatuses(ReadOnlyMemory<byte> payload, bool hasDirection)
    {
        var reader = new ZigbeeReader(payload);
        List<(ushort, ZclStatus)> failed = [];
        while (reader.HasMore)
        {
            var status = (ZclStatus)reader.ReadByte();
            if (reader.Remaining < (hasDirection ? 3 : 2))
            {
                if (status != ZclStatus.Success) failed.Add((0xFFFF, status));
                break;
            }
            if (hasDirection) reader.Skip(1);
            var id = reader.ReadUInt16();
            if (status != ZclStatus.Success) failed.Add((id, status));
        }
        return failed;
    }
}
