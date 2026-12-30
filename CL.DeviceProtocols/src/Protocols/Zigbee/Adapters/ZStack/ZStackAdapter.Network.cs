using System.Security.Cryptography;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.ZStack;

// Starting the stored network, making one, and taking one over.
public sealed partial class ZStackAdapter
{
    // Frames that were sent after the last backup are not in it: the counters go on well above it.
    private const uint CounterMargin = 2500;
    private const ushort GreenPowerGroup = 0x0B84;
    private static readonly IeeeAddress AnyNetwork = new(ulong.MaxValue);

    private sealed record Endpoint(byte Number, ushort Profile, ushort Device = 0x0005, ushort[]? In = null, ushort[]? Out = null);

    // Devices look for these; some only talk to an endpoint with a certain number. zigbee-herdsman adapter/z-stack/adapter/endpoints.ts.
    private static readonly Endpoint[] Endpoints =
    [
        new(1, 0x0104), new(2, 0x0101), new(3, 0x0104), new(4, 0x0107), new(5, 0x0108), new(6, 0x0109), new(8, 0x0104), new(10, 0x0104),
        new(11, 0x0104, 0x0400, [0x0501, 0x000A], [0x0500, 0x0502]), // alarm panels, and the time
        new(12, 0xC05E), new(13, 0x0104, In: [0x0019]), new(47, 0x0104), new(110, 0x0104), new(239, 0xC001), new(ZigbeeIds.GreenPowerEndpoint, ZigbeeIds.GreenPowerProfile),
    ];

    /// <inheritdoc/>
    public override Task<Result> ResumeAsync(CancellationToken cancellationToken) => TryAsync(async () =>
    {
        if (_stored is null) throw new ZnpException(Error.Conflict(DeviceProtocolsErrors.Refused, "The stick holds no network."));
        await StartStoredAsync(cancellationToken).ConfigureAwait(false);
        await FinishAsync(cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    /// <inheritdoc/>
    public override async Task<Result> FormAsync(CoordinatorBackup network, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(network);
        if (network.PanId is 0 or 0xFFFF) return Error.Validation(DeviceProtocolsErrors.Invalid, $"A network cannot have the number 0x{network.PanId:X4}.");
        if (network.NetworkKey is not { Length: 16 }) return Error.Validation(DeviceProtocolsErrors.Invalid, "A network key has 16 bytes.");
        var isNew = network is { FrameCounter: 0, Devices.Count: 0 };
        // The old firmware has no place to put counters and keys, and without them the devices do not listen.
        if (!Is3 && (network.FrameCounter > 0 || network.ZStackLinkKeySeed is not null || network.Devices.Any(d => d.LinkKey is not null)))
            return Error.Validation(ZigbeeErrors.FirmwareNotSupported, "A network cannot be moved to a stick with Z-Stack 1.2. It needs a newer firmware.");
        return await TryAsync(async () =>
        {
            _runs = false; // it is started anew several times
            _stored = null;
            // When this stops halfway, the stick must not look as if it held a network that somebody uses.
            await _memory.DeleteAsync(ConfiguredItem, cancellationToken).ConfigureAwait(false);
            if (isNew || !Is3) await CommissionAsync(network, true, cancellationToken).ConfigureAwait(false);
            else await RestoreAsync(network, cancellationToken).ConfigureAwait(false);
            await _memory.WriteAsync(ConfiguredItem, [0x55], cancellationToken).ConfigureAwait(false);
            _stored = await ReadStoredAsync(cancellationToken).ConfigureAwait(false);
            await FinishAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task StartStoredAsync(CancellationToken ct)
    {
        var info = await _znp.CommandAsync(MtSystem.Util, Mt.UtilDeviceInfo, [], ct).ConfigureAwait(false);
        const int stateAt = 1 + 8 + 2 + 1; // after the status, both addresses and the kind of device
        if (info.Length > stateAt && info[stateAt] == Mt.Coordinator) return;
        using var runs = _znp.WaitFor(IsCoordinatorNow);
        // A failure only tells that it starts from the beginning instead of going on.
        await _znp.CommandAsync(MtSystem.Zdo, Mt.ZdoStartup, new ZigbeeWriter().UInt16(100).ToArray(), ct, ZnpStatus.Failure, _times.LongRequest).ConfigureAwait(false);
        await runs.WaitAsync(_times.Start, "The network of the stick did not start.", ct).ConfigureAwait(false);
    }

    private static bool IsCoordinatorNow(MtFrame f) => f.Is(MtSystem.Zdo, Mt.ZdoStateChange) && f.Data is [Mt.Coordinator, ..];

    // The endpoints are not stored: they are told at every start.
    private async Task FinishAsync(CancellationToken ct)
    {
        using var answer = _znp.WaitFor(f => f.Is(MtSystem.Zdo, Mt.ZdoActiveEndpointsAnswer) && f.Reader().ReadUInt16() == ZigbeeIds.Coordinator);
        await SendZdoCoreAsync(ZigbeeIds.Coordinator, 0x0005, [0, 0], ct).ConfigureAwait(false);
        var r = (await answer.WaitAsync(_times.ZdoAnswer, "The stick did not tell its endpoints.", ct).ConfigureAwait(false)).Reader();
        r.Skip(2);
        if (r.ReadByte() is not 0 and var status) throw new ZnpException(Error.Conflict(ZigbeeErrors.AdapterRefused, $"The stick did not tell its endpoints: {Znp.Describe((ZnpStatus)status)}."));
        r.Skip(2);
        var there = r.ReadBytes(r.ReadByte());
        foreach (var e in Endpoints.Where(e => !there.Contains(e.Number)))
        {
            await _znp.CommandAsync(MtSystem.Af, Mt.AfRegister, new ZigbeeWriter().Byte(e.Number).UInt16(e.Profile).UInt16(e.Device).Byte(0).Byte(0)
                .Byte((byte)(e.In?.Length ?? 0)).UInt16List(e.In ?? []).Byte((byte)(e.Out?.Length ?? 0)).UInt16List(e.Out ?? []).ToArray(), ct).ConfigureAwait(false);
        }
        var group = new ZigbeeWriter().Byte(ZigbeeIds.GreenPowerEndpoint).UInt16(GreenPowerGroup).ToArray();
        if ((await _znp.CommandAsync(MtSystem.Zdo, Mt.ZdoFindGroup, group, ct, ZnpStatus.Failure).ConfigureAwait(false))[0] != 0)
            await _znp.CommandAsync(MtSystem.Zdo, Mt.ZdoAddGroup, [.. group, 0], ct).ConfigureAwait(false);
        _runs = true;
    }

    // ── A new network ───────────────────────────────────────────────────────

    private async Task CommissionAsync(CoordinatorBackup network, bool mustHaveNumber, CancellationToken ct)
    {
        await _memory.DeleteAsync(NvItem.Network, ct).ConfigureAwait(false);
        // 3: forget settings and network at the next start.
        await _memory.WriteAsync(NvItem.StartupOption, [3], ct).ConfigureAwait(false);
        await _znp.ResetAsync(ct).ConfigureAwait(false);
        await _memory.WriteAsync(NvItem.StartupOption, [0], ct).ConfigureAwait(false);
        await WriteSettingsAsync(network, ct).ConfigureAwait(false);
        if (Is3)
        {
            await _znp.CommandAsync(MtSystem.Commissioning, Mt.CommissioningChannel, new ZigbeeWriter().Byte(1).UInt32(1u << network.Channel).ToArray(), ct).ConfigureAwait(false);
            await _znp.CommandAsync(MtSystem.Commissioning, Mt.CommissioningChannel, new ZigbeeWriter().Byte(0).UInt32(0).ToArray(), ct).ConfigureAwait(false);
            using var runs = _znp.WaitFor(IsCoordinatorNow);
            await _znp.CommandAsync(MtSystem.Commissioning, Mt.CommissioningStart, [4], ct, timeout: _times.LongRequest).ConfigureAwait(false); // 4: form a network
            await runs.WaitAsync(_times.Commissioning, "The network could not be made. Most often there is one with the same number nearby already.", ct).ConfigureAwait(false);
        }
        else await StartStoredAsync(ct).ConfigureAwait(false);

        // It takes a while until the network is in the memory, and not the same on every chip.
        for (var i = 0; !NvFields.IsThere(await _memory.ReadAsync(NvItem.Network, NvLayout.Network, ct).ConfigureAwait(false)); i++)
        {
            if (i == 10) throw new ZnpException(Error.Timeout(DeviceProtocolsErrors.Timeout, "The network was made, but the stick did not store it."));
            await Task.Delay(_times.StoreCheck, ct).ConfigureAwait(false);
        }
        var info = new ZigbeeReader(await _znp.RequestAsync(MtSystem.Zdo, Mt.ZdoNetworkInfo, [], ct).ConfigureAwait(false));
        info.Skip(3); // short address and state
        // The stick takes another number when it hears a network with the wanted one.
        if (info.ReadUInt16() is var number && number != network.PanId && mustHaveNumber)
            throw new ZnpException(Error.Conflict(DeviceProtocolsErrors.Refused, $"There is another network with the number 0x{network.PanId:X4} nearby. Use another number."));
    }

    private async Task WriteSettingsAsync(CoordinatorBackup network, CancellationToken ct)
    {
        await _memory.UpdateAsync(NvItem.StartupOption, [0], ct).ConfigureAwait(false);
        await _memory.UpdateAsync(NvItem.LogicalType, [0], ct).ConfigureAwait(false); // the coordinator
        await _memory.UpdateAsync(NvItem.ZdoDirect, [1], ct).ConfigureAwait(false); // answers of device objects are passed on
        await _memory.UpdateAsync(NvItem.Channels, new ZigbeeWriter().UInt32(1u << network.Channel).ToArray(), ct).ConfigureAwait(false);
        await _memory.UpdateAsync(NvItem.PanId, new ZigbeeWriter().UInt16(network.PanId).ToArray(), ct).ConfigureAwait(false);
        await _memory.UpdateAsync(NvItem.ExtendedPanId, network.ExtendedPanId.ToWire(), ct).ConfigureAwait(false);
        await _memory.UpdateAsync(NvItem.UseExtendedPanId, network.ExtendedPanId.ToWire(), ct).ConfigureAwait(false);
        await _memory.UpdateAsync(NvItem.UsePreconfiguredKey, [0], ct).ConfigureAwait(false); // devices get the key when they join
        if (Is3)
        {
            await _memory.UpdateAsync(NvItem.PreconfiguredKey, network.NetworkKey, ct).ConfigureAwait(false);
            return;
        }
        // This version hides the key from the usual way, and has the well-known key of devices in its memory.
        await _znp.CommandAsync(MtSystem.Sapi, Mt.SapiWrite, [(byte)NvItem.PreconfiguredKey, 16, .. network.NetworkKey], ct).ConfigureAwait(false);
        await _memory.WriteAsync(NvItem.KeySeed, new ZigbeeWriter().Ieee(IeeeAddress.Unknown).Bytes(ZigbeeCrypto.WellKnownLinkKey).UInt32(0).UInt32(0).ToArray(), ct).ConfigureAwait(false);
    }

    // ── A network from another stick ────────────────────────────────────────

    // First a network that nobody knows, so that the stick makes all its tables; then what makes it the wanted one is written over it.
    private async Task RestoreAsync(CoordinatorBackup network, CancellationToken ct)
    {
        await CommissionAsync(new CoordinatorBackup
        {
            Coordinator = _address, PanId = (ushort)RandomNumberGenerator.GetInt32(1, 0xFFFE), ExtendedPanId = IeeeAddress.FromWire(RandomNumberGenerator.GetBytes(8)),
            Channel = RandomNumberGenerator.GetInt32(ZigbeeIds.FirstChannel, ZigbeeIds.LastChannel + 1), NetworkKey = RandomNumberGenerator.GetBytes(16),
        }, false, ct).ConfigureAwait(false);
        await WriteBackupAsync(network, ct).ConfigureAwait(false);
        await WriteSettingsAsync(network, ct).ConfigureAwait(false);
        await Task.Delay(_times.StoreSettle, ct).ConfigureAwait(false);
        await _znp.ResetAsync(ct).ConfigureAwait(false);
        await StartStoredAsync(ct).ConfigureAwait(false);
        if (network.Coordinator.IsKnown) _address = network.Coordinator;
    }

    private async Task WriteBackupAsync(CoordinatorBackup b, CancellationToken ct)
    {
        var nib = await _memory.ReadAsync(NvItem.Network, NvLayout.Network, ct).ConfigureAwait(false) ?? throw new ZigbeeFormatException("The network is not in the memory of the stick.");
        NvFields.SetNetwork(nib, b);

        // The tables have a fixed size, which depends on the firmware.
        var addresses = new NewTable("devices", (await ReadAddressesAsync(ct).ConfigureAwait(false)).Count, NvLayout.Address);
        var owners = new NewTable("keys", (await ReadOwnersAsync(ct).ConfigureAwait(false)).Count, NvLayout.KeyOwner);
        var keys = new NewTable("keys", (await ReadKeysAsync(ct).ConfigureAwait(false)).Count, NvLayout.LinkKey);
        var seeded = new NewTable("keys", (await ReadSeededAsync(ct).ConfigureAwait(false)).Count, NvLayout.SeedKey);
        var counters = new NewTable("counters", (await ReadCountersAsync(ct).ConfigureAwait(false)).Count, NvLayout.FrameCounter);
        counters.Add(NvFields.NewCounter(b.FrameCounter + CounterMargin, b.ExtendedPanId));
        // The last one counts for a network that has none of its own.
        counters.Entries[^1] = NvFields.NewCounter(b.FrameCounter + CounterMargin, AnyNetwork);

        foreach (var d in b.Devices.Where(d => d.IsChild || d.LinkKey is not null))
        {
            var use = (byte)((d.IsChild ? NvFields.Child : 0) | (d.LinkKey is null ? 0 : NvFields.Secured));
            var at = addresses.Add(NvFields.NewAddress(use, d.NetworkAddress ?? 0xFFFF, d.Address));
            if (d.LinkKey is not { } key) continue;
            if (b.ZStackLinkKeySeed is { } seed && NvFields.ShiftOf(key, seed, d.Address) is { } shift)
            {
                seeded.Add(NvFields.NewSeeded(d.SendCounter + CounterMargin, d.ReceiveCounter, d.Address, shift));
                continue;
            }
            var keyAt = keys.Add(NvFields.NewKey(key, d.SendCounter + CounterMargin, d.ReceiveCounter));
            owners.Add(NvFields.NewOwner((ushort)at, (ushort)(_product == V3x0 ? keyAt : NvItem.LinkKeyTable + keyAt)));
        }

        // Nothing was written until here: a backup that does not fit leaves the stick with a network that nobody uses.
        if (b.Coordinator.IsKnown) await _memory.WriteAsync(NvItem.OwnAddress, b.Coordinator.ToWire(), ct).ConfigureAwait(false);
        await _memory.WriteAsync(NvItem.Network, NvLayout.Network.Pack(nib, _memory.IsAligned), ct).ConfigureAwait(false);
        byte[] key0 = [b.KeySequence, .. b.NetworkKey];
        await _memory.UpdateAsync(NvItem.ActiveKeyInfo, key0, ct).ConfigureAwait(false);
        await _memory.UpdateAsync(NvItem.AlternateKeyInfo, key0, ct).ConfigureAwait(false);
        if (b.ZStackLinkKeySeed is { } own) await _memory.WriteAsync(NvItem.KeySeed, own, ct).ConfigureAwait(false);
        await _memory.WriteAsync(NvItem.KeyOwnerTable, [.. new ZigbeeWriter().UInt16((ushort)owners.Used).ToArray(), .. NvLayout.KeyOwner.PackTable(owners.Entries, _memory.IsAligned)], ct).ConfigureAwait(false);
        if (_product == V3x0)
        {
            await _memory.WriteTableAsync(NvItem.ExFrameCounterTable, NvLayout.FrameCounter, counters.Entries, ct).ConfigureAwait(false);
            await _memory.WriteTableAsync(NvItem.ExAddressTable, NvLayout.Address, addresses.Entries, ct).ConfigureAwait(false);
            await _memory.WriteTableAsync(NvItem.ExLinkKeyTable, NvLayout.LinkKey, keys.Entries, ct).ConfigureAwait(false);
            await _memory.WriteTableAsync(NvItem.ExSeedKeyTable, NvLayout.SeedKey, seeded.Entries, ct).ConfigureAwait(false);
            return;
        }
        await _memory.WriteRowAsync(NvItem.FrameCounterTable, NvLayout.FrameCounter, counters.Entries, ct).ConfigureAwait(false);
        await _memory.WriteAsync(NvItem.AddressTable, NvLayout.Address.PackTable(addresses.Entries, _memory.IsAligned), ct).ConfigureAwait(false);
        await _memory.WriteRowAsync(NvItem.LinkKeyTable, NvLayout.LinkKey, keys.Entries, ct).ConfigureAwait(false);
        await _memory.WriteRowAsync(NvItem.SeedKeyTable, NvLayout.SeedKey, seeded.Entries, ct).ConfigureAwait(false);
    }

    private sealed class NewTable(string what, int size, NvLayout layout)
    {
        public List<byte[]> Entries { get; } = [.. Enumerable.Range(0, size).Select(_ => layout.New())];
        public int Used { get; private set; }

        public int Add(byte[] entry)
        {
            if (Used >= Entries.Count) throw new ZnpException(Error.Conflict(DeviceProtocolsErrors.Refused, $"The network has more {what} than fit into this stick: it has room for {Entries.Count}."));
            Entries[Used] = entry;
            return Used++;
        }
    }

    // ── The tables ──────────────────────────────────────────────────────────

    private async Task<List<byte[]>> ReadAddressesAsync(CancellationToken ct) => _product == V3x0
        ? await _memory.ReadTableAsync(NvItem.ExAddressTable, NvLayout.Address, ct).ConfigureAwait(false)
        : NvLayout.Address.UnpackTable(await _memory.ReadAsync(NvItem.AddressTable, ct).ConfigureAwait(false), _memory.IsAligned);

    // How many are in use comes first; that can be read from the entries too.
    private async Task<List<byte[]>> ReadOwnersAsync(CancellationToken ct) =>
        Is3 && await _memory.ReadAsync(NvItem.KeyOwnerTable, ct).ConfigureAwait(false) is { Length: >= 2 } raw ? NvLayout.KeyOwner.UnpackTable(raw.AsSpan(2), _memory.IsAligned) : [];

    private async Task<List<byte[]>> ReadKeysAsync(CancellationToken ct) => await ReadAsync(NvItem.ExLinkKeyTable, NvItem.LinkKeyTable, 255, NvLayout.LinkKey, ct).ConfigureAwait(false);
    private async Task<List<byte[]>> ReadSeededAsync(CancellationToken ct) => await ReadAsync(NvItem.ExSeedKeyTable, NvItem.SeedKeyTable, 239, NvLayout.SeedKey, ct).ConfigureAwait(false);
    private async Task<List<byte[]>> ReadCountersAsync(CancellationToken ct) => await ReadAsync(NvItem.ExFrameCounterTable, NvItem.FrameCounterTable, 12, NvLayout.FrameCounter, ct).ConfigureAwait(false);

    private async Task<List<byte[]>> ReadAsync(ushort table, ushort first, int most, NvLayout layout, CancellationToken ct) => _product switch
    {
        V3x0 => await _memory.ReadTableAsync(table, layout, ct).ConfigureAwait(false),
        V30x => await _memory.ReadRowAsync(first, most, layout, ct).ConfigureAwait(false),
        _ => [],
    };

    // ── The backup ──────────────────────────────────────────────────────────

    /// <inheritdoc/>
    /// <remarks>The stick tells about all its devices, so they need not be named. The keys of some can be missing: Z-Stack forgets entries now and then.</remarks>
    public override Task<Result<CoordinatorBackup>> BackupAsync(IReadOnlyCollection<IeeeAddress> devices, CancellationToken cancellationToken) => TryAsync(() => ReadBackupAsync(cancellationToken), cancellationToken);

    private async Task<CoordinatorBackup> ReadBackupAsync(CancellationToken ct)
    {
        var nib = await _memory.ReadAsync(NvItem.Network, NvLayout.Network, ct).ConfigureAwait(false);
        if (nib is null || !NvFields.IsThere(nib)) throw new ZnpException(Error.Conflict(DeviceProtocolsErrors.Refused, "The stick holds no network."));
        var stored = NvFields.Network(nib);
        var (sequence, key) = await ReadNetworkKeyAsync(ct).ConfigureAwait(false);
        var addresses = await ReadAddressesAsync(ct).ConfigureAwait(false);
        var owners = (await ReadOwnersAsync(ct).ConfigureAwait(false)).Where(NvFields.IsUsedOwner).Select(NvFields.Owner).ToList();
        var keys = await ReadKeysAsync(ct).ConfigureAwait(false);
        var seeded = (await ReadSeededAsync(ct).ConfigureAwait(false)).Select(NvFields.Seeded).ToList();
        var seed = Is3 ? await _memory.ReadAsync(NvItem.KeySeed, ct).ConfigureAwait(false) : null;
        if (seed is not { Length: 16 }) seed = null;
        var counters = (await ReadCountersAsync(ct).ConfigureAwait(false)).Select(NvFields.Counter).ToList();

        (byte[] Key, uint Sent, uint Received)? KeyOf(int index, IeeeAddress device)
        {
            if (owners.Where(o => o.Address == index).Select(o => (int?)(_product == V3x0 ? o.Key : o.Key - NvItem.LinkKeyTable)).FirstOrDefault() is { } at)
                return at >= 0 && at < keys.Count && NvFields.IsUsedKey(keys[at]) ? NvFields.Key(keys[at]) : null;
            return seed is not null && seeded.Where(s => s.Device == device).Select(s => ((uint, uint, IeeeAddress, byte)?)s).FirstOrDefault() is { } found
                ? (NvFields.KeyFromSeed(seed, (byte)(found.Item4 % 16), device), found.Item1, found.Item2) : null;
        }

        return new CoordinatorBackup
        {
            Coordinator = new ZigbeeReader(await _znp.RequestAsync(MtSystem.Sys, Mt.SysGetAddress, [], ct).ConfigureAwait(false)).ReadIeee(),
            PanId = stored.PanId, ExtendedPanId = stored.ExtendedPanId, Channel = stored.Channel, UpdateId = stored.UpdateId, SecurityLevel = NvFields.SecurityLevel(nib),
            NetworkKey = key, KeySequence = sequence, ZStackLinkKeySeed = seed,
            // The one of this network, else the one for any; a stick without either has just started to count.
            FrameCounter = Is3 ? counters.Where(c => c.Network == stored.ExtendedPanId).Concat(counters.Where(c => c.Network == AnyNetwork)).Select(c => (uint?)c.Count).FirstOrDefault() ?? 1250 : 0,
            Devices = [.. addresses.Index().Where(e => NvFields.IsUsedAddress(e.Item)).Select(e => (e.Index, Entry: NvFields.Address(e.Item))).Where(e => (e.Entry.Use & (NvFields.Child | NvFields.Secured)) != 0).Select(e =>
            {
                var link = KeyOf(e.Index, e.Entry.Device);
                return new BackupDevice(e.Entry.Device)
                {
                    NetworkAddress = e.Entry.Node is 0xFFFF or 0xFFFE ? null : e.Entry.Node, IsChild = (e.Entry.Use & NvFields.Child) != 0,
                    LinkKey = link?.Key, SendCounter = link?.Sent ?? 0, ReceiveCounter = link?.Received ?? 0,
                };
            })],
        };
    }

    private async Task<(byte Sequence, byte[] Key)> ReadNetworkKeyAsync(CancellationToken ct)
    {
        if (Is3)
        {
            var info = await _memory.ReadAsync(NvItem.ActiveKeyInfo, NvLayout.KeyInfo, ct).ConfigureAwait(false) ?? throw new ZigbeeFormatException("The network key is not in the memory of the stick.");
            return (info[0], info[1..]);
        }
        var r = new ZigbeeReader(await _znp.CommandAsync(MtSystem.Sapi, Mt.SapiRead, [(byte)NvItem.PreconfiguredKey], ct).ConfigureAwait(false));
        r.Skip(2);
        return r.ReadBytes(r.ReadByte()) is { Length: 16 } key ? ((byte)0, key) : throw new ZigbeeFormatException("The network key has a wrong length.");
    }
}
