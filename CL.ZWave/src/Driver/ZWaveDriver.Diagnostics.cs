using CL.ZWave.Cc.Application;
using CL.ZWave.Core;
using CL.ZWave.Serial;
using CL.ZWave.Serial.Api.Capability;
using CL.ZWave.Serial.Api.Misc;
using CL.ZWave.Serial.Host;
using CodeLogic.Core.Results;

namespace CL.ZWave.Driver;

/// <summary>The controller's TX power setting.</summary>
/// <param name="Powerlevel">The normal TX power in dBm.</param>
/// <param name="Measured0dBm">The measured output power in dBm at a normal TX power of 0 dBm.</param>
public sealed record ControllerPowerlevel(double Powerlevel, double Measured0dBm);

/// <summary>Details of an RF region.</summary>
/// <param name="Region">The region.</param>
/// <param name="SupportsZWave">Whether classic Z-Wave works in it.</param>
/// <param name="SupportsLongRange">Whether Long Range works in it.</param>
/// <param name="IncludesRegion">A region this one includes, if any.</param>
public sealed record RFRegionInfo(RFRegion Region, bool SupportsZWave, bool SupportsLongRange, RFRegion? IncludesRegion);

// Controller diagnostics, TX power and region (zwave-js Controller.ts getBackgroundRSSI, toggleRF, getPowerlevel,
// setPowerlevel, get/setMaxLongRangePowerlevel, querySupportedRFRegions, queryRFRegionInfo, get/setRFRegion, and
// Driver.sendTestFrame).
public sealed partial class ZWaveDriver
{
    /// <summary>
    /// The most recent background RSSI per channel (zwave-js <c>getBackgroundRSSI</c>). Only meaningful when something was
    /// transmitted recently. Values of 125–127 are <see cref="RssiError"/> markers.
    /// </summary>
    public async Task<Result<GetBackgroundRssiResponse>> GetBackgroundRssiAsync(CancellationToken cancellationToken = default)
    {
        if (Unsupported(FunctionType.GetBackgroundRssi) is { } error) return error;
        return await Host.SendAsync(new GetBackgroundRssiRequest(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Turns the controller's radio receiver on or off (zwave-js <c>toggleRF</c>).</summary>
    public async Task<Result> SetRFReceiveModeAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (Unsupported(FunctionType.SetRFReceiveMode) is { } error) return error;
        _log.Info($"Z-Wave: turning RF {(enabled ? "on" : "off")}...");
        var r = await Host.SendAsync(new SetRFReceiveModeRequest(enabled), cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    /// <summary>
    /// Sends a NOP Power test frame to a node at the given power level and returns how the transmission went (zwave-js
    /// <c>Driver.sendTestFrame</c>). A node that did not ACK is <see cref="TransmitStatus.NoAck"/>, not an error.
    /// </summary>
    public async Task<Result<TransmitStatus>> SendTestFrameAsync(ushort nodeId, Powerlevel powerlevel, CancellationToken cancellationToken = default)
    {
        if (Unsupported(FunctionType.SendTestFrame) is { } error) return error;
        var r = await Host.ExecuteAsync(new SendTestFrameRequest(nodeId, powerlevel), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value!.Callback switch
        {
            SendTestFrameTransmitReport report => report.TransmitStatus,
            _ => Error.Conflict(ZWaveErrors.ResponseFailed, $"The controller did not send the test frame to node {nodeId}."),
        };
    }

    /// <summary>Reads the TX power, with 16-bit values when the controller supports them (zwave-js <c>getPowerlevel</c>).</summary>
    public async Task<Result<ControllerPowerlevel>> GetPowerlevelAsync(CancellationToken cancellationToken = default)
    {
        SerialApiSetupRequest<SerialApiSetupGetPowerlevelResponse> request = SupportsSetup(SerialApiSetupCommand.GetPowerlevel16Bit)
            ? new SerialApiSetupGetPowerlevel16BitRequest()
            : new SerialApiSetupGetPowerlevelRequest();
        if (UnsupportedSetup(request.Command, "getting the powerlevel") is { } error) return error;
        var r = await Host.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return new ControllerPowerlevel(r.Value!.Powerlevel, r.Value.Measured0dBm);
    }

    /// <summary>
    /// Sets the TX power, with 16-bit values when the controller supports them (zwave-js <c>setPowerlevel</c>). Ranges:
    /// -12.8 … +12.7 dBm for both values (8 bit), or -10 … +20 dBm and -10 … +10 dBm (16 bit). Use with care: the legal
    /// limits depend on the region.
    /// </summary>
    public async Task<Result> SetPowerlevelAsync(double powerlevel, double measured0dBm, CancellationToken cancellationToken = default)
    {
        SerialApiSetupRequest<SerialApiSetupSuccessResponse> request;
        try
        {
            request = SupportsSetup(SerialApiSetupCommand.SetPowerlevel16Bit)
                ? new SerialApiSetupSetPowerlevel16BitRequest(powerlevel, measured0dBm)
                : new SerialApiSetupSetPowerlevelRequest(powerlevel, measured0dBm);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            return Error.Validation(ZWaveErrors.PayloadInvalid, ex.Message);
        }
        if (UnsupportedSetup(request.Command, "setting the powerlevel") is { } error) return error;
        var r = await Host.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    /// <summary>Reads the maximum Long Range TX power in dBm (zwave-js <c>getMaxLongRangePowerlevel</c>).</summary>
    public async Task<Result<double>> GetMaxLongRangePowerlevelAsync(CancellationToken cancellationToken = default)
    {
        if (UnsupportedSetup(SerialApiSetupCommand.GetLongRangeMaximumTxPower, "getting the max. Long Range powerlevel") is { } error) return error;
        var r = await Host.SendAsync(new SerialApiSetupGetLongRangeMaximumTxPowerRequest(), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value!.Limit;
    }

    /// <summary>Sets the maximum Long Range TX power in dBm, -10 … +20 (zwave-js <c>setMaxLongRangePowerlevel</c>).</summary>
    public async Task<Result> SetMaxLongRangePowerlevelAsync(double limit, CancellationToken cancellationToken = default)
    {
        if (limit is < -10 or > 20) return Error.Validation(ZWaveErrors.PayloadInvalid, "The maximum LR TX power must be between -10.0 and +20.0 dBm.");
        if (UnsupportedSetup(SerialApiSetupCommand.SetLongRangeMaximumTxPower, "setting the max. Long Range powerlevel") is { } error) return error;
        var r = await Host.SendAsync(new SerialApiSetupSetLongRangeMaximumTxPowerRequest(limit), cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    /// <summary>Reads the current RF region (zwave-js <c>getRFRegion</c>).</summary>
    public async Task<Result<RFRegion>> GetRFRegionAsync(CancellationToken cancellationToken = default)
    {
        if (UnsupportedSetup(SerialApiSetupCommand.GetRFRegion, "getting the RF region") is { } error) return error;
        var r = await Host.SendAsync(new SerialApiSetupGetRFRegionRequest(), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value!.Region;
    }

    /// <summary>
    /// Sets the RF region (zwave-js <c>setRFRegion</c>). The controller applies it after a restart; zwave-js soft-resets
    /// right away, this method does not.
    /// </summary>
    public async Task<Result> SetRFRegionAsync(RFRegion region, CancellationToken cancellationToken = default)
    {
        if (UnsupportedSetup(SerialApiSetupCommand.SetRFRegion, "setting the RF region") is { } error) return error;
        var r = await Host.SendAsync(new SerialApiSetupSetRFRegionRequest(region), cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    /// <summary>Asks which RF regions the controller supports (zwave-js <c>querySupportedRFRegions</c>).</summary>
    public async Task<Result<IReadOnlyList<RFRegion>>> GetSupportedRFRegionsAsync(CancellationToken cancellationToken = default)
    {
        if (UnsupportedSetup(SerialApiSetupCommand.GetSupportedRegions, "getting the supported RF regions") is { } error) return error;
        var r = await Host.SendAsync(new SerialApiSetupGetSupportedRegionsRequest(), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return Result<IReadOnlyList<RFRegion>>.Success(r.Value!.SupportedRegions);
    }

    /// <summary>Asks for details of an RF region (zwave-js <c>queryRFRegionInfo</c>).</summary>
    public async Task<Result<RFRegionInfo>> GetRFRegionInfoAsync(RFRegion region, CancellationToken cancellationToken = default)
    {
        if (UnsupportedSetup(SerialApiSetupCommand.GetRegionInfo, "getting the RF region info") is { } error) return error;
        var r = await Host.SendAsync(new SerialApiSetupGetRegionInfoRequest(region), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        var v = r.Value!;
        return new RFRegionInfo(v.Region, v.SupportsZWave, v.SupportsLongRange, v.IncludesRegion);
    }

    private Error? Unsupported(FunctionType function) =>
        Host.Context.Supports(function) ? null : Error.Validation(ZWaveErrors.NotSupported, $"The controller does not support {function}.");

    // While the identity is unknown everything is tried; the controller's "unsupported" answer then fails the command.
    private bool SupportsSetup(SerialApiSetupCommand command) => Identity?.SupportedSetupCommands.Contains(command) == true;

    private Error? UnsupportedSetup(SerialApiSetupCommand command, string what)
    {
        if (Unsupported(FunctionType.SerialApiSetup) is { } error) return error;
        return Identity is null || Identity.SupportedSetupCommands.Contains(command)
            ? null
            : Error.Validation(ZWaveErrors.NotSupported, $"Your hardware does not support {what}!");
    }
}
