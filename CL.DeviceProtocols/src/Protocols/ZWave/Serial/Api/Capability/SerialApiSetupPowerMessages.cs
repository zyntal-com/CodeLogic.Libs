using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;

// Ported from zwave-js serial/src/serialapi/capability/SerialAPISetupMessages.ts: the TX power, Long Range maximum TX
// power and region sub-commands. Power values are in dBm on the API and 0.1 dBm on the wire.

/// <summary>The TX power setting of the controller.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="Powerlevel">The normal TX power in dBm.</param>
/// <param name="Measured0dBm">The measured output power in dBm at a normal TX power of 0 dBm (calibration).</param>
public sealed record SerialApiSetupGetPowerlevelResponse(SerialMessage Raw, double Powerlevel, double Measured0dBm) : ISerialApiMessage;

/// <summary>Asks for the TX power with 8-bit values (-12.8 … +12.7 dBm).</summary>
/// <remarks>Ported from zwave-js <c>SerialAPISetup_GetPowerlevelRequest</c>.</remarks>
public sealed class SerialApiSetupGetPowerlevelRequest : SerialApiSetupRequest<SerialApiSetupGetPowerlevelResponse>
{
    /// <inheritdoc/>
    public override SerialApiSetupCommand Command => SerialApiSetupCommand.GetPowerlevel;

    /// <inheritdoc/>
    protected override SerialApiSetupGetPowerlevelResponse Parse(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context)
    {
        var r = new PayloadReader(data);
        return new SerialApiSetupGetPowerlevelResponse(message, r.ReadSByte() / 10.0, r.ReadSByte() / 10.0);
    }
}

/// <summary>Asks for the TX power with 16-bit values (800 series).</summary>
/// <remarks>Ported from zwave-js <c>SerialAPISetup_GetPowerlevel16BitRequest</c>.</remarks>
public sealed class SerialApiSetupGetPowerlevel16BitRequest : SerialApiSetupRequest<SerialApiSetupGetPowerlevelResponse>
{
    /// <inheritdoc/>
    public override SerialApiSetupCommand Command => SerialApiSetupCommand.GetPowerlevel16Bit;

    /// <inheritdoc/>
    protected override SerialApiSetupGetPowerlevelResponse Parse(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context)
    {
        var r = new PayloadReader(data);
        return new SerialApiSetupGetPowerlevelResponse(message, r.ReadInt16() / 10.0, r.ReadInt16() / 10.0);
    }
}

/// <summary>Sets the TX power with 8-bit values. Changes a controller setting.</summary>
/// <remarks>Ported from zwave-js <c>SerialAPISetup_SetPowerlevelRequest</c>.</remarks>
public sealed class SerialApiSetupSetPowerlevelRequest : SerialApiSetupRequest<SerialApiSetupSuccessResponse>
{
    /// <summary>Creates the request.</summary>
    /// <param name="powerlevel">Normal TX power in dBm, -12.8 … +12.7.</param>
    /// <param name="measured0dBm">Measured output power at 0 dBm, -12.8 … +12.7.</param>
    public SerialApiSetupSetPowerlevelRequest(double powerlevel, double measured0dBm)
    {
        if (powerlevel is < -12.8 or > 12.7) throw new ArgumentOutOfRangeException(nameof(powerlevel), "The normal powerlevel must be between -12.8 and +12.7 dBm.");
        if (measured0dBm is < -12.8 or > 12.7) throw new ArgumentOutOfRangeException(nameof(measured0dBm), "The measured output power at 0 dBm must be between -12.8 and +12.7 dBm.");
        Powerlevel = powerlevel;
        Measured0dBm = measured0dBm;
    }

    /// <summary>Normal TX power in dBm.</summary>
    public double Powerlevel { get; }

    /// <summary>Measured output power at 0 dBm.</summary>
    public double Measured0dBm { get; }

    /// <inheritdoc/>
    public override SerialApiSetupCommand Command => SerialApiSetupCommand.SetPowerlevel;

    /// <inheritdoc/>
    protected override void WriteArguments(PayloadWriter writer, SerialApiContext context) =>
        writer.Byte((byte)(sbyte)Math.Round(Powerlevel * 10)).Byte((byte)(sbyte)Math.Round(Measured0dBm * 10));

    /// <inheritdoc/>
    protected override SerialApiSetupSuccessResponse Parse(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context) =>
        new(message, new PayloadReader(data).ReadByte() != 0);
}

/// <summary>Sets the TX power with 16-bit values (800 series). Changes a controller setting.</summary>
/// <remarks>Ported from zwave-js <c>SerialAPISetup_SetPowerlevel16BitRequest</c>.</remarks>
public sealed class SerialApiSetupSetPowerlevel16BitRequest : SerialApiSetupRequest<SerialApiSetupSuccessResponse>
{
    /// <summary>Creates the request.</summary>
    /// <param name="powerlevel">Normal TX power in dBm, -10 … +20.</param>
    /// <param name="measured0dBm">Measured output power at 0 dBm, -10 … +10.</param>
    public SerialApiSetupSetPowerlevel16BitRequest(double powerlevel, double measured0dBm)
    {
        if (powerlevel is < -10 or > 20) throw new ArgumentOutOfRangeException(nameof(powerlevel), "The normal powerlevel must be between -10.0 and +20.0 dBm.");
        if (measured0dBm is < -10 or > 10) throw new ArgumentOutOfRangeException(nameof(measured0dBm), "The measured output power at 0 dBm must be between -10.0 and +10.0 dBm.");
        Powerlevel = powerlevel;
        Measured0dBm = measured0dBm;
    }

    /// <summary>Normal TX power in dBm.</summary>
    public double Powerlevel { get; }

    /// <summary>Measured output power at 0 dBm.</summary>
    public double Measured0dBm { get; }

    /// <inheritdoc/>
    public override SerialApiSetupCommand Command => SerialApiSetupCommand.SetPowerlevel16Bit;

    /// <inheritdoc/>
    protected override void WriteArguments(PayloadWriter writer, SerialApiContext context) =>
        writer.UInt16((ushort)(short)Math.Round(Powerlevel * 10)).UInt16((ushort)(short)Math.Round(Measured0dBm * 10));

    /// <inheritdoc/>
    protected override SerialApiSetupSuccessResponse Parse(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context) =>
        new(message, new PayloadReader(data).ReadByte() != 0);
}

/// <summary>The maximum Long Range TX power.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="Limit">The limit in dBm.</param>
public sealed record SerialApiSetupGetLongRangeMaximumTxPowerResponse(SerialMessage Raw, double Limit) : ISerialApiMessage;

/// <summary>Asks for the maximum Long Range TX power.</summary>
/// <remarks>Ported from zwave-js <c>SerialAPISetup_GetLongRangeMaximumTxPowerRequest</c>.</remarks>
public sealed class SerialApiSetupGetLongRangeMaximumTxPowerRequest : SerialApiSetupRequest<SerialApiSetupGetLongRangeMaximumTxPowerResponse>
{
    /// <inheritdoc/>
    public override SerialApiSetupCommand Command => SerialApiSetupCommand.GetLongRangeMaximumTxPower;

    /// <inheritdoc/>
    protected override SerialApiSetupGetLongRangeMaximumTxPowerResponse Parse(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context) =>
        new(message, new PayloadReader(data).ReadInt16() / 10.0);
}

/// <summary>Sets the maximum Long Range TX power. Changes a controller setting.</summary>
/// <remarks>Ported from zwave-js <c>SerialAPISetup_SetLongRangeMaximumTxPowerRequest</c>.</remarks>
public sealed class SerialApiSetupSetLongRangeMaximumTxPowerRequest : SerialApiSetupRequest<SerialApiSetupSuccessResponse>
{
    /// <summary>Creates the request.</summary>
    /// <param name="limit">The limit in dBm, -10 … +20.</param>
    public SerialApiSetupSetLongRangeMaximumTxPowerRequest(double limit)
    {
        if (limit is < -10 or > 20) throw new ArgumentOutOfRangeException(nameof(limit), "The maximum LR TX power must be between -10.0 and +20.0 dBm.");
        Limit = limit;
    }

    /// <summary>The limit in dBm.</summary>
    public double Limit { get; }

    /// <inheritdoc/>
    public override SerialApiSetupCommand Command => SerialApiSetupCommand.SetLongRangeMaximumTxPower;

    /// <inheritdoc/>
    protected override void WriteArguments(PayloadWriter writer, SerialApiContext context) => writer.UInt16((ushort)(short)Math.Round(Limit * 10));

    /// <inheritdoc/>
    protected override SerialApiSetupSuccessResponse Parse(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context) =>
        new(message, new PayloadReader(data).ReadByte() != 0);
}

/// <summary>The RF regions the controller supports.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="SupportedRegions">The regions.</param>
public sealed record SerialApiSetupGetSupportedRegionsResponse(SerialMessage Raw, IReadOnlyList<RFRegion> SupportedRegions) : ISerialApiMessage;

/// <summary>Asks which RF regions the controller supports.</summary>
/// <remarks>Ported from zwave-js <c>SerialAPISetup_GetSupportedRegionsRequest</c>.</remarks>
public sealed class SerialApiSetupGetSupportedRegionsRequest : SerialApiSetupRequest<SerialApiSetupGetSupportedRegionsResponse>
{
    /// <inheritdoc/>
    public override SerialApiSetupCommand Command => SerialApiSetupCommand.GetSupportedRegions;

    /// <inheritdoc/>
    protected override SerialApiSetupGetSupportedRegionsResponse Parse(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context)
    {
        var r = new PayloadReader(data);
        var count = r.ReadByte();
        if (count == 0) throw new PayloadTooShortException(2, message.Payload.Length);
        var regions = r.ReadBytes(count);
        return new SerialApiSetupGetSupportedRegionsResponse(message, [.. regions.ToArray().Select(b => (RFRegion)b)]);
    }
}

/// <summary>Details of an RF region.</summary>
/// <param name="Raw">The frame.</param>
/// <param name="Region">The region.</param>
/// <param name="SupportsZWave">Whether classic Z-Wave works in it.</param>
/// <param name="SupportsLongRange">Whether Long Range works in it.</param>
/// <param name="IncludesRegion">A region this one includes (e.g. USA in USA Long Range), if any.</param>
public sealed record SerialApiSetupGetRegionInfoResponse(SerialMessage Raw, RFRegion Region, bool SupportsZWave, bool SupportsLongRange,
    RFRegion? IncludesRegion) : ISerialApiMessage;

/// <summary>Asks for details of an RF region.</summary>
/// <remarks>Ported from zwave-js <c>SerialAPISetup_GetRegionInfoRequest</c>.</remarks>
/// <param name="region">The region.</param>
public sealed class SerialApiSetupGetRegionInfoRequest(RFRegion region) : SerialApiSetupRequest<SerialApiSetupGetRegionInfoResponse>
{
    /// <summary>The region.</summary>
    public RFRegion Region => region;

    /// <inheritdoc/>
    public override SerialApiSetupCommand Command => SerialApiSetupCommand.GetRegionInfo;

    /// <inheritdoc/>
    protected override void WriteArguments(PayloadWriter writer, SerialApiContext context) => writer.Byte((byte)region);

    /// <inheritdoc/>
    protected override SerialApiSetupGetRegionInfoResponse Parse(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context)
    {
        var r = new PayloadReader(data);
        var reg = (RFRegion)r.ReadByte();
        var flags = r.ReadByte();
        RFRegion? includes = r.HasMore ? (RFRegion)r.ReadByte() : null;
        if (includes == RFRegion.Unknown) includes = null;
        return new SerialApiSetupGetRegionInfoResponse(message, reg, (flags & 0b1) != 0, (flags & 0b10) != 0, includes);
    }
}

/// <summary>Sets the RF region. Changes a controller setting; zwave-js soft-resets the controller afterwards.</summary>
/// <remarks>Ported from zwave-js <c>SerialAPISetup_SetRFRegionRequest</c>.</remarks>
/// <param name="region">The region.</param>
public sealed class SerialApiSetupSetRFRegionRequest(RFRegion region) : SerialApiSetupRequest<SerialApiSetupSuccessResponse>
{
    /// <summary>The region.</summary>
    public RFRegion Region => region;

    /// <inheritdoc/>
    public override SerialApiSetupCommand Command => SerialApiSetupCommand.SetRFRegion;

    /// <inheritdoc/>
    protected override void WriteArguments(PayloadWriter writer, SerialApiContext context) => writer.Byte((byte)region);

    /// <inheritdoc/>
    protected override SerialApiSetupSuccessResponse Parse(SerialMessage message, ReadOnlySpan<byte> data, SerialApiContext context) =>
        new(message, new PayloadReader(data).ReadByte() != 0);
}
