using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Transport;
using CodeLogic.Core.Logging;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Adapters.Ember;

/// <summary>
/// A stick with a chip of Silicon Labs and the firmware EmberZNet 7.4 or later (EZSP 13 to 19), e.g. Home Assistant Connect ZBT-1 and ZBT-2, SONOFF Dongle Plus-E and
/// SMLIGHT SLZB-07.
/// </summary>
/// <remarks>Ported from zigbee-herdsman <c>adapter/ember/adapter/emberAdapter.ts</c>.</remarks>
public sealed partial class EmberAdapter : ZigbeeAdapter
{
    private const ushort SiliconLabs = 0x1049;

    private readonly AshLink _line;
    private readonly EzspClient _ezsp;
    private readonly EmberTimings _timings;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<SlStatus, TaskCompletionSource> _statusWaits = new();
    // What came in is told from here, so that the loop that reads never waits, also not when a command has to be sent first.
    private readonly Channel<Func<Task>> _events = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly List<ushort> _groups = [];
    private Task _telling = Task.CompletedTask;
    private AdapterInfo? _info;
    private bool _isUp, _isCoordinator;
    private ushort _manufacturer = SiliconLabs;
    private int _lost;

    /// <summary>Creates the adapter. Nothing is opened yet.</summary>
    /// <param name="transport">The connection. The adapter owns it.</param>
    /// <param name="log">The log.</param>
    public EmberAdapter(IByteTransport transport, ILogger log) : this(transport, log, new EmberTimings()) { }

    internal EmberAdapter(IByteTransport transport, ILogger log, EmberTimings timings) : base(transport, log)
    {
        _timings = timings;
        _line = new AshLink(transport, Log, timings);
        _ezsp = new EzspClient(_line, Log, timings);
        _ezsp.Callback += OnCallback;
        _ezsp.Lost += OnStickLost;
    }

    /// <inheritdoc/>
    public override string Kind => AdapterKinds.Ember;

    /// <inheritdoc/>
    public override int MaxConcurrent => 16;

    /// <inheritdoc/>
    public override bool IsRunning => _line.IsConnected;

    /// <summary>The version of EZSP that is spoken; 0 before <see cref="OpenAsync"/>.</summary>
    public int ProtocolVersion => _ezsp.Version;

    // ── Opening ─────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    /// <remarks>
    /// The firmware only tells which network it holds after it started it, and its sizes can only be set before that. So this does both, as it happens at every start.
    /// None of it changes what is stored: the settings are gone when the stick starts again.
    /// </remarks>
    public override async Task<Result<AdapterInfo>> OpenAsync(CancellationToken cancellationToken)
    {
        var connected = await StoppableAsync(() => _line.ConnectAsync(cancellationToken)).ConfigureAwait(false);
        if (connected.IsFailure) return connected.Error!;
        _telling = Task.Run(TellAsync, CancellationToken.None);
        var agreed = await _ezsp.NegotiateAsync(cancellationToken).ConfigureAwait(false);
        if (agreed.IsFailure) return agreed.Error!;
        var firmware = await ReadFirmwareAsync(cancellationToken).ConfigureAwait(false);
        if (firmware.IsFailure) return firmware.Error!;
        var address = await _ezsp.AskAsync(EzspId.GetEui64, null, r => r.ReadIeee(), cancellationToken).ConfigureAwait(false);
        if (address.IsFailure) return address.Error!;
        var board = await ReadBoardAsync(cancellationToken).ConfigureAwait(false);

        foreach (var step in (Func<CancellationToken, Task<Result>>[])[SetUpAsync, RegisterEndpointsAsync, SetUpTrustCenterAsync, StartStoredNetworkAsync])
        {
            var done = await step(cancellationToken).ConfigureAwait(false);
            if (done.IsFailure) return done.Error!;
        }
        StoredNetwork? network = null;
        if (_isUp)
        {
            var read = await ReadNetworkAsync(cancellationToken).ConfigureAwait(false);
            if (read.IsFailure) return read.Error!;
            (_isCoordinator, network) = read.Value;
        }
        Log.Debug($"Zigbee: {Transport.Name} has {firmware.Value}, EZSP {_ezsp.Version}, address {address.Value}, {network?.ToString() ?? "no network"}");
        return _info = new AdapterInfo(address.Value, firmware.Value!, network) { Board = board };
    }

    private async Task<Result<string>> ReadFirmwareAsync(CancellationToken ct)
    {
        var read = await GetValueAsync(EzspValue.VersionInfo, ct).ConfigureAwait(false);
        if (read.IsFailure) return read.Error!;
        // build (2), major, minor, patch, special, type
        return read.Value is not { Length: 7 } v ? Error.Validation(ZigbeeErrors.FirmwareNotSupported, "The stick does not tell the version of its firmware. Update it to EmberZNet 7.4 or later.")
            : string.Create(CultureInfo.InvariantCulture, $"EmberZNet {v[2]}.{v[3]}.{v[4]}{(v[6] == 0xAA ? "" : " (test version)")}");
    }

    private async Task<string?> ReadBoardAsync(CancellationToken ct)
    {
        const byte boardName = 0x02;
        var read = await _ezsp.AskAsync(EzspId.GetMfgToken, w => w.Byte(boardName), r => r.ReadBytes(r.ReadByte()), ct).ConfigureAwait(false);
        if (read.IsFailure) return null; // only nice to know
        var text = Encoding.ASCII.GetString([.. read.Value!.TakeWhile(b => b is >= 0x20 and < 0x7F)]).Trim();
        return text.Length > 0 ? text : null;
    }

    private async Task<Result> SetUpAsync(CancellationToken ct)
    {
        // The firmware keeps its own value where it does not take one.
        foreach (var (what, value) in (IReadOnlyList<(EzspConfig, ushort)>)
        [
            (EzspConfig.TrustCenterAddressCacheSize, 2), // source routing and the trust centre need it
            (EzspConfig.IndirectTransmissionTimeout, 7680), (EzspConfig.MaxHops, 30), (EzspConfig.SupportedNetworks, 1),
        ]) if (await ConfigureAsync(what, value, ct).ConfigureAwait(false) is { } problem) return problem;
        const byte onlyValidBindings = 0x12, onlyTag = 0x40;
        foreach (var (what, decision) in (IReadOnlyList<(EzspPolicy, byte)>)[(EzspPolicy.BindingModification, onlyValidBindings), (EzspPolicy.MessageContentsInCallback, onlyTag)])
            if (await _ezsp.StatusAsync(EzspId.SetPolicy, w => w.Byte((byte)what).Byte(decision), true, ct).ConfigureAwait(false) is { IsFailure: true } failed) return failed.Error!;
        if (await SetValueAsync(EzspValue.TransientDeviceTimeout, new ZigbeeWriter().UInt16(10000).ToArray(), ct).ConfigureAwait(false) is { IsFailure: true } value1) return value1.Error!;
        if (await SetManufacturerAsync(SiliconLabs, ct).ConfigureAwait(false) is { IsFailure: true } code) return code;
        foreach (var (what, value) in (IReadOnlyList<(EzspConfig, ushort)>)
        [
            (EzspConfig.StackProfile, 2), (EzspConfig.SecurityLevel, 5), (EzspConfig.MaxEndDeviceChildren, 32), (EzspConfig.EndDevicePollTimeout, 8), (EzspConfig.TransientKeyTimeout, 300),
        ]) if (await ConfigureAsync(what, value, ct).ConfigureAwait(false) is { } problem) return problem;
        // A side effect of this one prevents lost broadcasts where there is much interference.
        return await SetValueAsync(EzspValue.CcaThreshold, [0], ct).ConfigureAwait(false) is { IsFailure: true } value2 ? value2.Error! : Result.Success();
    }

    // The error when the stick did not answer; a value that it does not take is no error.
    private async Task<Error?> ConfigureAsync(EzspConfig what, ushort value, CancellationToken ct)
    {
        var set = await _ezsp.StatusAsync(EzspId.SetConfiguration, w => w.Byte((byte)what).UInt16(value), true, ct).ConfigureAwait(false);
        if (set.IsFailure) return set.Error;
        if (set.Value != SlStatus.Ok) Log.Debug($"Zigbee: the stick does not take {what} = {value} ({set.Value.Text()}); it keeps its own");
        return null;
    }

    private sealed record Endpoint(byte Number, ushort Profile, ushort Device, ushort[] In, ushort[] Out, ushort[] Groups);

    private static readonly Endpoint[] Endpoints =
    [
        new(ZigbeeIds.HomeAutomationEndpoint, ZigbeeIds.HomeAutomationProfile, 0x0065, [0x0000, 0x0003, 0x0006, 0x0008, 0x000A, 0x0019, 0x0300],
            [0x0000, 0x0003, 0x0004, 0x0005, 0x0006, 0x0008, 0x0020, 0x0300, 0x0400, 0x0402, 0x0405, 0x0406, 0x0500, 0x0702, 0x0B01, 0x0B03, 0x0B04, 0x1000], [0, 901]),
        new(ZigbeeIds.GreenPowerEndpoint, ZigbeeIds.GreenPowerProfile, 0x0066, [0x0021], [0x0021], [0x0B84]),
    ];

    private async Task<Result> RegisterEndpointsAsync(CancellationToken ct)
    {
        const byte endpointFlags = 0x00, deviceVersion = 1;
        _groups.Clear();
        foreach (var e in Endpoints)
        {
            var known = await _ezsp.AskAsync(EzspId.GetExtendedValue, w => w.Byte(endpointFlags).UInt32(e.Number), r => _ezsp.ReadStatus(r, true), ct).ConfigureAwait(false);
            if (known.IsFailure) return known.Error!;
            if (known.Value != SlStatus.Ok)
            {
                var added = Check(await _ezsp.StatusAsync(EzspId.AddEndpoint, w => w.Byte(e.Number).UInt16(e.Profile).UInt16(e.Device).Byte(deviceVersion).Byte((byte)e.In.Length).Byte((byte)e.Out.Length).UInt16List(e.In).UInt16List(e.Out), true, ct)
                    .ConfigureAwait(false), $"add endpoint {e.Number}");
                if (added.IsFailure) return added;
            }
            foreach (var group in e.Groups)
            {
                var registered = await RegisterGroupAsync(group, e.Number, ct).ConfigureAwait(false);
                if (registered.IsFailure) return registered;
            }
        }
        return Result.Success();
    }

    // Messages to a group only come in when the group is in this table.
    private async Task<Result> RegisterGroupAsync(ushort group, byte endpoint, CancellationToken ct)
    {
        byte index;
        lock (_groups)
        {
            if (_groups.Contains(group)) return Result.Success();
            index = (byte)_groups.Count;
            _groups.Add(group);
        }
        var set = Check(await _ezsp.StatusAsync(EzspId.SetMulticastTableEntry, w => w.Byte(index).UInt16(group).Byte(endpoint).Byte(0), false, ct).ConfigureAwait(false), $"listen to group {group}");
        if (set.IsFailure) lock (_groups) _groups.Remove(group);
        return set;
    }

    private async Task<Result> SetUpTrustCenterAsync(CancellationToken ct)
    {
        const byte sendCurrentKey = 0x51, denyAppKeys = 0x60;
        var keys = Check(await _ezsp.StatusAsync(EzspId.SetPolicy, w => w.Byte((byte)EzspPolicy.TrustCenterKeyRequest).Byte(sendCurrentKey), true, ct).ConfigureAwait(false), "set what devices get when they ask for a key");
        if (keys.IsFailure) return keys;
        var apps = Check(await _ezsp.StatusAsync(EzspId.SetPolicy, w => w.Byte((byte)EzspPolicy.AppKeyRequest).Byte(denyAppKeys), true, ct).ConfigureAwait(false), "set what devices get when they ask for a key for each other");
        return apps.IsFailure ? apps : await SetJoinPolicyAsync(true, ct).ConfigureAwait(false);
    }

    // Whether new devices may join, or only those that are known come back.
    private async Task<Result> SetJoinPolicyAsync(bool allowNew, CancellationToken ct)
    {
        const byte joins = 0x01, unsecuredRejoins = 0x02;
        return Check(await _ezsp.StatusAsync(EzspId.SetPolicy, w => w.Byte((byte)EzspPolicy.TrustCenter).Byte(allowNew ? (byte)(joins | unsecuredRejoins) : unsecuredRejoins), true, ct).ConfigureAwait(false), "set who may join");
    }

    // ── The parts of the stack ──────────────────────────────────────────────

    private Task<Result<byte[]>> GetValueAsync(EzspValue what, CancellationToken ct) => _ezsp.AskAsync(EzspId.GetValue, w => w.Byte((byte)what), r => _ezsp.ReadStatus(r, true) == SlStatus.Ok ? r.ReadBytes(r.ReadByte()) : [], ct);

    private Task<Result<SlStatus>> SetValueAsync(EzspValue what, byte[] value, CancellationToken ct) => _ezsp.StatusAsync(EzspId.SetValue, w => w.Byte((byte)what).Byte((byte)value.Length).Bytes(value), true, ct);

    private async Task<Result> SetManufacturerAsync(ushort code, CancellationToken ct)
    {
        var set = await _ezsp.AskAsync(EzspId.SetManufacturerCode, w => w.UInt16(code), _ => true, ct).ConfigureAwait(false);
        if (set.IsFailure) return set.Error!;
        _manufacturer = code;
        return Result.Success();
    }

    private static Result Check(Result<SlStatus> answer, string what) => answer.IsFailure ? answer.Error!
        : answer.Value == SlStatus.Ok ? Result.Success() : Error.Conflict(ZigbeeErrors.AdapterRefused, $"The stick could not {what}: {answer.Value.Text()}.");

    private static async Task<Result> StoppableAsync(Func<Task<Result>> run)
    {
        try { return await run().ConfigureAwait(false); }
        catch (OperationCanceledException) { return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Stopped."); }
    }

    // ── The end ─────────────────────────────────────────────────────────────

    private void OnStickLost(string reason)
    {
        if (Interlocked.Exchange(ref _lost, 1) != 0) return;
        FailPending(reason);
        if (!_stop.IsCancellationRequested) OnLost(reason);
    }

    private async Task TellAsync()
    {
        try
        {
            await foreach (var tell in _events.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                try { await tell().ConfigureAwait(false); }
                catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException)) { Log.Error($"Zigbee: handling what {Transport.Name} told failed", ex); }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void Tell(Action action) => Tell(() => { action(); return Task.CompletedTask; });
    private void Tell(Func<Task> action) => _events.Writer.TryWrite(action);

    /// <inheritdoc/>
    public override async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return;
        await _stop.CancelAsync().ConfigureAwait(false);
        await _ezsp.DisposeAsync().ConfigureAwait(false);
        FailPending("The stick was closed.");
        await _telling.ConfigureAwait(false);
        _broadcasts.Dispose();
        _stop.Dispose();
    }
}
