using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Core;

/// <summary>Version field of a Z-Wave QR code.</summary>
/// <remarks>Ported from zwave-js <c>QRCodeVersion</c> (<c>core/src/qr/definitions.ts</c>).</remarks>
public enum QrCodeVersion : byte
{
    /// <summary>S2 only: the DSK for a classic S2 inclusion.</summary>
    S2 = 0,
    /// <summary>SmartStart: the node can be added to the provisioning list.</summary>
    SmartStart = 1,
}

/// <summary>TLV block types of a QR code / provisioning entry.</summary>
/// <remarks>Ported from zwave-js <c>ProvisioningInformationType</c>. Types from 0x32 on never appear in QR codes.</remarks>
public enum ProvisioningInformationType : byte
{
    /// <summary>Device classes and installer icon.</summary>
    ProductType = 0x00,
    /// <summary>Manufacturer, product type, product ID and application version.</summary>
    ProductId = 0x01,
    /// <summary>Longest interval between SmartStart inclusion requests.</summary>
    MaxInclusionRequestInterval = 0x02,
    /// <summary>A UUID.</summary>
    Uuid16 = 0x03,
    /// <summary>Supported protocols (Z-Wave, Long Range).</summary>
    SupportedProtocols = 0x04,
    /// <summary>Name (provisioning list only).</summary>
    Name = 0x32,
    /// <summary>Location (provisioning list only).</summary>
    Location = 0x33,
    /// <summary>SmartStart inclusion setting (provisioning list only).</summary>
    SmartStartInclusionSetting = 0x34,
    /// <summary>Advanced joining (provisioning list only).</summary>
    AdvancedJoining = 0x35,
    /// <summary>Bootstrapping mode (provisioning list only).</summary>
    BootstrappingMode = 0x36,
    /// <summary>Network status (provisioning list only).</summary>
    NetworkStatus = 0x37,
}

/// <summary>What a Z-Wave S2/SmartStart QR code says about a device: the start of a provisioning entry.</summary>
/// <remarks>Ported from zwave-js <c>QRProvisioningInformation</c>. zwave-js also copies the requested classes into a
/// <c>securityClasses</c> (granted) field; granting is the provisioning list's job, so it is left out here.</remarks>
public sealed record QrProvisioningInformation
{
    /// <summary>S2 or SmartStart.</summary>
    public required QrCodeVersion Version { get; init; }
    /// <summary>The security classes the device requests, lowest first.</summary>
    public required IReadOnlyList<SecurityClass> RequestedSecurityClasses { get; init; }
    /// <summary>The DSK as a string (<c>aaaaa-bbbbb-…</c>).</summary>
    public required string Dsk { get; init; }
    /// <summary>The DSK bytes.</summary>
    public required ReadOnlyMemory<byte> DskBytes { get; init; }
    /// <summary>Generic device class.</summary>
    public required byte GenericDeviceClass { get; init; }
    /// <summary>Specific device class.</summary>
    public required byte SpecificDeviceClass { get; init; }
    /// <summary>Z-Wave Plus installer icon type.</summary>
    public required ushort InstallerIconType { get; init; }
    /// <summary>Manufacturer ID.</summary>
    public required ushort ManufacturerId { get; init; }
    /// <summary>Product type.</summary>
    public required ushort ProductType { get; init; }
    /// <summary>Product ID.</summary>
    public required ushort ProductId { get; init; }
    /// <summary>Application version, <c>major.minor</c>.</summary>
    public required string ApplicationVersion { get; init; }
    /// <summary>Longest interval between SmartStart inclusion requests, in seconds (a multiple of 128), when given.</summary>
    public int? MaxInclusionRequestInterval { get; init; }
    /// <summary>The UUID as 32 lowercase hex digits, when given in presentation format 0.</summary>
    public string? Uuid { get; init; }
    /// <summary>The protocols the device supports, when given.</summary>
    public IReadOnlyList<ZWaveProtocol>? SupportedProtocols { get; init; }
    /// <summary>Non-critical TLV blocks that were not understood, keyed by type, with their raw digits.</summary>
    public IReadOnlyDictionary<int, string> UnknownBlocks { get; init; } = new Dictionary<int, string>();
}

/// <summary>Parses the strings scanned from Z-Wave S2 and SmartStart QR codes.</summary>
/// <remarks>Ported from zwave-js <c>core/src/qr/parse.ts</c> and <c>utils.ts</c> (<c>parseQRCodeString</c>).</remarks>
public static partial class QrCode
{
    /// <summary>Shortest possible code: "90", version (2), checksum (5), keys (3) and the DSK (40 digits).</summary>
    public const int MinLength = 52;

    /// <summary>
    /// Parses a scanned QR code string. Whitespace anywhere is ignored. When the whole string is not a valid code, the
    /// parser looks for one inside it (garbage before or after, several candidates). Invalid characters after the DSK
    /// are tolerated when the checksum matches the raw input (labels that print the application version as a float);
    /// parsing stops at the first one. Fails with <see cref="ZWaveErrors.QrCodeInvalid"/>.
    /// </summary>
    /// <param name="qr">The scanned text.</param>
    public static Result<QrProvisioningInformation> Parse(string? qr)
    {
        if (qr is null) return Invalid("no input");
        var normalized = WhitespaceRegex().Replace(qr, "");
        try
        {
            return ParseInternal(normalized, parseSubsets: false);
        }
        catch (QrCodeException)
        {
            // Fall back to searching for a valid code within the string.
        }

        var regex = CandidateRegex();
        var position = 0;
        while (position <= normalized.Length)
        {
            var match = regex.Match(normalized, position);
            if (!match.Success) break;
            try
            {
                return ParseInternal(match.Value, parseSubsets: true);
            }
            catch (QrCodeException)
            {
                // A valid code may start inside this candidate, after its "90".
                position = match.Index + 2;
            }
        }
        return Invalid("no valid QR code found");
    }

    private static Error Invalid(string reason) => Error.Validation(ZWaveErrors.QrCodeInvalid, $"Invalid QR code: {reason}");

    private static QrProvisioningInformation ParseInternal(string qr, bool parseSubsets)
    {
        if (!qr.StartsWith("90", StringComparison.Ordinal)) Fail("must start with 90");
        if (qr.Length < MinLength) Fail("too short");

        var firstInvalid = -1;
        for (var i = 0; i < qr.Length; i++)
        {
            if (qr[i] is < '0' or > '9')
            {
                firstInvalid = i;
                break;
            }
        }
        if (firstInvalid != -1 && (parseSubsets || firstInvalid < MinLength)) Fail("contains invalid characters");

        var version = ReadLevel(qr, 2);
        if (version > (int)QrCodeVersion.SmartStart) Fail("invalid version");

        var expectedChecksum = ReadUInt16(qr, 4);
        // Without subsets the checksum covers the entire (raw) input.
        if (!parseSubsets && ComputeChecksum(qr, qr.Length) != expectedChecksum) Fail("invalid checksum");

        var isTruncated = firstInvalid != -1;
        if (isTruncated) qr = qr[..firstInvalid];

        var keys = (byte)ReadUInt8(qr, 9);
        List<SecurityClass> requested = [];
        foreach (var bit in BitMask.Parse([keys], (int)SecurityClass.S2Unauthenticated))
        {
            var cls = (SecurityClass)bit;
            if (cls is not (SecurityClass.S2Unauthenticated or SecurityClass.S2Authenticated or SecurityClass.S2AccessControl or SecurityClass.S0Legacy))
                Fail("invalid security class requested");
            requested.Add(cls);
        }

        var offset = 12;
        var dsk = new byte[Security.Dsk.Length];
        for (var block = 0; block < 8; block++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(dsk.AsSpan(block * 2), (ushort)ReadUInt16(qr, offset));
            offset += 5;
        }

        var builder = new Builder { Version = (QrCodeVersion)version, Requested = requested, Dsk = dsk };

        // Parse TLV blocks until the checksum matches (the end of the code when parsing subsets).
        while (offset + 4 <= qr.Length)
        {
            var tlvLength = int.Parse(qr.AsSpan(offset + 2, 2), NumberStyles.None, CultureInfo.InvariantCulture);
            if (offset + 4 + tlvLength > qr.Length) break;
            offset += ParseTlv(qr[offset..], builder);
            if (parseSubsets && builder.HasProductId && builder.HasProductType && ComputeChecksum(qr, offset) == expectedChecksum)
                return builder.Build();
        }

        if (isTruncated && offset < qr.Length)
        {
            ParseTruncatedProductId(qr[offset..], builder);
        }

        if (!builder.HasProductId || !builder.HasProductType) Fail("missing required fields");

        // For truncated codes the checksum was already checked against the raw input.
        if (!isTruncated && ComputeChecksum(qr, offset) != expectedChecksum) Fail("invalid checksum");

        return builder.Build();
    }

    private static int ComputeChecksum(string qr, int endOffset)
    {
        Span<byte> hash = stackalloc byte[SHA1.HashSizeInBytes];
#pragma warning disable CA5350 // The QR code format defines its checksum as SHA-1; this is not a security use.
        SHA1.HashData(Encoding.ASCII.GetBytes(qr[9..endOffset]), hash);
#pragma warning restore CA5350
        return BinaryPrimitives.ReadUInt16BigEndian(hash);
    }

    /// <summary>Parses one TLV block at the start of <paramref name="qr"/>; returns the characters it took.</summary>
    private static int ParseTlv(string qr, Builder builder)
    {
        if (qr.Length < 4) Fail("incomplete TLV block");
        var typeCritical = ReadLevel(qr, 0);
        var type = typeCritical >> 1;
        var critical = (typeCritical & 1) != 0;
        var length = ReadLevel(qr, 2);
        if (qr.Length - 4 < length) Fail("incomplete TLV block");
        var data = qr.Substring(4, length);

        // A critical block that is not understood fails the code. A malformed non-critical block is kept raw, except
        // ProductType and ProductId, which are mandatory and must be valid.
        bool parsed;
        try
        {
            parsed = ParseTlvData(type, data, builder);
        }
        catch (QrCodeException) when (!critical && type != (int)ProvisioningInformationType.ProductType
            && type != (int)ProvisioningInformationType.ProductId)
        {
            parsed = false;
        }
        if (!parsed)
        {
            if (critical) Fail("Unsupported critical TLV block");
            builder.Unknown[type] = data;
        }
        return 4 + length;
    }

    private static bool ParseTlvData(int type, string data, Builder builder)
    {
        switch ((ProvisioningInformationType)type)
        {
            case ProvisioningInformationType.ProductType:
            {
                var deviceClasses = ReadUInt16(data, 0);
                var icon = ReadUInt16(data, 5);
                builder.GenericDeviceClass = (byte)(deviceClasses >> 8);
                builder.SpecificDeviceClass = (byte)deviceClasses;
                builder.InstallerIconType = (ushort)icon;
                builder.HasProductType = true;
                return true;
            }
            case ProvisioningInformationType.ProductId:
            {
                var manufacturerId = ReadUInt16(data, 0);
                var productType = ReadUInt16(data, 5);
                var productId = ReadUInt16(data, 10);
                var appVersion = ReadUInt16(data, 15);
                builder.ManufacturerId = (ushort)manufacturerId;
                builder.ProductType = (ushort)productType;
                builder.ProductId = (ushort)productId;
                builder.ApplicationVersion = string.Create(CultureInfo.InvariantCulture, $"{appVersion >> 8}.{appVersion & 0xFF}");
                builder.HasProductId = true;
                return true;
            }
            case ProvisioningInformationType.MaxInclusionRequestInterval:
                builder.MaxInclusionRequestInterval = 128 * ReadLevel(data, 0);
                return true;
            case ProvisioningInformationType.Uuid16:
            {
                // Only presentation format 0 is supported.
                if (ReadLevel(data, 0) != 0) return false;
                var uuid = new byte[16];
                for (var chunk = 0; chunk < 8; chunk++)
                    BinaryPrimitives.WriteUInt16BigEndian(uuid.AsSpan(chunk * 2), (ushort)ReadUInt16(data, 2 + chunk * 5));
                builder.Uuid = Convert.ToHexStringLower(uuid);
                return true;
            }
            case ProvisioningInformationType.SupportedProtocols:
            {
                var mask = data.Length switch
                {
                    2 => ReadLevel(data, 0),
                    3 => ReadUInt8(data, 0),
                    5 => ReadUInt16(data, 0),
                    _ => 0,
                };
                // zwave-js puts the value into a single byte.
                builder.SupportedProtocols = [.. BitMask.Parse([(byte)mask], (int)ZWaveProtocol.ZWave).Select(p => (ZWaveProtocol)p)];
                return true;
            }
            default:
                return false;
        }
    }

    /// <summary>
    /// Parses a ProductId block cut off at an invalid character. Only the application version may be incomplete; its
    /// remaining digits are used as they are, even though the value is then not what the label generator intended.
    /// </summary>
    private static void ParseTruncatedProductId(string tlv, Builder builder)
    {
        if (tlv.Length < 4 || ReadLevel(tlv, 0) >> 1 != (int)ProvisioningInformationType.ProductId) Fail("incomplete TLV block");
        if (ReadLevel(tlv, 2) != 20) Fail("invalid TLV length");
        var data = tlv[4..];
        // Manufacturer ID, product type and product ID take 15 digits, then at least one digit of the version.
        if (data.Length <= 15) Fail("incomplete TLV block");
        ParseTlvData((int)ProvisioningInformationType.ProductId, data[..15] + data[15..].PadLeft(5, '0'), builder);
    }

    private static int ReadNumber(string qr, int offset, int length)
    {
        if (offset < 0 || offset + length > qr.Length) Fail("invalid data");
        var value = 0;
        for (var i = offset; i < offset + length; i++)
        {
            var c = qr[i];
            if (c is < '0' or > '9') Fail("invalid data");
            value = value * 10 + (c - '0');
        }
        return value;
    }

    /// <summary>A number of two digits (0–99).</summary>
    private static int ReadLevel(string qr, int offset) => ReadNumber(qr, offset, 2);

    /// <summary>A byte written as three digits.</summary>
    private static int ReadUInt8(string qr, int offset)
    {
        var ret = ReadNumber(qr, offset, 3);
        if (ret > 0xFF) Fail("invalid data");
        return ret;
    }

    /// <summary>A 16-bit value written as five digits.</summary>
    private static int ReadUInt16(string qr, int offset)
    {
        var ret = ReadNumber(qr, offset, 5);
        if (ret > 0xFFFF) Fail("invalid data");
        return ret;
    }

    [DoesNotReturn]
    private static void Fail(string reason) => throw new QrCodeException(reason);

    [GeneratedRegex(@"\s")]
    private static partial Regex WhitespaceRegex();

    // "90" followed by at least MinLength - 2 digits.
    [GeneratedRegex("90[0-9]{50,}")]
    private static partial Regex CandidateRegex();

    /// <summary>Internal control flow of the parser; <see cref="Parse"/> turns it into a result.</summary>
    private sealed class QrCodeException(string reason) : Exception(reason);

    private sealed class Builder
    {
        public QrCodeVersion Version;
        public List<SecurityClass> Requested = [];
        public byte[] Dsk = [];
        public bool HasProductType;
        public bool HasProductId;
        public byte GenericDeviceClass;
        public byte SpecificDeviceClass;
        public ushort InstallerIconType;
        public ushort ManufacturerId;
        public ushort ProductType;
        public ushort ProductId;
        public string ApplicationVersion = "";
        public int? MaxInclusionRequestInterval;
        public string? Uuid;
        public List<ZWaveProtocol>? SupportedProtocols;
        public Dictionary<int, string> Unknown = [];

        public QrProvisioningInformation Build() => new()
        {
            Version = Version,
            RequestedSecurityClasses = Requested,
            Dsk = Security.Dsk.Format(Dsk),
            DskBytes = Dsk,
            GenericDeviceClass = GenericDeviceClass,
            SpecificDeviceClass = SpecificDeviceClass,
            InstallerIconType = InstallerIconType,
            ManufacturerId = ManufacturerId,
            ProductType = ProductType,
            ProductId = ProductId,
            ApplicationVersion = ApplicationVersion,
            MaxInclusionRequestInterval = MaxInclusionRequestInterval,
            Uuid = Uuid,
            SupportedProtocols = SupportedProtocols,
            UnknownBlocks = Unknown,
        };
    }
}
