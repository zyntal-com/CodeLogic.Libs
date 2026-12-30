using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Management;

// Ported from zwave-js cc/src/cc/FirmwareUpdateMetaDataCC.ts (implemented version 8) and the enums in
// cc/src/lib/_Types.ts, including the interview.

/// <summary>Firmware Update Meta Data CC (0x7A): over-the-air firmware updates of a node.</summary>
/// <remarks>
/// Ported from zwave-js <c>FirmwareUpdateMetaDataCC</c> (cc/src/cc/FirmwareUpdateMetaDataCC.ts). The update itself is
/// run by <c>ZWaveDriver.UpdateFirmwareAsync</c>.
/// </remarks>
public static class FirmwareUpdateMetaDataCc
{
    /// <summary>Meta Data Get.</summary>
    public const byte MetaDataGet = 0x01;
    /// <summary>Meta Data Report.</summary>
    public const byte MetaDataReport = 0x02;
    /// <summary>Request Get (start an update).</summary>
    public const byte RequestGet = 0x03;
    /// <summary>Request Report.</summary>
    public const byte RequestReport = 0x04;
    /// <summary>Get: the node asks for firmware fragments.</summary>
    public const byte Get = 0x05;
    /// <summary>Report: one firmware fragment.</summary>
    public const byte Report = 0x06;
    /// <summary>Status Report: the result of the update.</summary>
    public const byte StatusReport = 0x07;
    /// <summary>Activation Set (version 4).</summary>
    public const byte ActivationSet = 0x08;
    /// <summary>Activation Report (version 4).</summary>
    public const byte ActivationReport = 0x09;
    /// <summary>Prepare Get (version 5, firmware download from the node).</summary>
    public const byte PrepareGet = 0x0A;
    /// <summary>Prepare Report (version 5).</summary>
    public const byte PrepareReport = 0x0B;

    /// <summary>"firmwareUpgradable" (internal).</summary>
    public static ValueId FirmwareUpgradable => new(CommandClasses.FirmwareUpdateMetaData, 0, "firmwareUpgradable");

    /// <summary>"additionalFirmwareIDs" (internal, <c>int[]</c>).</summary>
    public static ValueId AdditionalFirmwareIds => new(CommandClasses.FirmwareUpdateMetaData, 0, "additionalFirmwareIDs");

    /// <summary>"continuesToFunction" (internal).</summary>
    public static ValueId ContinuesToFunction => new(CommandClasses.FirmwareUpdateMetaData, 0, "continuesToFunction");

    /// <summary>"supportsActivation" (internal).</summary>
    public static ValueId SupportsActivation => new(CommandClasses.FirmwareUpdateMetaData, 0, "supportsActivation");

    /// <summary>"supportsResuming" (internal).</summary>
    public static ValueId SupportsResuming => new(CommandClasses.FirmwareUpdateMetaData, 0, "supportsResuming");

    /// <summary>"supportsNonSecureTransfer" (internal).</summary>
    public static ValueId SupportsNonSecureTransfer => new(CommandClasses.FirmwareUpdateMetaData, 0, "supportsNonSecureTransfer");

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.FirmwareUpdateMetaData, 8, new Dictionary<byte, CcParser>
    {
        [MetaDataGet] = (_, _) => new FirmwareUpdateMetaDataGet(),
        [MetaDataReport] = FirmwareUpdateMetaDataReport.Parse,
        [RequestGet] = FirmwareUpdateRequestGet.Parse,
        [RequestReport] = FirmwareUpdateRequestReport.Parse,
        [Get] = FirmwareUpdateFragmentGet.Parse,
        [Report] = FirmwareUpdateFragmentReport.Parse,
        [StatusReport] = FirmwareUpdateStatusReport.Parse,
        [ActivationSet] = FirmwareUpdateActivationSet.Parse,
        [ActivationReport] = FirmwareUpdateActivationReport.Parse,
        [PrepareGet] = FirmwareUpdatePrepareGet.Parse,
        [PrepareReport] = FirmwareUpdatePrepareReport.Parse,
    })
    {
        Interviewer = new MetaDataInterviewer(),
    };

    /// <summary>
    /// zwave-js <c>FirmwareUpdateMetaDataCC.interview</c>: reads the update capabilities once (root device only,
    /// <c>skipEndpointInterview</c>). A timeout is logged, not an error.
    /// </summary>
    private sealed class MetaDataInterviewer : ICcInterviewer
    {
        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            if (ctx.EndpointIndex != 0) return Result.Success();
            ctx.Log($"Interviewing {ctx.CommandClass}...");
            ctx.Log("Querying firmware update capabilities...");
            var caps = await ctx.GetAsync(new FirmwareUpdateMetaDataGet(), ct).ConfigureAwait(false);
            if (caps.IsFailure)
            {
                ctx.Log("Firmware update capability query timed out");
                return Result.Success();
            }
            var c = caps.Value!;
            ctx.Log(c.FirmwareUpgradable
                ? $"Received firmware update capabilities: firmware targets {string.Join(", ", Enumerable.Range(0, 1 + c.AdditionalFirmwareIds.Count))}, "
                    + $"continues to function {c.ContinuesToFunction}, supports activation {c.SupportsActivation}"
                    + (c.SupportsResuming is { } r ? $", supports resuming {r}" : "")
                    + (c.SupportsNonSecureTransfer is { } n ? $", supports non-secure transfer {n}" : "")
                : "Received firmware update capabilities: firmware upgradeable false");
            return Result.Success();
        }
    }
}

/// <summary>Answer of the node to a <see cref="FirmwareUpdateRequestGet"/>.</summary>
public enum FirmwareUpdateRequestStatus : byte
{
    /// <summary>Invalid manufacturer or firmware ID.</summary>
    ErrorInvalidManufacturerOrFirmwareId = 0,
    /// <summary>A manual authentication event (e.g. a button push) was expected.</summary>
    ErrorAuthenticationExpected = 1,
    /// <summary>The fragment size is too large.</summary>
    ErrorFragmentSizeTooLarge = 2,
    /// <summary>The firmware target is not upgradable.</summary>
    ErrorNotUpgradable = 3,
    /// <summary>Invalid hardware version.</summary>
    ErrorInvalidHardwareVersion = 4,
    /// <summary>Another firmware update is in progress.</summary>
    ErrorFirmwareUpgradeInProgress = 5,
    /// <summary>The battery is too low.</summary>
    ErrorBatteryLow = 6,
    /// <summary>The node starts requesting fragments.</summary>
    Ok = 0xFF,
}

/// <summary>Result of a firmware update, from the node's Status Report.</summary>
public enum FirmwareUpdateStatus
{
    /// <summary>Not part of the standard: no Status Report (or no fragment request) arrived in time.</summary>
    ErrorTimeout = -1,
    /// <summary>The checksum of the image is wrong.</summary>
    ErrorChecksum = 0,
    /// <summary>The transfer failed; also used for aborted updates.</summary>
    ErrorTransmissionFailed = 1,
    /// <summary>Invalid manufacturer ID.</summary>
    ErrorInvalidManufacturerId = 2,
    /// <summary>Invalid firmware ID.</summary>
    ErrorInvalidFirmwareId = 3,
    /// <summary>Invalid firmware target.</summary>
    ErrorInvalidFirmwareTarget = 4,
    /// <summary>Invalid header information.</summary>
    ErrorInvalidHeaderInformation = 5,
    /// <summary>Invalid header format.</summary>
    ErrorInvalidHeaderFormat = 6,
    /// <summary>Not enough memory.</summary>
    ErrorInsufficientMemory = 7,
    /// <summary>Invalid hardware version.</summary>
    ErrorInvalidHardwareVersion = 8,
    /// <summary>Success; the image waits for an Activation Set.</summary>
    OkWaitingForActivation = 0xFD,
    /// <summary>Success; no restart needed.</summary>
    OkNoRestart = 0xFE,
    /// <summary>Success; the node restarts.</summary>
    OkRestartPending = 0xFF,
}

/// <summary>Answer to an <see cref="FirmwareUpdateActivationSet"/>.</summary>
public enum FirmwareUpdateActivationStatus : byte
{
    /// <summary>Invalid firmware.</summary>
    ErrorInvalidFirmware = 0,
    /// <summary>Activation failed.</summary>
    ErrorActivationFailed = 1,
    /// <summary>Activated.</summary>
    Ok = 0xFF,
}

/// <summary>Answer to a <see cref="FirmwareUpdatePrepareGet"/>.</summary>
public enum FirmwareDownloadStatus : byte
{
    /// <summary>Invalid manufacturer or firmware ID.</summary>
    ErrorInvalidManufacturerOrFirmwareId = 0,
    /// <summary>A manual authentication event was expected.</summary>
    ErrorAuthenticationExpected = 1,
    /// <summary>The fragment size is too large.</summary>
    ErrorFragmentSizeTooLarge = 2,
    /// <summary>The firmware cannot be downloaded.</summary>
    ErrorNotDownloadable = 3,
    /// <summary>Invalid hardware version.</summary>
    ErrorInvalidHardwareVersion = 4,
    /// <summary>The download can start.</summary>
    Ok = 0xFF,
}

/// <summary>Asks for the firmware update capabilities.</summary>
/// <remarks>zwave-js <c>FirmwareUpdateMetaDataCCMetaDataGet</c>.</remarks>
public sealed class FirmwareUpdateMetaDataGet : CcGet<FirmwareUpdateMetaDataReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.FirmwareUpdateMetaData;

    /// <inheritdoc/>
    public override byte Command => FirmwareUpdateMetaDataCc.MetaDataGet;
}

/// <summary>The current firmware and the update capabilities.</summary>
/// <remarks>zwave-js <c>FirmwareUpdateMetaDataCCMetaDataReport</c>.</remarks>
/// <param name="manufacturerId">Manufacturer ID.</param>
/// <param name="firmwareUpgradable">Whether firmware 0 (the Z-Wave chip) can be upgraded.</param>
public sealed class FirmwareUpdateMetaDataReport(ushort manufacturerId, bool firmwareUpgradable) : CommandClass
{
    /// <summary>Manufacturer ID.</summary>
    public ushort ManufacturerId => manufacturerId;

    /// <summary>Firmware ID of firmware 0.</summary>
    public ushort FirmwareId { get; init; }

    /// <summary>CRC-16 of firmware 0.</summary>
    public ushort Checksum { get; init; }

    /// <summary>Whether firmware 0 can be upgraded (always true for version 1 and 2).</summary>
    public bool FirmwareUpgradable => firmwareUpgradable;

    /// <summary>Largest fragment the node accepts (version 3).</summary>
    public ushort? MaxFragmentSize { get; init; }

    /// <summary>Firmware IDs of targets 1..n (version 3).</summary>
    public IReadOnlyList<ushort> AdditionalFirmwareIds { get; init; } = [];

    /// <summary>Hardware version (version 5).</summary>
    public byte? HardwareVersion { get; init; }

    /// <summary>Whether the node keeps working during the update (version 6).</summary>
    public bool? ContinuesToFunction { get; init; }

    /// <summary>Whether the node supports delayed activation (version 7).</summary>
    public bool? SupportsActivation { get; init; }

    /// <summary>Whether the node can resume an interrupted transfer (version 8).</summary>
    public bool? SupportsResuming { get; init; }

    /// <summary>Whether the node accepts fragments without encryption (version 8).</summary>
    public bool? SupportsNonSecureTransfer { get; init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.FirmwareUpdateMetaData;

    /// <inheritdoc/>
    public override byte Command => FirmwareUpdateMetaDataCc.MetaDataReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.UInt16(manufacturerId).UInt16(FirmwareId).UInt16(Checksum)
            .Byte(firmwareUpgradable ? (byte)0xFF : (byte)0)
            .Byte((byte)AdditionalFirmwareIds.Count)
            .UInt16(MaxFragmentSize ?? 0xFF);
        foreach (var id in AdditionalFirmwareIds) writer.UInt16(id);
        writer.Byte(HardwareVersion ?? 0xFF);
        writer.Byte((byte)((ContinuesToFunction == true ? 0b1 : 0) | (SupportsActivation == true ? 0b10 : 0)
            | (SupportsNonSecureTransfer == true ? 0b100 : 0) | (SupportsResuming == true ? 0b1000 : 0)));
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        if (EndpointIndex != 0) yield break;
        yield return new ValueUpdate(FirmwareUpdateMetaDataCc.FirmwareUpgradable, firmwareUpgradable);
        yield return new ValueUpdate(FirmwareUpdateMetaDataCc.AdditionalFirmwareIds, AdditionalFirmwareIds.Select(i => (int)i).ToArray());
        if (ContinuesToFunction is not null) yield return new ValueUpdate(FirmwareUpdateMetaDataCc.ContinuesToFunction, ContinuesToFunction);
        if (SupportsActivation is not null) yield return new ValueUpdate(FirmwareUpdateMetaDataCc.SupportsActivation, SupportsActivation);
        if (SupportsResuming is not null) yield return new ValueUpdate(FirmwareUpdateMetaDataCc.SupportsResuming, SupportsResuming);
        if (SupportsNonSecureTransfer is not null) yield return new ValueUpdate(FirmwareUpdateMetaDataCc.SupportsNonSecureTransfer, SupportsNonSecureTransfer);
    }

    internal static FirmwareUpdateMetaDataReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        var r = frame.Reader();
        var manufacturerId = r.ReadUInt16();
        var firmwareId = r.ReadUInt16();
        var checksum = r.ReadUInt16();
        // Version 1 and 2 have a single firmware which must be upgradable.
        var upgradable = p.Length < 7 || p[6] == 0xFF;
        if (p.Length < 10)
            return new FirmwareUpdateMetaDataReport(manufacturerId, upgradable) { FirmwareId = firmwareId, Checksum = checksum };

        r.ReadByte();
        var count = r.ReadByte();
        var maxFragmentSize = r.ReadUInt16();
        var ids = new ushort[count];
        for (var i = 0; i < count; i++) ids[i] = r.ReadUInt16();
        byte? hardwareVersion = r.TryReadByte();
        bool? continues = null, activation = null, resuming = null, nonSecure = null;
        if (hardwareVersion is not null && r.TryReadByte() is { } caps)
        {
            continues = (caps & 0b1) != 0;
            activation = (caps & 0b10) != 0;
            resuming = (caps & 0b1000) != 0;
            nonSecure = (caps & 0b100) != 0;
        }
        return new FirmwareUpdateMetaDataReport(manufacturerId, upgradable)
        {
            FirmwareId = firmwareId,
            Checksum = checksum,
            MaxFragmentSize = maxFragmentSize,
            AdditionalFirmwareIds = ids,
            HardwareVersion = hardwareVersion,
            ContinuesToFunction = continues,
            SupportsActivation = activation,
            SupportsResuming = resuming,
            SupportsNonSecureTransfer = nonSecure,
        };
    }
}

/// <summary>Asks the node to start a firmware update; the node answers with a <see cref="FirmwareUpdateRequestReport"/>.</summary>
/// <remarks>
/// zwave-js <c>FirmwareUpdateMetaDataCCRequestGet</c>. The version 3+ fields are always written (target 0 and fragment
/// size 32 when not set), as zwave-js does; the hardware version only when set.
/// </remarks>
/// <param name="manufacturerId">Manufacturer ID.</param>
/// <param name="firmwareId">Firmware ID of the target.</param>
/// <param name="checksum">CRC-16 of the whole image.</param>
public sealed class FirmwareUpdateRequestGet(ushort manufacturerId, ushort firmwareId, ushort checksum) : CcGet<FirmwareUpdateRequestReport>
{
    /// <summary>Manufacturer ID.</summary>
    public ushort ManufacturerId => manufacturerId;

    /// <summary>Firmware ID.</summary>
    public ushort FirmwareId => firmwareId;

    /// <summary>CRC-16 of the image.</summary>
    public ushort Checksum => checksum;

    /// <summary>Firmware target (version 3; 0 = Z-Wave chip).</summary>
    public byte? FirmwareTarget { get; init; }

    /// <summary>Fragment size in bytes (version 3).</summary>
    public ushort? FragmentSize { get; init; }

    /// <summary>Delay activation until an Activation Set (version 4).</summary>
    public bool? Activation { get; init; }

    /// <summary>Hardware version (version 5).</summary>
    public byte? HardwareVersion { get; init; }

    /// <summary>Resume an interrupted transfer (version 8).</summary>
    public bool? Resume { get; init; }

    /// <summary>Transfer the fragments without encryption (version 8).</summary>
    public bool? NonSecureTransfer { get; init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.FirmwareUpdateMetaData;

    /// <inheritdoc/>
    public override byte Command => FirmwareUpdateMetaDataCc.RequestGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.UInt16(manufacturerId).UInt16(firmwareId).UInt16(checksum)
            .Byte(FirmwareTarget ?? 0)
            .UInt16(FragmentSize ?? 32)
            .Byte((byte)((Activation == true ? 0b1 : 0) | (NonSecureTransfer == true ? 0b10 : 0) | (Resume == true ? 0b100 : 0)));
        // Not always set, but devices check it.
        if (HardwareVersion is { } hw) writer.Byte(hw);
    }

    internal static FirmwareUpdateRequestGet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var m = r.ReadUInt16();
        var f = r.ReadUInt16();
        var c = r.ReadUInt16();
        if (r.Remaining < 3) return new FirmwareUpdateRequestGet(m, f, c);
        var target = r.ReadByte();
        var size = r.ReadUInt16();
        bool? activation = null, nonSecure = null, resume = null;
        if (r.TryReadByte() is { } flags)
        {
            activation = (flags & 0b1) != 0;
            nonSecure = (flags & 0b10) != 0;
            resume = (flags & 0b100) != 0;
        }
        return new FirmwareUpdateRequestGet(m, f, c)
        {
            FirmwareTarget = target,
            FragmentSize = size,
            Activation = activation,
            NonSecureTransfer = nonSecure,
            Resume = resume,
            HardwareVersion = r.TryReadByte(),
        };
    }
}

/// <summary>Whether the node accepted the update request.</summary>
/// <remarks>zwave-js <c>FirmwareUpdateMetaDataCCRequestReport</c>.</remarks>
/// <param name="status">The answer.</param>
public sealed class FirmwareUpdateRequestReport(FirmwareUpdateRequestStatus status) : CommandClass
{
    /// <summary>The answer.</summary>
    public FirmwareUpdateRequestStatus Status => status;

    /// <summary>Whether the node resumes a previous transfer (version 8).</summary>
    public bool? Resume { get; init; }

    /// <summary>Whether the node accepts unencrypted fragments (version 8).</summary>
    public bool? NonSecureTransfer { get; init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.FirmwareUpdateMetaData;

    /// <inheritdoc/>
    public override byte Command => FirmwareUpdateMetaDataCc.RequestReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)status).Byte((byte)((Resume == true ? 0b100 : 0) | (NonSecureTransfer == true ? 0b10 : 0)));

    internal static FirmwareUpdateRequestReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var status = (FirmwareUpdateRequestStatus)r.ReadByte();
        if (r.TryReadByte() is not { } flags) return new FirmwareUpdateRequestReport(status);
        return new FirmwareUpdateRequestReport(status) { Resume = (flags & 0b100) != 0, NonSecureTransfer = (flags & 0b10) != 0 };
    }
}

/// <summary>The node asks for <paramref name="numReports"/> fragments starting at <paramref name="reportNumber"/> (1-based).</summary>
/// <remarks>zwave-js <c>FirmwareUpdateMetaDataCCGet</c>. Sent by the node; it expects Reports, not a single answer.</remarks>
/// <param name="numReports">How many fragments.</param>
/// <param name="reportNumber">The first fragment (15 bits).</param>
public sealed class FirmwareUpdateFragmentGet(byte numReports, ushort reportNumber) : CommandClass
{
    /// <summary>How many fragments.</summary>
    public byte NumReports => numReports;

    /// <summary>The first fragment (1-based).</summary>
    public ushort ReportNumber => (ushort)(reportNumber & 0x7FFF);

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.FirmwareUpdateMetaData;

    /// <inheritdoc/>
    public override byte Command => FirmwareUpdateMetaDataCc.Get;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(numReports).UInt16(ReportNumber);

    internal static FirmwareUpdateFragmentGet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new FirmwareUpdateFragmentGet(r.ReadByte(), (ushort)(r.ReadUInt16() & 0x7FFF));
    }
}

/// <summary>One firmware fragment.</summary>
/// <remarks>
/// zwave-js <c>FirmwareUpdateMetaDataCCReport</c>. From version 2 a CRC-16 over the CC header, the report number and
/// the data follows the data (version 1 nodes would treat it as firmware data). Parsing assumes version 2+, as zwave-js
/// does (only mock nodes parse this); <see cref="IsChecksumValid"/> checks the received CRC.
/// </remarks>
/// <param name="reportNumber">Fragment number (1-based, 15 bits).</param>
/// <param name="isLast">Whether this is the last fragment.</param>
/// <param name="firmwareData">The fragment.</param>
public sealed class FirmwareUpdateFragmentReport(ushort reportNumber, bool isLast, ReadOnlyMemory<byte> firmwareData) : CommandClass
{
    /// <summary>Fragment number (1-based).</summary>
    public ushort ReportNumber => (ushort)(reportNumber & 0x7FFF);

    /// <summary>Whether this is the last fragment.</summary>
    public bool IsLast => isLast;

    /// <summary>The fragment.</summary>
    public ReadOnlyMemory<byte> FirmwareData => firmwareData;

    /// <summary>The received CRC-16 (parsed reports only).</summary>
    public ushort? Checksum { get; private init; }

    /// <summary>Whether the received CRC-16 matches the data (parsed reports only; null when sent by us).</summary>
    public bool? IsChecksumValid { get; private init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.FirmwareUpdateMetaData;

    /// <inheritdoc/>
    public override byte Command => FirmwareUpdateMetaDataCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var header = (ushort)(ReportNumber | (isLast ? 0x8000 : 0));
        writer.UInt16(header).Bytes(firmwareData.Span);
        // zwave-js getEffectiveCCVersion: the supported version, or the implemented one when unknown.
        var version = context.GetSupportedVersion(NodeId, EndpointIndex, Cc);
        if (version == 0) version = FirmwareUpdateMetaDataCc.Definition.ImplementedVersion;
        if (version >= 2) writer.UInt16(ComputeChecksum(header, firmwareData.Span));
    }

    /// <summary>The CRC-16 of a fragment: over the CC ID, command, report header and data.</summary>
    public static ushort ComputeChecksum(ushort header, ReadOnlySpan<byte> data)
    {
        var crc = Crc16.Compute([(byte)CommandClasses.FirmwareUpdateMetaData, FirmwareUpdateMetaDataCc.Report]);
        crc = Crc16.Compute([(byte)(header >> 8), (byte)header], crc);
        return Crc16.Compute(data, crc);
    }

    internal static FirmwareUpdateFragmentReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 4) throw new PayloadTooShortException(4, p.Length);
        var header = (ushort)((p[0] << 8) | p[1]);
        var data = frame.Payload[2..^2];
        var checksum = (ushort)((p[^2] << 8) | p[^1]);
        return new FirmwareUpdateFragmentReport((ushort)(header & 0x7FFF), (header & 0x8000) != 0, data.ToArray())
        {
            Checksum = checksum,
            IsChecksumValid = checksum == ComputeChecksum(header, data.Span),
        };
    }
}

/// <summary>The result of the update.</summary>
/// <remarks>zwave-js <c>FirmwareUpdateMetaDataCCStatusReport</c>.</remarks>
/// <param name="status">The result.</param>
/// <param name="waitTime">Seconds until the node can be talked to again (version 3).</param>
public sealed class FirmwareUpdateStatusReport(FirmwareUpdateStatus status, ushort? waitTime = null) : CommandClass
{
    /// <summary>The result.</summary>
    public FirmwareUpdateStatus Status => status;

    /// <summary>Seconds until the node can be talked to again.</summary>
    public ushort? WaitTime => waitTime;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.FirmwareUpdateMetaData;

    /// <inheritdoc/>
    public override byte Command => FirmwareUpdateMetaDataCc.StatusReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)status).UInt16(waitTime ?? 0);

    internal static FirmwareUpdateStatusReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var status = (FirmwareUpdateStatus)r.ReadByte();
        return new FirmwareUpdateStatusReport(status, r.Remaining >= 2 ? r.ReadUInt16() : null);
    }
}

/// <summary>Activates a transferred image (version 4).</summary>
/// <remarks>zwave-js <c>FirmwareUpdateMetaDataCCActivationSet</c>.</remarks>
/// <param name="manufacturerId">Manufacturer ID.</param>
/// <param name="firmwareId">Firmware ID.</param>
/// <param name="checksum">CRC-16 of the image.</param>
/// <param name="firmwareTarget">Firmware target.</param>
public sealed class FirmwareUpdateActivationSet(ushort manufacturerId, ushort firmwareId, ushort checksum, byte firmwareTarget)
    : CcGet<FirmwareUpdateActivationReport>
{
    /// <summary>Manufacturer ID.</summary>
    public ushort ManufacturerId => manufacturerId;

    /// <summary>Firmware ID.</summary>
    public ushort FirmwareId => firmwareId;

    /// <summary>CRC-16 of the image.</summary>
    public ushort Checksum => checksum;

    /// <summary>Firmware target.</summary>
    public byte FirmwareTarget => firmwareTarget;

    /// <summary>Hardware version (version 5).</summary>
    public byte? HardwareVersion { get; init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.FirmwareUpdateMetaData;

    /// <inheritdoc/>
    public override byte Command => FirmwareUpdateMetaDataCc.ActivationSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.UInt16(manufacturerId).UInt16(firmwareId).UInt16(checksum).Byte(firmwareTarget);
        if (HardwareVersion is { } hw) writer.Byte(hw);
    }

    internal static FirmwareUpdateActivationSet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new FirmwareUpdateActivationSet(r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16(), r.ReadByte()) { HardwareVersion = r.TryReadByte() };
    }
}

/// <summary>Result of an activation (version 4).</summary>
/// <remarks>zwave-js <c>FirmwareUpdateMetaDataCCActivationReport</c>.</remarks>
/// <param name="manufacturerId">Manufacturer ID.</param>
/// <param name="firmwareId">Firmware ID.</param>
/// <param name="checksum">CRC-16 of the image.</param>
/// <param name="firmwareTarget">Firmware target.</param>
/// <param name="activationStatus">The result.</param>
public sealed class FirmwareUpdateActivationReport(ushort manufacturerId, ushort firmwareId, ushort checksum, byte firmwareTarget,
    FirmwareUpdateActivationStatus activationStatus) : CommandClass
{
    /// <summary>Manufacturer ID.</summary>
    public ushort ManufacturerId => manufacturerId;

    /// <summary>Firmware ID.</summary>
    public ushort FirmwareId => firmwareId;

    /// <summary>CRC-16 of the image.</summary>
    public ushort Checksum => checksum;

    /// <summary>Firmware target.</summary>
    public byte FirmwareTarget => firmwareTarget;

    /// <summary>The result.</summary>
    public FirmwareUpdateActivationStatus ActivationStatus => activationStatus;

    /// <summary>Hardware version (version 5).</summary>
    public byte? HardwareVersion { get; init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.FirmwareUpdateMetaData;

    /// <inheritdoc/>
    public override byte Command => FirmwareUpdateMetaDataCc.ActivationReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.UInt16(manufacturerId).UInt16(firmwareId).UInt16(checksum).Byte(firmwareTarget).Byte((byte)activationStatus);
        if (HardwareVersion is { } hw) writer.Byte(hw);
    }

    internal static FirmwareUpdateActivationReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new FirmwareUpdateActivationReport(r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16(), r.ReadByte(), (FirmwareUpdateActivationStatus)r.ReadByte())
        {
            HardwareVersion = r.TryReadByte(),
        };
    }
}

/// <summary>Asks a node to prepare a firmware download (version 5).</summary>
/// <remarks>zwave-js <c>FirmwareUpdateMetaDataCCPrepareGet</c>.</remarks>
/// <param name="manufacturerId">Manufacturer ID.</param>
/// <param name="firmwareId">Firmware ID.</param>
/// <param name="firmwareTarget">Firmware target.</param>
/// <param name="fragmentSize">Fragment size.</param>
/// <param name="hardwareVersion">Hardware version.</param>
public sealed class FirmwareUpdatePrepareGet(ushort manufacturerId, ushort firmwareId, byte firmwareTarget, ushort fragmentSize, byte hardwareVersion)
    : CcGet<FirmwareUpdatePrepareReport>
{
    /// <summary>Manufacturer ID.</summary>
    public ushort ManufacturerId => manufacturerId;

    /// <summary>Firmware ID.</summary>
    public ushort FirmwareId => firmwareId;

    /// <summary>Firmware target.</summary>
    public byte FirmwareTarget => firmwareTarget;

    /// <summary>Fragment size.</summary>
    public ushort FragmentSize => fragmentSize;

    /// <summary>Hardware version.</summary>
    public byte HardwareVersion => hardwareVersion;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.FirmwareUpdateMetaData;

    /// <inheritdoc/>
    public override byte Command => FirmwareUpdateMetaDataCc.PrepareGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.UInt16(manufacturerId).UInt16(firmwareId).Byte(firmwareTarget).UInt16(fragmentSize).Byte(hardwareVersion);

    internal static FirmwareUpdatePrepareGet Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new FirmwareUpdatePrepareGet(r.ReadUInt16(), r.ReadUInt16(), r.ReadByte(), r.ReadUInt16(), r.ReadByte());
    }
}

/// <summary>Answer to a <see cref="FirmwareUpdatePrepareGet"/> (version 5).</summary>
/// <remarks>zwave-js <c>FirmwareUpdateMetaDataCCPrepareReport</c>.</remarks>
/// <param name="status">The answer.</param>
/// <param name="checksum">CRC-16 of the image to download.</param>
public sealed class FirmwareUpdatePrepareReport(FirmwareDownloadStatus status, ushort checksum) : CommandClass
{
    /// <summary>The answer.</summary>
    public FirmwareDownloadStatus Status => status;

    /// <summary>CRC-16 of the image.</summary>
    public ushort Checksum => checksum;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.FirmwareUpdateMetaData;

    /// <inheritdoc/>
    public override byte Command => FirmwareUpdateMetaDataCc.PrepareReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)status).UInt16(checksum);

    internal static FirmwareUpdatePrepareReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        return new FirmwareUpdatePrepareReport((FirmwareDownloadStatus)r.ReadByte(), r.ReadUInt16());
    }
}
