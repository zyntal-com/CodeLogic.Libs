using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

/// <summary>Which way a traced frame or command went.</summary>
public enum TraceDirection
{
    /// <summary>From the controller stick (or a node) to us.</summary>
    In,

    /// <summary>From us to the controller stick (or a node).</summary>
    Out,
}

/// <summary>What a trace entry describes.</summary>
public enum TraceKind
{
    /// <summary>ACK, NAK or CAN: the one-byte frame handshake.</summary>
    Handshake,

    /// <summary>A Serial API data frame (SOF ... checksum).</summary>
    Frame,

    /// <summary>Bytes the parser threw away (noise, a broken frame).</summary>
    Discarded,

    /// <summary>A command to or from a node, decoded by the driver (after decryption and unwrapping).</summary>
    Command,

    /// <summary>Text or an XMODEM block or control byte to or from the bootloader of the controller stick.</summary>
    Bootloader,

    /// <summary>Text to or from the command line of an end device firmware.</summary>
    Cli,
}

/// <summary>
/// One line of the serial trace: a frame on the wire, or a node command as the driver understood it. Used for the
/// live serial monitor (<see cref="SerialApiHost.FrameTraced"/>, <c>ZWaveNetwork.SerialTraced</c>) and the serial
/// log file.
/// </summary>
/// <param name="Time">When it was seen.</param>
/// <param name="Direction">In or out.</param>
/// <param name="Kind">Handshake, frame, discarded bytes or decoded command.</param>
/// <param name="Summary">A readable description, e.g. <c>REQ SendData node 12 · UserCode 0x01 · cb 0x0A</c>.</param>
/// <param name="Hex">The bytes as hex (frames), or empty (commands).</param>
/// <param name="NodeId">The node, when the frame or command names one.</param>
/// <param name="Function">The Serial API function (frames), or the command type (commands).</param>
public sealed record SerialTraceEntry(DateTimeOffset Time, TraceDirection Direction, TraceKind Kind, string Summary, string Hex, ushort? NodeId, string? Function)
{
    /// <summary>The line written to logs: <c>» REQ SendData node 12 ... | 01 0A 00 13 ...</c>.</summary>
    public override string ToString() =>
        $"{(Direction == TraceDirection.In ? "«" : "»")} {Summary}{(Hex.Length > 0 ? $" | {Hex}" : "")}";
}

/// <summary>
/// Describes Serial API frames and CC commands for the trace. Decoding is best effort and read-only: it never
/// touches security state, so encrypted payloads are named but not opened here (the driver traces the decrypted
/// command separately).
/// </summary>
public static class SerialTraceDecoder
{
    /// <summary>Builds the trace entry for a frame seen on the wire.</summary>
    /// <param name="direction">In or out.</param>
    /// <param name="bytes">The whole frame.</param>
    /// <param name="time">When it was seen.</param>
    /// <param name="discarded">The parser threw these bytes away.</param>
    public static SerialTraceEntry Frame(TraceDirection direction, ReadOnlySpan<byte> bytes, DateTimeOffset time, bool discarded = false)
    {
        var hex = Hex(bytes);
        if (discarded)
            return new SerialTraceEntry(time, direction, TraceKind.Discarded, $"{bytes.Length} byte(s) discarded", hex, null, null);
        if (bytes.Length == 1)
        {
            var name = bytes[0] switch { 0x06 => "ACK", 0x15 => "NAK", 0x18 => "CAN", _ => $"0x{bytes[0]:X2}" };
            return new SerialTraceEntry(time, direction, TraceKind.Handshake, name, hex, null, null);
        }
        if (bytes.Length < 5 || bytes[0] != 0x01)
            return new SerialTraceEntry(time, direction, TraceKind.Discarded, $"{bytes.Length} byte(s) that are not a frame", hex, null, null);

        var type = bytes[2] == 0x00 ? "REQ" : "RES";
        var function = (FunctionType)bytes[3];
        var functionName = Enum.IsDefined(function) ? function.ToString() : $"0x{bytes[3]:X2}";
        var payload = bytes[4..^1];
        var (detail, node) = Detail(function, bytes[2] == 0x00, direction, payload);
        var summary = detail.Length > 0 ? $"{type} {functionName} {detail}" : $"{type} {functionName}";
        return new SerialTraceEntry(time, direction, TraceKind.Frame, summary, hex, node, functionName);
    }

    internal static SerialTraceEntry Text(TraceDirection direction, TraceKind kind, string text, DateTimeOffset time, ReadOnlySpan<byte> bytes) =>
        new(time, direction, kind, $"{(kind == TraceKind.Cli ? "CLI" : "Bootloader")}: {text}", Hex(bytes), null, null);

    /// <summary>Builds the trace entry for a node command as the driver decoded it.</summary>
    /// <param name="direction">In (received) or out (sent).</param>
    /// <param name="command">The command, unwrapped (the innermost command for received frames).</param>
    /// <param name="time">When it was received or sent.</param>
    /// <param name="bytes">The command's bytes (CC ID, command, payload) unencrypted, if known.</param>
    public static SerialTraceEntry Command(TraceDirection direction, CommandClass command, DateTimeOffset time, ReadOnlySpan<byte> bytes = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var name = command.GetType().Name;
        var fields = Fields(command);
        var endpoint = command.EndpointIndex != 0 ? $" endpoint {command.EndpointIndex}" : "";
        return new SerialTraceEntry(time, direction, TraceKind.Command,
            $"node {command.NodeId}{endpoint} {name}{(fields.Length > 0 ? " " + fields : "")}", HidesBytes(command) ? "" : Hex(bytes), command.NodeId, name);
    }

    /// <summary>Names a CC payload by its first bytes: <c>UserCode 0x01</c>.</summary>
    /// <param name="cc">The CC bytes: command class, command, parameters.</param>
    public static string CcName(ReadOnlySpan<byte> cc)
    {
        if (cc.Length == 0) return "(empty)";
        var id = (CommandClasses)cc[0];
        var name = Enum.IsDefined(id) ? id.ToString() : $"CC 0x{cc[0]:X2}";
        if (cc.Length < 2) return name;
        return (cc[0], cc[1]) switch
        {
            (0x9F, 0x03) => "Security2 encapsulation (encrypted)",
            (0x9F, 0x01) => "Security2 NonceGet",
            (0x9F, 0x02) => "Security2 NonceReport",
            (0x98, 0x81 or 0xC1) => "Security encapsulation (encrypted)",
            _ => $"{name} 0x{cc[1]:X2}",
        };
    }

    private static (string Detail, ushort? Node) Detail(FunctionType function, bool request, TraceDirection direction, ReadOnlySpan<byte> p)
    {
        try
        {
            switch (function)
            {
                // Out: [node, length, cc..., txOptions, callbackId]. In (callback): [callbackId, txStatus, ...].
                case FunctionType.SendData when request && direction == TraceDirection.Out && p.Length >= 2 && p.Length >= 2 + p[1]:
                    var callback = p.Length >= 4 + p[1] ? $" · cb 0x{p[3 + p[1]]:X2}" : "";
                    return ($"node {p[0]} · {CcName(p.Slice(2, p[1]))}{callback}", p[0]);
                case FunctionType.SendData when request && direction == TraceDirection.In && p.Length >= 2:
                    return ($"callback cb 0x{p[0]:X2} · {TransmitStatus(p[1])}", null);
                case FunctionType.SendData when !request && p.Length >= 1:
                    return (p[0] != 0 ? "accepted" : "rejected", null);
                // [rxStatus, node, length, cc...]
                case FunctionType.ApplicationCommand when p.Length >= 3 && p.Length >= 3 + p[2]:
                    return ($"node {p[1]} · {CcName(p.Slice(3, p[2]))}", p[1]);
                // [rxStatus, destination, source, length, cc...]
                case FunctionType.BridgeApplicationCommand when p.Length >= 4 && p.Length >= 4 + p[3]:
                    return ($"node {p[2]} · {CcName(p.Slice(4, p[3]))}", p[2]);
                // [status, node, ...]
                case FunctionType.ApplicationUpdateRequest when p.Length >= 2:
                    return ($"node {p[1]} · status 0x{p[0]:X2}", p[1]);
                default:
                    return (p.Length > 0 ? $"({p.Length} byte(s))" : "", null);
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            return ($"({p.Length} byte(s), unexpected layout)", null);
        }
    }

    private static string TransmitStatus(byte status) => status switch
    {
        0x00 => "OK",
        0x01 => "no ACK",
        0x02 => "failed",
        0x03 => "routing not idle",
        0x04 => "no route",
        0x05 => "verified",
        _ => $"status 0x{status:X2}",
    };

    private static string Hex(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return "";
        var sb = new StringBuilder(bytes.Length * 3);
        foreach (var b in bytes)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    // The command's own public properties (not those of CommandClass): "userId=0 status=Enabled code=0A1B...".
    private static readonly HashSet<string> BaseProperties = [.. typeof(CommandClass).GetProperties().Select(p => p.Name)];

    // S0 and S2 commands can carry a network key (key exchange during inclusion): their bytes never go in a log.
    private static bool HidesBytes(CommandClass command) => command.Cc is CommandClasses.Security or CommandClasses.Security2;

    // Properties that hold a network key, shown as hidden.
    private static bool IsSecret(PropertyInfo p) => p.Name.Contains("NetworkKey", StringComparison.Ordinal);

    private static string Fields(CommandClass command)
    {
        var parts = new List<string>();
        foreach (var p in command.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (BaseProperties.Contains(p.Name) || p.GetIndexParameters().Length > 0) continue;
            object? value;
            try
            {
                value = p.GetValue(command);
            }
            catch (TargetInvocationException)
            {
                continue;
            }
            if (value is null || value is CommandClass) continue; // nested commands are traced on their own
            if (IsSecret(p))
            {
                parts.Add($"{char.ToLowerInvariant(p.Name[0])}{p.Name[1..]}=(hidden)");
                continue;
            }
            parts.Add($"{char.ToLowerInvariant(p.Name[0])}{p.Name[1..]}={Format(value)}");
            if (parts.Count == 12) break;
        }
        return string.Join(' ', parts);
    }

    private static string Format(object value) => value switch
    {
        byte[] b => Convert.ToHexString(b),
        ReadOnlyMemory<byte> m => Convert.ToHexString(m.Span),
        Memory<byte> m => Convert.ToHexString(m.Span),
        string s => $"\"{s}\"",
        bool b => b ? "true" : "false",
        Enum e => e.ToString(),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        IDictionary d => "{" + string.Join(", ", d.Keys.Cast<object>().Take(8).Select(k => $"{k}: {Short(d[k])}")) + "}",
        IEnumerable e => "[" + string.Join(", ", e.Cast<object?>().Take(16).Select(Short)) + "]",
        _ => value.ToString() ?? "",
    };

    private static string Short(object? value) => value is null ? "null" : value is IEnumerable and not string ? "[…]" : Format(value);
}
