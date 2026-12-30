using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Controller;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Capability;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Host;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Driver;

// The joining side of security bootstrapping: this controller was included by another one and gets the keys of that
// network (zwave-js Controller.ts afterJoiningNetwork, bootstrapSecurityAfterJoining, expectSecurityBootstrapS2 and
// expectSecurityBootstrapS0). The including side is in ZWaveDriver.Inclusion.cs.
public sealed partial class ZWaveDriver
{
    private volatile bool _awaitingBootstrap;
    private JoinNetworkOptions _joinOptions = new();
    private (byte[] Private, byte[] Public)? _learnModeKeyPair;

    /// <summary>
    /// Joining another network ended. Raised after the key exchange, together with <see cref="NetworkJoined"/> or
    /// <see cref="JoiningNetworkFailed"/>. <see cref="NetworkKeys"/> then holds the received keys: <b>store them</b> and pass them
    /// to <see cref="UseNetworkKeys"/> (or the options) at the next start, because the other controller does not send them again.
    /// </summary>
    public event Action<JoinNetworkResult>? JoinNetworkFinished;

    /// <summary>
    /// The network keys in use: those of <see cref="ZWaveDriverOptions.NetworkKeys"/>, or the keys received when the controller
    /// joined another network.
    /// </summary>
    public IReadOnlyDictionary<SecurityClass, byte[]> NetworkKeys { get; private set; } = new Dictionary<SecurityClass, byte[]>();

    /// <summary>The Long Range network keys in use (see <see cref="NetworkKeys"/>).</summary>
    public IReadOnlyDictionary<SecurityClass, byte[]> LongRangeNetworkKeys { get; private set; } = new Dictionary<SecurityClass, byte[]>();

    /// <summary>
    /// The DSK of this controller. The user of another controller needs it, or its first five digits, to include this one with
    /// S2 Authenticated or S2 Access Control. It stays the same when <see cref="ZWaveDriverOptions.LearnModePrivateKey"/> is set.
    /// </summary>
    public string LearnModeDsk => Dsk.Format(LearnModeKeyPair.Public.AsSpan(0, Dsk.Length));

    private (byte[] Private, byte[] Public) LearnModeKeyPair
    {
        get
        {
            lock (_learnModeLock)
            {
                return _learnModeKeyPair ??= Options.LearnModePrivateKey is { } key ? (key, X25519.PublicKeyFromPrivate(key)) : X25519.GenerateKeyPair();
            }
        }
    }

    /// <summary>
    /// Replaces the network keys, for example with the keys of the network this controller joined earlier. Use it before nodes
    /// are interviewed.
    /// </summary>
    /// <param name="networkKeys">Keys per class.</param>
    /// <param name="longRangeNetworkKeys">Long Range keys per class.</param>
    public void UseNetworkKeys(IReadOnlyDictionary<SecurityClass, byte[]> networkKeys, IReadOnlyDictionary<SecurityClass, byte[]> longRangeNetworkKeys)
    {
        ArgumentNullException.ThrowIfNull(networkKeys);
        ArgumentNullException.ThrowIfNull(longRangeNetworkKeys);
        NetworkKeys = networkKeys;
        LongRangeNetworkKeys = longRangeNetworkKeys;
        ApplyKeys();
    }

    // Called on the receive loop, so nothing the including controller sends is missed.
    private void StartAfterJoining(ushort assignedNodeId)
    {
        try { ForgetAllNodes(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _log.Error("Z-Wave: a NodeRemoved handler threw", ex); }
        // The keys of the old network are worthless here; the node ID is needed to read encrypted frames.
        UseNetworkKeys(new Dictionary<SecurityClass, byte[]>(), new Dictionary<SecurityClass, byte[]>());
        Context.SecurityManager2 = new SecurityManager2();
        Context.SecurityManagerLongRange = new SecurityManager2();
        Host.Context.OwnNodeId = assignedNodeId;
        Context.OwnNodeId = assignedNodeId;

        var options = _joinOptions;
        var joinedAt = Host.Time.GetTimestamp();
        var waiter = Arm((inner, _) => inner is Security2KexGet or SecuritySchemeGet);
        _awaitingBootstrap = true;
        _ = Task.Run(() => AfterJoiningNetworkAsync(assignedNodeId, options, waiter, joinedAt), CancellationToken.None);
    }

    private async Task AfterJoiningNetworkAsync(ushort assignedNodeId, JoinNetworkOptions options, ArmedWaiter initiation, long joinedAt)
    {
        SecurityBootstrapFailure? failure = null;
        Dictionary<SecurityClass, byte[]> keys = [];
        uint homeId = 0;
        try
        {
            var ct = _cts?.Token ?? CancellationToken.None;
            using (initiation)
            {
                var waiting = WaitForInitiationAsync(initiation, ct);
                var identified = await IdentifyAfterJoiningAsync(ct).ConfigureAwait(false);
                if (identified.IsSuccess) homeId = Context.HomeId;
                var (command, receivedAt) = await waiting.ConfigureAwait(false);
                if (command is null)
                {
                    _log.Info("Z-Wave: the including controller did not start a key exchange; continuing without encryption");
                }
                else if (identified.IsFailure)
                {
                    // Without the home ID nothing can be encrypted.
                    failure = SecurityBootstrapFailure.Unknown;
                }
                // The including controller gives up: S0 10 s after the inclusion, S2 when the KEX Report takes longer than TA1.
                else if (Host.Time.GetElapsedTime(command is SecuritySchemeGet ? joinedAt : receivedAt)
                    > (command is SecuritySchemeGet ? Options.S0BootstrapTimeout : Options.KexTimeout))
                {
                    _log.Warning("Z-Wave: too late to answer the key exchange; continuing without encryption");
                    failure = SecurityBootstrapFailure.Timeout;
                }
                else
                {
                    var node = GetOrAddNode(command.NodeId);
                    SetStatus(node, NodeStatus.Alive);
                    failure = command is SecuritySchemeGet
                        ? await JoinWithS0Async(node, keys, ct).ConfigureAwait(false)
                        : await JoinWithS2Async(node, options, keys, ct).ConfigureAwait(false);
                    if (failure is not null) keys.Clear();
                }
            }
        }
        catch (OperationCanceledException)
        {
            failure = SecurityBootstrapFailure.Unknown;
            keys.Clear();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error("Z-Wave: the key exchange after joining the network failed", ex);
            failure = SecurityBootstrapFailure.Unknown;
            keys.Clear();
        }
        finally
        {
            _awaitingBootstrap = false;
            var longRange = NodeIds.IsLongRange(assignedNodeId);
            Dictionary<SecurityClass, byte[]> none = [];
            UseNetworkKeys(longRange ? none : keys, longRange ? keys : none);
            _networkLock.Release();
        }
        var granted = SecurityClasses.Order.Where(keys.ContainsKey).ToList();
        _log.Info($"Z-Wave: joining the network is complete; keys: {(granted.Count == 0 ? "none" : string.Join(", ", granted))}");
        Raise(() => JoinNetworkFinished?.Invoke(new JoinNetworkResult(true, assignedNodeId, homeId, granted, failure)), nameof(JoinNetworkFinished));
        Raise(() => NetworkJoined?.Invoke(assignedNodeId), nameof(NetworkJoined));
    }

    private async Task<(CommandClass? Command, long ReceivedAt)> WaitForInitiationAsync(ArmedWaiter waiter, CancellationToken ct)
    {
        var r = await waiter.WaitAsync(Options.JoinBootstrapTimeout, ct).ConfigureAwait(false);
        return (r.Value, Host.Time.GetTimestamp());
    }

    private async Task<Result> IdentifyAfterJoiningAsync(CancellationToken ct)
    {
        if (Identity is not null) return await RefreshIdentityAsync(ct).ConfigureAwait(false);
        // Started with a known home ID instead of StartAsync: read only what encryption needs.
        var id = await Host.SendAsync(new GetControllerIdRequest(), ct).ConfigureAwait(false);
        if (id.IsFailure) return id.Error!;
        Host.Context.HomeId = id.Value!.HomeId;
        Context.HomeId = id.Value.HomeId;
        return Result.Success();
    }

    // ── S2 ──────────────────────────────────────────────────────────────────

    private async Task<SecurityBootstrapFailure?> JoinWithS2Async(ZWaveNode node, JoinNetworkOptions options, Dictionary<SecurityClass, byte[]> keys, CancellationToken ct)
    {
        var m = Context.SecurityManager2For(node.Id)!;
        var requested = SecurityClasses.Order.Where(options.RequestedClasses.Contains).ToList();
        _log.Info($"Z-Wave: node {node.Id} started an S2 key exchange; asking for {string.Join(", ", requested)}");
        var shown = false;
        try
        {
            var failure = await RunJoinWithS2Async(node, m, requested, keys, dsk =>
            {
                shown = true;
                Call(() => options.ShowDsk?.Invoke(dsk));
            }, () =>
            {
                if (shown) Call(options.HideDsk);
                shown = false;
            }, ct).ConfigureAwait(false);
            foreach (var c in SecurityClasses.Order) node.SetSecurityClass(c, failure is null && keys.ContainsKey(c));
            if (failure is null) node.SetCc(CommandClasses.Security2, new CcSupport(true, false, true, 1));
            else _log.Warning($"Z-Wave: the S2 key exchange with node {node.Id} failed: {failure}");
            return failure;
        }
        finally
        {
            if (shown) Call(options.HideDsk);
            m.DeleteNonce(node.Id);
            m.TempKeys.TryRemove(node.Id, out _);
        }
    }

    private void Call(Action? callback)
    {
        try { callback?.Invoke(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _log.Debug($"Z-Wave: a callback for joining a network threw: {ex.Message}"); }
    }

    private async Task<SecurityBootstrapFailure?> RunJoinWithS2Async(ZWaveNode node, SecurityManager2 m, List<SecurityClass> requested,
        Dictionary<SecurityClass, byte[]> keys, Action<string> showDsk, Action hideDsk, CancellationToken ct)
    {
        // The including controller answers at once, so do not wait whether it could decrypt a frame.
        var plain = KexOptions(SecurityClass.None);
        var temp = KexOptions(SecurityClass.Temporary) with { SkipS2Verification = true };

        async Task<SecurityBootstrapFailure> AbortAsync(KexFailType fail, SecurityBootstrapFailure result)
        {
            var sent = await SendCommandAsync(new Security2KexFail(fail) { NodeId = node.Id }, plain, CancellationToken.None).ConfigureAwait(false);
            if (sent.IsFailure) _log.Debug($"Z-Wave: KEX Fail to node {node.Id} not sent: {sent.Error!.Message}");
            return result;
        }

        // KEX Report → KEX Set (TB2: the other user selects the classes to grant).
        Result<CommandClass?> answer;
        using (var waiter = ArmFrom(node.Id, c => c is Security2KexSet or Security2KexFail))
        {
            var sent = await SendCommandAsync(new Security2KexReport(false, false, [KexScheme1], [EcdhCurve25519], requested) { NodeId = node.Id }, plain, ct).ConfigureAwait(false);
            if (sent.IsFailure) return SecurityBootstrapFailure.Timeout;
            answer = await waiter.WaitAsync(Options.KexUserTimeout, ct).ConfigureAwait(false);
        }
        if (answer.IsFailure) return SecurityBootstrapFailure.Timeout;
        if (answer.Value is not Security2KexSet set) return SecurityBootstrapFailure.NodeCanceled;
        if (set.Echo) return await AbortAsync(KexFailType.NoVerify, SecurityBootstrapFailure.ParameterMismatch).ConfigureAwait(false);
        if (set.SelectedKexScheme != KexScheme1) return await AbortAsync(KexFailType.NoSupportedScheme, SecurityBootstrapFailure.ParameterMismatch).ConfigureAwait(false);
        if (set.SelectedEcdhProfile != EcdhCurve25519) return await AbortAsync(KexFailType.NoSupportedCurve, SecurityBootstrapFailure.ParameterMismatch).ConfigureAwait(false);
        if (set.PermitCsa) return await AbortAsync(KexFailType.BootstrappingCanceled, SecurityBootstrapFailure.ParameterMismatch).ConfigureAwait(false);
        if (set.GrantedKeys.Count == 0 || !set.GrantedKeys.All(requested.Contains))
            return await AbortAsync(KexFailType.NoKeyMatch, SecurityBootstrapFailure.ParameterMismatch).ConfigureAwait(false);

        // Our public key → its public key (TB3). With authentication ours is the static one, and the PIN is left out of it.
        var authenticated = set.GrantedKeys.Contains(SecurityClass.S2AccessControl) || set.GrantedKeys.Contains(SecurityClass.S2Authenticated);
        var (privateKey, publicKey) = authenticated ? LearnModeKeyPair : X25519.GenerateKeyPair();
        var sentPublicKey = publicKey.ToArray();
        if (authenticated)
        {
            sentPublicKey[0] = sentPublicKey[1] = 0;
            showDsk(LearnModeDsk);
        }
        using (var waiter = ArmFrom(node.Id, c => c is Security2PublicKeyReport or Security2KexFail))
        {
            var sent = await SendCommandAsync(new Security2PublicKeyReport(false, sentPublicKey) { NodeId = node.Id }, plain, ct).ConfigureAwait(false);
            if (sent.IsFailure) return SecurityBootstrapFailure.Timeout;
            answer = await waiter.WaitAsync(Options.KexTimeout, ct).ConfigureAwait(false);
        }
        if (answer.IsFailure) return SecurityBootstrapFailure.Timeout;
        if (answer.Value is not Security2PublicKeyReport theirs) return SecurityBootstrapFailure.NodeCanceled;
        if (!theirs.IncludingNode) return await AbortAsync(KexFailType.BootstrappingCanceled, SecurityBootstrapFailure.ParameterMismatch).ConfigureAwait(false);
        byte[] shared;
        try
        {
            shared = X25519.SharedSecret(privateKey, theirs.PublicKey);
        }
        catch (ArgumentException)
        {
            return await AbortAsync(KexFailType.BootstrappingCanceled, SecurityBootstrapFailure.Unknown).ConfigureAwait(false);
        }
        m.DeleteNonce(node.Id);
        m.TempKeys[node.Id] = S2Kdf.DeriveTempKeys(S2Kdf.ComputePrk(shared, theirs.PublicKey, publicKey));

        // KEX Set echo → KEX Report echo. The other side can only answer once its user entered the PIN.
        var echo = await ConfirmGrantedKeysAsync(node, set, ct).ConfigureAwait(false);
        if (echo is null) return SecurityBootstrapFailure.Timeout;
        if (echo is not Security2KexReport report) return SecurityBootstrapFailure.NodeCanceled;
        hideDsk();
        if (report.RequestCsa || report.Reserved != 0)
            return await AbortAsync(KexFailType.WrongSecurityLevel, SecurityBootstrapFailure.NodeCanceled).ConfigureAwait(false);
        // Someone who tampered with our first, unencrypted KEX Report to lower the security is noticed here.
        if (report.SecurityClass != SecurityClass.Temporary || report.RequestedKeys.Count != requested.Count || !report.RequestedKeys.All(requested.Contains))
            return await AbortAsync(KexFailType.WrongSecurityLevel, SecurityBootstrapFailure.S2WrongSecurityLevel).ConfigureAwait(false);

        // Ask for each key (TB4), prove that it works, and get the confirmation (TB5).
        foreach (var key in set.GrantedKeys)
        {
            using (var waiter = ArmFrom(node.Id, c => c is Security2NetworkKeyReport or Security2KexFail))
            {
                var sent = await SendCommandAsync(new Security2NetworkKeyGet(key) { NodeId = node.Id }, temp, ct).ConfigureAwait(false);
                if (sent.IsFailure) return SecurityBootstrapFailure.Timeout;
                answer = await waiter.WaitAsync(Options.KexTimeout, ct).ConfigureAwait(false);
            }
            if (answer.IsFailure) return SecurityBootstrapFailure.Timeout;
            if (answer.Value is not Security2NetworkKeyReport received) return SecurityBootstrapFailure.NodeCanceled;
            if (received.SecurityClass != SecurityClass.Temporary)
                return await AbortAsync(KexFailType.WrongSecurityLevel, SecurityBootstrapFailure.S2WrongSecurityLevel).ConfigureAwait(false);
            if (received.GrantedKey != key) return await AbortAsync(KexFailType.DifferentKey, SecurityBootstrapFailure.ParameterMismatch).ConfigureAwait(false);
            keys[key] = received.NetworkKey;
            m.SetKey(key, received.NetworkKey);

            using (var waiter = ArmFrom(node.Id, c => c is Security2TransferEnd or Security2KexFail))
            {
                m.DeleteNonce(node.Id); // a new nonce for the new key
                var sent = await SendCommandAsync(new Security2NetworkKeyVerify { NodeId = node.Id }, temp with { SecurityClass = key, S0KeyWithS2 = true }, ct).ConfigureAwait(false);
                if (sent.IsFailure) return SecurityBootstrapFailure.Timeout;
                // Back to the temporary key, unless the other side already asked for a nonce for it.
                m.ClearSpan(node.Id, key);
                answer = await waiter.WaitAsync(Options.KexTimeout, ct).ConfigureAwait(false);
            }
            if (answer.IsFailure) return SecurityBootstrapFailure.Timeout;
            if (answer.Value is not Security2TransferEnd end) return SecurityBootstrapFailure.NodeCanceled;
            if (end.SecurityClass != SecurityClass.Temporary)
                return await AbortAsync(KexFailType.WrongSecurityLevel, SecurityBootstrapFailure.S2WrongSecurityLevel).ConfigureAwait(false);
            if (!end.KeyVerified || end.KeyRequestComplete)
                return await AbortAsync(KexFailType.WrongSecurityLevel, SecurityBootstrapFailure.NodeCanceled).ConfigureAwait(false);
        }
        var done = await SendCommandAsync(new Security2TransferEnd(false, true) { NodeId = node.Id }, temp, ct).ConfigureAwait(false);
        return done.IsFailure ? SecurityBootstrapFailure.Timeout : null;
    }

    /// <summary>
    /// Sends the KEX Set echo until it is answered, every 10 s or as soon as the other side sends a nonce (it could not decrypt
    /// the last one: its user had not entered the PIN yet). Returns the answer, or null when none came in time.
    /// </summary>
    private async Task<CommandClass?> ConfirmGrantedKeysAsync(ZWaveNode node, Security2KexSet set, CancellationToken ct)
    {
        var options = KexOptions(SecurityClass.Temporary);
        var started = Host.Time.GetTimestamp();
        using var waiter = ArmFrom(node.Id, c => c is Security2KexReport { Echo: true } or Security2KexFail);
        var answered = waiter.WaitAsync(Options.KexUserTimeout, ct);
        for (var i = 0; i <= 25 && !answered.IsCompleted; i++)
        {
            var remaining = Options.KexUserTimeout - Host.Time.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero) break;
            await SendCommandAsync(new Security2KexSet(set.PermitCsa, true, set.SelectedKexScheme, set.SelectedEcdhProfile, set.GrantedKeys)
            {
                NodeId = node.Id,
                Reserved = set.Reserved,
            }, options, ct).ConfigureAwait(false);
            using var nonce = ArmFrom(node.Id, c => c is Security2NonceReport { Sos: true });
            await Task.WhenAny(answered, nonce.WaitAsync(remaining < Options.KexTimeout ? remaining : Options.KexTimeout, ct)).ConfigureAwait(false);
        }
        if (!answered.IsCompleted) return null;
        ct.ThrowIfCancellationRequested();
        var r = await answered.ConfigureAwait(false);
        return r.IsSuccess ? r.Value : null;
    }

    // ── S0 ──────────────────────────────────────────────────────────────────

    private async Task<SecurityBootstrapFailure?> JoinWithS0Async(ZWaveNode node, Dictionary<SecurityClass, byte[]> keys, CancellationToken ct)
    {
        _log.Info($"Z-Wave: node {node.Id} started an S0 key exchange");
        var plain = KexOptions(SecurityClass.None);
        var secure = KexOptions(SecurityClass.S0Legacy);
        SecurityBootstrapFailure? failure = SecurityBootstrapFailure.Timeout;
        try
        {
            // The key arrives encrypted with an all-zero key.
            Context.SecurityManagerS0 = new SecurityManagerS0(new byte[16], Context.OwnNodeId, Options.S0NonceLifetime);
            Result<CommandClass?> answer;
            using (var waiter = ArmFrom(node.Id, c => c is SecurityNetworkKeySet && c.Encapsulation.HasFlag(EncapsulationFlags.Security)))
            {
                var sent = await SendCommandAsync(new SecuritySchemeReport { NodeId = node.Id }, plain, ct).ConfigureAwait(false);
                if (sent.IsFailure) return failure;
                answer = await waiter.WaitAsync(Options.S0BootstrapTimeout, ct).ConfigureAwait(false);
            }
            if (answer.Value is not SecurityNetworkKeySet set) return failure;
            Context.SecurityManagerS0 = new SecurityManagerS0(set.NetworkKey, Context.OwnNodeId, Options.S0NonceLifetime);

            // Prove that the key works; a controller is then told to use the same scheme for the nodes it includes.
            using (var waiter = ArmFrom(node.Id, c => c is SecuritySchemeInherit && c.Encapsulation.HasFlag(EncapsulationFlags.Security)))
            {
                var sent = await SendCommandAsync(new SecurityNetworkKeyVerify { NodeId = node.Id }, secure, ct).ConfigureAwait(false);
                if (sent.IsFailure) return failure;
                answer = await waiter.WaitAsync(Options.S0BootstrapTimeout, ct).ConfigureAwait(false);
            }
            if (answer.IsFailure) return failure;
            if ((await SendCommandAsync(new SecuritySchemeReport { NodeId = node.Id }, secure, ct).ConfigureAwait(false)).IsFailure) return failure;

            keys[SecurityClass.S0Legacy] = set.NetworkKey;
            failure = null;
            return failure;
        }
        finally
        {
            foreach (var c in SecurityClasses.Order) node.SetSecurityClass(c, failure is null && c == SecurityClass.S0Legacy);
            if (failure is null) node.SetCc(CommandClasses.Security, new CcSupport(true, false, true, 1));
            else _log.Warning($"Z-Wave: the S0 key exchange with node {node.Id} failed: {failure}");
        }
    }
}
