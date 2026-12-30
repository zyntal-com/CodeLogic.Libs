using System.Text;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Management;

// Ported from zwave-js cc/src/cc/AssociationGroupInfoCC.ts (implemented version 3).
//
// The profile names of zwave-js AssociationGroupInfoProfile are not ported as an enum; profiles are kept as their
// 16-bit numbers (AssociationGroupInfoProfiles has the ones the library uses).

/// <summary>Well-known AGI profiles (zwave-js <c>AssociationGroupInfoProfile</c>).</summary>
public static class AssociationGroupInfoProfiles
{
    /// <summary>General: N/A.</summary>
    public const ushort GeneralNotApplicable = 0x0000;
    /// <summary>General: Lifeline.</summary>
    public const ushort GeneralLifeline = 0x0001;
    /// <summary>Control: Key 01 (up to Key 32 = 0x2020).</summary>
    public const ushort ControlKey01 = 0x2001;
}

/// <summary>Information about one association group.</summary>
/// <param name="Mode">Mode (always 0, as zwave-js reads it).</param>
/// <param name="Profile">The profile, e.g. <see cref="AssociationGroupInfoProfiles.GeneralLifeline"/>.</param>
/// <param name="EventCode">Event code (always 0, as zwave-js reads it).</param>
public sealed record AssociationGroupInfo(byte Mode, ushort Profile, ushort EventCode);

/// <summary>Association Group Information CC (0x59): names, profiles and issued commands of association groups.</summary>
public static class AssociationGroupInfoCc
{
    /// <summary>Name Get.</summary>
    public const byte NameGet = 0x01;
    /// <summary>Name Report.</summary>
    public const byte NameReport = 0x02;
    /// <summary>Info Get.</summary>
    public const byte InfoGet = 0x03;
    /// <summary>Info Report.</summary>
    public const byte InfoReport = 0x04;
    /// <summary>Command List Get.</summary>
    public const byte CommandListGet = 0x05;
    /// <summary>Command List Report.</summary>
    public const byte CommandListReport = 0x06;

    /// <summary>"hasDynamicInfo" (internal).</summary>
    public static ValueId HasDynamicInfo(byte endpoint = 0) => new(CommandClasses.AssociationGroupInformation, endpoint, "hasDynamicInfo");
    /// <summary>"name" of a group (internal).</summary>
    public static ValueId GroupName(int groupId, byte endpoint = 0) =>
        new(CommandClasses.AssociationGroupInformation, endpoint, "name", Cch.Key(groupId));
    /// <summary>"info" of a group (internal): an <see cref="AssociationGroupInfo"/>.</summary>
    public static ValueId GroupInfo(int groupId, byte endpoint = 0) =>
        new(CommandClasses.AssociationGroupInformation, endpoint, "info", Cch.Key(groupId));
    /// <summary>"issuedCommands" of a group (internal): CC → command bytes.</summary>
    public static ValueId IssuedCommands(int groupId, byte endpoint = 0) =>
        new(CommandClasses.AssociationGroupInformation, endpoint, "issuedCommands", Cch.Key(groupId));

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.AssociationGroupInformation, 3, new Dictionary<byte, CcParser>
    {
        [NameGet] = (f, _) => new AssociationGroupInfoNameGet(f.Reader().ReadByte()),
        [NameReport] = AssociationGroupInfoNameReport.Parse,
        [InfoGet] = AssociationGroupInfoInfoGet.Parse,
        [InfoReport] = AssociationGroupInfoInfoReport.Parse,
        [CommandListGet] = AssociationGroupInfoCommandListGet.Parse,
        [CommandListReport] = AssociationGroupInfoCommandListReport.Parse,
    })
    {
        Interviewer = new AgiInterviewer(),
    };

    /// <summary>
    /// The number of association groups: from Multi Channel Association when supported and known, else from
    /// Association (zwave-js <c>getAssociationGroupCountCached</c>).
    /// </summary>
    public static int AssociationGroupCount(ICcInterviewContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var mc = ctx.Supports(CommandClasses.MultiChannelAssociation) ? MultiChannelAssociationCc.GroupCountCached(ctx.GetValue, ctx.EndpointIndex) : 0;
        if (mc > 0) return mc;
        return ctx.Supports(CommandClasses.Association) ? AssociationCc.GroupCountCached(ctx.GetValue, ctx.EndpointIndex) : 0;
    }

    /// <summary>The groups whose issued commands contain a CC command (zwave-js <c>findGroupsForIssuedCommand</c>).</summary>
    public static IReadOnlyList<int> FindGroupsForIssuedCommand(ICcInterviewContext ctx, CommandClasses cc, byte command)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        List<int> ret = [];
        var count = AssociationGroupCount(ctx);
        for (var g = 1; g <= count; g++)
            if (ctx.GetValue(IssuedCommands(g, ctx.EndpointIndex)) is IReadOnlyDictionary<CommandClasses, IReadOnlyList<byte>> issued
                && issued.TryGetValue(cc, out var commands) && commands.Contains(command))
                ret.Add(g);
        return ret;
    }

    private sealed class AgiInterviewer : ICcInterviewer
    {
        public IReadOnlyList<CommandClasses> DependsOn { get; } = [CommandClasses.Association, CommandClasses.MultiChannelAssociation];

        public async Task<Result> InterviewAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            ctx.Log($"Interviewing {ctx.CommandClass}...");
            var count = AssociationGroupCount(ctx);
            for (var groupId = 1; groupId <= count; groupId++)
            {
                ctx.Log($"Association group #{groupId}: Querying name...");
                var name = await ctx.GetAsync(new AssociationGroupInfoNameGet(groupId), ct).ConfigureAwait(false);
                if (name.IsSuccess && name.Value!.Name.Length > 0) ctx.Log($"Association group #{groupId} has name \"{name.Value.Name}\"");

                ctx.Log($"Association group #{groupId}: Querying command list...");
                await ctx.GetAsync(new AssociationGroupInfoCommandListGet(groupId, allowCache: true), ct).ConfigureAwait(false);
            }
            return await RefreshValuesAsync(ctx, ct).ConfigureAwait(false);
        }

        public async Task<Result> RefreshValuesAsync(ICcInterviewContext ctx, CancellationToken ct)
        {
            // The group information is the only thing that can be dynamic.
            var count = AssociationGroupCount(ctx);
            var hasDynamicInfo = ctx.GetValue(HasDynamicInfo(ctx.EndpointIndex)) is true;
            for (var groupId = 1; groupId <= count; groupId++)
            {
                ctx.Log($"Association group #{groupId}: Querying info...");
                var info = await ctx.GetAsync(new AssociationGroupInfoInfoGet(groupId, refreshCache: hasDynamicInfo), ct).ConfigureAwait(false);
                if (info.IsSuccess && info.Value!.Groups.Count > 0)
                    ctx.Log($"Received info for association group #{groupId}: info is dynamic: {info.Value.HasDynamicInfo}, "
                        + $"profile: {Group1Helpers.Hex(info.Value.Groups[0].Profile)}");
            }
            return Result.Success();
        }
    }
}

/// <summary>Asks for the name of an association group.</summary>
/// <param name="groupId">The group.</param>
public sealed class AssociationGroupInfoNameGet(int groupId) : CcGet<AssociationGroupInfoNameReport>
{
    /// <summary>The group.</summary>
    public int GroupId => groupId;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.AssociationGroupInformation;

    /// <inheritdoc/>
    public override byte Command => AssociationGroupInfoCc.NameGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)groupId);

    /// <inheritdoc/>
    protected override bool Matches(AssociationGroupInfoNameReport report) => report.GroupId == groupId;
}

/// <summary>The name of an association group.</summary>
/// <param name="groupId">The group.</param>
/// <param name="name">The name (UTF-8, at most 42 bytes).</param>
public sealed class AssociationGroupInfoNameReport(int groupId, string name) : CommandClass
{
    /// <summary>The group.</summary>
    public int GroupId => groupId;

    /// <summary>The name.</summary>
    public string Name => name;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.AssociationGroupInformation;

    /// <inheritdoc/>
    public override byte Command => AssociationGroupInfoCc.NameReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        writer.Byte((byte)groupId).Byte((byte)bytes.Length).Bytes(bytes);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(AssociationGroupInfoCc.GroupName(groupId, EndpointIndex), name);
    }

    internal static AssociationGroupInfoNameReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        var length = p[1];
        // CC:0059.01.02.11.001: the name is at most 42 bytes.
        if (length > 42) throw new ArgumentException($"The name length {length} is above 42.");
        if (p.Length < 2 + length) throw new PayloadTooShortException(2 + length, p.Length);
        // The spec forbids NUL-terminated names, but some devices send them.
        var name = Group1Helpers.StripControlCharacters(Encoding.UTF8.GetString(p.Slice(2, length)));
        return new AssociationGroupInfoNameReport(p[0], name);
    }
}

/// <summary>Asks for the information of one group, or (list mode) of all groups.</summary>
/// <param name="groupId">The group (ignored in list mode).</param>
/// <param name="refreshCache">Ask the node to refresh dynamic information first.</param>
/// <param name="listMode">Ask for all groups.</param>
public sealed class AssociationGroupInfoInfoGet(int groupId, bool refreshCache = false, bool listMode = false) : CcGet<AssociationGroupInfoInfoReport>
{
    /// <summary>The group.</summary>
    public int GroupId => groupId;

    /// <summary>Whether the node should refresh dynamic information.</summary>
    public bool RefreshCache => refreshCache;

    /// <summary>Whether all groups are requested.</summary>
    public bool ListMode => listMode;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.AssociationGroupInformation;

    /// <inheritdoc/>
    public override byte Command => AssociationGroupInfoCc.InfoGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)((refreshCache ? 0b1000_0000 : 0) | (listMode ? 0b0100_0000 : 0))).Byte(listMode ? (byte)0 : (byte)groupId);

    /// <inheritdoc/>
    /// <remarks>Some endpoints answer with no groups at all (zwave-js tolerates that), so those reports match too.</remarks>
    protected override bool Matches(AssociationGroupInfoInfoReport report) =>
        listMode || report.Groups.Count == 0 || report.Groups.Any(g => g.GroupId == groupId);

    internal static AssociationGroupInfoInfoGet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        var listMode = (p[0] & 0b0100_0000) != 0;
        return new AssociationGroupInfoInfoGet(listMode ? 0 : p[1], (p[0] & 0b1000_0000) != 0, listMode);
    }
}

/// <summary>One group of an Info Report.</summary>
/// <param name="GroupId">The group.</param>
/// <param name="Info">Its information.</param>
public sealed record AssociationGroupInfoEntry(int GroupId, AssociationGroupInfo Info)
{
    /// <summary>The profile.</summary>
    public ushort Profile => Info.Profile;
}

/// <summary>The information of one or more groups.</summary>
/// <param name="isListMode">The report answers a list-mode request.</param>
/// <param name="hasDynamicInfo">The information can change.</param>
/// <param name="groups">The groups.</param>
public sealed class AssociationGroupInfoInfoReport(bool isListMode, bool hasDynamicInfo, IReadOnlyList<AssociationGroupInfoEntry> groups) : CommandClass
{
    /// <summary>Whether it answers a list-mode request.</summary>
    public bool IsListMode => isListMode;

    /// <summary>Whether the information can change.</summary>
    public bool HasDynamicInfo => hasDynamicInfo;

    /// <summary>The groups.</summary>
    public IReadOnlyList<AssociationGroupInfoEntry> Groups => groups;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.AssociationGroupInformation;

    /// <inheritdoc/>
    public override byte Command => AssociationGroupInfoCc.InfoReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Byte((byte)((isListMode ? 0b1000_0000 : 0) | (hasDynamicInfo ? 0b0100_0000 : 0) | (groups.Count & 0b0011_1111)));
        // Like zwave-js: mode, reserved and event code are written as zeros.
        foreach (var g in groups) writer.Byte((byte)g.GroupId).Byte(0).UInt16(g.Profile).Byte(0).UInt16(0);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(AssociationGroupInfoCc.HasDynamicInfo(EndpointIndex), hasDynamicInfo);
        foreach (var g in groups) yield return new ValueUpdate(AssociationGroupInfoCc.GroupInfo(g.GroupId, EndpointIndex), g.Info);
    }

    internal static AssociationGroupInfoInfoReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 1) throw new PayloadTooShortException(1, p.Length);
        var count = p[0] & 0b0011_1111;
        if (p.Length < 1 + count * 7) throw new PayloadTooShortException(1 + count * 7, p.Length);
        List<AssociationGroupInfoEntry> groups = [];
        for (var i = 0; i < count; i++)
        {
            var o = 1 + i * 7;
            // zwave-js ignores mode and event code (always 0).
            groups.Add(new AssociationGroupInfoEntry(p[o], new AssociationGroupInfo(0, (ushort)((p[o + 2] << 8) | p[o + 3]), 0)));
        }
        return new AssociationGroupInfoInfoReport((p[0] & 0b1000_0000) != 0, (p[0] & 0b0100_0000) != 0, groups);
    }
}

/// <summary>Asks for the commands an association group sends.</summary>
/// <param name="groupId">The group.</param>
/// <param name="allowCache">Allow the node to answer from a cache.</param>
public sealed class AssociationGroupInfoCommandListGet(int groupId, bool allowCache = true) : CcGet<AssociationGroupInfoCommandListReport>
{
    /// <summary>The group.</summary>
    public int GroupId => groupId;

    /// <summary>Whether the node may answer from a cache.</summary>
    public bool AllowCache => allowCache;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.AssociationGroupInformation;

    /// <inheritdoc/>
    public override byte Command => AssociationGroupInfoCc.CommandListGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte(allowCache ? (byte)0b1000_0000 : (byte)0).Byte((byte)groupId);

    /// <inheritdoc/>
    protected override bool Matches(AssociationGroupInfoCommandListReport report) => report.GroupId == groupId;

    internal static AssociationGroupInfoCommandListGet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        return new AssociationGroupInfoCommandListGet(p[1], (p[0] & 0b1000_0000) != 0);
    }
}

/// <summary>The commands an association group sends.</summary>
/// <param name="groupId">The group.</param>
/// <param name="commands">CC → command bytes, in the order received.</param>
public sealed class AssociationGroupInfoCommandListReport(int groupId, IReadOnlyDictionary<CommandClasses, IReadOnlyList<byte>> commands) : CommandClass
{
    /// <summary>The group.</summary>
    public int GroupId => groupId;

    /// <summary>CC → command bytes.</summary>
    public IReadOnlyDictionary<CommandClasses, IReadOnlyList<byte>> Commands => commands;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.AssociationGroupInformation;

    /// <inheritdoc/>
    public override byte Command => AssociationGroupInfoCc.CommandListReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        var list = new PayloadWriter();
        foreach (var (cc, cmds) in commands)
        {
            foreach (var cmd in cmds)
            {
                var id = (ushort)cc;
                if (id >= 0xF100) list.UInt16(id);
                else list.Byte((byte)id);
                list.Byte(cmd);
            }
        }
        var bytes = list.ToArray();
        writer.Byte((byte)groupId).Byte((byte)bytes.Length).Bytes(bytes);
    }

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(AssociationGroupInfoCc.IssuedCommands(groupId, EndpointIndex), commands);
    }

    internal static AssociationGroupInfoCommandListReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        var length = p[1];
        if (p.Length < 2 + length) throw new PayloadTooShortException(2 + length, p.Length);
        var list = p.Slice(2, length);
        // Insertion order is kept for the list of CCs (a List per CC, keys in first-seen order).
        List<CommandClasses> order = [];
        Dictionary<CommandClasses, List<byte>> map = [];
        var offset = 0;
        while (offset < length)
        {
            var idLength = list[offset] >= 0xF1 ? 2 : 1;
            // A truncated entry at the end is ignored.
            if (offset + idLength >= length) break;
            var cc = (CommandClasses)(idLength == 2 ? (list[offset] << 8) | list[offset + 1] : list[offset]);
            if (!map.TryGetValue(cc, out var cmds))
            {
                map[cc] = cmds = [];
                order.Add(cc);
            }
            cmds.Add(list[offset + idLength]);
            offset += idLength + 1;
        }
        return new AssociationGroupInfoCommandListReport(p[0], new OrderedCommandMap(order, map));
    }

    /// <summary>A read-only CC → commands map that enumerates in insertion order.</summary>
    private sealed class OrderedCommandMap(List<CommandClasses> order, Dictionary<CommandClasses, List<byte>> map)
        : IReadOnlyDictionary<CommandClasses, IReadOnlyList<byte>>
    {
        public IReadOnlyList<byte> this[CommandClasses key] => map[key];
        public IEnumerable<CommandClasses> Keys => order;
        public IEnumerable<IReadOnlyList<byte>> Values => order.Select(k => (IReadOnlyList<byte>)map[k]);
        public int Count => order.Count;
        public bool ContainsKey(CommandClasses key) => map.ContainsKey(key);

        public bool TryGetValue(CommandClasses key, out IReadOnlyList<byte> value)
        {
            var found = map.TryGetValue(key, out var list);
            value = list ?? [];
            return found;
        }

        public IEnumerator<KeyValuePair<CommandClasses, IReadOnlyList<byte>>> GetEnumerator() =>
            order.Select(k => new KeyValuePair<CommandClasses, IReadOnlyList<byte>>(k, map[k])).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
