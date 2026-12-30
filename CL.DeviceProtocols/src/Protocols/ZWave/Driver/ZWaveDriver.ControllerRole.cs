using System.Globalization;
using System.Security.Cryptography;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

/// <summary>A destination in the controller's own lifeline group.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="Endpoint">The endpoint, or null for the node itself.</param>
public sealed record ControllerAssociation(byte NodeId, byte? Endpoint = null);

// The controller as a node: what other nodes and controllers may ask it and set on it (zwave-js node/CCHandlers and
// Driver.ts handleSecurityCommandsSupportedGet / handleSecurity2CommandsSupportedGet).
public sealed partial class ZWaveDriver
{
    // Reserved IDs, as zwave-js: the library has no Z-Wave certification of its own.
    private const ushort UnknownVendor = 0xFFFF;
    private const ushort GatewayIcon = 0x0500;
    private const byte IndicatorNodeIdentify = 0x50;
    private const int MaxControllerAssociations = 1;
    private const int MaxPowerlevelTestFrames = 1000;

    /// <summary>
    /// The command classes in the controller's node information. Only what is always supported: it cannot change when the
    /// controller joins another network securely.
    /// </summary>
    public static IReadOnlyList<CommandClasses> ControllerNodeInformation { get; } =
    [
        CommandClasses.ZWavePlusInfo, CommandClasses.Security, CommandClasses.Security2, CommandClasses.TransportService,
        CommandClasses.Supervision, CommandClasses.CRC16Encapsulation, CommandClasses.MultiCommand, CommandClasses.InclusionController,
    ];

    // Supported in addition, told only to nodes that ask with their highest S2 class.
    private static readonly CommandClasses[] SecurelySupported =
    [
        CommandClasses.Association, CommandClasses.AssociationGroupInformation, CommandClasses.DeviceResetLocally,
        CommandClasses.FirmwareUpdateMetaData, CommandClasses.Indicator, CommandClasses.ManufacturerSpecific,
        CommandClasses.MultiChannelAssociation, CommandClasses.Powerlevel, CommandClasses.Version,
    ];

    private readonly Lock _roleLock = new();
    private List<ControllerAssociation> _associations = [];
    private IReadOnlyList<IndicatorObject>? _identifyValues;
    private (Powerlevel Level, DateTimeOffset Until) _powerlevel = (Powerlevel.NormalPower, DateTimeOffset.MinValue);
    private (byte Node, bool InProgress, ushort Acknowledged)? _powerlevelTest;

    /// <summary>Another node asks this controller to identify itself (Indicator "Node Identify"): blink something.</summary>
    public event Action<ZWaveNode>? IdentifyRequested;

    /// <summary>The controller's own lifeline group, as other controllers set it. Kept in the network cache.</summary>
    public IReadOnlyList<ControllerAssociation> ControllerAssociations
    {
        get { lock (_roleLock) return [.. _associations]; }
    }

    /// <summary><see cref="ControllerAssociations"/> changed: save the network cache.</summary>
    public event Action? ControllerAssociationsChanged;

    /// <summary>
    /// Tells the controller which node information to show to other nodes (<see cref="ControllerNodeInformation"/>). The
    /// controller uses it after its next reset. Does nothing when the firmware cannot do it.
    /// </summary>
    public async Task<Result> SetControllerNodeInformationAsync(CancellationToken cancellationToken = default)
    {
        if (Identity?.SupportedFunctions.Contains(FunctionType.SetApplicationNodeInformation) != true) return Result.Success();
        // Generic class "generic controller", no specific class.
        var r = await Host.ExecuteAsync(new SetApplicationNodeInformationRequest(true, 0x01, 0x00, ControllerNodeInformation), cancellationToken)
            .ConfigureAwait(false);
        return r.IsSuccess ? Result.Success() : r.Error!;
    }

    /// <summary>Handles a command that addresses the controller as a node. Null: not such a command.</summary>
    private SupervisionStatus? HandleControllerRole(ZWaveNode node, CommandClass command)
    {
        switch (command)
        {
            case ZWavePlusInfoGet:
                // Role type 0 is Central Static Controller, node type 0 a Z-Wave Plus node.
                return Answer(node, command, new ZWavePlusInfoReport(2, 0, 0, GatewayIcon, GatewayIcon));

            case VersionGet:
                return Answer(node, command, OwnVersion());
            case VersionCommandClassGet get:
                // The protocol classes are internal; the obsolete ones cannot be certified, so they count as not supported.
                var version = get.RequestedCc is CommandClasses.ZWaveProtocol or CommandClasses.ZWaveLongRange or CommandClasses.Hail
                    or CommandClasses.ManufacturerProprietary ? (byte)0 : CcRegistry.ImplementedVersion(get.RequestedCc);
                return Answer(node, command, new VersionCommandClassReport(get.RequestedCc, version));
            case VersionCapabilitiesGet:
                return Answer(node, command, new VersionCapabilitiesReport(false));

            case ManufacturerSpecificGet:
                return Answer(node, command, new ManufacturerSpecificReport(UnknownVendor, UnknownVendor, UnknownVendor));
            case ManufacturerSpecificDeviceSpecificGet:
                return Answer(node, command, new ManufacturerSpecificDeviceSpecificReport(DeviceIdType.PseudoRandom,
                    "0x" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))));

            case SecurityCommandsSupportedGet:
                if (command.SecurityClass != SecurityClass.S0Legacy) return SupervisionStatus.Success; // never answered in plain
                return Answer(node, command, new SecurityCommandsSupportedReport(0, new CommandClassList(
                    node.HighestSecurityClass == SecurityClass.S0Legacy ? ControllerNodeInformation : [], [])));
            case Security2CommandsSupportedGet:
                if (command.SecurityClass is not { } used || !used.IsS2()) return SupervisionStatus.Success;
                return Answer(node, command, new Security2CommandsSupportedReport(used == node.HighestSecurityClass ? SecurelySupported : []));

            case TimeTimeGet:
                var time = Host.Time.GetLocalNow();
                return Answer(node, command, new TimeTimeReport((byte)time.Hour, (byte)time.Minute, (byte)time.Second));
            case TimeDateGet:
                var date = Host.Time.GetLocalNow();
                return Answer(node, command, new TimeDateReport((ushort)date.Year, (byte)date.Month, (byte)date.Day));
            case TimeTimeOffsetGet:
                var dst = DstInfo.For(Host.Time.LocalTimeZone, Host.Time.GetUtcNow().UtcDateTime);
                return Answer(node, command, new TimeTimeOffsetReport(dst.StandardOffset, dst.DstOffset, dst.StartDate, dst.EndDate));

            case AssociationSupportedGroupingsGet:
                return Answer(node, command, new AssociationSupportedGroupingsReport(1));
            case AssociationGet:
                // Every group is answered with the lifeline, the only one there is.
                return Answer(node, command, new AssociationReport(1, MaxControllerAssociations,
                    [.. ControllerAssociations.Where(a => a.Endpoint is null).Select(a => a.NodeId)]));
            case AssociationSpecificGroupGet:
                return Answer(node, command, new AssociationSpecificGroupReport(0));
            case AssociationSet set:
                return AddAssociations(set.GroupId, set.NodeIds.Select(n => new ControllerAssociation(n)));
            case AssociationRemove remove:
                return RemoveAssociations(remove.GroupId, a => a.Endpoint is null && (remove.NodeIds is not { Count: > 0 } || remove.NodeIds.Contains(a.NodeId)));

            case MultiChannelAssociationSupportedGroupingsGet:
                return Answer(node, command, new MultiChannelAssociationSupportedGroupingsReport(1));
            case MultiChannelAssociationGet:
                var own = ControllerAssociations;
                return Answer(node, command, new MultiChannelAssociationReport(1, MaxControllerAssociations,
                    [.. own.Where(a => a.Endpoint is null).Select(a => a.NodeId)],
                    [.. own.Where(a => a.Endpoint is not null).Select(a => new EndpointAddress(a.NodeId, a.Endpoint!.Value))]));
            case MultiChannelAssociationSet set:
                return AddAssociations(set.GroupId, set.NodeIds.Select(n => new ControllerAssociation(n))
                    .Concat(set.Endpoints.Select(e => new ControllerAssociation(e.NodeId, e.Endpoint))));
            case MultiChannelAssociationRemove remove:
                var all = remove.NodeIds is not { Count: > 0 } && remove.Endpoints is not { Count: > 0 };
                return RemoveAssociations(remove.GroupId, a => all || (a.Endpoint is null
                    ? remove.NodeIds?.Contains(a.NodeId) == true
                    : remove.Endpoints?.Any(e => e.NodeId == a.NodeId && e.Endpoint == a.Endpoint) == true));

            case AssociationGroupInfoNameGet get:
                return get.GroupId == 1 ? Answer(node, command, new AssociationGroupInfoNameReport(1, "Lifeline")) : SupervisionStatus.Success;
            case AssociationGroupInfoInfoGet get:
                return get.ListMode || get.GroupId == 1
                    ? Answer(node, command, new AssociationGroupInfoInfoReport(get.ListMode, false,
                        [new AssociationGroupInfoEntry(1, new AssociationGroupInfo(0, AssociationGroupInfoProfiles.GeneralLifeline, 0))]))
                    : SupervisionStatus.Success;
            case AssociationGroupInfoCommandListGet get:
                return get.GroupId == 1
                    ? Answer(node, command, new AssociationGroupInfoCommandListReport(1, new Dictionary<CommandClasses, IReadOnlyList<byte>>
                    {
                        [CommandClasses.DeviceResetLocally] = [DeviceResetLocallyCc.Notification],
                    }))
                    : SupervisionStatus.Success;

            case IndicatorSupportedGet get:
                // 0 asks for the first indicator; unknown ones are answered with zeros.
                return Answer(node, command, get.IndicatorId is 0 or IndicatorNodeIdentify
                    ? new IndicatorSupportedReport(IndicatorNodeIdentify, 0, [0x03, 0x04, 0x05])
                    : new IndicatorSupportedReport(0, 0, []));
            case IndicatorGet get:
                return Answer(node, command, get.IndicatorId switch
                {
                    IndicatorNodeIdentify => new IndicatorReport(IdentifyValues()),
                    { } other => new IndicatorReport([new IndicatorObject(other, 0, 0)]),
                    null => new IndicatorReport((byte)0),
                });
            case IndicatorDescriptionGet get:
                // Only manufacturer-defined indicators have a description, and there are none.
                return Answer(node, command, new IndicatorDescriptionReport(get.IndicatorId, ""));
            case IndicatorSet set:
                if (set.Values is [{ IndicatorId: IndicatorNodeIdentify, PropertyId: 0x03 }, { IndicatorId: IndicatorNodeIdentify, PropertyId: 0x04 },
                    { IndicatorId: IndicatorNodeIdentify, PropertyId: 0x05 }])
                {
                    lock (_roleLock) _identifyValues = set.Values;
                    _log.Info($"Z-Wave: node {node.Id} asks the controller to identify itself");
                    Raise(() => IdentifyRequested?.Invoke(node), nameof(IdentifyRequested));
                }
                return SupervisionStatus.Success;

            case PowerlevelSet set:
                if (!Enum.IsDefined(set.Powerlevel)) return SupervisionStatus.Fail;
                // The power is not really lowered (the spec allows that), but it is reported as if it were.
                lock (_roleLock) _powerlevel = (set.Powerlevel, Host.Time.GetUtcNow() + TimeSpan.FromSeconds(set.Timeout ?? 0));
                return SupervisionStatus.Success;
            case PowerlevelGet:
                (Powerlevel Level, DateTimeOffset Until) power;
                lock (_roleLock) power = _powerlevel;
                var left = Math.Round((power.Until - Host.Time.GetUtcNow()).TotalSeconds);
                return Answer(node, command, left < 0 || power.Level == Powerlevel.NormalPower
                    ? new PowerlevelReport(Powerlevel.NormalPower)
                    : new PowerlevelReport(power.Level, (byte)Math.Min(left, 255)));
            case PowerlevelTestNodeSet set:
                return StartPowerlevelTest(node, set);
            case PowerlevelTestNodeGet:
                (byte Node, bool InProgress, ushort Acknowledged)? test;
                lock (_roleLock) test = _powerlevelTest;
                return Answer(node, command, test is not { } t
                    ? new PowerlevelTestNodeReport(0, PowerlevelTestStatus.Success, 0)
                    : new PowerlevelTestNodeReport(t.Node, t.InProgress ? PowerlevelTestStatus.InProgress
                        : t.Acknowledged > 0 ? PowerlevelTestStatus.Success : PowerlevelTestStatus.Failed, t.Acknowledged));
            default:
                return null;
        }
    }

    /// <summary>Sends a report back the way the question came: same endpoint, security class and CRC-16. Not awaited.</summary>
    private SupervisionStatus Answer(ZWaveNode node, CommandClass question, CommandClass report)
    {
        report.NodeId = node.Id;
        report.EndpointIndex = question.EndpointIndex;
        var crc = question.Encapsulation.HasFlag(EncapsulationFlags.Crc16);
        // Not awaited: an encrypted answer may wait for a nonce, which only the receive loop delivers.
        _ = Task.Run(() => SendReplyAsync(node.Id, report, question.SecurityClass ?? SecurityClass.None, crc), CancellationToken.None);
        return SupervisionStatus.Success;
    }

    private VersionReport OwnVersion()
    {
        var library = typeof(ZWaveDriver).Assembly.GetName().Version ?? new Version(1, 0);
        var major = Math.Min(library.Major, 255).ToString(CultureInfo.InvariantCulture);
        var minor = Math.Min(library.Minor, 255).ToString(CultureInfo.InvariantCulture);
        // Controllers without GetProtocolVersion (500 series) give the library version, e.g. "Z-Wave 6.07".
        var protocol = (Identity?.ProtocolVersion ?? "0.0").Split(' ')[^1];
        // Firmware 0 is the Z-Wave chip, firmware 1 this library.
        return new VersionReport(ZWaveLibraryType.StaticController, protocol,
            [Identity?.FirmwareVersion ?? "0.0", $"{major}.{minor}"], 0);
    }

    private IReadOnlyList<IndicatorObject> IdentifyValues()
    {
        lock (_roleLock)
            return _identifyValues ??
            [
                new IndicatorObject(IndicatorNodeIdentify, 0x03, 0), new IndicatorObject(IndicatorNodeIdentify, 0x04, 0),
                new IndicatorObject(IndicatorNodeIdentify, 0x05, 0),
            ];
    }

    private SupervisionStatus AddAssociations(int groupId, IEnumerable<ControllerAssociation> destinations)
    {
        if (groupId != 1) return SupervisionStatus.Fail;
        List<ControllerAssociation> wanted = [.. destinations];
        return ChangeAssociations(old => [.. old.Union(wanted)]) ? SupervisionStatus.Success : SupervisionStatus.Fail;
    }

    private SupervisionStatus RemoveAssociations(int? groupId, Predicate<ControllerAssociation> match)
    {
        // Group 0 (or none) means all groups, which is the same here; other groups do not exist.
        if (groupId is null or 0 or 1) ChangeAssociations(old => [.. old.Where(a => !match(a))]);
        return SupervisionStatus.Success;
    }

    /// <summary>Changes the controller's lifeline group; false when it would hold too many destinations.</summary>
    private bool ChangeAssociations(Func<List<ControllerAssociation>, List<ControllerAssociation>> change)
    {
        lock (_roleLock)
        {
            var updated = change(_associations);
            if (updated.Count > MaxControllerAssociations) return false;
            if (updated.SequenceEqual(_associations)) return true;
            _associations = updated;
        }
        Raise(() => ControllerAssociationsChanged?.Invoke(), nameof(ControllerAssociationsChanged));
        return true;
    }

    private SupervisionStatus StartPowerlevelTest(ZWaveNode node, PowerlevelTestNodeSet set)
    {
        if (!Enum.IsDefined(set.Powerlevel) || set.TestFrameCount is < 1 or > MaxPowerlevelTestFrames
            || set.TestNodeId == Context.OwnNodeId || !_nodes.ContainsKey(set.TestNodeId)) return SupervisionStatus.Fail;
        lock (_roleLock)
        {
            if (_powerlevelTest is { InProgress: true }) return SupervisionStatus.Fail; // others must not keep restarting it
            _powerlevelTest = (set.TestNodeId, true, 0);
        }
        var token = _cts?.Token ?? CancellationToken.None;
        _ = Task.Run(async () =>
        {
            ushort acknowledged = 0;
            try
            {
                for (var i = 0; i < set.TestFrameCount && !token.IsCancellationRequested; i++)
                {
                    var r = await SendTestFrameAsync(set.TestNodeId, set.Powerlevel, token).ConfigureAwait(false);
                    if (r.IsFailure) break; // the controller cannot send test frames
                    if (r.Value != TransmitStatus.Ok) continue;
                    acknowledged++;
                    lock (_roleLock) _powerlevelTest = (set.TestNodeId, true, acknowledged);
                }
            }
            finally
            {
                lock (_roleLock) _powerlevelTest = (set.TestNodeId, false, acknowledged);
            }
            Answer(node, set, new PowerlevelTestNodeReport(set.TestNodeId,
                acknowledged > 0 ? PowerlevelTestStatus.Success : PowerlevelTestStatus.Failed, acknowledged));
        }, CancellationToken.None);
        return SupervisionStatus.Success;
    }

    /// <summary>Tells the controller's lifeline that it leaves the network (before a hard reset).</summary>
    private async Task NotifyResetAsync(CancellationToken ct)
    {
        foreach (var a in ControllerAssociations)
        {
            var r = await SendCommandAsync(new DeviceResetLocallyNotification { NodeId = a.NodeId, EndpointIndex = a.Endpoint ?? 0 },
                new SendCommandOptions { MaxSendAttempts = 1, SendEvenIfAsleep = true }, ct).ConfigureAwait(false);
            if (r.IsFailure) _log.Debug($"Z-Wave: node {a.NodeId} was not told about the reset: {r.Error!.Message}");
        }
        ChangeAssociations(_ => []);
    }

    private void Raise(Action raise, string name)
    {
        try
        {
            raise();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error($"Z-Wave: a {name} handler threw", ex);
        }
    }
}
