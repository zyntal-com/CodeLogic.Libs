using System.Text;
using System.Text.RegularExpressions;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Modes;

/// <summary>Something the command line of an end device sent.</summary>
internal abstract record CliChunk;

/// <summary>The prompt: the next command can be sent.</summary>
internal sealed record CliPromptChunk : CliChunk;

/// <summary>Text, e.g. the answer to a command.</summary>
internal sealed record CliMessageChunk(string Text) : CliChunk;

/// <summary>A control byte.</summary>
internal sealed record CliFlowChunk(XModemByte Command) : CliChunk;

/// <summary>
/// Cuts the output of an end device command line into messages and prompts. Every command prints some lines and then
/// <c>"> "</c>; log lines can follow the prompt on the same line. Not thread-safe.
/// </summary>
/// <remarks>Ported from zwave-js <c>CLIParser</c>.</remarks>
internal sealed partial class CliParser
{
    private const int MaxBuffered = 64 * 1024;

    private string _buffer = "";

    [GeneratedRegex(@"^\[[A-Z]\] ", RegexOptions.CultureInvariant)]
    private static partial Regex LogLine();

    /// <summary>Whether text waits for its end.</summary>
    public bool HasPartialOutput => _buffer.Length > 0;

    public void Reset() => _buffer = "";

    public List<CliChunk> Push(ReadOnlySpan<byte> data)
    {
        List<CliChunk> chunks = [];
        _buffer += Encoding.Latin1.GetString(data);
        var control = 0;
        while (control < _buffer.Length && (XModemByte)_buffer[control] is var b and (XModemByte.Ack or XModemByte.Nak or XModemByte.Can or XModemByte.C))
        {
            chunks.Add(new CliFlowChunk(b));
            control++;
        }
        _buffer = _buffer[control..];

        var lines = _buffer.Split('\n');
        if (lines.Any(IsPrompt))
        {
            var output = string.Join('\n', lines.Select(line =>
            {
                if (!IsPrompt(line)) return line;
                var text = Normalize(line);
                return text.StartsWith("> ", StringComparison.Ordinal) ? text[2..] : "";
            })).Trim();
            if (output.Length > 0) chunks.Add(new CliMessageChunk(output));
            chunks.Add(new CliPromptChunk());
            _buffer = "";
        }
        else if (LogLine().IsMatch(_buffer) || _buffer.Length > MaxBuffered)
        {
            chunks.AddRange(Flush()); // a log message nobody asked for
        }
        return chunks;
    }

    /// <summary>Takes the text that waits as a message.</summary>
    public List<CliChunk> Flush()
    {
        var text = _buffer;
        _buffer = "";
        return string.IsNullOrWhiteSpace(text) ? [] : [new CliMessageChunk(text)];
    }

    private static string Normalize(string line) => line.StartsWith('\r') ? line[1..] : line;

    private static bool IsPrompt(string line)
    {
        var text = Normalize(line).TrimEnd();
        return text == ">" || text.StartsWith("> ", StringComparison.Ordinal);
    }
}
