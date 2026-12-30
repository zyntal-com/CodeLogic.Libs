using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Catalog.Aeotec;

/// <summary>Aeotec's updater: a Windows executable (.exe or .ex_) with the firmware image at the end.</summary>
/// <remarks>Ported from zwave-js <c>core/src/util/firmware.ts</c> (<c>extractFirmwareAeotec</c>).</remarks>
public sealed partial class AeotecFirmwareFormat : IFirmwareFileFormat
{
    private static ReadOnlySpan<byte> Marker => "Zensys.ZWave"u8;
    private static ReadOnlySpan<byte> CrcMarker => "ImageCalcCrc16"u8;

    [GeneratedRegex(@"^[a-zA-Z0-9_ -]+$", RegexOptions.CultureInvariant)]
    private static partial Regex ImageName();

    [GeneratedRegex(@"__TargetMcu(\d)__", RegexOptions.CultureInvariant)]
    private static partial Regex McuTarget();

    /// <summary>Makes CL.DeviceProtocols read these files. <c>UseCatalog()</c> does it too.</summary>
    public static void Register() => FirmwareFile.Register(new AeotecFirmwareFormat());

    /// <inheritdoc/>
    public string Name => "Aeotec";

    /// <inheritdoc/>
    public IReadOnlyList<string> Extensions { get; } = [".exe", ".ex_"];

    /// <inheritdoc/>
    public bool Matches(string fileName, ReadOnlyMemory<byte> rawData) =>
        Extensions.Any(e => fileName.EndsWith(e, StringComparison.OrdinalIgnoreCase)) && rawData.Span.IndexOf(Marker) >= 0;

    /// <inheritdoc/>
    public Result<FirmwareImage> Extract(string fileName, ReadOnlyMemory<byte> rawData)
    {
        var buffer = rawData.Span;
        if (buffer.Length < 2 || BinaryPrimitives.ReadUInt16BigEndian(buffer) != 0x4D5A)
            return Invalid("This does not appear to be a valid Aeotec updater (not an executable)!");
        if (buffer.Length < 256 + 10) return Invalid("This does not appear to be a valid Aeotec updater (invalid firmware length)!");

        // The image and its name are at the end of the executable.
        long start = BinaryPrimitives.ReadUInt32BigEndian(buffer[^8..]);
        long length = BinaryPrimitives.ReadUInt32BigEndian(buffer[^4..]);
        var controlBytes = 8;
        // Some executables also carry a CRC-16 ("ImageCalcCrc16").
        if (buffer.IndexOf(CrcMarker) >= 0) controlBytes += 2;
        if (start + length == buffer.Length - 256 - controlBytes)
        {
            // aligned
        }
        else if (start + length == buffer.Length - 256 - 8)
        {
            controlBytes = 8;
        }
        else
        {
            return Invalid("This does not appear to be a valid Aeotec updater (invalid firmware length)!");
        }

        var data = buffer.Slice((int)start, (int)length);
        var nameBytes = buffer.Slice(buffer.Length - 256 - controlBytes, 256);
        if (controlBytes == 10)
        {
            var checksum = BinaryPrimitives.ReadUInt16BigEndian(buffer[^10..]);
            var actual = Crc16.Compute(nameBytes, Crc16.Compute(data, 0xFE95));
            if (checksum != actual) return Invalid("This does not appear to be a valid Aeotec updater (invalid checksum)!");
        }

        // Some updaters store the target in the first byte of the name (a non-printable character).
        byte? target = nameBytes[0] < 0x20 ? nameBytes[0] : null;
        var nameOffset = target is null ? 0 : 1;
        var nameEnd = nameBytes[nameOffset..].IndexOf((byte)0);
        var name = Encoding.UTF8.GetString(nameEnd < 0 ? nameBytes[nameOffset..] : nameBytes.Slice(nameOffset, nameEnd));
        if (!ImageName().IsMatch(name)) return Invalid("This does not appear to be a valid Aeotec updater (invalid firmware name)!");

        // The name says which chip is targeted.
        if (name.Contains("__TargetZWave__", StringComparison.Ordinal)) target = 0;
        else if (McuTarget().Match(name) is { Success: true } m) target = byte.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return new FirmwareImage(data.ToArray(), target);
    }

    private static Error Invalid(string message) => Error.Validation(ZWaveErrors.FirmwareFileInvalid, message);
}
