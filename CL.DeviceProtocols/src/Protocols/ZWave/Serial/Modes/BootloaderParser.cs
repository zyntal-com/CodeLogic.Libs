using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;

/// <summary>The control bytes of an XMODEM-CRC transfer.</summary>
/// <remarks>zwave-js <c>XModemMessageHeaders</c>.</remarks>
internal enum XModemByte : byte
{
    Soh = 0x01,
    Eot = 0x04,
    Ack = 0x06,
    Nak = 0x15,
    Can = 0x18,
    /// <summary>The receiver is ready and wants CRC-16 checksums.</summary>
    C = 0x43,
}

/// <summary>Something the bootloader sent.</summary>
internal abstract record BootloaderChunk;

/// <summary>The menu.</summary>
internal sealed record BootloaderMenuChunk(string Version, IReadOnlyList<BootloaderOption> Options, string Raw) : BootloaderChunk;

/// <summary>Other text.</summary>
internal sealed record BootloaderMessageChunk(string Text) : BootloaderChunk;

/// <summary>A menu that cannot be read.</summary>
internal sealed record BootloaderErrorChunk(string Error, string Raw) : BootloaderChunk;

/// <summary>An XMODEM control byte.</summary>
internal sealed record BootloaderFlowChunk(XModemByte Command) : BootloaderChunk;

/// <summary>
/// Cuts the output of the Gecko bootloader into screens (ended by a NUL character) and XMODEM control bytes, and reads
/// the menu. Not thread-safe. The owner calls <see cref="Flush"/> when text without NUL waits for too long.
/// </summary>
/// <remarks>Ported from zwave-js <c>BootloaderScreenParser</c> and <c>BootloaderParser</c>.</remarks>
internal sealed partial class BootloaderParser
{
    /// <summary>
    /// How the menu starts. The first read can hold only a few characters of it, so this is enough to recognize it.
    /// </summary>
    public const string MenuPreamble = "Gecko Boo";

    private const string MenuSuffix = "BL >";
    private const int MaxBuffered = 16 * 1024;

    private string _buffer = "";

    [GeneratedRegex(@"^Gecko Bootloader v(\d+\.\d+\.\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex Preamble();

    [GeneratedRegex(@"^(\d{1,9})\. ([^\r\n]+)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Option();

    [GeneratedRegex(@"(error 0x)\0([0-9a-f]+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex MisplacedNul();

    [GeneratedRegex(@"error 0x\0[0-9a-f]?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex IncompleteErrorCode();

    /// <summary>Whether text waits for its end.</summary>
    public bool HasPartialOutput => _buffer.Length > 0;

    public void Reset() => _buffer = "";

    public List<BootloaderChunk> Push(ReadOnlySpan<byte> data)
    {
        List<BootloaderChunk> chunks = [];
        _buffer += Encoding.Latin1.GetString(data);
        // The bootloader can send the NUL of an error message before the code: "error 0x\012" instead of "error 0x12\0".
        // When the code is not here yet, wait for it (zwave-js loses the code then).
        if (!IncompleteErrorCode().IsMatch(_buffer))
        {
            _buffer = MisplacedNul().Replace(_buffer, "$1$2\0");
            int nul;
            while ((nul = _buffer.IndexOf('\0', StringComparison.Ordinal)) >= 0)
            {
                AddScreen(chunks, _buffer[..nul]);
                _buffer = _buffer[(nul + 1)..];
            }
            var control = 0;
            while (control < _buffer.Length && (XModemByte)_buffer[control] is var b and (XModemByte.Ack or XModemByte.Nak or XModemByte.Can or XModemByte.C))
            {
                chunks.Add(new BootloaderFlowChunk(b));
                control++;
            }
            _buffer = _buffer[control..];
        }
        if (_buffer.Length > MaxBuffered) chunks.AddRange(Flush());
        return chunks;
    }

    /// <summary>Takes the text that waits as a complete screen.</summary>
    public List<BootloaderChunk> Flush()
    {
        List<BootloaderChunk> chunks = [];
        var text = _buffer.Replace("\0", "", StringComparison.Ordinal);
        _buffer = "";
        AddScreen(chunks, text);
        return chunks;
    }

    private static void AddScreen(List<BootloaderChunk> chunks, string text)
    {
        var screen = text.Trim();
        if (screen.Length == 0) return;
        // A NUL can also end up in the wrong place before the menu, so the menu does not have to be at the start.
        var menu = screen.IndexOf(MenuPreamble, StringComparison.Ordinal);
        if (menu < 0 || !screen.EndsWith(MenuSuffix, StringComparison.Ordinal))
        {
            chunks.Add(new BootloaderMessageChunk(screen));
            return;
        }
        screen = screen[menu..];
        if (Preamble().Match(screen) is not { Success: true } version)
        {
            chunks.Add(new BootloaderErrorChunk("Could not determine the bootloader version.", screen));
            return;
        }
        BootloaderOption[] options =
        [
            .. Option().Matches(screen).Select(m =>
                new BootloaderOption(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), m.Groups[2].Value.Trim())),
        ];
        chunks.Add(new BootloaderMenuChunk(version.Groups[1].Value, options, screen));
    }
}
