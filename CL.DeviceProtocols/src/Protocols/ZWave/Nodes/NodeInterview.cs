using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Nodes;

/// <summary>
/// The generic node interview: protocol info, node information, security classes, then every CC on the root device and
/// on each endpoint in dependency order, Basic last. No device configuration is used.
/// </summary>
/// <remarks>
/// Ported from zwave-js <c>node/Node.ts</c> (<c>interviewInternal</c>, <c>queryProtocolInfo</c>, <c>queryNodeInfo</c>,
/// <c>interviewCCs</c>) and the Security/Security 2 interviews. Stages that already completed (from the cache) are
/// skipped, as zwave-js resumes at the stored <c>interviewStage</c>.
/// </remarks>
public sealed class NodeInterview(ZWaveDriver driver)
{
    // Interviewed first on the root device, in this order (zwave-js interviewCCs).
    private static readonly CommandClasses[] RootFirst = [CommandClasses.ManufacturerSpecific, CommandClasses.Version, CommandClasses.WakeUp];

    // Handled separately or never interviewed generically.
    private static readonly HashSet<CommandClasses> NotGeneric =
    [
        CommandClasses.Security, CommandClasses.Security2, CommandClasses.Basic, CommandClasses.NoOperation,
        CommandClasses.MultiCommand, CommandClasses.CRC16Encapsulation, CommandClasses.TransportService,
    ];

    /// <summary>Command classes that switch or set something (zwave-js <c>actuatorCCs</c>, and one it does not have).</summary>
    internal static readonly HashSet<CommandClasses> ActuatorCcs =
    [
        CommandClasses.BarrierOperator, CommandClasses.BinarySwitch, CommandClasses.ColorSwitch, CommandClasses.DoorLock,
        CommandClasses.MultilevelSwitch, CommandClasses.SimpleAVControl, CommandClasses.SoundSwitch, CommandClasses.ThermostatSetpoint,
        CommandClasses.ThermostatMode, CommandClasses.WindowCovering, CommandClasses.MoveToPositionWindowCovering,
    ];

    /// <summary>Command classes that measure or detect something (zwave-js <c>sensorCCs</c>).</summary>
    internal static readonly HashSet<CommandClasses> SensorCcs =
    [
        CommandClasses.AlarmSensor, CommandClasses.Battery, CommandClasses.BinarySensor, CommandClasses.EnergyProduction, CommandClasses.Meter,
        CommandClasses.MultilevelSensor, CommandClasses.Notification, CommandClasses.PulseMeter,
    ];

    private const int DetectAttempts = 3;
    private static readonly TimeSpan DetectRetryDelay = TimeSpan.FromMilliseconds(500);

    private ILogger Log => driver.Logger;

    /// <summary>Interviews a node, resuming after the last completed stage.</summary>
    public async Task<Result> InterviewAsync(ZWaveNode node, CancellationToken cancellationToken = default)
    {
        if (node.Id == driver.Context.OwnNodeId) return Result.Success();
        if (!driver.TryBeginInterview(node.Id)) return Result.Success(); // one is running already; it carries on
        // Also ends with the driver. Otherwise every question still open would fail at once, and the node would count as ready.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, driver.Stopping);
        try
        {
            return await InterviewCoreAsync(node, linked.Token).ConfigureAwait(false);
        }
        catch (NodeLostException)
        {
            return driver.Host.IsRunning
                ? Error.Timeout(DeviceProtocolsErrors.Timeout, $"Node {node.Id} stopped answering; its interview continues when it is back.")
                : Error.Unavailable(DeviceProtocolsErrors.NotConnected, $"The connection to the controller was lost during the interview of node {node.Id}.");
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            return Error.Unavailable(DeviceProtocolsErrors.Cancelled, $"The interview of node {node.Id} was stopped; it starts over from its last completed stage.");
        }
        finally
        {
            driver.EndInterview(node.Id);
        }
    }

    // The node or the controller is gone: what is still to be asked would be recorded as "not supported".
    private sealed class NodeLostException : Exception;

    private void ThrowIfLost(ZWaveNode node, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (node.Status == NodeStatus.Dead || !driver.Host.IsRunning) throw new NodeLostException();
    }

    private async Task<Result> InterviewCoreAsync(ZWaveNode node, CancellationToken cancellationToken)
    {
        Log.Info($"Z-Wave: interviewing node {node.Id} (stage {node.InterviewStage})");
        node.KeepAwake = true;
        var steps = new Steps(driver, node);
        try
        {
            if (node.InterviewStage < InterviewStage.ProtocolInfo)
            {
                var r = await QueryProtocolInfoAsync(node, cancellationToken).ConfigureAwait(false);
                if (r.IsFailure) return r;
            }
            if (node.InterviewStage < InterviewStage.NodeInfo)
            {
                steps.At(0.02, "What kind of device it is", node.IsSleeping && node.Status != NodeStatus.Awake);
                var r = await QueryNodeInfoAsync(node, cancellationToken).ConfigureAwait(false);
                if (r.IsFailure) return r;
            }
            if (node.InterviewStage < InterviewStage.CommandClasses)
            {
                var r = await InterviewCcsAsync(node, steps, cancellationToken).ConfigureAwait(false);
                if (r.IsFailure) return r;
            }
            if (node.Link is { } device)
            {
                steps.At(0.97, "Last things");
                try
                {
                    await device.OnInterviewCompleteAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                {
                    Log.Error($"Z-Wave: device \"{device.Device.Info.FullName}\" of node {node.Id} failed after the interview", ex);
                }
            }
            node.InterviewStage = InterviewStage.Complete;
            Log.Info($"Z-Wave: node {node.Id} interview complete");
            driver.ReportReading(node, new(ReadingState.Read, 1));
            driver.MarkReady(node);
            return Result.Success();
        }
        finally
        {
            node.KeepAwake = false;
            driver.ReleaseKeepAwake(node);
        }
    }

    /// <summary>
    /// Reads the protocol info from the controller if the node has none yet (it never waits for the node), so the caller
    /// knows whether the node sleeps before it starts the interview.
    /// </summary>
    public Task<Result> EnsureProtocolInfoAsync(ZWaveNode node, CancellationToken cancellationToken = default) =>
        node.InterviewStage >= InterviewStage.ProtocolInfo || node.Id == driver.Context.OwnNodeId
            ? Task.FromResult(Result.Success())
            : QueryProtocolInfoAsync(node, cancellationToken);

    private async Task<Result> QueryProtocolInfoAsync(ZWaveNode node, CancellationToken ct)
    {
        var info = await driver.Host.SendAsync(new GetNodeProtocolInfoRequest(node.Id), ct).ConfigureAwait(false);
        if (info.IsFailure) return info.Error!;
        node.Protocol = info.Value!.Protocol;
        node.DeviceClass = info.Value.DeviceClass;
        if (node.Status == NodeStatus.Unknown) driver.SetStatus(node, node.IsSleeping ? NodeStatus.Asleep : NodeStatus.Alive);
        Log.Debug($"Z-Wave: node {node.Id} is {(node.IsSleeping ? "sleeping" : node.Protocol.IsListening ? "listening" : "FLiRS")}, {node.DeviceClass}");
        node.InterviewStage = InterviewStage.ProtocolInfo;
        return Result.Success();
    }

    private async Task<Result> QueryNodeInfoAsync(ZWaveNode node, CancellationToken ct)
    {
        var awake = await driver.WaitForWakeUpAsync(node, ct, driver.WakeUpTimeout(node)).ConfigureAwait(false);
        if (awake.IsFailure) return awake;
        var nif = await driver.Host.SendAsync(new RequestNodeInfoRequest(node.Id), ct).ConfigureAwait(false);
        if (nif.IsFailure)
        {
            // A node that does not answer a ping either is dead: the interview continues when it is back.
            if (node.CanBeReached) _ = await driver.PingNodeAsync(node.Id, ct).ConfigureAwait(false);
            return nif.Error!;
        }
        if (nif.Value is not ApplicationUpdateNodeInfo update)
            return Error.Timeout(DeviceProtocolsErrors.Timeout, $"Node {node.Id} did not send its node information.");
        ApplyNodeInfo(node, update.Node);
        node.InterviewStage = InterviewStage.NodeInfo;
        return Result.Success();
    }

    /// <summary>Records the CCs of a node information frame on the root device.</summary>
    public static void ApplyNodeInfo(ZWaveNode node, NodeUpdatePayload payload)
    {
        node.DeviceClass = payload.DeviceClass;
        // Basic must not be listed; whether a node has it is found out at the end of the interview.
        foreach (var cc in payload.CommandClasses.Supported.Where(c => c != CommandClasses.Basic)) node.UpdateCc(cc, s => s with { IsSupported = true });
        foreach (var cc in payload.CommandClasses.Controlled.Where(c => c != CommandClasses.Basic)) node.UpdateCc(cc, s => s with { IsControlled = true });
    }

    private async Task<Result> InterviewCcsAsync(ZWaveNode node, Steps steps, CancellationToken ct)
    {
        steps.At(0.05, "Security");
        await DetectSecurityAsync(node, 0, ct).ConfigureAwait(false);
        DropRedundant(node, 0);

        steps.Plan(node.SupportedCcs(0).Count);
        foreach (var cc in RootFirst.Where(c => node.Supports(c)))
        {
            steps.Next(cc);
            await InterviewCcAsync(node, 0, cc, ct).ConfigureAwait(false);
            // Which device it is may depend on the firmware, which only Version tells.
            if (cc == CommandClasses.ManufacturerSpecific) driver.AttachDevice(node, firmwareMayFollow: node.Supports(CommandClasses.Version));
            else if (cc == CommandClasses.Version) driver.AttachDevice(node);
        }
        driver.AttachDevice(node);
        ApplyClassQuirks(node);
        // A command class that was only added now.
        if (node.Part?.Quirks.Adds(CommandClasses.WakeUp, 0) == true) await InterviewCcAsync(node, 0, CommandClasses.WakeUp, ct).ConfigureAwait(false);
        if (!node.Supports(CommandClasses.Version)) AssumeVersions(node, 0);

        var rest = Order(node, 0).Where(c => !RootFirst.Contains(c)).ToList();
        steps.Plan(rest.Count);
        foreach (var cc in rest)
        {
            steps.Next(cc);
            await InterviewCcAsync(node, 0, cc, ct).ConfigureAwait(false);
        }

        ApplyEndpoints(node);
        steps.Plan(node.EndpointIndexes.Sum(ep => node.SupportedCcs(ep).Count));
        foreach (var ep in node.EndpointIndexes)
        {
            await DetectSecurityAsync(node, ep, ct).ConfigureAwait(false);
            DropRedundant(node, ep);
            // Asks the root device for the versions it does not know itself; for the others endpoints use the root's.
            if (node.Supports(CommandClasses.Version)) await InterviewCcAsync(node, ep, CommandClasses.Version, ct).ConfigureAwait(false);
            else AssumeVersions(node, ep);
            ApplyClassQuirks(node, ep);
            foreach (var cc in Order(node, ep).Where(c => c != CommandClasses.Version))
            {
                steps.Next(cc, ep);
                await InterviewCcAsync(node, ep, cc, ct).ConfigureAwait(false);
            }
        }

        // Basic last. Nodes do not list it, so it is tried wherever it may exist; no answer means it does not.
        foreach (var ep in (byte[])[0, .. node.EndpointIndexes])
        {
            var quirks = node.Part?.Quirks ?? Devices.DeviceQuirks.None;
            if (!quirks.Removes(CommandClasses.Basic, ep) && (quirks.Adds(CommandClasses.Basic, ep) || MaySupportBasic(node, ep)))
            {
                node.UpdateCc(CommandClasses.Basic, s => s with { IsSupported = true }, ep);
                await InterviewCcAsync(node, ep, CommandClasses.Basic, ct).ConfigureAwait(false);
            }
            else if (node.Supports(CommandClasses.Basic, ep))
            {
                node.UpdateCc(CommandClasses.Basic, s => s with { IsSupported = false }, ep);
            }
        }

        ApplyClassQuirks(node);
        node.InterviewStage = InterviewStage.CommandClasses;
        return Result.Success();
    }

    // Tells how far it is. How much there is to ask comes out bit by bit, so each part gets a share of what is left, and it never goes back.
    private sealed class Steps(ZWaveDriver driver, ZWaveNode node)
    {
        private double _now, _step;

        public void At(double progress, string step, bool waits = false)
        {
            _now = Math.Max(_now, progress);
            driver.ReportReading(node, waits ? new(ReadingState.WaitingToWake) : new(ReadingState.Reading, _now, step));
        }

        /// <summary>So many questions are next. They take most of what is left; there may be outputs after them.</summary>
        public void Plan(int questions) => _step = questions == 0 ? 0 : (0.95 - _now) * 0.75 / questions;

        public void Next(CommandClasses cc, byte endpoint = 0)
        {
            var step = cc switch
            {
                CommandClasses.ManufacturerSpecific => "Which product it is",
                CommandClasses.Version => "Firmware",
                CommandClasses.WakeUp => "When it wakes up",
                CommandClasses.Configuration => "Settings",
                CommandClasses.Association or CommandClasses.MultiChannelAssociation or CommandClasses.AssociationGroupInformation => "Who it reports to",
                CommandClasses.MultiChannel => "Outputs",
                CommandClasses.Battery => "Battery",
                CommandClasses.Meter => "Meter",
                CommandClasses.Notification or CommandClasses.AlarmSensor or CommandClasses.BinarySensor => "What it detects",
                CommandClasses.MultilevelSensor => "What it measures",
                CommandClasses.CentralScene => "Buttons",
                CommandClasses.UserCode or CommandClasses.UserCredential or CommandClasses.EntryControl => "Codes",
                CommandClasses.ThermostatMode or CommandClasses.ThermostatSetpoint => "Temperatures",
                _ => "What it can do",
            };
            driver.ReportReading(node, new(ReadingState.Reading, _now, endpoint == 0 ? step : $"{step}, output {endpoint}"));
            _now = Math.Min(0.95, _now + _step);
        }
    }

    /// <summary>
    /// Adds the command classes a device does not tell about, and removes those that do not work (zwave-js
    /// <c>applyCommandClassesCompatFlag</c>).
    /// </summary>
    /// <param name="node">The node.</param>
    /// <param name="only">One endpoint, or null for all that exist.</param>
    internal static void ApplyClassQuirks(ZWaveNode node, byte? only = null)
    {
        if (node.Part?.Quirks is not { } quirks) return;
        List<byte> endpoints = only is { } one ? [one] : [0, .. node.EndpointIndexes];
        foreach (var a in quirks.AddedClasses.Where(a => endpoints.Contains(a.Endpoint)))
        {
            node.UpdateCc(a.CommandClass, s => s with
            {
                IsSupported = s.IsSupported || a.IsSupported,
                IsControlled = s.IsControlled || a.IsControlled,
                Secure = s.Secure || a.IsSecure,
                Version = a.Version ?? Math.Max(s.Version, (byte)1),
            }, a.Endpoint);
        }
        foreach (var ep in endpoints)
        {
            foreach (var r in quirks.RemovedClasses.Where(r => r.Endpoints.Contains(ep))) node.RemoveCc(r.CommandClass, ep);
        }
    }

    // Window Covering does all that Multilevel Switch does, and more precisely: the latter must not be offered next to it.
    private static void DropRedundant(ZWaveNode node, byte endpoint)
    {
        if (node.Supports(CommandClasses.WindowCovering, endpoint) && node.Supports(CommandClasses.MultilevelSwitch, endpoint))
            node.RemoveCc(CommandClasses.MultilevelSwitch, endpoint);
    }

    // Without the Version command class the versions cannot be asked: assume what we implement, as zwave-js does.
    private static void AssumeVersions(ZWaveNode node, byte endpoint)
    {
        foreach (var cc in node.CommandClasses.Where(c => c.Key.Endpoint == endpoint && c.Value.Version == 0).Select(c => c.Key.Cc).ToList())
            node.UpdateCc(cc, s => s with { Version = node.DefinitionOf(cc)?.ImplementedVersion ?? 0 }, endpoint);
    }

    /// <summary>
    /// Whether an endpoint may have Basic (zwave-js <c>maySupportBasicCC</c>): not next to a command class that
    /// does the same better, and not for device classes that rule it out.
    /// </summary>
    internal static bool MaySupportBasic(ZWaveNode node, byte endpoint)
    {
        if (ActuatorCcs.Any(cc => node.Supports(cc, endpoint))) return false;
        var deviceClass = endpoint == 0 ? node.DeviceClass : node.GetValue(MultiChannelCc.EndpointDeviceClass(endpoint)) as DeviceClass?;
        return deviceClass is not ({ Generic: 0x01 or 0x31 } or { Generic: 0x02, Specific: 0x07 } or { Generic: 0x07, Specific: 0x01 }
            or { Generic: 0x0F, Specific: 0x01 or 0x03 } or { Generic: 0x18, Specific: 0x01 } or { Generic: 0x21, Specific: 0x01 }
            or { Generic: 0x40, Specific: 0x0B });
    }

    /// <summary>Creates endpoint CC entries from the Multi Channel interview results.</summary>
    private static void ApplyEndpoints(ZWaveNode node)
    {
        if (node.GetValue(MultiChannelCc.EndpointIndizes) is not byte[] endpoints) return;
        foreach (var ep in endpoints)
        {
            if (node.GetValue(MultiChannelCc.EndpointCcs(ep)) is not IEnumerable<CommandClasses> ccs) continue;
            foreach (var cc in ccs) node.UpdateCc(cc, s => s with { IsSupported = true }, ep);
        }
    }

    /// <summary>CCs of an endpoint with an interviewer, in dependency order (zwave-js topological sort).</summary>
    public static IReadOnlyList<CommandClasses> Order(ZWaveNode node, byte endpoint)
    {
        var candidates = node.SupportedCcs(endpoint)
            .Where(c => !NotGeneric.Contains(c) && node.DefinitionOf(c)?.Interviewer is not null)
            .ToHashSet();
        var ordered = new List<CommandClasses>();
        var visiting = new HashSet<CommandClasses>();
        void Visit(CommandClasses cc)
        {
            if (ordered.Contains(cc) || !visiting.Add(cc)) return; // already placed, or a cycle: break it
            foreach (var dep in node.DefinitionOf(cc)!.Interviewer!.DependsOn.Where(candidates.Contains)) Visit(dep);
            ordered.Add(cc);
        }
        foreach (var cc in candidates.OrderBy(c => (ushort)c)) Visit(cc);
        return ordered;
    }

    private async Task InterviewCcAsync(ZWaveNode node, byte endpoint, CommandClasses cc, CancellationToken ct)
    {
        var interviewer = node.DefinitionOf(cc)?.Interviewer;
        if (interviewer is null) return;
        if (driver.RunDeviceHook(node, d => d.Part.SkipInterview(cc, endpoint)))
        {
            Log.Debug($"Z-Wave: node {node.Id} endpoint {endpoint}: {cc} interview skipped by the device");
            return;
        }
        var context = new NodeInterviewContext(driver, node, endpoint, cc);
        try
        {
            var r = await interviewer.InterviewAsync(context, ct).ConfigureAwait(false);
            ThrowIfLost(node, ct);
            if (r.IsFailure) Log.Debug($"Z-Wave: node {node.Id} endpoint {endpoint}: {cc} interview failed: {r.Error!.Message}");
            if (cc == CommandClasses.Notification) driver.ApplyNotificationQuirks(node, endpoint);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not NodeLostException and not OutOfMemoryException)
        {
            Log.Error($"Z-Wave: node {node.Id} endpoint {endpoint}: {cc} interview threw", ex);
        }
    }

    /// <summary>
    /// Finds the granted security classes (root device) or the secure CCs of an endpoint: S2 Commands Supported Get with
    /// each class that is not known to be missing, then S0 (zwave-js Security2CC/SecurityCC interview).
    /// </summary>
    private async Task DetectSecurityAsync(ZWaveNode node, byte endpoint, CancellationToken ct)
    {
        var ctx = driver.Context;
        var probe = new SendCommandOptions { ReportTimeout = TimeSpan.FromSeconds(3) };

        if (node.Supports(CommandClasses.Security2) && ctx.SecurityManager2For(node.Id) is { } m)
        {
            var classes = endpoint == 0
                ? SecurityClasses.Order.Where(c => SecurityClasses.IsS2(c) && node.HasSecurityClass(c) != false && m.HasKeysFor(c)).ToList()
                : node.HighestSecurityClass is { } h && SecurityClasses.IsS2(h) ? [h] : [];
            // A class the node is known to have must not be forgotten because an answer got lost: ask again, and keep it.
            var known = node.HighestSecurityClass is { } highest && SecurityClasses.IsS2(highest) ? highest : (SecurityClass?)null;
            if (known is { } only && endpoint == 0) classes = [.. classes.Where(c => c == only)];
            foreach (var c in classes)
            {
                Result<CommandClass?> r;
                for (var attempt = 1; ; attempt++)
                {
                    r = await driver.SendCommandAsync(new Security2CommandsSupportedGet { NodeId = node.Id, EndpointIndex = endpoint },
                        probe with { SecurityClass = c }, ct).ConfigureAwait(false);
                    if (r.IsSuccess || known is null || endpoint != 0 || attempt == DetectAttempts || r.Error!.Code == DeviceProtocolsErrors.Cancelled) break;
                    await Task.Delay(DetectRetryDelay, driver.Host.Time, ct).ConfigureAwait(false);
                }
                if (!r.IsSuccess) ThrowIfLost(node, ct); // no answer then says nothing about the class
                if (r.IsSuccess && r.Value is Security2CommandsSupportedReport report)
                {
                    MarkSecure(node, endpoint, report.SupportedCommandClasses);
                    if (endpoint == 0)
                    {
                        node.SetSecurityClass(c, true);
                        // Lower classes are not "missing"; the highest granted class is what matters for sending.
                        Log.Info($"Z-Wave: node {node.Id} uses {c}");
                        foreach (var lower in SecurityClasses.Order.Where(o => o != c && node.HasSecurityClass(o) is null)) node.SetSecurityClass(lower, false);
                    }
                    return;
                }
                if (endpoint == 0 && known is null) node.SetSecurityClass(c, false);
            }
            if (known is not null)
            {
                // Without the list, plain commands would most likely be ignored: use security for all of the endpoint.
                if (endpoint > 0) foreach (var cc in node.SupportedCcs(endpoint)) node.UpdateCc(cc, s => s with { Secure = true }, endpoint);
                Log.Warning($"Z-Wave: node {node.Id} endpoint {endpoint} did not say which command classes it supports with {known}");
                return;
            }
        }

        var s0Possible = endpoint == 0 ? node.HasSecurityClass(SecurityClass.S0Legacy) != false : node.HighestSecurityClass == SecurityClass.S0Legacy;
        if (node.Supports(CommandClasses.Security) && ctx.SecurityManagerS0 is not null && s0Possible && node.HighestSecurityClass is null or SecurityClass.S0Legacy or SecurityClass.None)
        {
            var known = node.HasSecurityClass(SecurityClass.S0Legacy) == true;
            Result<CommandClass?> r;
            for (var attempt = 1; ; attempt++)
            {
                r = await driver.SendCommandAsync(new SecurityCommandsSupportedGet { NodeId = node.Id, EndpointIndex = endpoint },
                    probe with { SecurityClass = SecurityClass.S0Legacy, ReportTimeout = TimeSpan.FromSeconds(5) }, ct).ConfigureAwait(false);
                if (r.IsSuccess || !known || endpoint != 0 || attempt == DetectAttempts || r.Error!.Code == DeviceProtocolsErrors.Cancelled) break;
                await Task.Delay(DetectRetryDelay, driver.Host.Time, ct).ConfigureAwait(false);
            }
            if (!r.IsSuccess) ThrowIfLost(node, ct); // no answer then says nothing about the class
            if (r.IsSuccess && r.Value is SecurityCommandsSupportedReport report)
            {
                MarkSecure(node, endpoint, report.CommandClasses.Supported);
                foreach (var cc in report.CommandClasses.Controlled)
                    node.UpdateCc(cc, s => s with { IsControlled = s.IsControlled || cc != CommandClasses.Basic, Secure = true }, endpoint);
                if (endpoint == 0)
                {
                    node.SetSecurityClass(SecurityClass.S0Legacy, true);
                    foreach (var other in SecurityClasses.Order.Where(o => node.HasSecurityClass(o) is null)) node.SetSecurityClass(other, false);
                    Log.Info($"Z-Wave: node {node.Id} uses S0");
                }
                return;
            }
        }

        if (endpoint == 0)
        {
            foreach (var c in SecurityClasses.Order.Where(c => node.HasSecurityClass(c) is null)) node.SetSecurityClass(c, false);
        }
    }

    private static void MarkSecure(ZWaveNode node, byte endpoint, IEnumerable<CommandClasses> ccs)
    {
        // Whether Basic is supported is found out at the end of the interview.
        foreach (var cc in ccs) node.UpdateCc(cc, s => s with { IsSupported = s.IsSupported || cc != CommandClasses.Basic, Secure = true }, endpoint);
    }
}

/// <summary>Connects a CC interviewer to a node endpoint through the driver.</summary>
internal sealed class NodeInterviewContext(ZWaveDriver driver, ZWaveNode node, byte endpoint, CommandClasses cc,
    MessagePriority priority = MessagePriority.Normal, ValueSource source = ValueSource.Report) : ICcInterviewContext
{
    public ushort NodeId => node.Id;
    public IDeviceInterviewOverrides? Device => node.Part;
    public byte EndpointIndex => endpoint;
    public CommandClasses CommandClass => cc;
    public byte Version => VersionOf(cc);
    public CcContext CcContext => driver.Context;
    public bool Supports(CommandClasses other) => node.Supports(other, endpoint);
    public IReadOnlyCollection<CommandClasses> SupportedCommandClasses => node.SupportedCcs(endpoint);
    public bool Controls(CommandClasses other) => node.GetCc(other, endpoint)?.IsControlled == true;

    public byte VersionOf(CommandClasses other)
    {
        var implemented = node.DefinitionOf(other)?.ImplementedVersion ?? 0;
        var v = node.GetVersion(other, endpoint);
        if (v == 0) v = 1;
        return implemented == 0 ? v : Math.Min(v, implemented);
    }

    public ICcInterviewContext? Root => endpoint == 0 ? null : new NodeInterviewContext(driver, node, 0, cc, priority, source);
    public bool IsFrequentListening => node.Protocol is { IsListening: false, FrequentListening: not FrequentListening.No };
    public bool IsListeningOrFlirs => node.CanBeReached;
    public IReadOnlyList<byte> EndpointIndexes => node.EndpointIndexes;

    public async Task<Result> SendAsync(CommandClass command, CancellationToken cancellationToken)
    {
        command.NodeId = node.Id;
        command.EndpointIndex = endpoint;
        var r = await driver.SendCommandAsync(command, new SendCommandOptions { NoReport = true, UseSupervision = true, Priority = priority }, cancellationToken).ConfigureAwait(false);
        return r.IsSuccess ? Result.Success() : r.Error!;
    }

    public Task<Result<TReport>> GetAsync<TReport>(CcGet<TReport> get, CancellationToken cancellationToken) where TReport : CommandClass
    {
        get.NodeId = node.Id;
        get.EndpointIndex = endpoint;
        return driver.GetAsync(get, priority == MessagePriority.Normal ? null : new SendCommandOptions { Priority = priority }, cancellationToken);
    }

    public object? GetValue(ValueId id) => node.GetValue(id);
    public void SetValue(ValueId id, object? value) => driver.StoreValue(node, new ValueUpdate(id, value), source);
    public void SetMetadata(ValueId id, ValueMetadata metadata) => node.SetMetadata(id, metadata);
    public void SetSupported(CommandClasses other, bool supported) => node.UpdateCc(other, s => s with { IsSupported = supported }, endpoint);
    public void SetVersion(CommandClasses other, byte version) => node.UpdateCc(other, s => s with { Version = version }, endpoint);
    public void Log(string message) => driver.Logger.Debug($"Z-Wave: node {node.Id} endpoint {endpoint} {cc}: {message}");
}
