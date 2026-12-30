using System.Globalization;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Mesh;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Library;

// The mesh as the map that every protocol has. The details of Z-Wave are in GetMeshSnapshot and AnalyzeMesh.
public sealed partial class ZWaveNetwork
{
    private static string AddressOf(ushort nodeId) => nodeId.ToString(CultureInfo.InvariantCulture);

    /// <inheritdoc/>
    public override bool HasMap => true;

    /// <inheritdoc/>
    public override Result<NetworkMap> GetMap()
    {
        if (_driver is not { Identity: not null } d) return NotConnected();
        var snapshot = d.GetMeshSnapshot();
        var analysis = MeshAnalyzer.Analyze(snapshot);
        var details = analysis.Nodes.ToDictionary(n => n.Id);
        return new NetworkMap(snapshot.At, analysis.Score,
        [
            .. snapshot.Nodes.Select(n =>
            {
                var more = details.GetValueOrDefault(n.Id);
                return new MapNode(AddressOf(n.Id), n.IsController ? "Controller" : d.Nodes.TryGetValue(n.Id, out var node) ? d.GetDevice(node).Name : n.Name)
                {
                    IsController = n.IsController, IsRepeater = n.IsRepeater, IsSleeping = n.IsSleeping, IsOnline = n.Status != NodeStatus.Dead,
                    Hops = more?.Hops, Score = more?.Score, Signal = Dbm(n.Statistics.Rssi), RoundTripMs = n.Statistics.RoundTripMs, LastSeen = n.LastSeen,
                };
            }),
        ],
        [
            .. analysis.Links.Select(l => new MapLink(l.Kind switch
            {
                MeshLinkKind.Main => MapLinkKind.Route,
                MeshLinkKind.Backup => MapLinkKind.Backup,
                MeshLinkKind.Failed => MapLinkKind.Failed,
                _ => MapLinkKind.Neighbor,
            }, AddressOf(l.From), AddressOf(l.To), Dbm(l.Rssi))),
        ],
        [
            .. analysis.Findings.Select(f => new MapFinding(f.Code, f.Severity switch
            {
                FindingSeverity.Problem => MapSeverity.Problem,
                FindingSeverity.Warning => MapSeverity.Warning,
                _ => MapSeverity.Info,
            }, [.. f.Nodes.Select(AddressOf)], f.Title, f.Why, f.Action switch
            {
                SuggestedAction.RefreshNeighbors => MapAction.Refresh,
                SuggestedAction.UpdateNeighbors or SuggestedAction.RebuildRoutes => MapAction.Repair,
                SuggestedAction.AddRepeater => MapAction.AddRepeater,
                SuggestedAction.MoveNode => MapAction.Move,
                SuggestedAction.CheckPower => MapAction.CheckPower,
                _ => MapAction.None,
            })),
        ]);
    }

    // 125 to 127 are not a strength: no signal, too strong to measure, not measured.
    private static int? Dbm(sbyte? rssi) => rssi is < 125 and var r ? r : null;

    /// <inheritdoc/>
    public override async Task<Result> RefreshMapAsync(CancellationToken cancellationToken = default)
    {
        var r = await RefreshNeighborsAsync(true, cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    /// <inheritdoc/>
    public override async Task<Result<LinkTest>> TestLinkAsync(Device device, CancellationToken cancellationToken = default)
    {
        if (NodeOf(device) is not { } node) return NotHere();
        var r = await TestLinkAsync(node.Id, 5, cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : new LinkTest(r.Value!.Sent, r.Value.Acknowledged, r.Value.AvgMs, Dbm(r.Value.Rssi));
    }

    /// <inheritdoc/>
    public override async Task<Result<RepairResult>> RepairAsync(IReadOnlyList<Device>? devices = null, IProgress<RepairProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var nodes = devices?.Select(NodeOf).ToList();
        if (nodes?.Contains(null) == true) return NotHere();
        var told = progress is null ? null : new Forward(p => progress.Report(new RepairProgress(p.Done, p.Total, p.NodeId is { } id ? AddressOf(id) : null, p.Message)));
        var r = await HealNetworkAsync(new HealOptions { Nodes = nodes is null ? null : [.. nodes.Select(n => n!.Id)] }, told, cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : new RepairResult(r.Value!.Succeeded,
            r.Value.Nodes.Where(n => n.Status is not (HealNodeStatus.Succeeded or HealNodeStatus.Skipped)).ToDictionary(n => AddressOf(n.NodeId), n => n.Message ?? n.Status.ToString()), r.Value.Cancelled);
    }

    /// <inheritdoc/>
    public override Task<Result> RefreshDeviceAsync(Device device, CancellationToken cancellationToken = default) =>
        NodeOf(device) is { } node ? RefreshAsync(node.Id, cancellationToken) : Task.FromResult<Result>(NotHere());

    private ZWaveNode? NodeOf(Device device) => device?.Link is ZWaveLink link && ReferenceEquals(link.Driver, _driver) ? link.Node : null;

    private static Error NotHere() => Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "The device is not in this network.");

    // In order and at once, unlike Progress<T>.
    private sealed class Forward(Action<HealProgress> report) : IProgress<HealProgress>
    {
        public void Report(HealProgress value) => report(value);
    }
}
