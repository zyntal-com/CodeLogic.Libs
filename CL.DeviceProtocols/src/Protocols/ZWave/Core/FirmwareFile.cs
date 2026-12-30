using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Core;

/// <summary>Firmware file formats that <see cref="FirmwareFile"/> recognizes.</summary>
/// <remarks>zwave-js <c>FirmwareFileFormat</c> (core/src/util/_Types.ts).</remarks>
public enum FirmwareFileFormat
{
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

/// <summary>
/// A firmware file format of a manufacturer. Add it with <see cref="FirmwareFile.Register"/>.
/// </summary>
public interface IFirmwareFileFormat
{
    /// <summary>A unique name.</summary>
    string Name { get; }

    /// <summary>File extensions with a dot, such as ".exe". They are only used to find the firmware in a ZIP archive.</summary>
    IReadOnlyList<string> Extensions { get; }

    /// <summary>Whether a file has this format.</summary>
    /// <param name="fileName">The file name.</param>
    /// <param name="rawData">The contents.</param>
    bool Matches(string fileName, ReadOnlyMemory<byte> rawData);

    /// <summary>Reads the image. Return a failure with <see cref="ZWaveErrors.FirmwareFileInvalid"/> for a damaged file.</summary>
    /// <param name="fileName">The file name.</param>
    /// <param name="rawData">The contents.</param>
    Result<FirmwareImage> Extract(string fileName, ReadOnlyMemory<byte> rawData);
}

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
    private static ReadOnlySpan<byte> HecMarker => "HSENC2"u8;

    [GeneratedRegex(@"\.(hex|ota|otz|hec|gbl|bin)$", RegexOptions.CultureInvariant)]
    private static partial Regex FirmwareExtension();

    private static readonly Lock Gate = new();
    private static IReadOnlyList<IFirmwareFileFormat> _custom = [];

    /// <summary>
    /// Adds a file format, or replaces the one with the same name. <see cref="Load"/> asks these before the built-in formats, also
    /// for files inside a ZIP archive.
    /// </summary>
    /// <param name="format">The format.</param>
    public static void Register(IFirmwareFileFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        lock (Gate) _custom = [.. _custom.Where(f => f.Name != format.Name), format];
    }

    /// <summary>Guesses the format from the file name and contents (zwave-js <c>guessFirmwareFileFormat</c>).</summary>
    public static Result<FirmwareFileFormat> GuessFormat(string fileName, ReadOnlySpan<byte> rawData)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var name = fileName.ToLowerInvariant();
        if (name.EndsWith(".bin", StringComparison.Ordinal)) return FirmwareFileFormat.Bin;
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
        if (Unzip(zipData) is not { } file) return null;
        var format = GuessFormat(file.FileName, file.RawData);
        return format.IsSuccess ? (file.FileName, format.Value, file.RawData) : null;
    }

    private static bool IsFirmware(string name) =>
        FirmwareExtension().IsMatch(name) || _custom.Any(f => f.Extensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase)));

    // The single firmware file of a ZIP archive, whether its format is recognized or not.
    private static (string FileName, byte[] RawData)? Unzip(byte[] zipData)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zipData, writable: false), ZipArchiveMode.Read);
            // Only the first match is inflated; the result is only usable when exactly one file matches.
            var matches = archive.Entries.Where(e => IsFirmware(e.Name) && e.Length <= MaxFirmwareSize).Take(2).ToList();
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
            return (entry.FullName, buffer.ToArray());
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
        {
            // Callers pass raw firmware files here too and fall back to GuessFormat.
            return null;
        }
    }

    /// <summary>
    /// Reads a firmware file: unpacks a ZIP archive with one firmware file, otherwise guesses the format from
    /// <paramref name="fileName"/>, then extracts the image. Formats added with <see cref="Register"/> come first.
    /// </summary>
    public static Result<FirmwareImage> Load(string fileName, byte[] rawData)
    {
        ArgumentNullException.ThrowIfNull(rawData);
        if (Unzip(rawData) is { } file)
        {
            if (LoadCustom(file.FileName, file.RawData) is { } inner) return inner;
            var innerFormat = GuessFormat(file.FileName, file.RawData);
            if (innerFormat.IsSuccess) return Extract(file.RawData, innerFormat.Value);
        }
        if (LoadCustom(fileName, rawData) is { } custom) return custom;
        var format = GuessFormat(fileName, rawData);
        if (format.IsFailure) return format.Error!;
        return Extract(rawData, format.Value);
    }

    private static Result<FirmwareImage>? LoadCustom(string fileName, byte[] rawData)
    {
        foreach (var format in _custom)
        {
            try
            {
                if (format.Matches(fileName, rawData)) return format.Extract(fileName, rawData);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return Invalid($"The firmware file could not be read as {format.Name}: {ex.Message}");
            }
        }
        return null;
    }

    /// <summary>Extracts the image from a file of a known format (zwave-js <c>extractFirmware</c>).</summary>
    public static Result<FirmwareImage> Extract(ReadOnlySpan<byte> rawData, FirmwareFileFormat format)
    {
        switch (format)
        {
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
