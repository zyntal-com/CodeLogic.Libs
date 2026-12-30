using System.Security.Cryptography;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.Ember;

// The network: starting, forming, saving, and who may join.
public sealed partial class EmberAdapter
{
    // A backup is always older than the network. Devices ignore a counter that they saw already, so it goes on a bit later.
    private const uint FrameCounterMargin = 10_000;
    private const byte KeyNetwork = 1, KeyTrustCenter = 2;

    // ── Starting ────────────────────────────────────────────────────────────

    private async Task<Result> StartStoredNetworkAsync(CancellationToken ct)
    {
        const ushort parentInToken = 0x0001, rejoinOnReboot = 0x0002;
        var none = false;
        var up = await UntilAsync(SlStatus.NetworkUp, async () =>
        {
            var started = await _ezsp.StatusAsync(EzspId.NetworkInit, w => w.UInt16(parentInToken | rejoinOnReboot), false, ct).ConfigureAwait(false);
            none = started.IsSuccess && started.Value == SlStatus.NotJoined;
            return none ? Result.Success() : Check(started, "start its network");
        }, () => none, ct).ConfigureAwait(false);
        if (up.IsFailure) return up;
        _isUp = !none;
        return Result.Success();
    }

    private async Task<Result<(bool IsCoordinator, StoredNetwork Network)>> ReadNetworkAsync(CancellationToken ct)
    {
        const byte coordinator = 1;
        var status = SlStatus.Fail;
        var read = await _ezsp.AskAsync(EzspId.GetNetworkParameters, null, r =>
        {
            status = _ezsp.ReadStatus(r);
            var type = r.ReadByte();
            var extended = r.ReadIeee();
            var pan = r.ReadUInt16();
            r.Skip(1); // the strength of the radio
            var channel = r.ReadByte();
            r.Skip(3); // how it joined, and the manager
            return (type == coordinator, new StoredNetwork(pan, extended, channel, r.ReadByte()));
        }, ct).ConfigureAwait(false);
        if (read.IsFailure) return read.Error!;
        return status == SlStatus.Ok ? read.Value : Error.Conflict(ZigbeeErrors.AdapterRefused, $"The stick could not tell its network: {status.Text()}.");
    }

    /// <inheritdoc/>
    public override async Task<Result> ResumeAsync(CancellationToken cancellationToken)
    {
        if (_info is null) return NotOpen();
        if (!_isUp) return Error.NotFound(DeviceProtocolsErrors.NetworkNotFound, "The stick holds no network.");
        // It runs since it was opened.
        return _isCoordinator ? await BecomeConcentratorAsync(cancellationToken).ConfigureAwait(false)
            : Error.Conflict(DeviceProtocolsErrors.Refused, "The stick is a part of a network, but not its coordinator.");
    }

    // The coordinator tells the routers the way to itself, and learns the ways to them.
    private async Task<Result> BecomeConcentratorAsync(CancellationToken ct)
    {
        const ushort withMuchMemory = 0xFFF9;
        const byte reschedule = 2;
        var set = Check(await _ezsp.StatusAsync(EzspId.SetConcentrator, w => w.Flag(true).UInt16(withMuchMemory).UInt16(5).UInt16(60).Byte(3).Byte(1).Byte(0), false, ct).ConfigureAwait(false), "be the centre of the routes");
        if (set.IsFailure) return set;
        var mode = await _ezsp.AskAsync(EzspId.SetSourceRouteDiscoveryMode, w => w.Byte(reschedule), r => r.ReadUInt32(), ct).ConfigureAwait(false);
        return mode.IsFailure ? mode.Error! : Result.Success();
    }

    // ── Forming ─────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public override async Task<Result> FormAsync(CoordinatorBackup network, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(network);
        if (_info is not { } info) return NotOpen();
        if (network.NetworkKey is not { Length: 16 } || network.EmberHashedLinkKey is { Length: not 16 }) return Error.Validation(DeviceProtocolsErrors.Invalid, "A key must have 16 bytes.");
        if (network.Channel is < ZigbeeIds.FirstChannel or > ZigbeeIds.LastChannel) return Error.Validation(DeviceProtocolsErrors.Invalid, $"The channel {network.Channel} does not exist.");
        var isNew = network.FrameCounter == 0 && network.Devices.Count == 0;
        if (_isUp)
        {
            var left = await LeaveAsync(cancellationToken).ConfigureAwait(false);
            if (left.IsFailure) return left;
        }
        if (!isNew && network.Coordinator.IsKnown && network.Coordinator != info.Address)
            Log.Warning($"Zigbee: the network had the coordinator {network.Coordinator}, and has {info.Address} now. Devices that were told to report to the old one must be read again.");
        var formed = await FormAsync(network, isNew, cancellationToken).ConfigureAwait(false);
        if (formed.IsFailure) return formed;
        _isUp = _isCoordinator = true;
        Log.Info($"Zigbee: {Transport.Name} is the coordinator of the {(isNew ? "new " : "")}{network}");
        return await BecomeConcentratorAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result> LeaveAsync(CancellationToken ct)
    {
        var left = await UntilAsync(SlStatus.NetworkDown, async () =>
            Check(await _ezsp.StatusAsync(EzspId.LeaveNetwork, w => { if (_ezsp.Version >= 14) w.Byte(0); }, false, ct).ConfigureAwait(false), "leave its network"), null, ct).ConfigureAwait(false);
        if (left.IsFailure) return left;
        _isUp = false;
        return await StoppableAsync(async () =>
        {
            await Task.Delay(_timings.Settle, ct).ConfigureAwait(false);
            return Result.Success();
        }).ConfigureAwait(false);
    }

    private async Task<Result> FormAsync(CoordinatorBackup network, bool isNew, CancellationToken ct)
    {
        const ushort globalLinkKey = 0x0004, hashedLinkKeys = 0x0084, haveLinkKey = 0x0100, haveNetworkKey = 0x0200, requireEncryptedKey = 0x0800, keepFrameCounter = 0x1000;
        const ushort joinersUseGlobalKey = 0x0010, nobodySendsUsAway = 0x0100;
        if (isNew)
        {
            var cleared = await _ezsp.StatusAsync(EzspId.ClearKeyTable, null, false, ct).ConfigureAwait(false);
            if (cleared.IsFailure) return cleared.Error!;
        }
        else
        {
            var keys = await ImportLinkKeysAsync([.. network.Devices.Where(d => d.LinkKey is { Length: 16 })], ct).ConfigureAwait(false);
            if (keys.IsFailure) return keys;
            var counter = network.FrameCounter > uint.MaxValue - FrameCounterMargin ? uint.MaxValue : network.FrameCounter + FrameCounterMargin;
            var set = Check(await SetValueAsync(EzspValue.NwkFrameCounter, new ZigbeeWriter().UInt32(counter).ToArray(), ct).ConfigureAwait(false), "set the frame counter");
            if (set.IsFailure) return set;
        }
        // Each device gets a key of its own, made from this one and its address.
        var linkKey = network.EmberHashedLinkKey ?? RandomNumberGenerator.GetBytes(16);
        var bits = (ushort)(globalLinkKey | hashedLinkKeys | haveLinkKey | haveNetworkKey | requireEncryptedKey | (isNew ? 0 : keepFrameCounter));
        var security = Check(await _ezsp.StatusAsync(EzspId.SetInitialSecurityState, w => w.UInt16(bits).Bytes(linkKey).Bytes(network.NetworkKey).Byte(network.KeySequence).Ieee(IeeeAddress.Unknown), false, ct)
            .ConfigureAwait(false), "take the keys of the network");
        if (security.IsFailure) return security;
        var extended = Check(await SetValueAsync(EzspValue.ExtendedSecurityBitmask, new ZigbeeWriter().UInt16(joinersUseGlobalKey | nobodySendsUsAway).ToArray(), ct).ConfigureAwait(false), "set how devices join");
        if (extended.IsFailure) return extended;

        var formed = await UntilAsync(SlStatus.NetworkUp, async () => Check(await _ezsp.StatusAsync(EzspId.FormNetwork, w => w.Ieee(network.ExtendedPanId).UInt16(network.PanId).Byte(5).Byte((byte)network.Channel)
            .Byte(0).UInt16(ZigbeeIds.Coordinator).Byte(network.UpdateId).UInt32(ZigbeeIds.ChannelMask(Enumerable.Range(ZigbeeIds.FirstChannel, 16))), false, ct).ConfigureAwait(false), "form the network"), null, ct).ConfigureAwait(false);
        if (formed.IsFailure) return formed;
        // Without this the stick would forget the network when it is unplugged.
        var kept = await SetValueAsync(EzspValue.StackTokenWriting, [1], ct).ConfigureAwait(false);
        return kept.IsFailure ? kept.Error! : Result.Success();
    }

    private async Task<Result> ImportLinkKeysAsync(IReadOnlyList<BackupDevice> devices, CancellationToken ct)
    {
        var size = await ReadKeyTableSizeAsync(ct).ConfigureAwait(false);
        if (size.IsFailure) return size.Error!;
        if (devices.Count > size.Value)
            Log.Warning($"Zigbee: {devices.Count} devices have a key of their own, and the stick has room for {size.Value}. The others go on working; one that has to join anew must be added again.");
        for (var i = 0; i < size.Value; i++)
        {
            var index = (byte)i;
            if (i >= devices.Count)
            {
                // Whether there was one to erase does not matter.
                var erased = await _ezsp.StatusAsync(EzspId.EraseKeyTableEntry, w => w.Byte(index), false, ct).ConfigureAwait(false);
                if (erased.IsFailure) return erased.Error!;
                continue;
            }
            var device = devices[i];
            var set = Check(await _ezsp.AskAsync(EzspId.ImportLinkKey, w => w.Byte(index).Ieee(device.Address).Bytes(device.LinkKey), r => (SlStatus)r.ReadUInt32(), ct).ConfigureAwait(false), $"take the key of {device.Address}");
            if (set.IsFailure) return set;
        }
        return Result.Success();
    }

    private async Task<Result<int>> ReadKeyTableSizeAsync(CancellationToken ct)
    {
        var status = SlStatus.Fail;
        var read = await _ezsp.AskAsync(EzspId.GetConfiguration, w => w.Byte((byte)EzspConfig.KeyTableSize), r =>
        {
            status = _ezsp.ReadStatus(r, true);
            return (int)r.ReadUInt16();
        }, ct).ConfigureAwait(false);
        return read.IsFailure ? read.Error! : status == SlStatus.Ok ? Math.Min(read.Value, 255) : 0;
    }

    // ── Saving ──────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public override async Task<Result<CoordinatorBackup>> BackupAsync(IReadOnlyCollection<IeeeAddress> devices, CancellationToken cancellationToken)
    {
        if (_info is not { } info) return NotOpen();
        if (!_isUp) return Error.NotFound(DeviceProtocolsErrors.NetworkNotFound, "The stick holds no network.");
        var network = await ReadNetworkAsync(cancellationToken).ConfigureAwait(false);
        if (network.IsFailure) return network.Error!;
        var status = SlStatus.Fail;
        var key = await _ezsp.AskAsync(EzspId.GetNetworkKeyInfo, null, r =>
        {
            status = (SlStatus)r.ReadUInt32();
            var isSet = r.ReadByte() != 0;
            r.Skip(1); // the next key
            var sequence = r.ReadByte();
            r.Skip(1);
            return (IsSet: isSet, Sequence: sequence, Counter: r.ReadUInt32());
        }, cancellationToken).ConfigureAwait(false);
        if (key.IsFailure) return key.Error!;
        if (status != SlStatus.Ok || !key.Value.IsSet) return Error.Conflict(ZigbeeErrors.AdapterRefused, $"The stick could not tell about its network key: {status.Text()}.");
        var link = await ExportKeyAsync(KeyTrustCenter, cancellationToken).ConfigureAwait(false);
        if (link.IsFailure) return link.Error!;
        var networkKey = await ExportKeyAsync(KeyNetwork, cancellationToken).ConfigureAwait(false);
        if (networkKey.IsFailure) return networkKey.Error!;
        var known = await ExportLinkKeysAsync(cancellationToken).ConfigureAwait(false);
        if (known.IsFailure) return known.Error!;
        var (_, stored) = network.Value;
        return new CoordinatorBackup
        {
            Coordinator = info.Address, PanId = stored.PanId, ExtendedPanId = stored.ExtendedPanId, Channel = stored.Channel, UpdateId = stored.UpdateId, NetworkKey = networkKey.Value!,
            KeySequence = key.Value.Sequence, FrameCounter = key.Value.Counter, EmberHashedLinkKey = link.Value, Devices = known.Value!,
        };
    }

    private async Task<Result<byte[]>> ExportKeyAsync(byte kind, CancellationToken ct)
    {
        var status = SlStatus.Fail;
        // kind, index, derived kind, address, network index, flags, permissions of the key
        var read = await _ezsp.AskAsync(EzspId.ExportKey, w => w.Byte(kind).Byte(0).UInt16(0).UInt(0, 8).Byte(0).Byte(0).UInt32(0), r =>
        {
            if (_ezsp.Version >= 14) status = (SlStatus)r.ReadUInt32();
            var key = r.ReadBytes(16);
            if (_ezsp.Version < 14) status = (SlStatus)r.ReadUInt32();
            return key;
        }, ct).ConfigureAwait(false);
        return read.IsFailure || status == SlStatus.Ok ? read : Error.Conflict(ZigbeeErrors.AdapterRefused, $"The stick could not give out a key: {status.Text()}.");
    }

    private async Task<Result<IReadOnlyList<BackupDevice>>> ExportLinkKeysAsync(CancellationToken ct)
    {
        var size = await ReadKeyTableSizeAsync(ct).ConfigureAwait(false);
        if (size.IsFailure) return size.Error!;
        List<BackupDevice> all = [];
        for (var i = 0; i < size.Value; i++)
        {
            var index = (byte)i;
            var read = await _ezsp.AskAsync(EzspId.ExportLinkKeyByIndex, w => w.Byte(index), ReadLinkKey, ct).ConfigureAwait(false);
            if (read.IsFailure) return read.Error!;
            if (read.Value is { Address.IsKnown: true } device) all.Add(device);
        }
        return Result<IReadOnlyList<BackupDevice>>.Success(all);
    }

    // The device is null for an empty place in the table.
    private BackupDevice? ReadLinkKey(ZigbeeReader r)
    {
        SlStatus status;
        IeeeAddress address;
        if (_ezsp.Version >= 14)
        {
            status = (SlStatus)r.ReadUInt32();
            if (status != SlStatus.Ok) return null;
            r.Skip(4); // kind, index, derived kind
            address = r.ReadIeee();
            r.Skip(6); // network index, flags, permissions of the key
        }
        else
        {
            status = SlStatus.Ok;
            address = r.ReadIeee();
        }
        var key = r.ReadBytes(16);
        r.Skip(2); // which of the following are there
        var (sent, received) = (r.ReadUInt32(), r.ReadUInt32());
        r.Skip(2); // how long it is valid
        if (_ezsp.Version < 14) status = (SlStatus)r.ReadUInt32();
        return status == SlStatus.Ok ? new BackupDevice(address) { LinkKey = key, SendCounter = sent, ReceiveCounter = received } : null;
    }

    // ── Joining ─────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public override async Task<Result> PermitJoinAsync(byte seconds, CancellationToken cancellationToken)
    {
        if (seconds == 255) return Error.Validation(DeviceProtocolsErrors.Invalid, "The network can be open for 254 seconds at most.");
        if (!_isUp) return NotOpen();
        if (seconds > 0)
        {
            // For all devices that have no install code.
            var key = await AddJoinKeyAsync(IeeeAddress.Unknown, ZigbeeCrypto.WellKnownLinkKey.ToArray(), cancellationToken).ConfigureAwait(false);
            if (key.IsFailure) return key;
        }
        else
        {
            var cleared = await _ezsp.AskAsync(EzspId.ClearTransientLinkKeys, null, _ => true, cancellationToken).ConfigureAwait(false);
            if (cleared.IsFailure) return cleared.Error!;
        }
        var policy = await SetJoinPolicyAsync(seconds > 0, cancellationToken).ConfigureAwait(false);
        return policy.IsFailure ? policy : Check(await _ezsp.StatusAsync(EzspId.PermitJoining, w => w.Byte(seconds), false, cancellationToken).ConfigureAwait(false), seconds > 0 ? "open its network" : "close its network");
    }

    /// <inheritdoc/>
    public override async Task<Result> AddJoinKeyAsync(IeeeAddress device, byte[] key, CancellationToken cancellationToken)
    {
        if (key is not { Length: 16 }) return Error.Validation(DeviceProtocolsErrors.Invalid, "A key must have 16 bytes.");
        return Check(await _ezsp.AskAsync(EzspId.ImportTransientKey, w =>
        {
            w.Ieee(device).Bytes(key);
            if (_ezsp.Version < 14) w.Byte(0); // flags
        }, r => (SlStatus)r.ReadUInt32(), cancellationToken).ConfigureAwait(false), "take a key to join with");
    }

    /// <inheritdoc/>
    public override async Task<Result> SetTransmitPowerAsync(sbyte dBm, CancellationToken cancellationToken) =>
        Check(await _ezsp.StatusAsync(EzspId.SetRadioPower, w => w.Byte((byte)dBm), false, cancellationToken).ConfigureAwait(false), $"set the radio to {dBm} dBm");

    // ── Waiting for the network ─────────────────────────────────────────────

    // Runs a command, and waits until the stack tells that it is so. It can tell that before the answer to the command comes.
    private async Task<Result> UntilAsync(SlStatus wanted, Func<Task<Result>> run, Func<bool>? isDone, CancellationToken ct)
    {
        var told = _statusWaits[wanted] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var done = await run().ConfigureAwait(false);
            if (done.IsFailure || isDone?.Invoke() == true) return done;
            await told.Task.WaitAsync(_timings.Network, ct).ConfigureAwait(false);
            return IsRunning ? Result.Success() : NotOpen();
        }
        catch (TimeoutException) { return Error.Timeout(DeviceProtocolsErrors.Timeout, wanted == SlStatus.NetworkUp ? "The network of the stick did not start." : "The stick did not leave its network."); }
        catch (OperationCanceledException) { return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Stopped."); }
        finally { _statusWaits.TryRemove(wanted, out _); }
    }

    private Error NotOpen() => Error.Unavailable(DeviceProtocolsErrors.NotConnected, _info is null || !IsRunning ? "The stick is not connected." : "The network of the stick is not running.");
}
