using System.Text;
using System.Text.RegularExpressions;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/NodeNamingCC.ts (implemented version 1).

/// <summary>Node Naming and Location CC (0x77): a name and location stored on the node (root device only).</summary>
public static class NodeNamingAndLocationCc
{
    /// <summary>Name Set.</summary>
    public const byte NameSet = 0x01;
    /// <summary>Name Get.</summary>
    public const byte NameGet = 0x02;
    /// <summary>Name Report.</summary>
    public const byte NameReport = 0x03;
    /// <summary>Location Set.</summary>
    public const byte LocationSet = 0x04;
    /// <summary>Location Get.</summary>
    public const byte LocationGet = 0x05;
    /// <summary>Location Report.</summary>
    public const byte LocationReport = 0x06;

    /// <summary>"name" (always on the root device).</summary>
    public static ValueId Name() => new(CommandClasses.NodeNamingAndLocation, 0, "name");
    /// <summary>"location" (always on the root device).</summary>
    public static ValueId Location() => new(CommandClasses.NodeNamingAndLocation, 0, "location");

    /// <summary>Metadata of "name".</summary>
    public static ValueMetadata NameMetadata { get; } = new() { Kind = ValueKind.String, Label = "Node name", Writeable = true };
    /// <summary>Metadata of "location".</summary>
    public static ValueMetadata LocationMetadata { get; } = new() { Kind = ValueKind.String, Label = "Node location", Writeable = true };

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.NodeNamingAndLocation, 1, new Dictionary<byte, CcParser>
    {
        [NameSet] = (f, _) => new NodeNamingAndLocationNameSet(DecodeText(f)),
        [NameGet] = (_, _) => new NodeNamingAndLocationNameGet(),
        [NameReport] = (f, _) => new NodeNamingAndLocationNameReport(DecodeText(f)),
        [LocationSet] = (f, _) => new NodeNamingAndLocationLocationSet(DecodeText(f)),
        [LocationGet] = (_, _) => new NodeNamingAndLocationLocationGet(),
        [LocationReport] = (f, _) => new NodeNamingAndLocationLocationReport(DecodeText(f)),
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            // As the name says, this is for the node, not for endpoints (skipEndpointInterview)
            if (ctx.EndpointIndex != 0) return Result.Success();
            ctx.Log("retrieving node name...");
            var name = await ctx.GetAsync(new NodeNamingAndLocationNameGet(), ct);
            if (name.IsSuccess) ctx.Log($"is named \"{name.Value!.Name}\"");
            ctx.Log("retrieving node location...");
            var location = await ctx.GetAsync(new NodeNamingAndLocationLocationGet(), ct);
            if (location.IsSuccess) ctx.Log($"received location: {location.Value!.Location}");
            return Result.Success();
        }),
        SetValue = (id, value, _) => id.Property switch
        {
            "name" => new NodeNamingAndLocationNameSet(value as string ?? throw new ArgumentException("Expected a string.")),
            "location" => new NodeNamingAndLocationLocationSet(value as string ?? throw new ArgumentException("Expected a string.")),
            _ => null,
        },
        PollValue = id => id.Property switch
        {
            "name" => new NodeNamingAndLocationNameGet(),
            "location" => new NodeNamingAndLocationLocationGet(),
            _ => null,
        },
    };

    /// <summary>Decodes the text payload: encoding byte (2 = UTF-16BE, else ASCII), up to 16 bytes of text.</summary>
    internal static string DecodeText(CcFrame frame)
    {
        var r = frame.Reader();
        var encoding = r.ReadByte();
        var text = r.ReadRest();
        if (text.Length > 16) throw new ArgumentException("The text is longer than 16 bytes.");
        if (encoding == 2)
        {
            if (text.Length % 2 != 0) throw new ArgumentException("UTF-16 text has an odd length.");
            return Group2Text.StripControlCharacters(Encoding.BigEndianUnicode.GetString(text));
        }
        return Group2Text.StripControlCharacters(Encoding.Latin1.GetString(text));
    }

    /// <summary>Encodes text: ASCII when possible, else UTF-16BE, cut to 16 bytes.</summary>
    internal static void WriteText(PayloadWriter writer, string text)
    {
        var ascii = text.All(c => c <= 0x7F);
        var bytes = ascii ? Encoding.ASCII.GetBytes(text) : Encoding.BigEndianUnicode.GetBytes(text);
        writer.Byte(ascii ? (byte)0x00 : (byte)0x02).Bytes(bytes.AsSpan(0, Math.Min(16, bytes.Length)));
    }
}

/// <summary>Text helpers for strings received from nodes.</summary>
internal static partial class Group2Text
{
    [GeneratedRegex(@"[\u0000-\u001f\u007f-\u009f\u061c\u200e\u200f\u2028\u2029\u202a-\u202e\u2066-\u2069]")]
    private static partial Regex ControlCharacters();

    /// <summary>
    /// Cuts at the first NUL and removes control characters, so node strings cannot manipulate logs or UIs
    /// (zwave-js <c>stripControlCharacters</c>).
    /// </summary>
    public static string StripControlCharacters(string text)
    {
        var nul = text.IndexOf('\0');
        if (nul >= 0) text = text[..nul];
        return ControlCharacters().Replace(text, "");
    }
}

/// <summary>Sets the node name.</summary>
/// <param name="name">The name (cut to 16 bytes when encoded).</param>
public sealed class NodeNamingAndLocationNameSet(string name) : CommandClass
{
    /// <summary>The name.</summary>
    public string Name => name;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.NodeNamingAndLocation;

    /// <inheritdoc/>
    public override byte Command => NodeNamingAndLocationCc.NameSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => NodeNamingAndLocationCc.WriteText(writer, name);
}

/// <summary>Asks for the node name.</summary>
public sealed class NodeNamingAndLocationNameGet : CcGet<NodeNamingAndLocationNameReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.NodeNamingAndLocation;

    /// <inheritdoc/>
    public override byte Command => NodeNamingAndLocationCc.NameGet;
}

/// <summary>The node name.</summary>
/// <param name="name">The name.</param>
public sealed class NodeNamingAndLocationNameReport(string name) : CommandClass
{
    /// <summary>The name.</summary>
    public string Name => name;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.NodeNamingAndLocation;

    /// <inheritdoc/>
    public override byte Command => NodeNamingAndLocationCc.NameReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => NodeNamingAndLocationCc.WriteText(writer, name);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(NodeNamingAndLocationCc.Name(), name, NodeNamingAndLocationCc.NameMetadata);
    }
}

/// <summary>Sets the node location.</summary>
/// <param name="location">The location (cut to 16 bytes when encoded).</param>
public sealed class NodeNamingAndLocationLocationSet(string location) : CommandClass
{
    /// <summary>The location.</summary>
    public string Location => location;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.NodeNamingAndLocation;

    /// <inheritdoc/>
    public override byte Command => NodeNamingAndLocationCc.LocationSet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => NodeNamingAndLocationCc.WriteText(writer, location);
}

/// <summary>Asks for the node location.</summary>
public sealed class NodeNamingAndLocationLocationGet : CcGet<NodeNamingAndLocationLocationReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.NodeNamingAndLocation;

    /// <inheritdoc/>
    public override byte Command => NodeNamingAndLocationCc.LocationGet;
}

/// <summary>The node location.</summary>
/// <param name="location">The location.</param>
public sealed class NodeNamingAndLocationLocationReport(string location) : CommandClass
{
    /// <summary>The location.</summary>
    public string Location => location;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.NodeNamingAndLocation;

    /// <inheritdoc/>
    public override byte Command => NodeNamingAndLocationCc.LocationReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => NodeNamingAndLocationCc.WriteText(writer, location);

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(NodeNamingAndLocationCc.Location(), location, NodeNamingAndLocationCc.LocationMetadata);
    }
}
