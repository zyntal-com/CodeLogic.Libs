using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;
using System.Collections.Concurrent;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Devices;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Transport;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

/// <summary>A command a node sent, unwrapped.</summary>
/// <param name="NodeId">The sender.</param>
/// <param name="Command">The innermost command (endpoint, security class and encapsulation flags set).</param>
/// <param name="Received">The command as received (outermost layer).</param>
/// <param name="Status">Receive status.</param>
public sealed record ReceivedCommand(ushort NodeId, CommandClass Command, CommandClass Received, ReceiveStatus Status);

/// <summary>
/// The CC layer on top of <see cref="SerialApiHost"/>: sends commands with the right encapsulation (Supervision, Multi
/// Channel, CRC-16 or S2/S0), runs the S2/S0 nonce exchanges, waits for reports, and turns received frames into
/// unwrapped commands (decrypting, answering nonce requests and Supervision, reassembling Transport Service datagrams).
/// </summary>
/// <remarks>
/// Ported from zwave-js <c>driver/Driver.ts</c> (<c>sendCommand</c>, <c>encapsulateCommands</c>, <c>handleRequest</c>,
/// <c>unwrapCommands</c>) and <c>MessageGenerators.ts</c> (<c>secureMessageGeneratorS2/S0</c>,
/// <c>maybeTransportServiceGenerator</c>). Generators are async methods here; a transaction holds the
/// <see cref="PriorityGate"/> while protocol replies go out without it.
/// </remarks>
public sealed partial class ZWaveDriver : IAsyncDisposable
{
    private readonly ILogger _log;
    private readonly PriorityGate _gate = new();
    private readonly ConcurrentDictionary<ushort, ZWaveNode> _nodes = new();
    private readonly List<Waiter> _waiters = [];
    private readonly Lock _waiterLock = new();
    private readonly ConcurrentDictionary<(ushort Node, byte Session), TransportServiceSession> _transportSessions = new();
    private readonly ConcurrentDictionary<ushort, SecurityCommandEncapsulation> _s0Partials = new();
    private CancellationTokenSource? _cts;
    private Task? _receiveLoop;
    private int _supervisionSession;

    // Updates of a supervised command that nobody waited for yet, by node and session.
    private readonly ConcurrentDictionary<(ushort Node, byte Session), SupervisionReport> _earlySupervision = new();

    private sealed record Waiter(Func<CommandClass, CommandClass, bool> Match, TaskCompletionSource<CommandClass> Tcs)
    {
        /// <summary>Counts the frames of a split report that arrived; each one restarts the timeout.</summary>
        public int Parts;
    }

    private readonly ConcurrentDictionary<(ushort Node, byte Endpoint, Type Type, int Session), List<CommandClass>> _partialReports = new();

    /// <summary>Creates a driver on a started host.</summary>
    public ZWaveDriver(SerialApiHost host, ZWaveDriverOptions? options = null, ILogger? logger = null)
    {
        Host = host;
        Options = options ?? new ZWaveDriverOptions();
        _log = logger ?? NullLogger.Instance;
        Context = new CcContext
        {
            GetSupportedVersion = (node, ep, cc) => _nodes.TryGetValue(node, out var n) ? n.GetVersion(cc, ep) : (byte)0,
            GetHighestSecurityClass = node => _nodes.TryGetValue(node, out var n) ? n.HighestSecurityClass : null,
            HasSecurityClass = (node, c) => _nodes.TryGetValue(node, out var n) ? n.HasSecurityClass(c) : null,
            SetSecurityClass = (node, c, granted) => GetOrAddNode(node).SetSecurityClass(c, granted),
            GetDefinition = (node, cc) => _nodes.TryGetValue(node, out var n) ? n.Part?.DefinitionFor(cc) : null,
            GetQuirks = node => _nodes.TryGetValue(node, out var n) ? QuirksOf(n) : DeviceQuirks.None,
        };
        UseNetworkKeys(Options.NetworkKeys, Options.LongRangeNetworkKeys);
        CommandReceived += OnFirmwareUpdateCommand;
    }

    /// <summary>The Serial API host.</summary>
    public SerialApiHost Host { get; }

    /// <summary>Settings.</summary>
    public ZWaveDriverOptions Options { get; }

    /// <summary>The CC encoding/parsing context.</summary>
    public CcContext Context { get; }

    /// <summary>The controller identity, after <see cref="StartAsync"/>.</summary>
    public ControllerIdentity? Identity { get; private set; }

    /// <summary>Known nodes.</summary>
    public IReadOnlyDictionary<ushort, ZWaveNode> Nodes => _nodes;

    /// <summary>Transactions waiting for the queue.</summary>
    public int QueueLength => _gate.Waiting;

    /// <summary>A node sent a command (after unwrapping and protocol handling).</summary>
    public event Action<ReceivedCommand>? CommandReceived;

    /// <summary>Another unsolicited Serial API message arrived (node info, SerialApiStarted, ...).</summary>
    public event Action<ISerialApiMessage>? MessageReceived;

    /// <summary>Raw CC bytes as received from a node, before decryption or unwrapping (diagnostics).</summary>
    public event Action<ushort, ReadOnlyMemory<byte>>? FrameReceived;

    /// <summary>A received frame could not be used (decryption failure, unknown command).</summary>
    public event Action<ushort, UnknownCommand>? CommandDropped;

    /// <summary>
    /// Finds out whether a controller answers, reads its identity and starts receiving. It also
    /// switches transmit reports on, and tells a Long Range capable controller how wide node IDs are. Also succeeds,
    /// without <see cref="Identity"/>, when the module stays in its bootloader (<see cref="ZWaveDriverOptions.BootloaderMode"/>)
    /// or runs an end device firmware: check <see cref="Mode"/>.
    /// </summary>
    public async Task<Result> StartAsync(CancellationToken cancellationToken = default)
    {
        var mode = await DetectAndRecoverAsync(cancellationToken).ConfigureAwait(false);
        if (mode.IsFailure) return mode.Error!;
        if (mode.Value != Serial.Modes.SerialMode.SerialApi) return Result.Success();
        var id = await ControllerIdentity.QueryAsync(Host, cancellationToken).ConfigureAwait(false);
        if (id.IsFailure) return id.Error!;
        Identity = id.Value;
        Start(id.Value!.HomeId, id.Value.OwnNodeId);
        foreach (var n in id.Value.AllNodeIds) GetOrAddNode(n);
        await ConfigureControllerAsync(cancellationToken).ConfigureAwait(false);
        await BecomeSucWhenThereIsNoneAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    // zwave-js identify: a network needs a SUC/SIS, which hands out routes and lets nodes be added. A primary controller takes
    // the role when the network has none yet, or when the one it names is not part of it.
    private async Task BecomeSucWhenThereIsNoneAsync(CancellationToken ct)
    {
        if (Identity is not { } id || !Host.Context.Supports(FunctionType.SetSucNodeId)) return;
        if (!ShouldBecomeSuc(id.Capabilities, id.SucNodeId, id.OwnNodeId, id.AllNodeIds)) return;
        _log.Info("Z-Wave: the network has no SUC/SIS, taking the role");
        var r = await SetSucNodeIdAsync(id.OwnNodeId, enableSuc: true, enableSis: true, ct).ConfigureAwait(false);
        if (r.IsFailure) _log.Warning($"Z-Wave: the controller did not become SUC/SIS: {r.Error!.Message}");
        else Identity = id with { SucNodeId = id.OwnNodeId };
    }

    internal static bool ShouldBecomeSuc(GetControllerCapabilitiesResponse capabilities, ushort sucNodeId, ushort ownNodeId, IEnumerable<ushort> nodeIds)
    {
        if (capabilities.IsSecondary || capabilities.IsStaticUpdateController) return false;
        var none = sucNodeId == 0 && capabilities.NoNodesIncluded && !capabilities.IsSisPresent;
        var missing = sucNodeId != 0 && sucNodeId != ownNodeId && !nodeIds.Contains(sucNodeId);
        return none || missing;
    }

    /// <summary>Starts receiving with a known home ID and own node ID.</summary>
    public void Start(uint homeId, ushort ownNodeId)
    {
        if (_receiveLoop is not null) throw new InvalidOperationException("The driver is already started.");
        Context.HomeId = homeId;
        Context.OwnNodeId = ownNodeId;
        Context.NodeIdType = Host.Context.NodeIdType;
        if (Context.SecurityManagerS0 is { } s0) s0.OwnNodeId = ownNodeId;
        _cts = new CancellationTokenSource();
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_cts.Token));
    }

    /// <summary>Stops receiving.</summary>
    public async Task StopAsync()
    {
        if (_cts is null) return;
        await _cts.CancelAsync().ConfigureAwait(false);
        if (_receiveLoop is not null)
        {
            try { await _receiveLoop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        _cts.Dispose();
        _cts = null;
        _receiveLoop = null;
        lock (_waiterLock)
        {
            foreach (var w in _waiters) w.Tcs.TrySetCanceled();
            _waiters.Clear();
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    /// <summary>The node, created on first use.</summary>
    public ZWaveNode GetOrAddNode(ushort nodeId) => _nodes.GetOrAdd(nodeId, id => new ZWaveNode(id));

    /// <summary>Removes a node (after exclusion).</summary>
    public bool RemoveNode(ushort nodeId)
    {
        Context.SecurityManager2For(nodeId)?.DeleteNonce(nodeId);
        Context.SecurityManagerS0?.DeleteAllNoncesFor(nodeId);
        ChangeAssociations(old => [.. old.Where(a => a.NodeId != nodeId)]); // it would take the only place forever
        return _nodes.TryRemove(nodeId, out _);
    }

    private void ApplyKeys()
    {
        SecurityManager2? classic = null, longRange = null;
        var keys = NetworkKeys;
        if (keys.Any(k => SecurityClasses.IsS2(k.Key)))
        {
            var m = new SecurityManager2();
            foreach (var (c, k) in keys.Where(k => SecurityClasses.IsS2(k.Key))) m.SetKey(c, k);
            // During S2 bootstrapping the joining node verifies a granted S0 key with S2 encryption under that key.
            if (keys.TryGetValue(SecurityClass.S0Legacy, out var s0Key)) m.SetKey(SecurityClass.S0Legacy, s0Key);
            classic = m;
        }
        if (LongRangeNetworkKeys.Count > 0)
        {
            var lr = new SecurityManager2();
            foreach (var (c, k) in LongRangeNetworkKeys) lr.SetKey(c, k);
            longRange = lr;
        }
        Context.SecurityManager2 = classic;
        Context.SecurityManagerLongRange = longRange;
        Context.SecurityManagerS0 = keys.TryGetValue(SecurityClass.S0Legacy, out var s0)
            ? new SecurityManagerS0(s0, Context.OwnNodeId, Options.S0NonceLifetime)
            : null;
    }

    // ── Sending ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Sends a command to its node (<see cref="CommandClass.NodeId"/>, <see cref="CommandClass.EndpointIndex"/>) and, if
    /// it expects one, returns the report. With Supervision the result is the final <see cref="SupervisionReport"/>.
    /// </summary>
    public async Task<Result<CommandClass?>> SendCommandAsync(CommandClass command, SendCommandOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= SendCommandOptions.Default;
        var node = GetOrAddNode(command.NodeId);
        if (AnswerForDevice(node, command) is { } known) return known;
        BeginActivity(node);
        try
        {
            // Sleeping nodes: wait for the Wake Up Notification (zwave-js wake-up queue).
            if (node.IsSleeping && node.Status != NodeStatus.Awake && !options.SendEvenIfAsleep)
            {
                var awake = await WaitForWakeUpAsync(node, cancellationToken).ConfigureAwait(false);
                if (awake.IsFailure) return awake.Error!;
            }

            var result = await SendQueuedAsync(node, command, options, cancellationToken).ConfigureAwait(false);

            // A sleeping node that does not ACK has gone back to sleep: wait for the next wake-up and try once more.
            if (result.IsFailure && result.Error!.Code == DeviceProtocolsErrors.Unreachable && node.IsSleeping && !options.SendEvenIfAsleep)
            {
                SetStatus(node, NodeStatus.Asleep);
                var awake = await WaitForWakeUpAsync(node, cancellationToken).ConfigureAwait(false);
                if (awake.IsFailure) return awake.Error!;
                result = await SendQueuedAsync(node, command, options, cancellationToken).ConfigureAwait(false);
            }
            return result;
        }
        catch (OperationCanceledException)
        {
            return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "The command was cancelled while queued.");
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException)
        {
            // A value the command cannot encode, found while serializing it.
            return Error.Validation(DeviceProtocolsErrors.Invalid, $"The command for node {node.Id} cannot be sent: {ex.Message}");
        }
        finally
        {
            EndActivity(node);
        }
    }

    /// <summary>
    /// Sends a command when it is its turn. While the node says it is busy, its commands wait; one it answered with
    /// "busy" is sent again (zwave-js <c>handleNodeBusy</c>).
    /// </summary>
    private async Task<Result<CommandClass?>> SendQueuedAsync(ZWaveNode node, CommandClass command, SendCommandOptions options, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            Result<CommandClass?> result;
            while (true)
            {
                await WaitWhileBusyAsync(node, ct).ConfigureAwait(false);
                using var slot = await _gate.AcquireAsync(options.Priority, ct).ConfigureAwait(false);
                // The node may have become busy while this command was queued: let others go first.
                if (_busyUntil.TryGetValue(node.Id, out var until) && until > Host.Time.GetUtcNow()) continue;
                result = await SendCoreAsync(command, options, ct).ConfigureAwait(false);
                break;
            }
            if (result.IsSuccess && result.Value is ApplicationRejectedRequest)
                return Error.Conflict(DeviceProtocolsErrors.NotSupported, $"Node {node.Id} rejected {command.GetType().Name}.");
            // The node is still busy with it: wait for the end, but let other commands go on (a blind takes a minute).
            if (result.IsSuccess && result.Value is SupervisionReport { Status: SupervisionStatus.Working, MoreUpdatesFollow: true } working)
            {
                result = await FollowSupervisionAsync(node, working, ct).ConfigureAwait(false);
                if (result.IsSuccess) RememberSchedules(node, command);
                return result;
            }
            if (result.IsFailure || result.Value is not ApplicationBusy busy) return result;
            MarkBusy(node, busy);
            if (attempt >= Math.Max(1, options.MaxSendAttempts ?? Options.MaxSendAttempts))
                return Error.Timeout(DeviceProtocolsErrors.Timeout, $"Node {node.Id} is busy and did not answer.");
        }
    }

    /// <summary>Sends a Get and returns the typed report.</summary>
    public async Task<Result<TReport>> GetAsync<TReport>(CcGet<TReport> get, SendCommandOptions? options = null, CancellationToken cancellationToken = default)
        where TReport : CommandClass
    {
        var r = await SendCommandAsync(get, options, cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        return r.Value is TReport report
            ? report
            : Error.Timeout(DeviceProtocolsErrors.Timeout, $"Node {get.NodeId} did not send a {typeof(TReport).Name}.");
    }

    /// <summary>
    /// Every node command as the driver sees it: received commands after decryption and unwrapping, and commands
    /// before they are encapsulated and sent. Together with <see cref="SerialApiHost.FrameTraced"/> this is the serial
    /// monitor. Commands are also logged at Trace level.
    /// </summary>
    public event Action<SerialTraceEntry>? CommandTraced;

    private void TraceCommand(TraceDirection direction, CommandClass command)
    {
        var handler = CommandTraced;
        var log = _log.IsEnabled(LogLevel.Trace);
        if (handler is null && !log) return;
        var entry = SerialTraceDecoder.Command(direction, command, Host.Time.GetUtcNow(), CommandBytes(command).Span);
        if (log) _log.Trace($"Z-Wave {entry}");
        if (handler is null) return;
        try
        {
            handler(entry);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Debug($"Z-Wave: a CommandTraced handler threw: {ex.Message}");
        }
    }

    // The plain bytes of a traced command: as received, or as it will be serialized (before encapsulation).
    private ReadOnlyMemory<byte> CommandBytes(CommandClass command)
    {
        if (!command.ReceivedBytes.IsEmpty) return command.ReceivedBytes;
        try
        {
            return command.Serialize(Context);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            return ReadOnlyMemory<byte>.Empty;
        }
    }

    private async Task<Result<CommandClass?>> SendCoreAsync(CommandClass command, SendCommandOptions options, CancellationToken ct)
    {
        var node = GetOrAddNode(command.NodeId);
        // Not in plain instead: the node would not take it, and what it carries (a door code, say) would be readable on the air.
        if (options.SecurityClass is null && LacksKeyFor(node, command))
            return Error.Validation(DeviceProtocolsErrors.KeyMissing, $"Node {node.Id} was included with {node.HighestSecurityClass}, and the network key for that is missing.");
        RunDeviceHook(node, d => d.Part.OnSendingCommand(command));
        TraceCommand(TraceDirection.Out, command);
        var payload = command;
        var endpoint = command.EndpointIndex;
        SupervisionGet? supervised = null;

        var withoutSupervision = new ValueId(CommandClasses.Supervision, endpoint, "ccSupported", Cch.Key((ushort)command.Cc));
        if (options.UseSupervision && !command.ExpectsReport && node.Supports(CommandClasses.Supervision) && node.Part?.UseSupervision != false
            && node.GetValue(withoutSupervision) is not false)
        {
            var session = (byte)(Interlocked.Increment(ref _supervisionSession) & 0x3F);
            payload = supervised = new SupervisionGet(session, payload);
            _earlySupervision.TryRemove((node.Id, session), out _);
        }
        if (endpoint > 0)
        {
            payload = node.GetVersion(CommandClasses.MultiChannel) == 1
                ? new MultiChannelEncapsulationV1(payload, endpoint)
                : new MultiChannelEncapsulation(payload, endpoint);
        }

        var securityClass = options.SecurityClass ?? ChooseSecurityClass(node, command);
        var expected = supervised is not null || (command.ExpectsReport && !options.NoReport);
        Func<CommandClass, bool> isAnswer = supervised is not null
            ? r => r is SupervisionReport sr && sr.SessionId == supervised.SessionId
            : r => (command.IsExpectedReport(r) && r.EndpointIndex == endpoint) || AsksToRetry(r) || r is ApplicationRejectedRequest;

        var result = securityClass switch
        {
            SecurityClass.S0Legacy when !options.S0KeyWithS2 => await SendS0Async(node, payload, options, expected ? isAnswer : null, ct).ConfigureAwait(false),
            { } c when SecurityClasses.IsS2(c) || c is SecurityClass.Temporary or SecurityClass.S0Legacy =>
                await SendS2Async(node, payload, c, options, expected ? isAnswer : null, ct).ConfigureAwait(false),
            _ => await SendPlainAsync(node, options.UseCrc16 ? new Crc16Encapsulation(payload) : payload, options, expected ? isAnswer : null, ct)
                .ConfigureAwait(false),
        };
        if (result.IsFailure || supervised is null || result.Value is not SupervisionReport first)
        {
            if (result.IsSuccess) RememberSchedules(node, command);
            return result;
        }
        if (first is { Status: SupervisionStatus.Working, MoreUpdatesFollow: true }) return first; // the caller waits for the end
        var final = SupervisionOutcome(node, first);
        if (final.IsSuccess) RememberSchedules(node, command);
        if (final.IsSuccess || final.Error!.Code != ZWaveErrors.SupervisionNoSupport) return final;
        // The node knows Supervision but not for this command class: remember that and send it plainly. A second follow-up
        // of the same multicast would put the node's multicast state one step ahead.
        node.SetValue(withoutSupervision, false);
        return await SendCoreAsync(command, options with { UseSupervision = false, MulticastGroupId = null }, ct).ConfigureAwait(false);
    }

    // Locks do not report which schedules they have, so what we set is all that is known.
    private void RememberSchedules(ZWaveNode node, CommandClass command)
    {
        if (command.Cc != CommandClasses.ScheduleEntryLock) return;
        var users = node.GetValue(Cc.Specialized.UserCodeCc.SupportedUsers(command.EndpointIndex)) is { } n ? Cch.ToInt(n) : 0;
        foreach (var update in Cc.Specialized.ScheduleEntryLockCc.CachedValuesAfterSet(command, users)) StoreValue(node, update, ValueSource.Set);
    }

    // Whether a command must be encrypted for the node, and the key for that is not there.
    private bool LacksKeyFor(ZWaveNode node, CommandClass command)
    {
        if (CcRegistry.Get(command.Cc)?.NeverSecure == true || command.Cc is CommandClasses.Security or CommandClasses.Security2) return false;
        if (node.HighestSecurityClass is not { } highest || highest == SecurityClass.None) return false;
        if (highest == SecurityClass.S0Legacy)
            return !(node.GetCc(command.Cc, command.EndpointIndex) is { Secure: false, IsSupported: true }) && Context.SecurityManagerS0 is null;
        return SecurityClasses.IsS2(highest) && Context.SecurityManager2For(node.Id)?.HasKeysFor(highest) != true;
    }

    private SecurityClass ChooseSecurityClass(ZWaveNode node, CommandClass command)
    {
        // The standard definition on purpose: a device cannot turn encryption off.
        if (CcRegistry.Get(command.Cc)?.NeverSecure == true) return SecurityClass.None;
        var highest = node.HighestSecurityClass;
        if (highest is null or SecurityClass.None) return SecurityClass.None;
        // With S0, a CC listed as supported non-securely in the NIF goes out plain unless it is also listed as secure. A node with
        // S2 supports all its CCs with encryption, and a plain answer from it would be dropped.
        var cc = node.GetCc(command.Cc, command.EndpointIndex);
        if (highest == SecurityClass.S0Legacy && cc is { Secure: false } && cc.IsSupported && command.Cc != CommandClasses.Security2 && command.Cc != CommandClasses.Security)
            return SecurityClass.None;
        if (highest == SecurityClass.S0Legacy && Context.SecurityManagerS0 is null) return SecurityClass.None;
        if (SecurityClasses.IsS2(highest.Value) && Context.SecurityManager2For(node.Id)?.HasKeysFor(highest.Value) != true) return SecurityClass.None;
        return highest.Value;
    }

    private async Task<Result<CommandClass?>> FollowSupervisionAsync(ZWaveNode node, SupervisionReport report, CancellationToken ct)
    {
        while (report.Status == SupervisionStatus.Working && report.MoreUpdatesFollow)
        {
            var wait = (report.RemainingDuration?.Value ?? TimeSpan.Zero) + Options.SupervisionGrace;
            var session = report.SessionId;
            using var waiter = Arm((inner, _) => inner.NodeId == node.Id && inner is SupervisionReport s && s.SessionId == session);
            // It may have come before anyone waited for it.
            if (_earlySupervision.TryRemove((node.Id, session), out var early))
            {
                report = early;
                continue;
            }
            var next = await waiter.WaitAsync(wait, ct).ConfigureAwait(false);
            if (next.IsFailure) return next.Error!;
            report = (SupervisionReport)next.Value!;
        }
        return SupervisionOutcome(node, report);
    }

    private static Result<CommandClass?> SupervisionOutcome(ZWaveNode node, SupervisionReport report) => report.Status switch
    {
        SupervisionStatus.Success or SupervisionStatus.Working => report,
        SupervisionStatus.NoSupport => Error.Validation(ZWaveErrors.SupervisionNoSupport, $"Node {node.Id} does not support the supervised command."),
        _ => Error.Conflict(ZWaveErrors.SupervisionFailed, $"Node {node.Id} reported that the supervised command failed."),
    };

    private async Task<Result<CommandClass?>> SendPlainAsync(ZWaveNode node, CommandClass frame, SendCommandOptions options,
        Func<CommandClass, bool>? isAnswer, CancellationToken ct)
    {
        using var waiter = isAnswer is null ? null : Arm((inner, _) => inner.NodeId == node.Id && isAnswer(inner));
        var sent = await SendFrameAsync(node, frame, options, ct).ConfigureAwait(false);
        if (sent.IsFailure) return sent.Error!;
        if (waiter is null) return (CommandClass?)null;
        return await waiter.WaitAsync(options.ReportTimeout ?? QuirksOf(node).ReportTimeout ?? Options.ReportTimeout, ct).ConfigureAwait(false);
    }

    private async Task<Result<CommandClass?>> SendS2Async(ZWaveNode node, CommandClass payload, SecurityClass securityClass,
        SendCommandOptions options, Func<CommandClass, bool>? isAnswer, CancellationToken ct)
    {
        var m = Context.SecurityManager2For(node.Id);
        if (m is null) return Error.Validation(DeviceProtocolsErrors.KeyMissing, "S2 is not set up (no network keys).");
        var useClass = securityClass == SecurityClass.Temporary ? (SecurityClass?)null : securityClass;
        var encap = new Security2MessageEncapsulation(payload, useClass,
            options.MulticastGroupId is { } group ? [Security2Extension.Mgrp(group)] : null);
        if (options.MulticastGroupId is { } followed) _lastFollowUp[node.Id] = followed;

        // A SPAN set up under another class (e.g. from a frame the node sent with a lower class) gives nonces the
        // node cannot match with this class's key: start a fresh SPAN for this class instead.
        if (useClass is { } wanted && m.GetSpanState(node.Id) == SpanState.Span
            && m.GetSpanSecurityClass(node.Id) is { } spanClass && spanClass != SecurityClass.Temporary && spanClass != wanted)
        {
            _log.Debug($"Z-Wave: the S2 SPAN with node {node.Id} uses {spanClass}; starting a new one for {wanted}");
            m.ClearSpan(node.Id);
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (m.GetSpanState(node.Id) is SpanState.None or SpanState.LocalEi)
            {
                var nonce = await RequestS2NonceAsync(node, options, ct).ConfigureAwait(false);
                if (nonce.IsFailure) return nonce.Error!;
            }

            // The node answers either with the report or, when it could not decrypt, with a Nonce Report (resync).
            using var waiter = Arm((inner, outer) => inner.NodeId == node.Id &&
                ((isAnswer is not null && inner.Encapsulation.HasFlag(EncapsulationFlags.Security) && isAnswer(inner))
                 || inner is Security2NonceReport { Sos: true }));
            var sent = await SendFrameAsync(node, encap, options, ct).ConfigureAwait(false);
            if (sent.IsFailure) return sent.Error!;
            if (isAnswer is null && options.SkipS2Verification) return (CommandClass?)null;

            // Without an expected report, a resync still has to be noticed: wait briefly for a Nonce Report.
            var timeout = isAnswer is null ? TimeSpan.FromMilliseconds(250) : options.ReportTimeout ?? QuirksOf(node).ReportTimeout ?? Options.ReportTimeout;
            var answer = await waiter.WaitAsync(timeout, ct).ConfigureAwait(false);
            if (answer.IsFailure) return isAnswer is null ? (CommandClass?)null : answer;
            if (answer.Value is Security2NonceReport)
            {
                _log.Debug($"Z-Wave: node {node.Id} could not decrypt our S2 frame; resending once");
                encap.PrepareRetransmission();
                continue;
            }
            return answer;
        }
        return Error.Conflict(ZWaveErrors.DecryptFailed, $"Node {node.Id} could not decrypt the S2 frame after a resync.");
    }

    private async Task<Result> RequestS2NonceAsync(ZWaveNode node, SendCommandOptions options, CancellationToken ct)
    {
        using var waiter = Arm((inner, _) => inner.NodeId == node.Id && inner is Security2NonceReport { Sos: true });
        var sent = await SendFrameAsync(node, new Security2NonceGet(), options, ct).ConfigureAwait(false);
        if (sent.IsFailure) return sent.Error!;
        var r = await waiter.WaitAsync(Options.NonceTimeout, ct).ConfigureAwait(false);
        return r.IsSuccess ? Result.Success() : Error.Timeout(ZWaveErrors.NoNonce, $"Node {node.Id} did not send an S2 nonce.");
    }

    private async Task<Result<CommandClass?>> SendS0Async(ZWaveNode node, CommandClass payload, SendCommandOptions options,
        Func<CommandClass, bool>? isAnswer, CancellationToken ct)
    {
        var s0 = Context.SecurityManagerS0;
        if (s0 is null) return Error.Validation(DeviceProtocolsErrors.KeyMissing, "S0 is not set up (no network key).");

        var nonce = s0.TakeFreeNonce(node.Id);
        if (nonce is null)
        {
            using var nonceWaiter = Arm((inner, _) => inner.NodeId == node.Id && inner is SecurityNonceReport);
            var asked = await SendFrameAsync(node, new SecurityNonceGet(), options, ct).ConfigureAwait(false);
            if (asked.IsFailure) return asked.Error!;
            var report = await nonceWaiter.WaitAsync(Options.NonceTimeout, ct).ConfigureAwait(false);
            if (report.IsFailure) return Error.Timeout(ZWaveErrors.NoNonce, $"Node {node.Id} did not send an S0 nonce.");
            nonce = ((SecurityNonceReport)report.Value!).Nonce;
        }

        using var waiter = isAnswer is null ? null : Arm((inner, _) => inner.NodeId == node.Id && isAnswer(inner));
        var sent = await SendFrameAsync(node, new SecurityCommandEncapsulation(payload, nonce, alternativeNetworkKey: options.S0NetworkKeyOverride), options, ct).ConfigureAwait(false);
        if (sent.IsFailure) return sent.Error!;
        if (waiter is null) return (CommandClass?)null;
        return await waiter.WaitAsync(options.ReportTimeout ?? QuirksOf(node).ReportTimeout ?? Options.ReportTimeout, ct).ConfigureAwait(false);
    }

    /// <summary>Serializes and sends one frame with SendData, splitting it with Transport Service if it is too large.</summary>
    private async Task<Result> SendFrameAsync(ZWaveNode node, CommandClass frame, SendCommandOptions options, CancellationToken ct)
    {
        frame.NodeId = node.Id;
        byte[] bytes;
        try
        {
            bytes = frame.Serialize(Context);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return Error.Validation(DeviceProtocolsErrors.Invalid, $"Cannot encode {frame.GetType().Name}: {ex.Message}");
        }

        var max = (node.IsLongRange ? Identity?.MaxLongRangePayloadSize : null) ?? Identity?.MaxPayloadSize ?? 46;
        if (bytes.Length > max && node.Supports(CommandClasses.TransportService))
        {
            var session = (byte)(Random.Shared.Next(16));
            foreach (var segment in TransportServiceCc.Segment(bytes, session))
            {
                var r = await SendBytesAsync(node, segment.Serialize(Context), options, ct).ConfigureAwait(false);
                if (r.IsFailure) return r;
            }
            return Result.Success();
        }
        if (Fit(bytes.Length, node.Id, options.TransmitOptions, multicast: false) is not { } transmit)
            return Error.Validation(ZWaveErrors.PayloadTooLong,
                $"The command for node {node.Id} is {bytes.Length} bytes; the controller takes {max} and the node has no Transport Service.");
        return await SendBytesAsync(node, bytes, options with { TransmitOptions = transmit }, ct).ConfigureAwait(false);
    }

    private async Task<Result> SendBytesAsync(ZWaveNode node, byte[] bytes, SendCommandOptions options, CancellationToken ct)
    {
        var attempts = Math.Max(1, options.MaxSendAttempts ?? Options.MaxSendAttempts);
        Error? last = null;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            var r = await Host.SendAsync(new SendDataRequest(node.Id, bytes, options.TransmitOptions), ct).ConfigureAwait(false);
            RecordTransmit(node, r.IsSuccess ? r.Value?.TxReport : null, r.IsSuccess);
            if (r.IsSuccess)
            {
                node.LastSeen = DateTimeOffset.UtcNow;
                if (node.Status is NodeStatus.Dead or NodeStatus.Unknown) SetStatus(node, node.IsSleeping ? NodeStatus.Awake : NodeStatus.Alive);
                return Result.Success();
            }
            last = r.Error;
            if (r.Error!.Code == DeviceProtocolsErrors.Cancelled) return r.Error;
            if (attempt < attempts)
            {
                _log.Debug($"Z-Wave: sending to node {node.Id} failed ({r.Error.Message}), attempt {attempt}; retrying");
                try { await Task.Delay(TimeSpan.FromMilliseconds(500), Host.Time, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Cancelled."); }
            }
        }
        if (last!.Code == DeviceProtocolsErrors.Unreachable && node.CanBeReached) SetStatus(node, NodeStatus.Dead);
        return last;
    }

    /// <summary>Sends a protocol reply at once, without taking the queue (nonces, Supervision reports, segment control).</summary>
    private async Task SendReplyAsync(ushort nodeId, CommandClass reply, SecurityClass? securityClass = null, bool useCrc16 = false)
    {
        try
        {
            var node = GetOrAddNode(nodeId);
            var options = new SendCommandOptions { Priority = MessagePriority.Immediate, SecurityClass = securityClass ?? SecurityClass.None, MaxSendAttempts = 1, UseCrc16 = useCrc16 };
            var r = await SendCoreAsync(reply, options, _cts?.Token ?? CancellationToken.None).ConfigureAwait(false);
            if (r.IsFailure) _log.Debug($"Z-Wave: reply {reply.GetType().Name} to node {nodeId} failed: {r.Error!.Message}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error($"Z-Wave: reply {reply.GetType().Name} to node {nodeId} threw", ex);
        }
    }

    // ── Waiting ─────────────────────────────────────────────────────────────

    /// <summary>Waits for a received command (innermost, outermost) matching the predicate.</summary>
    public async Task<Result<CommandClass>> WaitForAsync(Func<CommandClass, CommandClass, bool> match, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        using var w = Arm(match);
        var r = await w.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        return r.IsSuccess ? r.Value! : r.Error!;
    }

    private ArmedWaiter Arm(Func<CommandClass, CommandClass, bool> match)
    {
        var w = new Waiter(match, new TaskCompletionSource<CommandClass>(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (_waiterLock) _waiters.Add(w);
        return new ArmedWaiter(this, w);
    }

    private sealed class ArmedWaiter(ZWaveDriver owner, Waiter waiter) : IDisposable
    {
        public async Task<Result<CommandClass?>> WaitAsync(TimeSpan timeout, CancellationToken ct)
        {
            try
            {
                while (true)
                {
                    var parts = Volatile.Read(ref waiter.Parts);
                    try { return await waiter.Tcs.Task.WaitAsync(timeout, owner.Host.Time, ct).ConfigureAwait(false); }
                    catch (TimeoutException) when (Volatile.Read(ref waiter.Parts) != parts) { } // more of the report came: go on
                }
            }
            catch (TimeoutException)
            {
                return Error.Timeout(DeviceProtocolsErrors.Timeout, "The node did not answer in time.");
            }
            catch (OperationCanceledException)
            {
                return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Cancelled.");
            }
        }

        public void Dispose()
        {
            lock (owner._waiterLock) owner._waiters.Remove(waiter);
        }
    }

    /// <summary>
    /// Collects a report that is split over several frames. Returns the merged report with the last frame, null while more
    /// frames follow, and any other command as it is.
    /// </summary>
    private CommandClass? Collect(CommandClass command, CommandClass outer)
    {
        if (command is not IPartialReport part) return command;
        var key = (command.NodeId, command.EndpointIndex, command.GetType(), part.PartialSession);
        if (part.ReportsToFollow == 0)
        {
            if (!_partialReports.TryRemove(key, out var earlier)) return command;
            return part.Merge([.. earlier, command]);
        }
        var parts = _partialReports.GetOrAdd(key, _ => []);
        // The count goes down with every frame; when it does not, an earlier report was cut off.
        if (parts.Count > 0 && ((IPartialReport)parts[^1]).ReportsToFollow <= part.ReportsToFollow) parts.Clear();
        parts.Add(command);
        lock (_waiterLock)
        {
            foreach (var w in _waiters)
            {
                try { if (w.Match(command, outer)) Interlocked.Increment(ref w.Parts); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { _log.Error("Z-Wave: a command waiter threw", ex); }
            }
        }
        return null;
    }

    private bool IsAwaited(CommandClass inner, CommandClass outer)
    {
        lock (_waiterLock)
        {
            return _waiters.Exists(w =>
            {
                try { return w.Match(inner, outer); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { return false; } // reported when it is delivered
            });
        }
    }

    private bool Deliver(CommandClass inner, CommandClass outer)
    {
        Waiter? hit = null;
        lock (_waiterLock)
        {
            foreach (var w in _waiters)
            {
                bool ok;
                try { ok = w.Match(inner, outer); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _log.Error("Z-Wave: a command waiter threw", ex);
                    ok = false;
                }
                if (!ok || w.Tcs.Task.IsCompleted) continue;
                hit = w;
                break;
            }
            if (hit is not null) _waiters.Remove(hit);
        }
        return hit?.Tcs.TrySetResult(inner) == true;
    }

    // ── Receiving ───────────────────────────────────────────────────────────

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var message in Host.Unsolicited.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    await HandleMessageAsync(message).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
                {
                    _log.Error($"Z-Wave: handling {message} threw", ex);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>Handles one unsolicited Serial API message (public for tests and custom hosts).</summary>
    public async Task HandleMessageAsync(SerialMessage message)
    {
        var parsed = MessageRegistry.ParseUnsolicited(message, Host.Context);
        if (parsed.IsFailure)
        {
            _log.Debug($"Z-Wave: cannot parse {message}: {parsed.Error!.Message}");
            return;
        }
        if (parsed.Value is IReceivedCommand rc)
        {
            await HandleCommandBytesAsync(rc.SourceNodeId, rc.CommandBytes, rc.Status).ConfigureAwait(false);
            return;
        }
        switch (parsed.Value)
        {
            case SerialApiStartedRequest started:
                OnControllerRestarted(started);
                break;
            case ApplicationUpdateSmartStartHomeId smartStart:
                OnSmartStartRequest(smartStart);
                break;
            case ApplicationUpdateNodeInfo { UpdateType: ApplicationUpdateType.NodeAdded } added:
                OnNodeAddedByOther(added);
                break;
            case ApplicationUpdateNodeInfo { UpdateType: ApplicationUpdateType.NodeInfoReceived } nif:
                OnNodeInfoReceived(nif);
                break;
            case ApplicationUpdateNodeId { UpdateType: ApplicationUpdateType.NodeRemoved } removed:
                OnNodeRemovedByOther(removed.NodeId);
                break;
        }
        MessageReceived?.Invoke(parsed.Value!);
    }

    private async Task HandleCommandBytesAsync(ushort source, ReadOnlyMemory<byte> bytes, ReceiveStatus status)
    {
        if (status.FromForeignHomeId) return;
        // The controller knows every node of its network; while it joins another one, the nodes there are still unknown.
        if (Identity is not null && !_nodes.ContainsKey(source) && !IsJoiningNetwork && !_awaitingBootstrap)
        {
            _log.Debug($"Z-Wave: ignoring a command from unknown node {source}");
            return;
        }
        FrameReceived?.Invoke(source, bytes);
        var node = GetOrAddNode(source);
        node.LastSeen = DateTimeOffset.UtcNow;
        node.UpdateStatistics(s => s with { CommandsRx = s.CommandsRx + 1 });
        if (node.Status is NodeStatus.Dead or NodeStatus.Unknown && node.CanBeReached) SetStatus(node, NodeStatus.Alive);

        var cc = CcRegistry.Parse(bytes, source, Context, 0, status.FrameType);
        await HandleCommandAsync(node, cc, status).ConfigureAwait(false);
    }

    private async Task HandleCommandAsync(ZWaveNode node, CommandClass cc, ReceiveStatus status)
    {
        switch (cc)
        {
            case UnknownCommand { Error: Security2DecodeException s2 } unknown:
                await HandleS2DecodeErrorAsync(node, s2).ConfigureAwait(false);
                CommandDropped?.Invoke(node.Id, unknown);
                return;
            case UnknownCommand unknown when unknown.Reason is not null:
                _log.Debug($"Z-Wave: dropped a command from node {node.Id}: {unknown.Reason}");
                CommandDropped?.Invoke(node.Id, unknown);
                return;
            case Security2NonceGet:
                await AnswerS2NonceGetAsync(node).ConfigureAwait(false);
                return;
            case SecurityNonceGet:
                await AnswerS0NonceGetAsync(node).ConfigureAwait(false);
                return;
            case TransportServiceFirstSegment or TransportServiceSubsequentSegment:
                await HandleSegmentAsync(node, cc, status).ConfigureAwait(false);
                return;
        }

        // S0: a first half waits for its second; the NonceGet variant also asks us for a nonce.
        if (cc is SecurityCommandEncapsulation s0)
        {
            if (s0.RequestNonce) _ = AnswerS0NonceGetAsync(node);
            if (s0.ExpectMoreMessages)
            {
                _s0Partials[node.Id] = s0;
                return;
            }
            if (s0.Sequenced && s0.SecondFrame)
            {
                if (!_s0Partials.TryRemove(node.Id, out var first)) return;
                try { s0.MergePartial(first, Context); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or PayloadTooShortException)
                {
                    _log.Debug($"Z-Wave: S0 sequence from node {node.Id} could not be merged: {ex.Message}");
                    return;
                }
            }
            if (s0.Encapsulated is null) return;
        }

        if (IsSecurityLevelTooLow(node, cc))
        {
            _log.Warning($"Z-Wave: ignoring {Innermost(cc).GetType().Name} from node {node.Id}: it came with less security than the node was granted");
            return;
        }
        NoteMulticastSync(node, cc);
        if (NeedsMulticastSync(node, cc)) _ = Task.Run(() => SendReplyAsync(node.Id, new Security2NonceReport(false, true) { NodeId = node.Id }));

        // Unwrap: collect the layers to find Supervision and the innermost command(s).
        SupervisionGet? supervision = null;
        var current = cc;
        while (current is IEncapsulatingCc { Encapsulated: { } inner })
        {
            if (current is SupervisionGet sg) supervision = sg;
            current = inner;
        }

        IReadOnlyList<CommandClass> commands = current is IMultiEncapsulatingCc multi ? multi.EncapsulatedCommands : [current];
        var outcome = SupervisionStatus.Success;
        foreach (var received in commands)
        {
            var command = Collect(received, cc);
            // "Unknown event" as the answer to a Get means that there is no notification: idle.
            if (command is NotificationReport { NotificationEvent: 0xFE } none && IsAwaited(none, cc)) command = none.AsGetResponse();
            if (command is null)
            {
                TraceCommand(TraceDirection.In, received);
                continue;
            }
            if (ShouldDiscard(node, command))
            {
                _log.Debug($"Z-Wave: ignoring {command.GetType().Name} from node {node.Id} endpoint {command.EndpointIndex} ({command.FrameType})");
                continue;
            }
            command = Translate(node, command, cc);
            if (QuirksOf(node).Removes(command.Cc, command.EndpointIndex) && !IsAwaited(command, cc))
            {
                _log.Debug($"Z-Wave: ignoring {command.GetType().Name} from node {node.Id}: {command.Cc} does not work on this device");
                continue;
            }
            if (command is Security2NonceGet)
            {
                await AnswerS2NonceGetAsync(node).ConfigureAwait(false);
                continue;
            }
            if (command is WakeUpNotification) OnWakeUp(node);
            else if (command.ExpectsReport) MarkAwake(node); // a node that asks something is awake to hear the answer
            if (!IsAbsorbed(node, command))
            {
                // zwave-js: a controller must not support Basic; devices that report with a Basic Set send it unsupervised.
                var refused = command is BasicSet && command.Encapsulation.HasFlag(EncapsulationFlags.Supervision) && node.Part?.UsesBasicSet != true;
                var handled = !refused && RunDeviceHook(node, d => d.OnCommandReceived(command));
                if (!handled && !refused)
                {
                    var userCodes = UserCodesBefore(node, command, cc);
                    ApplyValues(node, command);
                    if (userCodes is not null) RaiseUserCodeChanges(node, command, userCodes);
                }
                var result = refused ? SupervisionStatus.NoSupport
                    : Deliver(command, cc) || handled ? SupervisionStatus.Success
                    : HandleUnsolicited(node, command);
                if (result != SupervisionStatus.Success) outcome = result;
            }
            CommandReceived?.Invoke(new ReceivedCommand(node.Id, command, cc, status));
            TraceCommand(TraceDirection.In, command);
        }

        if (supervision is not null && status.FrameType == FrameType.Singlecast)
        {
            var inner = supervision.Encapsulated!;
            var reply = new SupervisionReport(supervision.SessionId, outcome)
            {
                NodeId = node.Id,
                EndpointIndex = inner.EndpointIndex,
            };
            // Not awaited: an encrypted reply may wait for a nonce report, and only this receive loop delivers it.
            _ = Task.Run(() => SendReplyAsync(node.Id, reply, inner.SecurityClass ?? SecurityClass.None, inner.Encapsulation.HasFlag(EncapsulationFlags.Crc16)));
        }
    }

    private static CommandClass Innermost(CommandClass cc)
    {
        while (cc is IEncapsulatingCc { Encapsulated: { } inner }) cc = inner;
        return cc;
    }

    private async Task HandleS2DecodeErrorAsync(ZWaveNode node, Security2DecodeException error)
    {
        var m = Context.SecurityManager2For(node.Id);
        if (m is null) return;
        switch (error.Error)
        {
            case Security2DecodeError.NoSpan or Security2DecodeError.CannotDecode when _bootstrappingS2Node == node.Id:
                // zwave-js: before the temporary key exists the frame is ignored; with it, a first failure without a
                // SPAN gets a nonce and a repeated one means the PIN was wrong.
                if (!m.TempKeys.ContainsKey(node.Id))
                {
                    _log.Debug($"Z-Wave: ignoring an S2 frame from node {node.Id}: its DSK is not verified yet");
                }
                else if (m.GetSpanState(node.Id) == SpanState.None)
                {
                    await SendReplyAsync(node.Id, new Security2NonceReport(true, false, m.GenerateNonce(node.Id)) { NodeId = node.Id }).ConfigureAwait(false);
                }
                else
                {
                    _log.Warning($"Z-Wave: cannot decode S2 from node {node.Id} during bootstrapping; the PIN is probably wrong");
                    _cancelBootstrapS2?.TrySetResult(KexFailType.BootstrappingCanceled);
                }
                break;
            case Security2DecodeError.NoSpan or Security2DecodeError.CannotDecode:
                // Resync: hand out a new receiver EI.
                _log.Debug($"Z-Wave: cannot decode S2 from node {node.Id} ({error.Error}); sending a nonce");
                await SendReplyAsync(node.Id, new Security2NonceReport(true, false, m.GenerateNonce(node.Id)) { NodeId = node.Id }).ConfigureAwait(false);
                break;
            case Security2DecodeError.NoMpan:
                await SendReplyAsync(node.Id, new Security2NonceReport(false, true) { NodeId = node.Id }).ConfigureAwait(false);
                break;
        }
    }

    private async Task AnswerS2NonceGetAsync(ZWaveNode node)
    {
        var m = Context.SecurityManager2For(node.Id);
        if (m is null) return;
        if (_bootstrappingS2Node == node.Id)
        {
            lock (_bootstrapLock)
            {
                // The joining node wants to send its KEX Set echo, which we cannot decrypt before the temporary key
                // exists (the user may still be entering the PIN): answer once it does.
                if (!m.TempKeys.ContainsKey(node.Id))
                {
                    _deferredS2NonceGet = true;
                    return;
                }
            }
        }
        await SendReplyAsync(node.Id, new Security2NonceReport(true, false, m.GenerateNonce(node.Id)) { NodeId = node.Id }).ConfigureAwait(false);
    }

    private async Task AnswerS0NonceGetAsync(ZWaveNode node)
    {
        var nonce = Context.SecurityManagerS0?.GenerateNonce(node.Id);
        if (nonce is null) return;
        await SendReplyAsync(node.Id, new SecurityNonceReport(nonce) { NodeId = node.Id }).ConfigureAwait(false);
    }

    private async Task HandleSegmentAsync(ZWaveNode node, CommandClass segment, ReceiveStatus status)
    {
        TransportServiceSession? session;
        switch (segment)
        {
            case TransportServiceFirstSegment first:
                session = TransportServiceSession.Start(node.Id, first);
                _transportSessions[(node.Id, first.SessionId)] = session;
                break;
            case TransportServiceSubsequentSegment next:
                if (!_transportSessions.TryGetValue((node.Id, next.SessionId), out session))
                {
                    // We missed the first segment: ask for it.
                    session = new TransportServiceSession(node.Id, next.SessionId, next.DatagramSize);
                    _transportSessions[(node.Id, next.SessionId)] = session;
                }
                session.Add(next.DatagramOffset, next.PartialDatagram);
                break;
            default:
                return;
        }

        if (session.IsComplete)
        {
            _transportSessions.TryRemove((node.Id, session.SessionId), out _);
            await SendReplyAsync(node.Id, new TransportServiceSegmentComplete(session.SessionId) { NodeId = node.Id }).ConfigureAwait(false);
            var cc = CcRegistry.Parse(session.Datagram, node.Id, Context, 0, status.FrameType);
            await HandleCommandAsync(node, cc, status).ConfigureAwait(false);
            return;
        }

        // Ask for the first gap if no further segment arrives within the timeout.
        var token = session.LastActivity;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(Options.TransportServiceSegmentTimeout, Host.Time).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            if (session.LastActivity != token || session.IsComplete || session.FirstMissingOffset is not { } gap) return;
            await SendReplyAsync(node.Id, new TransportServiceSegmentRequest(session.SessionId, (ushort)gap) { NodeId = node.Id }).ConfigureAwait(false);
        });
    }
}
