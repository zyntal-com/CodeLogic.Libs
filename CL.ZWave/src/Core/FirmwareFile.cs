using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using CodeLogic.Core.Results;

namespace CL.ZWave.Core;

/// <summary>Firmware file formats that <see cref="FirmwareFile"/> recognizes.</summary>
/// <remarks>zwave-js <c>FirmwareFileFormat</c> (core/src/util/_Types.ts).</remarks>
public enum FirmwareFileFormat
{
    /// <summary>A Windows executable (.exe or .ex_) with Aeotec's updater, the image appended at the end.</summary>
    Aeotec,
    /// <summary>.otz: by convention Intel HEX, sometimes raw binary.</summary>
    Otz,
    /// <summary>.ota: by convention Intel HEX, sometimes raw binary.</summary>
    Ota,
    /// <summary>.hex: Intel HEX.</summary>
    Hex,
    /// <summary>.hec: encrypted Intel HEX (recognized, but not supported).</summary>
    Hec,
    /// <summary>.gbl: a Gecko bootloader image (raw binary).</summary>
    Gecko,
    /// <summary>.bin: raw binary.</summary>
    Bin,
}

/// <summary>A firmware image to send to a node.</summary>
/// <remarks>zwave-js <c>Firmware</c> (core/src/util/_Types.ts).</remarks>
/// <param name="Data">The image.</param>
/// <param name="FirmwareTarget">The target (0 = Z-Wave chip); null when the file does not say, which updates target 0.</param>
/// <param name="FirmwareId">The firmware ID to send; null uses the node's current ID of that target.</param>
public sealed record FirmwareImage(ReadOnlyMemory<byte> Data, byte? FirmwareTarget = null, ushort? FirmwareId = null);

/// <summary>Reads firmware update files: format detection, ZIP archives and image extraction.</summary>
/// <remarks>
/// Ported from zwave-js <c>core/src/util/firmware.ts</c> (<c>guessFirmwareFileFormat</c>, <c>tryUnzipFirmwareFile</c>,
/// <c>extractFirmware</c>) with an Intel HEX reader that follows <c>nrf-intel-hex</c>. The encrypted <c>.hec</c> format
/// is recognized but rejected: decrypting it needs a vendor key, which is out of scope here.
/// </remarks>
public static partial class FirmwareFile
{
    /// <summary>The largest image accepted (10 MiB), as in zwave-js.</summary>
    public const int MaxFirmwareSize = 10 * 1024 * 1024;

    private const uint GeckoMagic = 0xEB17A603;
    private static ReadOnlySpan<byte> AeotecMarker => "Zensys.ZWave"u8;
    private static ReadOnlySpan<byte> HecMarker => "HSENC2"u8;
    private static ReadOnlySpan<byte> AeotecCrcMarker => "ImageCalcCrc16"u8;

    [GeneratedRegex(@"\.(hex|exe|ex_|ota|otz|hec|gbl|bin)$", RegexOptions.CultureInvariant)]
    private static partial Regex FirmwareExtension();

    [GeneratedRegex(@"^[a-zA-Z0-9_ -]+$", RegexOptions.CultureInvariant)]
    private static partial Regex AeotecName();

    [GeneratedRegex(@"__TargetMcu(\d)__", RegexOptions.CultureInvariant)]
    private static partial Regex AeotecMcuTarget();

    /// <summary>Guesses the format from the file name and contents (zwave-js <c>guessFirmwareFileFormat</c>).</summary>
    public static Result<FirmwareFileFormat> GuessFormat(string fileName, ReadOnlySpan<byte> rawData)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var name = fileName.ToLowerInvariant();
        if (name.EndsWith(".bin", StringComparison.Ordinal)) return FirmwareFileFormat.Bin;
        if ((name.EndsWith(".exe", StringComparison.Ordinal) || name.EndsWith(".ex_", StringComparison.Ordinal)) && rawData.IndexOf(AeotecMarker) >= 0)
            return FirmwareFileFormat.Aeotec;
        if (name.EndsWith(".hex", StringComparison.Ordinal)) return FirmwareFileFormat.Hex;
        if (name.EndsWith(".ota", StringComparison.Ordinal)) return FirmwareFileFormat.Ota;
        if (name.EndsWith(".otz", StringComparison.Ordinal)) return FirmwareFileFormat.Otz;
        if (name.EndsWith(".gbl", StringComparison.Ordinal) && rawData.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(rawData) == GeckoMagic)
            return FirmwareFileFormat.Gecko;
        if (name.EndsWith(".hec", StringComparison.Ordinal) && rawData.StartsWith(HecMarker)) return FirmwareFileFormat.Hec;
        return Invalid("Could not detect firmware format");
    }

    /// <summary>
    /// Extracts the single firmware file from a ZIP archive (zwave-js <c>tryUnzipFirmwareFile</c>). Returns null when the
    /// data is not a ZIP archive, holds no or more than one firmware file, or the file's format is not recognized.
    /// </summary>
    public static (string FileName, FirmwareFileFormat Format, byte[] RawData)? TryUnzip(byte[] zipData)
    {
        ArgumentNullException.ThrowIfNull(zipData);
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zipData, writable: false), ZipArchiveMode.Read);
            // Only the first match is inflated; the result is only usable when exactly one file matches.
            var matches = archive.Entries.Where(e => FirmwareExtension().IsMatch(e.Name) && e.Length <= MaxFirmwareSize).Take(2).ToList();
            if (matches.Count != 1) return null;
            var entry = matches[0];
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxFirmwareSize) return null;
            }
            var data = buffer.ToArray();
            var format = GuessFormat(entry.FullName, data);
            return format.IsSuccess ? (entry.FullName, format.Value, data) : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
        {
            // Callers pass raw firmware files here too and fall back to GuessFormat.
            return null;
        }
    }

    /// <summary>
    /// Reads a firmware file: unpacks a ZIP archive with one firmware file, otherwise guesses the format from
    /// <paramref name="fileName"/>, then extracts the image.
    /// </summary>
    public static Result<FirmwareImage> Load(string fileName, byte[] rawData)
    {
        ArgumentNullException.ThrowIfNull(rawData);
        if (TryUnzip(rawData) is { } unzipped) return Extract(unzipped.RawData, unzipped.Format);
        var format = GuessFormat(fileName, rawData);
        if (format.IsFailure) return format.Error!;
        return Extract(rawData, format.Value);
    }

    /// <summary>Extracts the image from a file of a known format (zwave-js <c>extractFirmware</c>).</summary>
    public static Result<FirmwareImage> Extract(ReadOnlySpan<byte> rawData, FirmwareFileFormat format)
    {
        switch (format)
        {
            case FirmwareFileFormat.Aeotec:
                return ExtractAeotec(rawData);
            case FirmwareFileFormat.Otz or FirmwareFileFormat.Ota:
                // By convention Intel HEX, but some manufacturers use these for binary data: try HEX, else raw.
                if (!rawData.ContainsAnyInRange((byte)128, (byte)255))
                {
                    var hex = ParseHex(rawData);
                    if (hex.Image is not null) return hex.Image;
                    if (!hex.Malformed) return Invalid(hex.Message!);
                }
                return new FirmwareImage(rawData.ToArray());
            case FirmwareFileFormat.Hex:
            {
                var hex = ParseHex(rawData);
                return hex.Image is not null ? hex.Image : Invalid(hex.Message!);
            }
            case FirmwareFileFormat.Hec:
                return Invalid("Encrypted .hec firmware files are not supported.");
            case FirmwareFileFormat.Gecko or FirmwareFileFormat.Bin:
                // No description of the contents: the caller picks the target (Gecko files are for target 0).
                return new FirmwareImage(rawData.ToArray());
            default:
                return Invalid($"Unknown firmware format {format}.");
        }
    }

    private static Error Invalid(string message) => Error.Validation(ZWaveErrors.FirmwareFileInvalid, message);

    private static Result<FirmwareImage> ExtractAeotec(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < 2 || BinaryPrimitives.ReadUInt16BigEndian(buffer) != 0x4D5A)
            return Invalid("This does not appear to be a valid Aeotec updater (not an executable)!");
        if (buffer.Length < 256 + 10) return Invalid("This does not appear to be a valid Aeotec updater (invalid firmware length)!");

        // The image and its name are at the end of the executable.
        long start = BinaryPrimitives.ReadUInt32BigEndian(buffer[^8..]);
        long length = BinaryPrimitives.ReadUInt32BigEndian(buffer[^4..]);
        var controlBytes = 8;
        // Some executables also carry a CRC-16 ("ImageCalcCrc16").
        if (buffer.IndexOf(AeotecCrcMarker) >= 0) controlBytes += 2;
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
        if (!AeotecName().IsMatch(name)) return Invalid("This does not appear to be a valid Aeotec updater (invalid firmware name)!");

        // The name says which chip is targeted.
        if (name.Contains("__TargetZWave__", StringComparison.Ordinal)) target = 0;
        else if (AeotecMcuTarget().Match(name) is { Success: true } m) target = byte.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return new FirmwareImage(data.ToArray(), target);
    }

    private readonly record struct HexResult(FirmwareImage? Image, bool Malformed, string? Message);

    /// <summary>
    /// Intel HEX (record types 00–05) into a flat image starting at address 0, gaps filled with 0xFF (as zwave-js does
    /// with the <c>nrf-intel-hex</c> memory map). <see cref="HexResult.Malformed"/> marks syntax errors (zwave-js
    /// <c>Argument_Invalid</c>), as opposed to a too large image.
    /// </summary>
    private static HexResult ParseHex(ReadOnlySpan<byte> raw)
    {
        var text = Encoding.ASCII.GetString(raw);
        var blocks = new List<(long Address, byte[] Data)>();
        long baseAddress = 0;
        var eof = false;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            if (eof) return Malformed("Data after the EOF record.");
            if (line[0] != ':' || line.Length < 11 || (line.Length - 1) % 2 != 0) return Malformed($"Malformed line \"{Short(line)}\".");
            byte[] bytes;
            try
            {
                bytes = Convert.FromHexString(line.AsSpan(1));
            }
            catch (FormatException)
            {
                return Malformed($"Malformed line \"{Short(line)}\".");
            }
            var count = bytes[0];
            if (bytes.Length != count + 5) return Malformed($"Wrong record length in \"{Short(line)}\".");
            byte sum = 0;
            foreach (var b in bytes) sum += b;
            if (sum != 0) return Malformed($"Wrong checksum in \"{Short(line)}\".");
            var address = (bytes[1] << 8) | bytes[2];
            var type = bytes[3];
            var data = bytes.AsSpan(4, count);
            switch (type)
            {
                case 0x00:
                    blocks.Add((baseAddress + address, data.ToArray()));
                    break;
                case 0x01:
                    eof = true;
                    break;
                case 0x02 when count == 2:
                    baseAddress = ((data[0] << 8) | data[1]) * 16L;
                    break;
                case 0x04 when count == 2:
                    baseAddress = (long)((data[0] << 8) | data[1]) << 16;
                    break;
                case 0x03 or 0x05:
                    break; // start addresses do not matter for the image
                default:
                    return Malformed($"Unsupported record in \"{Short(line)}\".");
            }
        }
        if (!eof) return Malformed("The EOF record is missing.");

        long size = 0;
        foreach (var (address, data) in blocks) size = Math.Max(size, address + data.Length);
        if (size > MaxFirmwareSize)
            return new HexResult(null, false, $"The firmware image would be {size} bytes large, which exceeds the maximum of {MaxFirmwareSize} bytes!");
        var image = new byte[size];
        image.AsSpan().Fill(0xFF);
        foreach (var (address, data) in blocks) data.CopyTo(image, address);
        return new HexResult(new FirmwareImage(image), false, null);

        static HexResult Malformed(string message) => new(null, true, $"Could not parse HEX firmware file: {message}");
        static string Short(string line) => line.Length > 40 ? line[..40] + "..." : line;
    }
}
