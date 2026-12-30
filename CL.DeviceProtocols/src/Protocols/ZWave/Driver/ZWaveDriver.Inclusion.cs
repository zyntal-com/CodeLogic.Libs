using System.Text.RegularExpressions;
using System.Threading.Channels;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CL.DeviceProtocols.Protocols.ZWave.Serial;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.NetworkMgmt;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

/// <summary>Inclusion, exclusion, secure bootstrapping (S2 and S0), SmartStart and failed nodes.</summary>
/// <remarks>
/// Ported from zwave-js <c>controller/Controller.ts</c>: <c>beginInclusion</c>, <c>handleAddNodeStatusReport</c>,
/// <c>beginExclusion</c>, <c>secureBootstrapS2</c>, <c>secureBootstrapS0</c>, <c>handleSmartStartInclusion</c> and
/// <c>removeFailedNode</c>. Only one network operation runs at a time.
/// </remarks>
public sealed partial class ZWaveDriver
{
    private const byte KexScheme1 = 1;
    private const byte EcdhCurve25519 = 0;

    private static readonly TimeSpan StatusStepTimeout = TimeSpan.FromSeconds(60);
    private readonly SemaphoreSlim _networkLock = new(1, 1);
    private readonly List<ProvisioningEntry> _provisioning = [];
    private readonly Lock _provisioningLock = new();
    private bool _smartStartListening;
    private ushort? _bootstrappingS2Node;
    private readonly Lock _bootstrapLock = new();
    private bool _deferredS2NonceGet;
    private TaskCompletionSource<KexFailType>? _cancelBootstrapS2;

    /// <summary>The node being bootstrapped with S2, if any.</summary>
    public ushort? BootstrappingS2Node => _bootstrappingS2Node;

    /// <summary>Cancels a running S2 bootstrapping, sending KEX Fail with <paramref name="reason"/>.</summary>
    public void CancelSecureBootstrapS2(KexFailType reason = KexFailType.BootstrappingCanceled) => _cancelBootstrapS2?.TrySetResult(reason);

    /// <summary>A node was added to the network (after secure bootstrapping, before its interview).</summary>
    public event Action<InclusionResult>? NodeAdded;

    /// <summary>A node was removed from the network (exclusion or failed-node removal).</summary>
    public event Action<ushort>? NodeRemoved;

    /// <summary>A node is not in the network any more: the same as <see cref="NodeRemoved"/>, with what was known about it.</summary>
    internal event Action<ZWaveNode>? NodeLeft;

    /// <summary>Whether an inclusion, exclusion or other network operation is running.</summary>
    public bool IsNetworkBusy => _networkLock.CurrentCount == 0;

    // ── Inclusion ───────────────────────────────────────────────────────────

    /// <summary>
    /// Puts the controller into inclusion mode and adds the next node that asks to join (press its button), then
    /// secures it as <see cref="InclusionOptions.Strategy"/> says and interviews it in the background.
    /// </summary>
    public async Task<Result<InclusionResult>> IncludeNodeAsync(InclusionOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new InclusionOptions();
        if (!await _networkLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return Error.Conflict(DeviceProtocolsErrors.Busy, "Another network operation is running.");
        try
        {
            using var statuses = ListenFor<AddNodeStatusReport>();
            var start = await Host.SendAsync(new AddNodeToNetworkRequest(AddNodeType.Any), cancellationToken).ConfigureAwait(false);
            if (start.IsFailure) return start.Error!;
            if (start.Value!.Status != AddNodeStatus.Ready)
                return Error.Conflict(DeviceProtocolsErrors.AddFailed, "The controller could not start inclusion.");
            _log.Info("Z-Wave: inclusion started");
            return await RunAddNodeAsync(statuses, options, null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await ResumeSmartStartAsync().ConfigureAwait(false);
            _networkLock.Release();
        }
    }

    private async Task<Result<InclusionResult>> RunAddNodeAsync(StatusListener<AddNodeStatusReport> statuses, InclusionOptions options,
        ProvisioningEntry? provisioning, CancellationToken ct)
    {
        NodeUpdatePayload? info = null;
        var isController = false;
        var timeout = options.Timeout;
        while (true)
        {
            var report = await statuses.ReadAsync(timeout, ct).ConfigureAwait(false);
            if (report is null)
            {
                await StopInclusionAsync().ConfigureAwait(false);
                return ct.IsCancellationRequested
                    ? Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Inclusion was cancelled.")
                    : Error.Timeout(DeviceProtocolsErrors.AddFailed, "No node joined in time.");
            }
            switch (report.Status)
            {
                case AddNodeStatus.NodeFound:
                    timeout = StatusStepTimeout;
                    continue;
                case AddNodeStatus.AddingEndNode or AddNodeStatus.AddingController:
                    info = report.NodeInfo;
                    isController = report.Status == AddNodeStatus.AddingController;
                    continue;
                case AddNodeStatus.ProtocolDone:
                    var stop = await Host.SendAsync(new AddNodeToNetworkRequest(AddNodeType.Stop), CancellationToken.None).ConfigureAwait(false);
                    if (stop.IsFailure || stop.Value!.Status == AddNodeStatus.Failed)
                        return Error.Conflict(DeviceProtocolsErrors.AddFailed, "The controller could not finish the inclusion.");
                    break;
                case AddNodeStatus.Done:
                    break;
                case AddNodeStatus.Failed:
                    await StopInclusionAsync(waitForCallback: false).ConfigureAwait(false);
                    return Error.Conflict(DeviceProtocolsErrors.AddFailed, "Inclusion failed.");
                default:
                    continue;
            }
            break;
        }
        if (info is null) return Error.Conflict(DeviceProtocolsErrors.AddFailed, "The controller did not report the new node.");

        var node = GetOrAddNode(info.NodeId);
        NodeInterview.ApplyNodeInfo(node, info);
        SetStatus(node, NodeStatus.Alive);
        _log.Info($"Z-Wave: node {node.Id} joined the network");
        if (!node.IsLongRange)
        {
            // Where the node learns its routes to the controller from; without one it is only heard in direct range.
            var suc = await AssignSucReturnRoutesCoreAsync(node.Id, ct).ConfigureAwait(false);
            if (suc.IsFailure) _log.Warning($"Z-Wave: no return route to the controller for node {node.Id}: {suc.Error!.Message}");
        }

        var (failure, low) = await BootstrapSecurityAsync(node, options, isController, provisioning, ct).ConfigureAwait(false);
        var result = new InclusionResult(node, low, failure);
        if (provisioning is not null) provisioning.NodeId = node.Id;
        NodeAdded?.Invoke(result);
        if (options.Interview) _ = Task.Run(() => InterviewInBackgroundAsync(node.Id), CancellationToken.None);
        return result;
    }

    private async Task InterviewInBackgroundAsync(ushort nodeId)
    {
        try
        {
            var r = await InterviewNodeAsync(nodeId, _cts?.Token ?? CancellationToken.None).ConfigureAwait(false);
            if (r.IsFailure) _log.Warning($"Z-Wave: interview of new node {nodeId} failed: {r.Error!.Message}");
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Takes the controller out of inclusion mode.</summary>
    public async Task<Result> StopInclusionAsync(bool waitForCallback = true)
    {
        var stop = new AddNodeToNetworkRequest(AddNodeType.Stop, waitForCallback: waitForCallback);
        var r = await Host.ExecuteAsync(stop).ConfigureAwait(false);
        return r.IsSuccess ? Result.Success() : r.Error!;
    }

    private async Task<(SecurityBootstrapFailure? Failure, bool LowSecurity)> BootstrapSecurityAsync(ZWaveNode node, InclusionOptions options,
        bool isController, ProvisioningEntry? provisioning, CancellationToken ct)
    {
        var forcedS2 = false;
        if (provisioning is not null && !node.Supports(CommandClasses.Security2))
        {
            // SmartStart implies S2 even when the NIF does not list it.
            node.SetCc(CommandClasses.Security2, new CcSupport(true, false, true, 1));
            forcedS2 = true;
        }
        var strategy = provisioning is not null ? InclusionStrategy.SecurityS2 : options.Strategy;
        if (node.Supports(CommandClasses.Security2) && strategy is InclusionStrategy.Default or InclusionStrategy.SecurityS2)
        {
            var failure = await SecureBootstrapS2Async(node, options, provisioning, ct).ConfigureAwait(false);
            var actual = node.HighestSecurityClass;
            if (failure is null && actual == SecurityClass.S0Legacy) failure = SecurityBootstrapFailure.S0Downgrade;
            else if (failure is null && (actual is null || !SecurityClasses.IsS2(actual.Value))) failure = SecurityBootstrapFailure.Unknown;
            if (forcedS2 && (actual is null || !SecurityClasses.IsS2(actual.Value))) node.RemoveCc(CommandClasses.Security2);
            return (failure, failure is not null);
        }
        if (node.Supports(CommandClasses.Security) &&
            (strategy == InclusionStrategy.SecurityS0 || (strategy == InclusionStrategy.Default && (options.ForceSecurity || RequiresSecurity(node.DeviceClass)))))
        {
            var failure = await SecureBootstrapS0Async(node, isController, ct).ConfigureAwait(false);
            return (failure, failure is not null);
        }
        foreach (var c in SecurityClasses.Order) node.SetSecurityClass(c, false);
        return (null, false);
    }

    /// <summary>Device classes that must be secured (zwave-js <c>requiresSecurity</c>): secure entry control devices.</summary>
    private static bool RequiresSecurity(DeviceClass? dc) =>
        dc is { Generic: 0x40 } d && d.Specific is 0x03 or 0x05 or 0x06 or 0x07 or 0x08 or 0x09 or 0x0A or 0x0B;

    // ── S2 bootstrapping ────────────────────────────────────────────────────

    private SendCommandOptions KexOptions(SecurityClass security) => new()
    {
        Priority = MessagePriority.Controller,
        SecurityClass = security,
        NoReport = true,
        SendEvenIfAsleep = true,
    };

    private async Task<SecurityBootstrapFailure?> SecureBootstrapS2Async(ZWaveNode node, InclusionOptions options, ProvisioningEntry? provisioning,
        CancellationToken ct)
    {
        _bootstrappingS2Node = node.Id;
        _deferredS2NonceGet = false;
        _cancelBootstrapS2 = new TaskCompletionSource<KexFailType>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            return await RunSecureBootstrapS2Async(node, options, provisioning, _cancelBootstrapS2.Task, ct).ConfigureAwait(false);
        }
        finally
        {
            _bootstrappingS2Node = null;
            _cancelBootstrapS2 = null;
            _deferredS2NonceGet = false;
        }
    }

    private async Task<SecurityBootstrapFailure?> RunSecureBootstrapS2Async(ZWaveNode node, InclusionOptions options, ProvisioningEntry? provisioning,
        Task<KexFailType> cancelled, CancellationToken ct)
    {
        void Ungrant()
        {
            foreach (var c in SecurityClasses.Order) node.SetSecurityClass(c, false);
        }

        var m = Context.SecurityManager2For(node.Id);
        var keys = node.IsLongRange ? LongRangeNetworkKeys : NetworkKeys;
        if (m is null)
        {
            Ungrant();
            return SecurityBootstrapFailure.NoKeysConfigured;
        }
        var callbacks = provisioning is not null ? ProvisioningCallbacks(provisioning) : options.UserCallbacks ?? Options.InclusionUserCallbacks;
        if (callbacks is null)
        {
            Ungrant();
            return SecurityBootstrapFailure.S2NoUserCallbacks;
        }

        var plain = KexOptions(SecurityClass.None);
        var temp = KexOptions(SecurityClass.Temporary);

        async Task<SecurityBootstrapFailure> AbortAsync(KexFailType? fail, SecurityBootstrapFailure result, bool user = false)
        {
            if (fail is { } f)
            {
                var sent = await SendCommandAsync(new Security2KexFail(f) { NodeId = node.Id }, plain, CancellationToken.None).ConfigureAwait(false);
                if (sent.IsFailure) _log.Debug($"Z-Wave: KEX Fail to node {node.Id} not sent: {sent.Error!.Message}");
            }
            Ungrant();
            m.DeleteNonce(node.Id);
            m.TempKeys.TryRemove(node.Id, out _);
            if (user)
            {
                try { callbacks.Abort?.Invoke(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { _log.Debug($"Z-Wave: inclusion abort callback threw: {ex.Message}"); }
            }
            _log.Warning($"Z-Wave: S2 bootstrapping of node {node.Id} failed: {result}");
            return result;
        }

        // KEX Get → KEX Report (TA1).
        var kex = await GetAsync(new Security2KexGet { NodeId = node.Id }, plain with { NoReport = false, ReportTimeout = Options.KexTimeout }, ct)
            .ConfigureAwait(false);
        if (kex.IsFailure) return await AbortAsync(null, SecurityBootstrapFailure.Timeout).ConfigureAwait(false);
        var kexParams = kex.Value!;
        if (kexParams.Echo) return await AbortAsync(KexFailType.NoVerify, SecurityBootstrapFailure.ParameterMismatch).ConfigureAwait(false);
        if (kexParams.SupportedKexSchemes is not [KexScheme1])
            return await AbortAsync(KexFailType.NoSupportedScheme, SecurityBootstrapFailure.ParameterMismatch).ConfigureAwait(false);
        if (kexParams.SupportedEcdhProfiles is not [EcdhCurve25519])
            return await AbortAsync(KexFailType.NoSupportedCurve, SecurityBootstrapFailure.ParameterMismatch).ConfigureAwait(false);
        if (kexParams.RequestCsa) return await AbortAsync(KexFailType.BootstrappingCanceled, SecurityBootstrapFailure.ParameterMismatch).ConfigureAwait(false);

        // Only classes we have keys for can be granted.
        var supported = kexParams.RequestedKeys.Where(k => SecurityClasses.Order.Contains(k) && keys.ContainsKey(k)).ToList();
        if (supported.Count == 0) return await AbortAsync(KexFailType.NoKeyMatch, SecurityBootstrapFailure.ParameterMismatch).ConfigureAwait(false);

        // Ask the application which classes to grant (TAI1).
        var grant = await WithTimeoutAsync(t => callbacks.GrantSecurityClassesAsync(new InclusionGrant(supported, false), t), Options.KexUserTimeout, ct)
            .ConfigureAwait(false);
        if (grant is null) return await AbortAsync(KexFailType.BootstrappingCanceled, SecurityBootstrapFailure.UserCanceled, user: true).ConfigureAwait(false);
        var granted = supported.Where(grant.SecurityClasses.Contains).ToList();
        if (granted.Count == 0) return await AbortAsync(KexFailType.BootstrappingCanceled, SecurityBootstrapFailure.UserCanceled, user: true).ConfigureAwait(false);

        // KEX Set → the node's Public Key Report (TA2).
        Result<CommandClass?> pubKeyAnswer;
        using (var pubWaiter = ArmFrom(node.Id, c => c is Security2PublicKeyReport or Security2KexFail))
        {
            var set = await SendCommandAsync(new Security2KexSet(false, false, KexScheme1, EcdhCurve25519, granted) { NodeId = node.Id }, plain, ct)
                .ConfigureAwait(false);
            if (set.IsFailure) return await AbortAsync(null, SecurityBootstrapFailure.Timeout).ConfigureAwait(false);
            pubKeyAnswer = await pubWaiter.WaitAsync(Options.KexTimeout, ct).ConfigureAwait(false);
        }
        if (pubKeyAnswer.IsFailure) return await AbortAsync(null, SecurityBootstrapFailure.Timeout).ConfigureAwait(false);
        if (pubKeyAnswer.Value is not Security2PublicKeyReport { IncludingNode: false } nodeKeyReport)
            return await AbortAsync(null, SecurityBootstrapFailure.NodeCanceled).ConfigureAwait(false);
        var nodePublicKey = nodeKeyReport.PublicKey.ToArray();
        var tai2 = Host.Time.GetTimestamp();

        var (privateKey, publicKey) = X25519.GenerateKeyPair();
        // The node may answer with its KEX Set echo as soon as it has our key and a nonce: listen from here on.
        using var echoWaiter = ArmFrom(node.Id, c => c is Security2KexSet { Echo: true } or Security2KexFail);
        var sentKey = await SendCommandAsync(new Security2PublicKeyReport(true, publicKey) { NodeId = node.Id }, plain, ct).ConfigureAwait(false);
        if (sentKey.IsFailure) return await AbortAsync(null, SecurityBootstrapFailure.Timeout).ConfigureAwait(false);

        // Authenticated classes: the node hides the first two key bytes; the PIN (first DSK block) fills them in (TAI2).
        if (granted.Contains(SecurityClass.S2AccessControl) || granted.Contains(SecurityClass.S2Authenticated))
        {
            var dsk = Dsk.Format(nodePublicKey.AsSpan(0, 16))[5..];
            string? pin;
            if (Dsk.IsValid(options.Dsk) || (provisioning is not null && Dsk.IsValid(provisioning.Dsk)))
            {
                var full = Dsk.IsValid(options.Dsk) ? options.Dsk! : provisioning!.Dsk;
                pin = full[5..] == dsk ? full[..5] : null;
            }
            else
            {
                var remaining = Options.KexUserTimeout - Host.Time.GetElapsedTime(tai2);
                pin = remaining <= TimeSpan.Zero ? null
                    : await WithTimeoutAsync(t => callbacks.ValidateDskAndEnterPinAsync(dsk, t), remaining, ct).ConfigureAwait(false);
            }
            if (pin is null || !PinPattern().IsMatch(pin))
                return await AbortAsync(KexFailType.BootstrappingCanceled, SecurityBootstrapFailure.UserCanceled, user: true).ConfigureAwait(false);
            Dsk.ApplyPin(nodePublicKey, ushort.Parse(pin, System.Globalization.CultureInfo.InvariantCulture));
        }

        byte[] shared;
        try
        {
            shared = X25519.SharedSecret(privateKey, nodePublicKey);
        }
        catch (ArgumentException)
        {
            return await AbortAsync(KexFailType.BootstrappingCanceled, SecurityBootstrapFailure.Unknown).ConfigureAwait(false);
        }
        var tempKeys = S2Kdf.DeriveTempKeys(S2Kdf.ComputePrk(shared, publicKey, nodePublicKey));
        bool answerDeferred;
        lock (_bootstrapLock)
        {
            m.DeleteNonce(node.Id);
            m.TempKeys[node.Id] = tempKeys;
            answerDeferred = _deferredS2NonceGet;
            _deferredS2NonceGet = false;
        }
        if (answerDeferred)
        {
            await SendReplyAsync(node.Id, new Security2NonceReport(true, false, m.GenerateNonce(node.Id)) { NodeId = node.Id }).ConfigureAwait(false);
        }

        // The node echoes KEX Set under the temporary key. If it cannot be decrypted, the PIN was wrong.
        var echoTimeout = Options.KexUserTimeout - Host.Time.GetElapsedTime(tai2);
        if (echoTimeout <= TimeSpan.Zero) return await AbortAsync(null, SecurityBootstrapFailure.UserCanceled, user: true).ConfigureAwait(false);
        var waiting = echoWaiter.WaitAsync(echoTimeout, ct);
        if (await Task.WhenAny(waiting, cancelled).ConfigureAwait(false) == cancelled)
            return await AbortAsync(await cancelled.ConfigureAwait(false), SecurityBootstrapFailure.S2IncorrectPin).ConfigureAwait(false);
        var echoAnswer = await waiting.ConfigureAwait(false);
        if (echoAnswer.IsFailure) return await AbortAsync(null, SecurityBootstrapFailure.Timeout).ConfigureAwait(false);
        switch (echoAnswer.Value)
        {
            case Security2KexFail:
                return await AbortAsync(null, SecurityBootstrapFailure.NodeCanceled).ConfigureAwait(false);
            case Security2KexSet { Echo: false } or Security2KexSet { Reserved: not 0 }:
                return await AbortAsync(KexFailType.WrongSecurityLevel, SecurityBootstrapFailure.NodeCanceled).ConfigureAwait(false);
            case Security2KexSet echo when echo.SecurityClass != SecurityClass.Temporary
                || echo.GrantedKeys.Count != granted.Count || !echo.GrantedKeys.All(granted.Contains):
                return await AbortAsync(KexFailType.WrongSecurityLevel, SecurityBootstrapFailure.S2WrongSecurityLevel).ConfigureAwait(false);
        }

        // Confirm the node's KEX Report, then hand out each granted key (TA3, TA4).
        var confirm = new Security2KexReport(kexParams.RequestCsa, true, kexParams.SupportedKexSchemes, kexParams.SupportedEcdhProfiles, kexParams.RequestedKeys)
        {
            NodeId = node.Id,
            Reserved = kexParams.Reserved,
        };
        CommandClass? last = confirm;
        for (var i = 0; i < granted.Count; i++)
        {
            Result<CommandClass?> keyRequest;
            using (var keyWaiter = ArmFrom(node.Id, c => c is Security2NetworkKeyGet or Security2KexFail))
            {
                var sent = await SendCommandAsync(last!, temp, ct).ConfigureAwait(false);
                if (sent.IsFailure) return await AbortAsync(null, SecurityBootstrapFailure.Timeout).ConfigureAwait(false);
                keyRequest = await keyWaiter.WaitAsync(Options.KexTimeout, ct).ConfigureAwait(false);
            }
            if (keyRequest.IsFailure) return await AbortAsync(null, SecurityBootstrapFailure.Timeout).ConfigureAwait(false);
            if (keyRequest.Value is not Security2NetworkKeyGet get) return await AbortAsync(null, SecurityBootstrapFailure.NodeCanceled).ConfigureAwait(false);
            if (get.SecurityClass != SecurityClass.Temporary)
                return await AbortAsync(KexFailType.WrongSecurityLevel, SecurityBootstrapFailure.S2WrongSecurityLevel).ConfigureAwait(false);
            var requested = get.RequestedKey;
            if (!granted.Contains(requested))
                return await AbortAsync(KexFailType.KeyNotGranted, SecurityBootstrapFailure.S2WrongSecurityLevel).ConfigureAwait(false);

            // The node verifies the key with S2 under that key: decrypting it needs the class marked as granted.
            node.SetSecurityClass(requested, true);
            Result<CommandClass?> verify;
            using (var verifyWaiter = ArmFrom(node.Id, c => c is Security2NetworkKeyVerify or Security2KexFail))
            {
                var sent = await SendCommandAsync(new Security2NetworkKeyReport(requested, keys[requested]) { NodeId = node.Id }, temp, ct).ConfigureAwait(false);
                if (sent.IsFailure) return await AbortAsync(null, SecurityBootstrapFailure.Timeout).ConfigureAwait(false);
                verify = await verifyWaiter.WaitAsync(Options.KexTimeout, ct).ConfigureAwait(false);
            }
            if (verify.IsFailure) return await AbortAsync(null, SecurityBootstrapFailure.Timeout).ConfigureAwait(false);
            if (verify.Value is not Security2NetworkKeyVerify) return await AbortAsync(null, SecurityBootstrapFailure.NodeCanceled).ConfigureAwait(false);
            if (verify.Value.SecurityClass != requested)
                return await AbortAsync(KexFailType.NoVerify, SecurityBootstrapFailure.S2WrongSecurityLevel).ConfigureAwait(false);

            // Back to the temporary key for the rest of the exchange.
            node.ForgetSecurityClass(requested);
            m.DeleteNonce(node.Id);
            last = new Security2TransferEnd(true, false) { NodeId = node.Id };
            if (i < granted.Count - 1) continue;

            // After the last key the node ends the exchange (TA5).
            Result<CommandClass?> end;
            using (var endWaiter = ArmFrom(node.Id, c => c is Security2TransferEnd or Security2KexFail))
            {
                var sent = await SendCommandAsync(last, temp, ct).ConfigureAwait(false);
                if (sent.IsFailure) return await AbortAsync(null, SecurityBootstrapFailure.Timeout).ConfigureAwait(false);
                end = await endWaiter.WaitAsync(Options.KexTimeout, ct).ConfigureAwait(false);
            }
            if (end.IsFailure) return await AbortAsync(null, SecurityBootstrapFailure.Timeout).ConfigureAwait(false);
            if (end.Value is not Security2TransferEnd { KeyRequestComplete: true })
                return await AbortAsync(KexFailType.NoVerify, SecurityBootstrapFailure.Timeout).ConfigureAwait(false);
        }

        foreach (var c in SecurityClasses.Order) node.SetSecurityClass(c, granted.Contains(c));
        m.DeleteNonce(node.Id);
        m.TempKeys.TryRemove(node.Id, out _);
        _log.Info($"Z-Wave: node {node.Id} was granted {string.Join(", ", granted)}");
        return null;
    }

    private static InclusionUserCallbacks ProvisioningCallbacks(ProvisioningEntry entry) => new()
    {
        GrantSecurityClassesAsync = (requested, _) =>
            Task.FromResult<InclusionGrant?>(new InclusionGrant([.. requested.SecurityClasses.Where(entry.SecurityClasses.Contains)], false)),
        ValidateDskAndEnterPinAsync = (dsk, _) => Task.FromResult(entry.Dsk[5..] == dsk ? entry.Dsk[..5] : null),
    };

    [GeneratedRegex(@"^\d{5}$")]
    private static partial Regex PinPattern();

    private static async Task<T?> WithTimeoutAsync<T>(Func<CancellationToken, Task<T?>> call, TimeSpan timeout, CancellationToken ct) where T : class
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            return await call(cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    // ── S0 bootstrapping ────────────────────────────────────────────────────

    private async Task<SecurityBootstrapFailure?> SecureBootstrapS0Async(ZWaveNode node, bool isController, CancellationToken ct)
    {
        foreach (var c in SecurityClasses.Order.Where(c => c != SecurityClass.S0Legacy)) node.SetSecurityClass(c, false);
        if (Context.SecurityManagerS0 is not { } s0)
        {
            node.SetSecurityClass(SecurityClass.S0Legacy, false);
            return SecurityBootstrapFailure.NoKeysConfigured;
        }
        var plain = new SendCommandOptions
        {
            Priority = MessagePriority.Controller,
            SecurityClass = SecurityClass.None,
            ReportTimeout = Options.S0BootstrapTimeout,
            SendEvenIfAsleep = true,
        };
        var secure = plain with { SecurityClass = SecurityClass.S0Legacy };

        var ok = (await GetAsync(new SecuritySchemeGet { NodeId = node.Id }, plain, ct).ConfigureAwait(false)).IsSuccess
            // The network key goes out under the temporary all-zero key; the node confirms with the real one.
            && (await GetAsync(new SecurityNetworkKeySet(s0.NetworkKey) { NodeId = node.Id }, secure with { S0NetworkKeyOverride = new byte[16] }, ct)
                .ConfigureAwait(false)).IsSuccess
            && (!isController || (await GetAsync(new SecuritySchemeInherit { NodeId = node.Id }, secure, ct).ConfigureAwait(false)).IsSuccess);
        if (!ok)
        {
            node.SetSecurityClass(SecurityClass.S0Legacy, false);
            node.RemoveCc(CommandClasses.Security);
            _log.Warning($"Z-Wave: S0 bootstrapping of node {node.Id} failed");
            return SecurityBootstrapFailure.Timeout;
        }
        node.SetSecurityClass(SecurityClass.S0Legacy, true);
        _log.Info($"Z-Wave: node {node.Id} was granted S0");
        return null;
    }

    // ── Exclusion and failed nodes ──────────────────────────────────────────

    /// <summary>Puts the controller into exclusion mode and removes the next node that asks to leave. Returns its ID.</summary>
    public async Task<Result<ushort>> ExcludeNodeAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (!await _networkLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return Error.Conflict(DeviceProtocolsErrors.Busy, "Another network operation is running.");
        try
        {
            using var statuses = ListenFor<RemoveNodeStatusReport>();
            var start = await Host.SendAsync(new RemoveNodeFromNetworkRequest(RemoveNodeType.Any), cancellationToken).ConfigureAwait(false);
            if (start.IsFailure) return start.Error!;
            if (start.Value!.Status != RemoveNodeStatus.Ready)
                return Error.Conflict(DeviceProtocolsErrors.RemoveFailed, "The controller could not start exclusion.");
            _log.Info("Z-Wave: exclusion started");

            ushort? removed = null;
            var wait = timeout ?? TimeSpan.FromSeconds(60);
            while (true)
            {
                var report = await statuses.ReadAsync(wait, cancellationToken).ConfigureAwait(false);
                if (report is null)
                {
                    await Host.ExecuteAsync(new RemoveNodeFromNetworkRequest(RemoveNodeType.Stop)).ConfigureAwait(false);
                    return cancellationToken.IsCancellationRequested
                        ? Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Exclusion was cancelled.")
                        : Error.Timeout(DeviceProtocolsErrors.RemoveFailed, "No node left in time.");
                }
                switch (report.Status)
                {
                    case RemoveNodeStatus.NodeFound:
                        wait = StatusStepTimeout;
                        continue;
                    case RemoveNodeStatus.RemovingEndNode or RemoveNodeStatus.RemovingController:
                        removed = report.NodeId;
                        continue;
                    case RemoveNodeStatus.Done:
                        await Host.ExecuteAsync(new RemoveNodeFromNetworkRequest(RemoveNodeType.Stop, waitForCallback: false)).ConfigureAwait(false);
                        if (removed is not { } id) return Error.Conflict(DeviceProtocolsErrors.RemoveFailed, "The controller did not report the removed node.");
                        // Node ID 0 means the node was not part of this network (reset to factory defaults).
                        if (id != 0)
                        {
                            ForgetNode(id);
                            RemoveFromAssociationsInBackground(id);
                        }
                        _log.Info($"Z-Wave: node {id} left the network");
                        return id;
                    case RemoveNodeStatus.Failed:
                        await Host.ExecuteAsync(new RemoveNodeFromNetworkRequest(RemoveNodeType.Stop, waitForCallback: false)).ConfigureAwait(false);
                        return Error.Conflict(DeviceProtocolsErrors.RemoveFailed, "Exclusion failed.");
                }
            }
        }
        finally
        {
            await ResumeSmartStartAsync().ConfigureAwait(false);
            _networkLock.Release();
        }
    }

    /// <summary>Takes the controller out of exclusion mode.</summary>
    public async Task<Result> StopExclusionAsync()
    {
        var r = await Host.ExecuteAsync(new RemoveNodeFromNetworkRequest(RemoveNodeType.Stop)).ConfigureAwait(false);
        return r.IsSuccess ? Result.Success() : r.Error!;
    }

    /// <summary>
    /// Removes a node the controller considers failed (it must not answer). The controller checks that first and refuses
    /// when the node responds.
    /// </summary>
    public async Task<Result> RemoveFailedNodeAsync(ushort nodeId, CancellationToken cancellationToken = default)
    {
        if (!await _networkLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return Error.Conflict(DeviceProtocolsErrors.Busy, "Another network operation is running.");
        try
        {
            var r = await Host.SendAsync(new RemoveFailedNodeRequest(nodeId), cancellationToken).ConfigureAwait(false);
            if (r.IsFailure && r.Error!.Code is DeviceProtocolsErrors.Unreachable or DeviceProtocolsErrors.Refused)
                return Error.Conflict(DeviceProtocolsErrors.RemoveFailed, $"The controller did not remove node {nodeId}: {r.Error.Message}");
            if (r.IsFailure) return r.Error!;
            if (r.Value!.Status != RemoveFailedNodeStatus.NodeRemoved)
                return Error.Conflict(DeviceProtocolsErrors.RemoveFailed, $"The controller did not remove node {nodeId} ({r.Value.Status}).");
            ForgetNode(nodeId);
            RemoveFromAssociationsInBackground(nodeId);
            _log.Info($"Z-Wave: failed node {nodeId} was removed");
            return Result.Success();
        }
        finally
        {
            _networkLock.Release();
        }
    }

    private void ForgetNode(ushort nodeId)
    {
        var left = _nodes.GetValueOrDefault(nodeId);
        RemoveNode(nodeId);
        lock (_provisioningLock)
        {
            foreach (var e in _provisioning.Where(e => e.NodeId == nodeId)) e.NodeId = null;
        }
        if (left is not null) Raise(() => NodeLeft?.Invoke(left), nameof(NodeLeft));
        NodeRemoved?.Invoke(nodeId);
    }

    // ── SmartStart ──────────────────────────────────────────────────────────

    /// <summary>The SmartStart provisioning list.</summary>
    public IReadOnlyList<ProvisioningEntry> ProvisioningEntries
    {
        get
        {
            lock (_provisioningLock) return [.. _provisioning];
        }
    }

    /// <summary>Adds or replaces (by DSK) a SmartStart provisioning entry.</summary>
    public Result Provision(ProvisioningEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!Dsk.IsValid(entry.Dsk)) return Error.Validation(ZWaveErrors.DskInvalid, "The DSK is not valid.");
        lock (_provisioningLock)
        {
            _provisioning.RemoveAll(e => e.Dsk == entry.Dsk);
            _provisioning.Add(entry);
        }
        return Result.Success();
    }

    /// <summary>Removes a SmartStart provisioning entry by DSK. Returns false when it was not listed.</summary>
    public bool Unprovision(string dsk)
    {
        lock (_provisioningLock) return _provisioning.RemoveAll(e => e.Dsk == dsk) > 0;
    }

    /// <summary>
    /// Lets the controller listen for SmartStart nodes: provisioned nodes that announce themselves are included and
    /// secured with their listed classes automatically.
    /// </summary>
    public async Task<Result> EnableSmartStartAsync(CancellationToken cancellationToken = default)
    {
        var r = await Host.ExecuteAsync(new EnableSmartStartListenRequest(), cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        _smartStartListening = true;
        return Result.Success();
    }

    /// <summary>Stops listening for SmartStart nodes.</summary>
    public async Task<Result> DisableSmartStartAsync()
    {
        _smartStartListening = false;
        return await StopInclusionAsync(waitForCallback: false).ConfigureAwait(false);
    }

    private static bool MatchesNwiHomeId(string dsk, ReadOnlySpan<byte> nwiHomeId)
    {
        var parsed = Dsk.Parse(dsk);
        return !parsed.IsFailure && Dsk.NwiHomeId(parsed.Value!).AsSpan().SequenceEqual(nwiHomeId);
    }

    private void OnSmartStartRequest(ApplicationUpdateSmartStartHomeId request)
    {
        ProvisioningEntry? entry;
        lock (_provisioningLock)
        {
            entry = _provisioning.FirstOrDefault(e => e.Active && e.NodeId is null && e.LongRange == request.IsLongRange
                && MatchesNwiHomeId(e.Dsk, request.NwiHomeId));
        }
        if (entry is null)
        {
            _log.Debug("Z-Wave: SmartStart request from a node that is not provisioned; ignored");
            return;
        }
        _ = Task.Run(() => IncludeSmartStartAsync(entry, request.IsLongRange), CancellationToken.None);
    }

    private async Task IncludeSmartStartAsync(ProvisioningEntry entry, bool longRange)
    {
        if (!await _networkLock.WaitAsync(0).ConfigureAwait(false)) return;
        try
        {
            using var statuses = ListenFor<AddNodeStatusReport>();
            var dsk = Dsk.Parse(entry.Dsk).Value!;
            var start = await Host.SendAsync(AddNodeDskToNetworkRequest.FromDsk(dsk, longRange ? ZWaveProtocol.LongRange : ZWaveProtocol.ZWave))
                .ConfigureAwait(false);
            if (start.IsFailure || start.Value!.Status != AddNodeStatus.Ready)
            {
                _log.Warning("Z-Wave: SmartStart inclusion could not start");
                return;
            }
            var r = await RunAddNodeAsync(statuses, new InclusionOptions { Strategy = InclusionStrategy.SecurityS2, Dsk = entry.Dsk }, entry,
                _cts?.Token ?? CancellationToken.None).ConfigureAwait(false);
            if (r.IsFailure) _log.Warning($"Z-Wave: SmartStart inclusion failed: {r.Error!.Message}");
        }
        catch (OperationCanceledException) { }
        finally
        {
            _networkLock.Release();
            await ResumeSmartStartAsync().ConfigureAwait(false);
        }
    }

    private async Task ResumeSmartStartAsync()
    {
        if (!_smartStartListening) return;
        var again = await Host.ExecuteAsync(new EnableSmartStartListenRequest()).ConfigureAwait(false);
        if (again.IsFailure) _log.Debug($"Z-Wave: SmartStart listen not re-enabled: {again.Error!.Message}");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private ArmedWaiter ArmFrom(ushort nodeId, Func<CommandClass, bool> match) => Arm((inner, _) => inner.NodeId == nodeId && match(inner));

    private StatusListener<T> ListenFor<T>() where T : class, ISerialApiMessage => new(this);

    /// <summary>Collects unsolicited status reports of one type while a network operation runs.</summary>
    private sealed class StatusListener<T> : IDisposable where T : class, ISerialApiMessage
    {
        private readonly ZWaveDriver _owner;
        private readonly Channel<T> _channel = Channel.CreateUnbounded<T>();

        public StatusListener(ZWaveDriver owner)
        {
            _owner = owner;
            owner.MessageReceived += OnMessage;
        }

        private void OnMessage(ISerialApiMessage message)
        {
            if (message is T t) _channel.Writer.TryWrite(t);
        }

        public async Task<T?> ReadAsync(TimeSpan timeout, CancellationToken ct)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            try
            {
                return await _channel.Reader.ReadAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        public void Dispose() => _owner.MessageReceived -= OnMessage;
    }
}
