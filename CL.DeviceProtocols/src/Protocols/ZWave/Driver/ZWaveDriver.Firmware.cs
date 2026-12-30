using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Threading.Channels;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

/// <summary>Options for <see cref="ZWaveDriver.UpdateFirmwareAsync(ushort, IReadOnlyList{FirmwareImage}, FirmwareUpdateOptions?, CancellationToken)"/>.</summary>
/// <remarks>zwave-js <c>FirmwareUpdateOptions</c>, plus the timeouts zwave-js hard-codes.</remarks>
public sealed record FirmwareUpdateOptions
{
    /// <summary>Resume an interrupted transfer of the same image, if the node supports it.</summary>
    public bool Resume { get; init; }

    /// <summary>Send the fragments without encryption, if the node supports it (much faster on secure nodes).</summary>
    public bool NonSecureTransfer { get; init; }

    /// <summary>Interview the node again after a successful update, once its wait time has passed (zwave-js always does).</summary>
    public bool InterviewAfterUpdate { get; init; } = true;

    /// <summary>How long the node may take to answer the update request (zwave-js: the report timeout plus 60 s).</summary>
    public TimeSpan RequestReportTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How long to wait for each fragment request (zwave-js: 2 minutes).</summary>
    public TimeSpan FragmentRequestTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How long to wait for the final Status Report (zwave-js: 5 minutes).</summary>
    public TimeSpan StatusReportTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Wait between the parts of a multi-target update. Null: the node's wait time plus a margin, as zwave-js
    /// (<see cref="FirmwareUpdateResult.WaitTime"/> is always computed that way).
    /// </summary>
    public TimeSpan? WaitBetweenParts { get; init; }
}

/// <summary>What a node supports for firmware updates.</summary>
/// <remarks>zwave-js <c>FirmwareUpdateCapabilities</c>.</remarks>
/// <param name="FirmwareUpgradable">Whether the firmware can be updated at all.</param>
/// <param name="FirmwareTargets">The targets (0 = Z-Wave chip, then 1..n); empty when not upgradable.</param>
/// <param name="ContinuesToFunction">Whether the node keeps working during the update.</param>
/// <param name="SupportsActivation">Whether the node supports delayed activation.</param>
/// <param name="SupportsResuming">Whether the node can resume an interrupted transfer.</param>
/// <param name="SupportsNonSecureTransfer">Whether the node accepts unencrypted fragments.</param>
public sealed record FirmwareUpdateCapabilities(bool FirmwareUpgradable, IReadOnlyList<byte> FirmwareTargets, bool? ContinuesToFunction,
    bool? SupportsActivation, bool? SupportsResuming, bool? SupportsNonSecureTransfer);

/// <summary>Progress of a firmware update.</summary>
/// <remarks>zwave-js <c>FirmwareUpdateProgress</c>.</remarks>
/// <param name="CurrentFile">The part being transferred (1-based).</param>
/// <param name="TotalFiles">Number of parts.</param>
/// <param name="SentFragments">Fragments of this part sent so far.</param>
/// <param name="TotalFragments">Fragments of this part.</param>
/// <param name="Progress">Total progress over all parts in %, two decimals.</param>
public sealed record FirmwareUpdateProgress(int CurrentFile, int TotalFiles, int SentFragments, int TotalFragments, double Progress);

/// <summary>The outcome of a firmware update.</summary>
/// <remarks>zwave-js <c>FirmwareUpdateResult</c>.</remarks>
/// <param name="Status">The node's status (for multi-part updates: of the last part).</param>
/// <param name="Success">Whether the update succeeded.</param>
/// <param name="WaitTime">How long to wait before talking to the node again (successful updates).</param>
/// <param name="ReInterview">Whether the node is interviewed again; wait for <see cref="ZWaveDriver.NodeReady"/>.</param>
public sealed record FirmwareUpdateResult(FirmwareUpdateStatus Status, bool Success, TimeSpan? WaitTime, bool ReInterview);

// OTA firmware updates of nodes (zwave-js node/mixins/70_FirmwareUpdate.ts and Driver.computeNetCCPayloadSize /
// getMaxPayloadLength / getConservativeWaitTimeAfterFirmwareUpdate).
public sealed partial class ZWaveDriver
{
    private readonly ConcurrentDictionary<ushort, FirmwareUpdateSession> _firmwareSessions = new();
    private readonly ConcurrentDictionary<ushort, ushort> _previousFirmwareCrc = new();

    /// <summary>Progress of a running firmware update (at most every 250 ms, and always for the last fragment).</summary>
    public event Action<ZWaveNode, FirmwareUpdateProgress>? FirmwareUpdateProgressed;

    /// <summary>A firmware update finished (successfully or not, also when aborted).</summary>
    public event Action<ZWaveNode, FirmwareUpdateResult>? FirmwareUpdateFinished;

    private sealed class FirmwareUpdateSession
    {
        /// <summary>Fragment requests and Status Reports from the node.</summary>
        public Channel<CommandClass> Inbox { get; } = Channel.CreateUnbounded<CommandClass>();

        /// <summary>Request Reports from the node.</summary>
        public Channel<FirmwareUpdateRequestReport> RequestReports { get; } = Channel.CreateUnbounded<FirmwareUpdateRequestReport>();

        /// <summary>Cancelled by an abort while no transfer runs.</summary>
        public CancellationTokenSource AbortBeforeTransfer { get; } = new();

        /// <summary>Completed with whether the node confirmed an abort during a transfer.</summary>
        public TaskCompletionSource<bool> AbortAcknowledged { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public volatile bool Transferring;
        public volatile bool AbortRequested;
        public volatile bool TooLateToAbort;
    }

    private sealed record PreparedUpdate(FirmwareUpdateMetaDataReport Meta, int FragmentSizeSecure, int FragmentSizeNonSecure);

    private readonly record struct PartResult(FirmwareUpdateStatus Status, bool Success, ushort? WaitTime = null);

    // A node that falls asleep during the transfer has given up on the update.
    private static readonly PartResult NodeAsleepResult = new(FirmwareUpdateStatus.ErrorTransmissionFailed, false);

    /// <summary>Whether a firmware update runs for the node.</summary>
    public bool IsFirmwareUpdateInProgress(ushort nodeId) => _firmwareSessions.ContainsKey(nodeId);

    /// <summary>Asks the node for its firmware update capabilities (zwave-js <c>getFirmwareUpdateCapabilities</c>).</summary>
    public async Task<Result<FirmwareUpdateCapabilities>> GetFirmwareUpdateCapabilitiesAsync(ushort nodeId, CancellationToken cancellationToken = default)
    {
        var meta = await GetAsync(new FirmwareUpdateMetaDataGet { NodeId = nodeId }, null, cancellationToken).ConfigureAwait(false);
        if (meta.IsFailure) return meta.Error!;
        return ToCapabilities(meta.Value!.FirmwareUpgradable, meta.Value.AdditionalFirmwareIds.Count, meta.Value.ContinuesToFunction,
            meta.Value.SupportsActivation, meta.Value.SupportsResuming, meta.Value.SupportsNonSecureTransfer);
    }

    /// <summary>The firmware update capabilities from the last interview (zwave-js <c>getFirmwareUpdateCapabilitiesCached</c>).</summary>
    public FirmwareUpdateCapabilities GetFirmwareUpdateCapabilitiesCached(ushort nodeId)
    {
        var node = GetOrAddNode(nodeId);
        if (node.GetValue(FirmwareUpdateMetaDataCc.FirmwareUpgradable) is not true
            || node.GetValue(FirmwareUpdateMetaDataCc.AdditionalFirmwareIds) is not int[] additional)
            return ToCapabilities(false, 0, null, null, null, null);
        return ToCapabilities(true, additional.Length, node.GetValue(FirmwareUpdateMetaDataCc.ContinuesToFunction) as bool?,
            node.GetValue(FirmwareUpdateMetaDataCc.SupportsActivation) as bool?, node.GetValue(FirmwareUpdateMetaDataCc.SupportsResuming) as bool?,
            node.GetValue(FirmwareUpdateMetaDataCc.SupportsNonSecureTransfer) as bool?);
    }

    private static FirmwareUpdateCapabilities ToCapabilities(bool upgradable, int additional, bool? continues, bool? activation, bool? resuming, bool? nonSecure) =>
        upgradable
            ? new FirmwareUpdateCapabilities(true, [.. Enumerable.Range(0, 1 + additional).Select(i => (byte)i)], continues, activation, resuming, nonSecure)
            : new FirmwareUpdateCapabilities(false, [], null, null, null, null);

    /// <summary>Updates one firmware target of a node. See <see cref="UpdateFirmwareAsync(ushort, IReadOnlyList{FirmwareImage}, FirmwareUpdateOptions?, CancellationToken)"/>.</summary>
    public Task<Result<FirmwareUpdateResult>> UpdateFirmwareAsync(ushort nodeId, FirmwareImage update, FirmwareUpdateOptions? options = null,
        CancellationToken cancellationToken = default) => UpdateFirmwareAsync(nodeId, [update], options, cancellationToken);

    /// <summary>
    /// Runs an OTA firmware update of one or more targets of a node, one after the other, and returns once it is
    /// complete. The node requests the fragments; each is sent as a Firmware Update Meta Data Report whose size fits the
    /// largest payload after encapsulation (and the node's limit). Progress is raised as
    /// <see cref="FirmwareUpdateProgressed"/>, the outcome as <see cref="FirmwareUpdateFinished"/>.
    /// </summary>
    /// <remarks>
    /// Ported from zwave-js <c>updateFirmware</c>, <c>prepareFirmwareUpdateInternal</c>, <c>beginFirmwareUpdateInternal</c>
    /// and <c>doFirmwareUpdateInternal</c>. A node's failure status is a successful <see cref="Result"/> with
    /// <see cref="FirmwareUpdateResult.Success"/> false; errors are reserved for updates that could not start (busy,
    /// target not upgradable, request refused or unanswered) and cancellation. Unlike zwave-js, a Status Report the node
    /// sends in the middle of the transfer ends it at once instead of timing out.
    /// <b>Use at your own risk:</b> a wrong image can make a device unusable.
    /// </remarks>
    public async Task<Result<FirmwareUpdateResult>> UpdateFirmwareAsync(ushort nodeId, IReadOnlyList<FirmwareImage> updates,
        FirmwareUpdateOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updates);
        options ??= new FirmwareUpdateOptions();
        if (updates.Count == 0) return Error.Validation(DeviceProtocolsErrors.Invalid, "At least one update must be provided.");
        if (updates.Any(u => u.Data.IsEmpty)) return Error.Validation(DeviceProtocolsErrors.Invalid, "All firmware updates must have a non-empty data buffer.");
        if (updates.Select(u => u.FirmwareTarget ?? 0).Distinct().Count() != updates.Count)
            return Error.Validation(DeviceProtocolsErrors.Invalid, "The target of all provided firmware updates must be unique.");

        var session = new FirmwareUpdateSession();
        if (!_firmwareSessions.TryAdd(nodeId, session))
            return Error.Conflict(DeviceProtocolsErrors.Busy, $"A firmware update is already in progress for node {nodeId}.");
        if (IsControllerFirmwareUpdateInProgress)
        {
            _firmwareSessions.TryRemove(nodeId, out _);
            return ControllerUpdateBusy();
        }
        var node = GetOrAddNode(nodeId);
        var keepAwake = node.KeepAwake;
        try
        {
            var result = await RunFirmwareUpdateAsync(node, session, updates, options, cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess && result.Value!.Success) keepAwake = true; // a sleeping node is interviewed when it wakes up
            return result;
        }
        catch (OperationCanceledException) when (session.AbortBeforeTransfer.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return FinishAborted(node);
        }
        catch (OperationCanceledException)
        {
            return Error.Unavailable(DeviceProtocolsErrors.Cancelled, $"The firmware update of node {nodeId} was cancelled.");
        }
        finally
        {
            _firmwareSessions.TryRemove(nodeId, out _);
            session.AbortAcknowledged.TrySetResult(false);
            session.AbortBeforeTransfer.Dispose();
            node.KeepAwake = keepAwake;
            if (!keepAwake) ReleaseKeepAwake(node);
        }
    }

    /// <summary>
    /// Aborts a running firmware update (zwave-js <c>abortFirmwareUpdate</c>). Before the transfer started, the update
    /// just stops. During the transfer, the next fragment request is answered with a corrupted fragment so the node
    /// gives up, and this waits for the node to confirm. Once the last fragment was sent, it is too late.
    /// </summary>
    public async Task<Result> AbortFirmwareUpdateAsync(ushort nodeId, CancellationToken cancellationToken = default)
    {
        if (!_firmwareSessions.TryGetValue(nodeId, out var session)) return Result.Success();
        _log.Info($"Z-Wave: node {nodeId}: aborting firmware update...");
        if (!session.Transferring)
        {
            try { await session.AbortBeforeTransfer.CancelAsync().ConfigureAwait(false); }
            catch (ObjectDisposedException) { }
            return Result.Success();
        }
        if (session.TooLateToAbort)
            return Error.Conflict(ZWaveErrors.FirmwareUpdateAbortFailed, "The firmware update was transmitted completely, cannot abort anymore.");
        session.AbortRequested = true;
        bool aborted;
        try
        {
            aborted = await session.AbortAcknowledged.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Stopped waiting for the node to confirm the abort.");
        }
        if (!aborted) return Error.Conflict(ZWaveErrors.FirmwareUpdateAbortFailed, $"Node {nodeId} did not acknowledge the aborted update.");
        _log.Info($"Z-Wave: node {nodeId}: firmware update aborted");
        return Result.Success();
    }

    private Result<FirmwareUpdateResult> FinishAborted(ZWaveNode node)
    {
        var result = new FirmwareUpdateResult(FirmwareUpdateStatus.ErrorTransmissionFailed, false, null, false);
        FirmwareUpdateFinished?.Invoke(node, result);
        return result;
    }

    private async Task<Result<FirmwareUpdateResult>> RunFirmwareUpdateAsync(ZWaveNode node, FirmwareUpdateSession session,
        IReadOnlyList<FirmwareImage> updates, FirmwareUpdateOptions options, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, session.AbortBeforeTransfer.Token);
        var token = linked.Token;
        node.KeepAwake = true;

        if (node.IsSleeping && node.Status != NodeStatus.Awake)
        {
            var awake = await WaitForWakeUpAsync(node, token).ConfigureAwait(false);
            if (awake.IsFailure) return AbortedOr(awake.Error!);
        }
        var prepared = await PrepareFirmwareUpdateAsync(node, [.. updates.Select(u => u.FirmwareTarget ?? 0)], token).ConfigureAwait(false);
        if (prepared.IsFailure) return AbortedOr(prepared.Error!);
        var prep = prepared.Value!;
        var meta = prep.Meta;

        // Resume and non-secure transfer only when the node supports them (non-secure only matters for secure nodes).
        var resume = options.Resume && meta.SupportsResuming == true;
        var nonSecureTransfer = options.NonSecureTransfer && node.UsesSecurity && meta.SupportsNonSecureTransfer == true;

        var checksums = updates.Select(u => Crc16.Compute(u.Data.Span)).ToArray();
        var skipFinishedFiles = -1;
        var shouldResume = resume && _previousFirmwareCrc.ContainsKey(node.Id);
        if (shouldResume)
        {
            skipFinishedFiles = Array.IndexOf(checksums, _previousFirmwareCrc[node.Id]);
            if (skipFinishedFiles == -1) shouldResume = false;
        }

        var totalBytes = updates.Sum(u => (long)u.Data.Length);
        long sentBytesOfPreviousFiles = 0;
        PartResult partResult = default;
        TimeSpan conservativeWait = TimeSpan.Zero;

        for (var i = 0; i < updates.Count; i++)
        {
            var update = updates[i];
            var target = update.FirmwareTarget ?? 0;
            var firmwareId = update.FirmwareId ?? (target == 0 ? meta.FirmwareId : meta.AdditionalFirmwareIds[target - 1]);
            if (i < skipFinishedFiles)
            {
                _log.Info($"Z-Wave: node {node.Id}: skipping already completed firmware update (part {i + 1} / {updates.Count})...");
                sentBytesOfPreviousFiles += update.Data.Length;
                continue;
            }
            _log.Info($"Z-Wave: node {node.Id}: updating firmware (part {i + 1} / {updates.Count})...");

            if (node.IsSleeping && node.Status == NodeStatus.Asleep)
            {
                var awake = await WaitForWakeUpAsync(node, token).ConfigureAwait(false);
                if (awake.IsFailure) return AbortedOr(awake.Error!);
            }

            var fragmentSize = nonSecureTransfer ? prep.FragmentSizeNonSecure : prep.FragmentSizeSecure;
            var started = await BeginFirmwareUpdateAsync(node, session, meta, target, firmwareId, fragmentSize, checksums[i], shouldResume,
                nonSecureTransfer, options, token).ConfigureAwait(false);
            if (started.IsFailure) return AbortedOr(started.Error!);

            if (started.Value is not { } accepted)
            {
                partResult = NodeAsleepResult;
            }
            else
            {
                // The node may not accept the unencrypted transfer: then the fragments must fit the encrypted frames.
                var transferNonSecure = accepted.NonSecureTransfer;
                if (nonSecureTransfer && !transferNonSecure) fragmentSize = prep.FragmentSizeSecure;
                _previousFirmwareCrc[node.Id] = checksums[i];
                if (shouldResume) _log.Info($"Z-Wave: node {node.Id} {(accepted.Resume ? "accepted" : "did not accept")} resuming the update...");
                if (transferNonSecure) _log.Info($"Z-Wave: node {node.Id}: firmware will be transferred without encryption...");

                var file = i + 1;
                var dataLength = update.Data.Length;
                long lastProgress = 0;
                partResult = await DoFirmwareUpdateAsync(node, session, update.Data, fragmentSize, transferNonSecure, options, (fragment, total) =>
                {
                    var now = Environment.TickCount64;
                    if (fragment == total || now - lastProgress >= 250)
                    {
                        lastProgress = now;
                        var sent = sentBytesOfPreviousFiles + Math.Min((long)fragment * fragmentSize, dataLength);
                        FirmwareUpdateProgressed?.Invoke(node, new FirmwareUpdateProgress(file, updates.Count, fragment, total,
                            Math.Round(sent * 100.0 / totalBytes, 2)));
                    }
                    if (fragment == total) sentBytesOfPreviousFiles += dataLength;
                }, ct).ConfigureAwait(false);
            }
            session.Transferring = false;
            // A node that fell asleep cannot acknowledge the abort.
            if (session.AbortRequested) session.AbortAcknowledged.TrySetResult(false);

            conservativeWait = ConservativeWaitTimeAfterFirmwareUpdate(partResult.WaitTime);
            if (!partResult.Success)
            {
                _log.Info($"Z-Wave: node {node.Id}: firmware update (part {i + 1} / {updates.Count}) failed with status {partResult.Status}");
                var failed = new FirmwareUpdateResult(partResult.Status, false, null, false);
                FirmwareUpdateFinished?.Invoke(node, failed);
                return failed;
            }
            if (i < updates.Count - 1)
            {
                _log.Info($"Z-Wave: node {node.Id}: firmware update (part {i + 1} / {updates.Count}) succeeded with status {partResult.Status}; "
                    + $"continuing with the next part in {(options.WaitBetweenParts ?? conservativeWait).TotalSeconds} seconds...");
                shouldResume = false;
                await Task.Delay(options.WaitBetweenParts ?? conservativeWait, Host.Time, token).ConfigureAwait(false);
            }
        }

        _previousFirmwareCrc.TryRemove(node.Id, out _);
        var result = new FirmwareUpdateResult(partResult.Status, true, conservativeWait, options.InterviewAfterUpdate);
        OnNodeFirmwareUpdated(node, result);
        FirmwareUpdateFinished?.Invoke(node, result);
        return result;

        Result<FirmwareUpdateResult> AbortedOr(Error error) =>
            session.AbortBeforeTransfer.IsCancellationRequested && !ct.IsCancellationRequested ? FinishAborted(node) : error;
    }

    /// <summary>zwave-js <c>Driver.getConservativeWaitTimeAfterFirmwareUpdate</c>: the advertised time plus a margin.</summary>
    internal static TimeSpan ConservativeWaitTimeAfterFirmwareUpdate(ushort? advertisedSeconds) => TimeSpan.FromSeconds(advertisedSeconds switch
    {
        null or 0 => 5,
        < 20 => advertisedSeconds.Value + 5,
        < 60 => advertisedSeconds.Value + 10,
        _ => advertisedSeconds.Value + 30,
    });

    /// <summary>
    /// zwave-js <c>Driver.onNodeFirmwareUpdated</c>: forgets the nonces (the node restarted) and interviews the node again
    /// after its wait time.
    /// </summary>
    private void OnNodeFirmwareUpdated(ZWaveNode node, FirmwareUpdateResult result)
    {
        Context.SecurityManagerS0?.DeleteAllNoncesFor(node.Id);
        Context.SecurityManager2For(node.Id)?.DeleteNonce(node.Id);
        if (!result.ReInterview || _cts is null) return;
        var token = _cts.Token;
        var wait = result.WaitTime ?? TimeSpan.FromSeconds(5);
        _log.Info($"Z-Wave: node {node.Id}: firmware updated, scheduling interview in {wait.TotalSeconds} seconds...");
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(wait, Host.Time, token).ConfigureAwait(false);
                node.InterviewStage = InterviewStage.None;
                var r = await InterviewNodeAsync(node.Id, token).ConfigureAwait(false);
                if (r.IsFailure) _log.Info($"Z-Wave: node {node.Id}: interview after the firmware update stopped: {r.Error!.Message}");
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
    }

    /// <summary>
    /// zwave-js <c>prepareFirmwareUpdateInternal</c>: checks that the targets can be updated and computes the fragment
    /// sizes with and without encryption.
    /// </summary>
    private async Task<Result<PreparedUpdate>> PrepareFirmwareUpdateAsync(ZWaveNode node, IReadOnlyList<byte> targets, CancellationToken ct)
    {
        var metaResult = await GetAsync(new FirmwareUpdateMetaDataGet { NodeId = node.Id }, null, ct).ConfigureAwait(false);
        if (metaResult.IsFailure)
        {
            return metaResult.Error!.Code == DeviceProtocolsErrors.Timeout
                ? Error.Timeout(ZWaveErrors.FirmwareUpdateFailedToStart, $"Failed to start the update: node {node.Id} did not respond in time!")
                : metaResult.Error!;
        }
        var meta = metaResult.Value!;
        var version = EffectiveFirmwareCcVersion(node);
        foreach (var target in targets)
        {
            if (target == 0)
            {
                if (!meta.FirmwareUpgradable)
                    return Error.Validation(ZWaveErrors.FirmwareNotUpgradable, "Failed to start the update: The Z-Wave chip firmware is not upgradable!");
            }
            else if (version < 3)
            {
                return Error.Validation(ZWaveErrors.FirmwareTargetNotFound,
                    "Failed to start the update: The node does not support upgrading a different firmware target than 0!");
            }
            else if (target > meta.AdditionalFirmwareIds.Count)
            {
                return Error.Validation(ZWaveErrors.FirmwareTargetNotFound, $"Failed to start the update: Firmware target #{target} not found on this node!");
            }
        }

        var fcc = new FirmwareUpdateMetaDataGet { NodeId = node.Id };
        var overhead = 2 + (version >= 2 ? 2 : 0); // report number, checksum
        var secure = ComputeNetCcPayloadSize(node, fcc) - overhead;
        var nonSecure = ComputeNetCcPayloadSize(node, fcc, ignoreEncapsulation: true) - overhead;
        // A maximum fragment size of 0 would stall the update; it is ignored like a missing one.
        if (meta.MaxFragmentSize is { } max and > 0)
        {
            secure = Math.Min(secure, max);
            nonSecure = Math.Min(nonSecure, max);
        }
        return new PreparedUpdate(meta, secure, nonSecure);
    }

    private static byte EffectiveFirmwareCcVersion(ZWaveNode node)
    {
        var v = node.GetVersion(CommandClasses.FirmwareUpdateMetaData);
        return v != 0 ? v : FirmwareUpdateMetaDataCc.Definition.ImplementedVersion;
    }

    /// <summary>
    /// The largest CC payload (including the CC's own header) that fits one frame to the node with the encapsulation it
    /// would get (zwave-js <c>Driver.computeNetCCPayloadSize</c> and <c>getMaxPayloadLength</c>; singlecast only).
    /// </summary>
    internal int ComputeNetCcPayloadSize(ZWaveNode node, CommandClass command, bool ignoreEncapsulation = false,
        TransmitOptions transmitOptions = TransmitOptions.Default)
    {
        int baseLength;
        if (node.IsLongRange && Identity?.MaxLongRangePayloadSize is { } lr)
        {
            baseLength = lr;
        }
        else
        {
            // INS13954-7, 4.3.3.1.5
            var max = Identity?.MaxPayloadSize ?? 46;
            baseLength = (transmitOptions & TransmitOptions.Explore) != 0 ? max
                : (transmitOptions & TransmitOptions.AutoRoute) != 0 ? max + 2
                : max + 8;
        }

        var overhead = ((ushort)command.Cc >= 0xF100 ? 2 : 1) + 1;
        if (!ignoreEncapsulation)
        {
            // Multi Channel: CC + command + source + destination (V1: CC + command + endpoint).
            if (command.EndpointIndex > 0) overhead += node.GetVersion(CommandClasses.MultiChannel) == 1 ? 3 : 4;
            var securityClass = ChooseSecurityClass(node, command);
            if (securityClass == SecurityClass.S0Legacy) overhead += 2 + 18; // nonce, receiver nonce ID, MAC
            else if (SecurityClasses.IsS2(securityClass)) overhead += 2 + 2 + 8; // sequence number, control, auth tag
        }
        return baseLength - overhead;
    }

    /// <summary>
    /// zwave-js <c>beginFirmwareUpdateInternal</c>: sends the Request Get and waits for the node's answer, which may take
    /// a while. Null value: the node fell asleep first.
    /// </summary>
    private async Task<Result<(bool Resume, bool NonSecureTransfer)?>> BeginFirmwareUpdateAsync(ZWaveNode node, FirmwareUpdateSession session,
        FirmwareUpdateMetaDataReport meta, byte target, ushort firmwareId, int fragmentSize, ushort checksum, bool resume, bool nonSecureTransfer,
        FirmwareUpdateOptions options, CancellationToken ct)
    {
        _log.Info($"Z-Wave: node {node.Id}: starting firmware update...");
        // Requests that are left over from an earlier attempt must not be answered.
        while (session.Inbox.Reader.TryRead(out _)) { }
        while (session.RequestReports.Reader.TryRead(out _)) { }

        session.Transferring = true;
        var request = new FirmwareUpdateRequestGet(meta.ManufacturerId, firmwareId, checksum)
        {
            NodeId = node.Id,
            FirmwareTarget = target,
            FragmentSize = (ushort)fragmentSize,
            Activation = false,
            HardwareVersion = meta.HardwareVersion,
            Resume = resume,
            NonSecureTransfer = nonSecureTransfer,
        };
        // The answer can take a minute (manual activation on some devices), so it is collected from the inbox.
        var sent = await SendCommandAsync(request, new SendCommandOptions { NoReport = true }, ct).ConfigureAwait(false);
        if (sent.IsFailure)
        {
            session.Transferring = false;
            return sent.Error!;
        }
        var (report, asleep) = await ReadUntilAsleepAsync(session.RequestReports.Reader, node, Options.ReportTimeout + options.RequestReportTimeout, ct)
            .ConfigureAwait(false);
        if (asleep) return ((bool, bool)?)null;
        if (report is null)
        {
            session.Transferring = false;
            return Error.Timeout(ZWaveErrors.FirmwareUpdateFailedToStart, $"Failed to start the update: node {node.Id} did not answer the update request!");
        }

        var message = report.Status switch
        {
            FirmwareUpdateRequestStatus.Ok => null,
            FirmwareUpdateRequestStatus.ErrorAuthenticationExpected => "A manual authentication event (e.g. button push) was expected!",
            FirmwareUpdateRequestStatus.ErrorBatteryLow => "The battery level is too low!",
            FirmwareUpdateRequestStatus.ErrorFirmwareUpgradeInProgress => "A firmware upgrade is already in progress!",
            FirmwareUpdateRequestStatus.ErrorInvalidManufacturerOrFirmwareId => "Invalid manufacturer or firmware id!",
            FirmwareUpdateRequestStatus.ErrorInvalidHardwareVersion => "Invalid hardware version!",
            FirmwareUpdateRequestStatus.ErrorNotUpgradable => $"Firmware target #{target} is not upgradable!",
            FirmwareUpdateRequestStatus.ErrorFragmentSizeTooLarge => "The chosen fragment size is too large!",
            _ => $"The node answered with status {report.Status}!",
        };
        if (message is not null)
        {
            session.Transferring = false;
            var code = report.Status switch
            {
                FirmwareUpdateRequestStatus.ErrorFirmwareUpgradeInProgress => DeviceProtocolsErrors.Busy,
                FirmwareUpdateRequestStatus.ErrorNotUpgradable => ZWaveErrors.FirmwareNotUpgradable,
                _ => ZWaveErrors.FirmwareUpdateFailedToStart,
            };
            return Error.Conflict(code, $"Failed to start the update: {message}");
        }
        return (report.Resume == true, report.NonSecureTransfer == true);
    }

    /// <summary>
    /// zwave-js <c>doFirmwareUpdateInternal</c>: answers the node's fragment requests until the last fragment went out (or
    /// the update was aborted), then waits for the Status Report.
    /// </summary>
    private async Task<PartResult> DoFirmwareUpdateAsync(ZWaveNode node, FirmwareUpdateSession session, ReadOnlyMemory<byte> data, int fragmentSize,
        bool nonSecureTransfer, FirmwareUpdateOptions options, Action<int, int> onProgress, CancellationToken ct)
    {
        var numFragments = (data.Length + fragmentSize - 1) / fragmentSize;
        FirmwareUpdateStatusReport? statusReport = null;

        while (statusReport is null)
        {
            var (received, asleep) = await ReadUntilAsleepAsync(session.Inbox.Reader, node, options.FragmentRequestTimeout, ct).ConfigureAwait(false);
            if (asleep) return NodeAsleepResult;
            if (received is null)
            {
                // The device may stop requesting fragments; time out so the update can be restarted.
                _log.Warning($"Z-Wave: node {node.Id}: firmware update timed out");
                return new PartResult(FirmwareUpdateStatus.ErrorTimeout, false);
            }
            if (received is FirmwareUpdateStatusReport early)
            {
                statusReport = early;
                break;
            }
            var request = (FirmwareUpdateFragmentGet)received;

            // A node that requests fragments is awake.
            if (node.IsSleeping && node.Status != NodeStatus.Awake) SetStatus(node, NodeStatus.Awake);

            if (request.ReportNumber > numFragments || request.ReportNumber == 0)
            {
                _log.Info($"Z-Wave: node {node.Id}: received Firmware Update Get for an out-of-bounds fragment. Forcing the node to abort...");
                await SendCorruptedFirmwareFragmentAsync(node, request.ReportNumber, fragmentSize, nonSecureTransfer, ct).ConfigureAwait(false);
                if (node.Status == NodeStatus.Asleep) return NodeAsleepResult;
                break;
            }

            var done = false;
            for (var num = request.ReportNumber; num < request.ReportNumber + request.NumReports && num <= numFragments; num++)
            {
                var offset = (num - 1) * fragmentSize;
                var fragment = data.Slice(offset, Math.Min(fragmentSize, data.Length - offset));
                if (session.AbortRequested)
                {
                    await SendCorruptedFirmwareFragmentAsync(node, request.ReportNumber, fragment.Length, nonSecureTransfer, ct).ConfigureAwait(false);
                    if (node.Status == NodeStatus.Asleep) return NodeAsleepResult;
                    done = true;
                    break;
                }

                _log.Debug($"Z-Wave: node {node.Id}: sending firmware fragment {num} / {numFragments}");
                var isLast = num == numFragments;
                var sent = await SendFirmwareFragmentAsync(node, num, isLast, fragment, nonSecureTransfer, ct).ConfigureAwait(false);
                if (sent.IsFailure)
                {
                    if (sent.Error!.Code == DeviceProtocolsErrors.Cancelled) throw new OperationCanceledException(ct);
                    if (node.Status == NodeStatus.Asleep) return NodeAsleepResult;
                    // Wait for the node to request the fragment again.
                    _log.Warning($"Z-Wave: node {node.Id}: failed to send firmware fragment {num} / {numFragments}");
                    break;
                }
                // Once the last fragment is out, aborting is no longer possible (set before the progress event, whose
                // handlers may try to abort).
                if (isLast) session.TooLateToAbort = true;
                onProgress(num, numFragments);
                if (isLast)
                {
                    done = true;
                    break;
                }
            }
            if (done) break;
        }

        // Finalize: wait for the node's verdict (the spec gives no limit; zwave-js waits 5 minutes).
        if (statusReport is null)
        {
            using var timeout = new CancellationTokenSource(options.StatusReportTimeout, Host.Time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            try
            {
                while (statusReport is null)
                {
                    if (await session.Inbox.Reader.ReadAsync(linked.Token).ConfigureAwait(false) is FirmwareUpdateStatusReport sr) statusReport = sr;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }

        if (session.AbortRequested) session.AbortAcknowledged.TrySetResult(statusReport?.Status == FirmwareUpdateStatus.ErrorTransmissionFailed);
        if (statusReport is null)
        {
            _log.Warning($"Z-Wave: node {node.Id}: the node did not acknowledge the completed update");
            return new PartResult(FirmwareUpdateStatus.ErrorTimeout, false);
        }
        // OkWaitingForActivation should not happen: delayed activation is never requested.
        return new PartResult(statusReport.Status, statusReport.Status >= FirmwareUpdateStatus.OkWaitingForActivation, statusReport.WaitTime);
    }

    private Task<Result<CommandClass?>> SendFirmwareFragmentAsync(ZWaveNode node, int number, bool isLast, ReadOnlyMemory<byte> fragment,
        bool nonSecureTransfer, CancellationToken ct) =>
        SendCommandAsync(new FirmwareUpdateFragmentReport((ushort)number, isLast, fragment) { NodeId = node.Id },
            new SendCommandOptions { SecurityClass = nonSecureTransfer ? SecurityClass.None : null, SendEvenIfAsleep = true }, ct);

    /// <summary>zwave-js <c>sendCorruptedFirmwareUpdateReport</c>: random data marked as the last fragment, so the node aborts.</summary>
    private async Task SendCorruptedFirmwareFragmentAsync(ZWaveNode node, int number, int length, bool nonSecureTransfer, CancellationToken ct)
    {
        var r = await SendFirmwareFragmentAsync(node, number, true, RandomNumberGenerator.GetBytes(Math.Max(1, length)), nonSecureTransfer, ct)
            .ConfigureAwait(false);
        if (r.IsFailure) _log.Debug($"Z-Wave: node {node.Id}: corrupted firmware fragment not delivered: {r.Error!.Message}");
    }

    /// <summary>
    /// Reads the next item, giving up when the node falls asleep (zwave-js <c>waitForCommandUntilAsleep</c>). Item null and
    /// Asleep false: timeout.
    /// </summary>
    private async Task<(T? Item, bool Asleep)> ReadUntilAsleepAsync<T>(ChannelReader<T> reader, ZWaveNode node, TimeSpan timeout, CancellationToken ct)
        where T : class
    {
        if (node.Status == NodeStatus.Asleep) return (null, true);
        using var asleep = new CancellationTokenSource();
        using var expired = new CancellationTokenSource(timeout, Host.Time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, asleep.Token, expired.Token);
        void OnStatus(ZWaveNode n, NodeStatus s)
        {
            if (n.Id == node.Id && s == NodeStatus.Asleep)
            {
                try { asleep.Cancel(); }
                catch (ObjectDisposedException) { }
            }
        }
        NodeStatusChanged += OnStatus;
        try
        {
            return (await reader.ReadAsync(linked.Token).ConfigureAwait(false), false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, asleep.IsCancellationRequested);
        }
        finally
        {
            NodeStatusChanged -= OnStatus;
        }
    }

    /// <summary>
    /// Routes Firmware Update Meta Data commands: those of a running update go to its session; requests that treat us
    /// as an update target are answered (zwave-js <c>handleFirmwareUpdateMetaDataGet</c>, <c>...RequestGet</c>,
    /// <c>...PrepareGet</c>, <c>handleUnexpectedFirmwareUpdateGet</c>).
    /// </summary>
    private void OnFirmwareUpdateCommand(ReceivedCommand received)
    {
        var command = received.Command;
        if (command.Cc != CommandClasses.FirmwareUpdateMetaData) return;
        if (_firmwareSessions.TryGetValue(received.NodeId, out var session))
        {
            switch (command)
            {
                case FirmwareUpdateFragmentGet or FirmwareUpdateStatusReport:
                    session.Inbox.Writer.TryWrite(command);
                    return;
                case FirmwareUpdateRequestReport report:
                    session.RequestReports.Writer.TryWrite(report);
                    return;
            }
        }

        CommandClass? reply = command switch
        {
            // We do not support updating our own firmware. Z-Wave JS advertises itself as firmware 1 with ID 0.
            FirmwareUpdateMetaDataGet => new FirmwareUpdateMetaDataReport(0xFFFF, false) { HardwareVersion = 0, AdditionalFirmwareIds = [0] },
            FirmwareUpdateRequestGet => new FirmwareUpdateRequestReport(FirmwareUpdateRequestStatus.ErrorNotUpgradable),
            FirmwareUpdatePrepareGet => new FirmwareUpdatePrepareReport(FirmwareDownloadStatus.ErrorNotDownloadable, 0),
            _ => null,
        };
        var token = _cts?.Token ?? CancellationToken.None;
        if (reply is not null)
        {
            reply.NodeId = received.NodeId;
            reply.EndpointIndex = command.EndpointIndex;
            var options = new SendCommandOptions { SecurityClass = command.SecurityClass ?? SecurityClass.None, SendEvenIfAsleep = true };
            _ = Task.Run(async () =>
            {
                var r = await SendCommandAsync(reply, options, token).ConfigureAwait(false);
                if (r.IsFailure) _log.Debug($"Z-Wave: answer {reply.GetType().Name} to node {received.NodeId} failed: {r.Error!.Message}");
            }, CancellationToken.None);
            return;
        }
        if (command is FirmwareUpdateFragmentGet get)
        {
            // No update in progress: make the node abort with a corrupted fragment.
            _log.Info($"Z-Wave: node {received.NodeId}: received Firmware Update Get, but no firmware update is in progress. Forcing the node to abort...");
            var node = GetOrAddNode(received.NodeId);
            var secure = command.SecurityClass is { } c && c != SecurityClass.None;
            var size = ComputeNetCcPayloadSize(node, command, ignoreEncapsulation: !secure) - 2 - (EffectiveFirmwareCcVersion(node) >= 2 ? 2 : 0);
            _ = Task.Run(() => SendCorruptedFirmwareFragmentAsync(node, get.ReportNumber, size, !secure, token), CancellationToken.None);
        }
    }
}
