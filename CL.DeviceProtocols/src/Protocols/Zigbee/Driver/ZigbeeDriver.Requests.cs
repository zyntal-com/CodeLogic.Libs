using System.Collections.Concurrent;
using CL.DeviceProtocols.Protocols.Zigbee.Adapters;
using CL.DeviceProtocols.Protocols.Zigbee.Core;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;
using CL.DeviceProtocols.Protocols.Zigbee.Zdo;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Driver;

// Asking and telling devices something, and waiting for what they say.
public sealed partial class ZigbeeDriver
{
    // Fewer in one frame than there could be: some devices answer to a long list with nothing.
    private const int AttributesPerRead = 6;

    // ── Attributes ──────────────────────────────────────────────────────────

    /// <summary>Reads attributes. What came back is stored, too. An attribute that the device does not have is in the result with its status.</summary>
    /// <param name="node">The device.</param>
    /// <param name="endpoint">Its endpoint.</param>
    /// <param name="cluster">The cluster.</param>
    /// <param name="attributes">The attributes.</param>
    /// <param name="options">How to send it, or null.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public async Task<Result<IReadOnlyList<AttributeRecord>>> ReadAsync(ZigbeeNode node, byte endpoint, ushort cluster, IReadOnlyList<ushort> attributes, ZigbeeSendOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(attributes);
        List<AttributeRecord> all = [];
        foreach (var part in attributes.Chunk(AttributesPerRead))
        {
            var answer = await GeneralAsync(node, endpoint, cluster, ZclGeneral.ReadAttributes, ZclPayloads.Read(part), ZclGeneral.ReadAttributesResponse, options, cancellationToken).ConfigureAwait(false);
            if (answer.IsFailure) return answer.Error!;
            // It was stored where it came in, like a report.
            all.AddRange(ZclPayloads.ReadAttributes(answer.Value!.Payload, ZclGeneral.ReadAttributesResponse, node.Cluster(cluster), answer.Value.Header.Manufacturer, out _, OwnForms(node, cluster)));
        }
        return all;
    }

    /// <summary>Writes attributes. The new values are stored when the device took them.</summary>
    /// <param name="node">The device.</param>
    /// <param name="endpoint">Its endpoint.</param>
    /// <param name="cluster">The cluster.</param>
    /// <param name="attributes">The attributes with their types and values.</param>
    /// <param name="options">How to send it, or null.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public async Task<Result> WriteAsync(ZigbeeNode node, byte endpoint, ushort cluster, IReadOnlyList<AttributeRecord> attributes, ZigbeeSendOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(attributes);
        byte[] payload;
        try { payload = ZclPayloads.Write(attributes); }
        catch (ArgumentException ex) { return Error.Validation(DeviceProtocolsErrors.Invalid, ex.Message); }
        var answer = await GeneralAsync(node, endpoint, cluster, ZclGeneral.WriteAttributes, payload, ZclGeneral.WriteAttributesResponse, options, cancellationToken, attributes.Select(a => a.Id)).ConfigureAwait(false);
        if (answer.IsFailure) return answer.Error!;
        if (answer.Value is { } a && Failed(a, false, cluster, node) is { } refused) return refused;
        Store(node, attributes.Select(r => (ValueKey.Of(endpoint, cluster, r.Id, options?.Manufacturer), r.Value)), false);
        return Result.Success();
    }

    /// <summary>Tells a device when to report attributes by itself.</summary>
    /// <param name="node">The device.</param>
    /// <param name="endpoint">Its endpoint.</param>
    /// <param name="cluster">The cluster.</param>
    /// <param name="records">The attributes, and when.</param>
    /// <param name="options">How to send it, or null.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public async Task<Result> ConfigureReportingAsync(ZigbeeNode node, byte endpoint, ushort cluster, IReadOnlyList<ReportingRecord> records, ZigbeeSendOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(records);
        var answer = await GeneralAsync(node, endpoint, cluster, ZclGeneral.ConfigureReporting, ZclPayloads.ConfigureReporting(records), ZclGeneral.ConfigureReportingResponse, options, cancellationToken, records.Select(r => r.Id)).ConfigureAwait(false);
        return answer.IsFailure ? answer.Error! : answer.Value is { } a && Failed(a, true, cluster, node) is { } refused ? refused : Result.Success();
    }

    private static Error? Failed(ZclFrame answer, bool hasDirection, ushort cluster, ZigbeeNode node)
    {
        try
        {
            if (ZclPayloads.ReadStatuses(answer.Payload, hasDirection) is not [var (id, status), ..]) return null;
            return StatusError(status, id == 0xFFFF ? null : node.Cluster(cluster).Attribute(id, answer.Header.Manufacturer)?.Name ?? $"0x{id:X4}", node.Cluster(cluster).Name);
        }
        catch (ZigbeeFormatException ex) { return Error.Validation(ZigbeeErrors.FrameInvalid, $"The answer cannot be read: {ex.Message}"); }
    }

    private static Error StatusError(ZclStatus status, string? what, string cluster)
    {
        var about = what is null ? cluster : $"{cluster}.{what}";
        return status is ZclStatus.UnsupportedAttribute or ZclStatus.UnsupportedCommand or ZclStatus.UnsupportedGeneralCommand or ZclStatus.UnsupportedManufacturerCommand
                or ZclStatus.UnsupportedManufacturerGeneralCommand or ZclStatus.UnsupportedCluster or ZclStatus.UnreportableAttribute
            ? Error.Validation(DeviceProtocolsErrors.NotSupported, $"The device cannot do this ({status}).", about)
            : Error.Conflict(ZigbeeErrors.StatusNotOk, $"The device did not take it ({status}).", about);
    }

    private Task<Result<ZclFrame?>> GeneralAsync(ZigbeeNode node, byte endpoint, ushort cluster, ZclGeneral command, byte[] payload, ZclGeneral answer, ZigbeeSendOptions? options, CancellationToken ct, IEnumerable<ushort>? ids = null) =>
        // Of two that say something about the same attributes, only the last one matters to a device that was asleep meanwhile.
        RequestAsync(node, endpoint, cluster, true, (byte)command, payload, (byte)answer, options, ids is null ? $"{command}:{endpoint}:{cluster}:{Convert.ToHexString(payload)}" : $"{command}:{endpoint}:{cluster}:{string.Join(',', ids)}", ct);

    // ── Commands ────────────────────────────────────────────────────────────

    /// <summary>Sends a command of a cluster.</summary>
    /// <param name="node">The device.</param>
    /// <param name="endpoint">Its endpoint.</param>
    /// <param name="cluster">The cluster.</param>
    /// <param name="command">The command.</param>
    /// <param name="values">What it has with it, by name; null for nothing.</param>
    /// <param name="options">How to send it, or null.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The command that the device answered with, or null when it only said that it did it.</returns>
    public async Task<Result<ZigbeeCommand?>> CommandAsync(ZigbeeNode node, byte endpoint, ushort cluster, ZclCommand command, IReadOnlyDictionary<string, object?>? values = null, ZigbeeSendOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(command);
        byte[] payload;
        try { payload = ZclCodec.WriteCommand(command, values ?? new Dictionary<string, object?>()); }
        catch (ArgumentException ex) { return Error.Validation(DeviceProtocolsErrors.Invalid, ex.Message); }
        // Several commands of a kind that wait for a sleeping device: only the last one counts, except where each has a target of its own.
        var key = options?.Replaces is { } own ? $"own:{endpoint}:{cluster}:{own}" : cluster is 0x0004 or 0x0005 or 0x0101 or >= 0xE000 ? $"cmd:{endpoint}:{cluster}:{command.Id}:{Convert.ToHexString(payload)}" : $"cmd:{endpoint}:{cluster}";
        var answer = await RequestAsync(node, endpoint, cluster, false, command.Id, payload, command.Response, options, key, cancellationToken).ConfigureAwait(false);
        if (answer.IsFailure) return answer.Error!;
        return Result<ZigbeeCommand?>.Success(answer.Value is { Header.IsGeneral: false } frame ? Decode(node, endpoint, cluster, frame) : null);
    }

    private static ZigbeeCommand Decode(ZigbeeNode node, byte endpoint, ushort cluster, ZclFrame frame)
    {
        var command = node.Cluster(cluster).Command(frame.Header.Command, frame.Header.FromServer);
        IReadOnlyDictionary<string, object?> values = new Dictionary<string, object?>();
        if (command is not null)
        {
            try { values = ZclCodec.ReadCommand(command, frame.Payload); }
            catch (ZigbeeFormatException) { command = null; }
        }
        return new ZigbeeCommand(node, endpoint, cluster, frame.Header, command, values, frame.Payload);
    }

    // ── The device object ───────────────────────────────────────────────────

    /// <summary>Asks the device object of a device something, and waits for the answer.</summary>
    /// <param name="node">The device.</param>
    /// <param name="cluster">One of <see cref="ZdoClusters"/>.</param>
    /// <param name="data">What is asked (<see cref="ZdoMessages"/>).</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The answer with its status, which is a good one.</returns>
    public Task<Result<byte[]>> ZdoAsync(ZigbeeNode node, ushort cluster, byte[] data, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        return InTurnAsync(node, ct => ZdoAsync(node.NetworkAddress, node.Address, cluster, data, ct), cancellationToken);
    }

    internal async Task<Result<byte[]>> ZdoAsync(ushort to, IeeeAddress device, ushort cluster, byte[] data, CancellationToken cancellationToken)
    {
        var answer = (ushort)(cluster | ZdoClusters.Response);
        using var waiter = Wait(w => w.Zdo is { } z && z.ClusterId == answer && (z.Node == to || to >= ZigbeeIds.FirstBroadcast));
        await _radio.WaitAsync(cancellationToken).ConfigureAwait(false);
        Result sent;
        try { sent = await _adapter.SendZdoAsync(new ZdoMessage(to, cluster, data) { Address = device }, cancellationToken).ConfigureAwait(false); }
        finally { _radio.Release(); }
        if (sent.IsFailure) return sent.Error!;
        var got = await waiter.TakeAsync(_options.ResponseTimeout, _options.Time, cancellationToken).ConfigureAwait(false);
        if (got.IsFailure) return got.Error!;
        var payload = got.Value!.Zdo!.Data;
        return ZdoMessages.StatusOf(payload) is not 0 and var status ? Error.Conflict(ZigbeeErrors.StatusNotOk, $"The device did not do it ({ZdoMessages.Describe(status)}).") : payload;
    }

    /// <summary>Makes a device send the reports of a cluster to the stick.</summary>
    public async Task<Result> BindAsync(ZigbeeNode node, byte endpoint, ushort cluster, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        var bound = await ZdoAsync(node, ZdoClusters.Bind, ZdoMessages.Bind(node.Address, endpoint, cluster, Info.Address, ZigbeeIds.HomeAutomationEndpoint), cancellationToken).ConfigureAwait(false);
        return bound.IsFailure ? bound.Error! : Result.Success();
    }

    // ── Sending ─────────────────────────────────────────────────────────────

    private byte NextSequence() => (byte)Interlocked.Increment(ref _sequence);

    private Task<Result<ZclFrame?>> RequestAsync(ZigbeeNode node, byte endpoint, ushort cluster, bool isGeneral, byte command, byte[] payload, byte? answer, ZigbeeSendOptions? options, string key, CancellationToken ct)
    {
        options ??= ZigbeeSendOptions.Default;
        return DeliverAsync(node, options.OnlyNow || options.Sequence is not null ? null : key, SendAsync, ct);

        async Task<Result<ZclFrame?>> SendAsync(CancellationToken stop)
        {
            var sequence = options.Sequence ?? NextSequence();
            var header = new ZclHeader(isGeneral, command, sequence) { FromServer = options.FromServer, NoDefaultResponse = options.NoAnswer || answer is not null, Manufacturer = options.Manufacturer };
            if (options.NoAnswer)
            {
                var only = await SendFrameAsync(node, endpoint, cluster, new ZclFrame(header, payload), options.ProfileId, stop).ConfigureAwait(false);
                return only.IsFailure ? only.Error! : Result<ZclFrame?>.Success(null);
            }
            using var waiter = Wait(m => m.Frame is { } f && ReferenceEquals(m.Node, node) && m.Cluster == cluster && m.Endpoint == endpoint && f.Header.Sequence == sequence
                && (IsDefaultFor(f) || (f.Header.IsGeneral == isGeneral && f.Header.Command == answer)));
            var sent = await SendFrameAsync(node, endpoint, cluster, new ZclFrame(header, payload), options.ProfileId, stop).ConfigureAwait(false);
            if (sent.IsFailure) return sent.Error!;
            var got = await waiter.TakeAsync(options.Timeout ?? _options.ResponseTimeout, _options.Time, stop).ConfigureAwait(false);
            if (got.IsFailure) return got.Error!;
            var frame = got.Value!.Frame!;
            if (!IsDefaultFor(frame)) return frame;
            var status = (ZclStatus)frame.Payload[1];
            return status != ZclStatus.Success ? StatusError(status, isGeneral ? ((ZclGeneral)command).ToString() : node.Cluster(cluster).Command(command, options.FromServer)?.Name, node.Cluster(cluster).Name)
                : Result<ZclFrame?>.Success(null);
        }

        bool IsDefaultFor(ZclFrame f) => f.Header is { IsGeneral: true, Command: (byte)ZclGeneral.DefaultResponse } && f.Payload.Length >= 2 && f.Payload[0] == command;
    }

    // One message, without waiting for its turn at the device: answers go out this way, too.
    private async Task<Result> SendFrameAsync(ZigbeeNode node, byte endpoint, ushort cluster, ZclFrame frame, ushort? profile, CancellationToken ct)
    {
        await _radio.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _adapter.SendAsync(new ApsRequest(Delivery.Device, node.NetworkAddress, cluster, frame.ToArray())
            {
                Address = node.Address, DestinationEndpoint = endpoint, ProfileId = profile ?? ProfileOf(node, endpoint), SourceEndpoint = endpoint == ZigbeeIds.GreenPowerEndpoint ? ZigbeeIds.GreenPowerEndpoint : ZigbeeIds.HomeAutomationEndpoint,
            }, ct).ConfigureAwait(false);
        }
        finally { _radio.Release(); }
    }

    // Light Link devices answer in the profile of Home Automation; only what is no public profile matters.
    private static ushort ProfileOf(ZigbeeNode node, byte endpoint) =>
        node.Endpoint(endpoint)?.ProfileId is ZigbeeIds.GreenPowerProfile ? ZigbeeIds.GreenPowerProfile : ZigbeeIds.HomeAutomationProfile;

    /// <summary>Sends a command to a group: every device in it does it at once. Nobody answers.</summary>
    /// <param name="group">The number of the group.</param>
    /// <param name="cluster">The cluster.</param>
    /// <param name="command">The command.</param>
    /// <param name="values">What it has with it, by name; null for nothing.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public async Task<Result> CommandGroupAsync(ushort group, ZclCluster cluster, ZclCommand command, IReadOnlyDictionary<string, object?>? values = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cluster);
        ArgumentNullException.ThrowIfNull(command);
        byte[] payload;
        try { payload = ZclCodec.WriteCommand(command, values ?? new Dictionary<string, object?>()); }
        catch (ArgumentException ex) { return Error.Validation(DeviceProtocolsErrors.Invalid, ex.Message); }
        await _radio.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var frame = new ZclFrame(new ZclHeader(false, command.Id, NextSequence()) { NoDefaultResponse = true, Manufacturer = cluster.Manufacturer }, payload);
            return await _adapter.SendAsync(new ApsRequest(Delivery.Group, group, cluster.Id, frame.ToArray()), cancellationToken).ConfigureAwait(false);
        }
        finally { _radio.Release(); }
    }

    // ── Devices that sleep ──────────────────────────────────────────────────

    private static bool IsNotThere(Error error) => error.Code is DeviceProtocolsErrors.Unreachable or DeviceProtocolsErrors.Timeout;

    // A device takes one after the other: many have room for one message only.
    private async Task<Result<T>> InTurnAsync<T>(ZigbeeNode node, Func<CancellationToken, Task<Result<T>>> send, CancellationToken cancellationToken)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        var turn = _turns.GetOrAdd(node.Address, _ => new SemaphoreSlim(1));
        try
        {
            await turn.WaitAsync(both.Token).ConfigureAwait(false);
            try
            {
                var result = await send(both.Token).ConfigureAwait(false);
                // Once can be chance. One that sleeps is not expected to hear everything.
                if (result.IsFailure && result.Error!.Code == DeviceProtocolsErrors.Unreachable && !node.IsSleeping && ++node.Failures >= 2) SetOnline(node, false);
                return result;
            }
            finally { turn.Release(); }
        }
        catch (OperationCanceledException) { return Error.Unavailable(_stop.IsCancellationRequested ? DeviceProtocolsErrors.NotConnected : DeviceProtocolsErrors.Cancelled, _stop.IsCancellationRequested ? "The network is not connected." : "Cancelled."); }
    }

    private sealed class Waiting<T>
    {
        public TaskCompletionSource<Task<Result<T>>> Replaced { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<Result<T>> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly ConcurrentDictionary<(IeeeAddress, string), object> _waiting = new();

    // Tried at once: many battery devices ask their parent for messages every few seconds. What does not get there waits until something is heard of the device.
    private async Task<Result<T>> DeliverAsync<T>(ZigbeeNode node, string? key, Func<CancellationToken, Task<Result<T>>> send, CancellationToken cancellationToken)
    {
        var first = await InTurnAsync(node, send, cancellationToken).ConfigureAwait(false);
        if (first.IsSuccess || key is null || !node.IsSleeping || !IsNotThere(first.Error!)) return first;

        var mine = new Waiting<T>();
        _waiting.AddOrUpdate((node.Address, key), mine, (_, old) =>
        {
            (old as Waiting<T>)?.Replaced.TrySetResult(mine.Done.Task);
            return mine;
        });
        _log.Debug($"Zigbee: {node} sleeps; it gets this when it wakes up ({first.Error!.Message})");
        var last = first;
        try
        {
            using var time = new CancellationTokenSource(_options.SleepTimeout, _options.Time);
            using var any = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token, time.Token, node.Gone.Token);
            while (true)
            {
                var heard = node.NextHeard;
                try
                {
                    // A newer one took its place: what becomes of that is the answer here, too.
                    if (await Task.WhenAny(heard, mine.Replaced.Task).WaitAsync(any.Token).ConfigureAwait(false) == mine.Replaced.Task)
                        return await (await mine.Replaced.Task.ConfigureAwait(false)).WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return last = node.Gone.IsCancellationRequested ? Error.NotFound(DeviceProtocolsErrors.DeviceNotFound, "The device left the network.")
                        : time.IsCancellationRequested ? Error.Timeout(DeviceProtocolsErrors.Timeout, "The device did not wake up in time.") : Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Cancelled.");
                }
                last = await InTurnAsync(node, send, cancellationToken).ConfigureAwait(false);
                if (last.IsSuccess || !IsNotThere(last.Error!)) return last;
            }
        }
        finally
        {
            _waiting.TryRemove(new((node.Address, key), mine));
            mine.Done.TrySetResult(last);
        }
    }

    // ── Waiting for answers ─────────────────────────────────────────────────

    private sealed record Incoming(ZigbeeNode? Node, byte Endpoint, ushort Cluster, ZclFrame? Frame, ZdoMessage? Zdo);

    private sealed class Waiter(ZigbeeDriver driver, Func<Incoming, bool> wanted) : IDisposable
    {
        private readonly TaskCompletionSource<Result<Incoming>> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Offer(Incoming m) => wanted(m) && _done.TrySetResult(m);
        public void End(Error error) => _done.TrySetResult(error);

        public async Task<Result<Incoming>> TakeAsync(TimeSpan timeout, TimeProvider time, CancellationToken ct)
        {
            try { return await _done.Task.WaitAsync(timeout, time, ct).ConfigureAwait(false); }
            catch (TimeoutException) { return Error.Timeout(DeviceProtocolsErrors.Timeout, "The device did not answer in time."); }
        }

        public void Dispose() { lock (driver._waiters) driver._waiters.Remove(this); }
    }

    // Set up before anything is sent: the answer can be faster than the next line.
    private Waiter Wait(Func<Incoming, bool> wanted)
    {
        var waiter = new Waiter(this, wanted);
        lock (_waiters) _waiters.Add(waiter);
        if (_stop.IsCancellationRequested) waiter.End(Error.Unavailable(DeviceProtocolsErrors.NotConnected, "The network is not connected."));
        return waiter;
    }

    private bool Offer(Incoming message)
    {
        lock (_waiters) return _waiters.Any(w => w.Offer(message));
    }

    private void EndAll(Error error)
    {
        lock (_waiters) foreach (var w in _waiters) w.End(error);
    }
}
