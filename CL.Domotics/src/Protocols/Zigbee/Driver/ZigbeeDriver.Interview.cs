using System.Text.RegularExpressions;
using CL.Domotics.Protocols.Zigbee.Core;
using CL.Domotics.Protocols.Zigbee.Zcl;
using CL.Domotics.Protocols.Zigbee.Zdo;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.Zigbee.Driver;

// Reading a device: who made it, which endpoints and clusters it has, and setting it up.
// Ported from zigbee-herdsman "interviewInternal" and "interviewQuirks" in controller/model/device.ts.
public sealed partial class ZigbeeDriver
{
    private const ushort TuyaMaker = 4619, TuyaMakerOther = 4098;

    // The two that say which product it is go first: some devices sleep again soon.
    private static readonly ushort[] BasicAttributes = [0x0005, 0x0004, 0x0007, 0x0000, 0x0001, 0x0002, 0x0003, 0x0006, 0x4000];

    /// <summary>Sets a device up after its product is known: bindings, reports, and what it is right now. It may be called more than once.</summary>
    public Func<ZigbeeNode, CancellationToken, Task<Result>>? Configure { get; set; }

    private void Tell(ZigbeeNode node, DeviceReading reading)
    {
        node.Reading = reading;
        Raise("telling how far reading is", () => ReadingChanged?.Invoke(node));
    }

    private Task PauseAsync(double seconds, CancellationToken ct) => Task.Delay(TimeSpan.FromSeconds(seconds * _options.PauseFactor), _options.Time, ct);

    /// <summary>Reads a device. One that sleeps and does not hear it is read when it wakes up.</summary>
    /// <param name="node">The device.</param>
    /// <param name="cancellationToken">Stops reading.</param>
    public async Task InterviewAsync(ZigbeeNode node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        lock (node)
        {
            if (node.Reading is { State: ReadingState.Reading or ReadingState.WaitingToWake }) return;
            node.Reading = new(ReadingState.Reading);
        }
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token, node.Gone.Token);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var heard = node.NextHeard;
                var problem = await ReadAllAsync(node, both.Token).ConfigureAwait(false);
                if (problem is null) return;
                _log.Debug($"Zigbee: reading {node} stopped: {problem}");
                // One that never said what it is may sleep, too.
                if (attempt >= 20 || node.Kind is not (NodeKind.EndDevice or NodeKind.Unknown) || node.ListensAlways == true)
                {
                    Tell(node, new(ReadingState.Failed, 0, null, problem));
                    return;
                }
                Tell(node, new(ReadingState.WaitingToWake));
                await heard.WaitAsync(both.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { node.Reading = node.IsReady ? new(ReadingState.Read, 1) : new(ReadingState.NotRead); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error($"Zigbee: reading {node} failed", ex);
            Tell(node, new(ReadingState.Failed, 0, null, ex.Message));
        }
    }

    // Null when it is done, else why not.
    private async Task<string?> ReadAllAsync(ZigbeeNode node, CancellationToken ct)
    {
        void Step(double progress, string text) => Tell(node, new(ReadingState.Reading, progress, text));

        Step(0, "What kind of device it is");
        Result<byte[]> answer = Error.Unavailable(DomoticsErrors.Unreachable, "It does not answer.");
        // The first question often gets lost while a device is still joining.
        for (var i = 0; i < 6 && answer.IsFailure; i++) answer = await ZdoAsync(node, ZdoClusters.NodeDescriptor, ZdoMessages.About(node.NetworkAddress), ct).ConfigureAwait(false);
        if (answer.IsFailure)
        {
            // Some never say it, and are known well enough all the same.
            if (!IsKnownQuirk(node)) return $"It does not say what kind of device it is: {answer.Error!.Message}";
        }
        else
        {
            var descriptor = ZdoMessages.ReadNodeDescriptor(answer.Value!);
            (node.Kind, node.ManufacturerCode, node.ListensAlways) = (descriptor.Kind, descriptor.Manufacturer, descriptor.ListensAlways);
        }

        // Tuya: end devices leave again when they are asked too early, and others sleep so soon that the name must come first.
        if (node.ManufacturerCode == TuyaMaker && node.Kind == NodeKind.EndDevice && !node.IsReady) await PauseAsync(10, ct).ConfigureAwait(false);
        else if (node.ManufacturerCode is 0 or TuyaMakerOther && node.Product.Model is null) await ReadAsync(node, 1, Basic, [0x0005, 0x0004], ZigbeeSendOptions.Now, ct).ConfigureAwait(false);

        Step(0.15, "Its endpoints");
        answer = await ZdoAsync(node, ZdoClusters.ActiveEndpoints, ZdoMessages.About(node.NetworkAddress), ct).ConfigureAwait(false);
        if (answer.IsFailure) answer = await ZdoAsync(node, ZdoClusters.ActiveEndpoints, ZdoMessages.About(node.NetworkAddress), ct).ConfigureAwait(false);
        if (answer.IsFailure)
        {
            if (!IsKnownQuirk(node)) return $"It does not tell its endpoints: {answer.Error!.Message}";
            if (node.Endpoints.Count == 0) node.Endpoints = [new ZigbeeEndpoint(1)];
        }
        else
        {
            // Some name 0, which is the device object and no endpoint.
            var ids = ZdoMessages.ReadActiveEndpoints(answer.Value!).Where(e => e != 0).Distinct().Order().ToList();
            var endpoints = new List<ZigbeeEndpoint>();
            foreach (var (id, i) in ids.Select((id, i) => (id, i)))
            {
                Step(0.2 + 0.2 * i / ids.Count, "What it can do");
                var simple = await ZdoAsync(node, ZdoClusters.SimpleDescriptor, ZdoMessages.SimpleDescriptor(node.NetworkAddress, id), ct).ConfigureAwait(false);
                if (simple.IsFailure)
                {
                    if (IsNotThere(simple.Error!) && !IsKnownQuirk(node)) return $"It does not tell what endpoint {id} can do: {simple.Error!.Message}";
                    endpoints.Add(node.Endpoint(id) ?? new ZigbeeEndpoint(id));
                    continue;
                }
                var d = ZdoMessages.ReadSimpleDescriptor(simple.Value!);
                endpoints.Add(new ZigbeeEndpoint(id) { ProfileId = d.ProfileId, DeviceId = d.DeviceId, Inputs = d.InputClusters, Outputs = d.OutputClusters });
            }
            node.Endpoints = endpoints;
        }

        Step(0.4, "Which product it is");
        if (await ReadProductAsync(node, ct).ConfigureAwait(false) is { } unknown && !IsKnownQuirk(node)) return unknown;
        if (node.ReadAgain) node.ConfiguredFor = null;
        Raise("finding the product", () => ProductKnown?.Invoke(node));

        foreach (var e in node.Endpoints.Where(e => e.Inputs.Contains(IasZone)).ToList())
        {
            Step(0.55, "Connecting its sensor");
            if (await EnrollZoneAsync(node, e.Id, ct).ConfigureAwait(false) is { } why && !IsKnownQuirk(node)) return why;
        }
        if (node.EndpointWith(PollControl) is { } poll)
        {
            var bound = await BindAsync(node, poll.Id, PollControl, ct).ConfigureAwait(false);
            if (bound.IsFailure) _log.Debug($"Zigbee: {node} will not ask whether something waits for it: {bound.Error!.Message}");
        }

        Step(0.65, "Setting it up");
        if (Configure is { } configure)
        {
            var done = await configure(node, ct).ConfigureAwait(false);
            // It joined and is known; what could not be set up is done at the next start, or when it is read again.
            if (done.IsFailure) _log.Warning($"Zigbee: {node} was not set up completely: {done.Error!.Message}");
        }
        node.IsReady = true;
        node.ReadAgain = false;
        Tell(node, new(ReadingState.Read, 1));
        _log.Info($"Zigbee: {node} was read: {node.Product.Manufacturer} {node.Product.Model}");
        Raise("telling that a device is ready", () => NodeReady?.Invoke(node));
        return null;
    }

    private async Task<string?> ReadProductAsync(ZigbeeNode node, CancellationToken ct)
    {
        foreach (var e in node.Endpoints.Where(e => e.Inputs.Contains(Basic) || e.Inputs.Count == 0).ToList())
        {
            foreach (var id in BasicAttributes)
            {
                if (!node.ReadAgain && IsKnown(node.Product, id)) continue;
                var read = await ReadAsync(node, e.Id, Basic, [id], ZigbeeSendOptions.Now, ct).ConfigureAwait(false);
                // Without the names nobody knows what it is, and it may have come back with another address meanwhile.
                if (read.IsFailure && IsNotThere(read.Error!) && id is 0x0004 or 0x0005 && !IsKnown(node.Product, id))
                {
                    await PauseAsync(10, ct).ConfigureAwait(false);
                    read = await ReadAsync(node, e.Id, Basic, [id], ZigbeeSendOptions.Now, ct).ConfigureAwait(false);
                    if (read.IsFailure && IsNotThere(read.Error!)) return $"It does not say which product it is: {read.Error!.Message}";
                }
            }
            if (node.Product.Model is not null) break;
        }
        return null;

        static bool IsKnown(ZigbeeProduct p, ushort id) => id switch
        {
            0x0000 => p.ZclVersion is not null, 0x0001 => p.ApplicationVersion is not null, 0x0002 => p.StackVersion is not null, 0x0003 => p.HardwareVersion is not null,
            0x0004 => p.Manufacturer is not null, 0x0005 => p.Model is not null, 0x0006 => p.DateCode is not null, 0x0007 => p.PowerSource is not (null or 0), 0x4000 => p.SoftwareBuild is not null,
            _ => true,
        };
    }

    // A sensor only tells what it sees after it knows whom.
    private async Task<string?> EnrollZoneAsync(ZigbeeNode node, byte endpoint, CancellationToken ct)
    {
        async Task<bool?> IsEnrolledAsync()
        {
            var read = await ReadAsync(node, endpoint, IasZone, [0x0010, 0x0000], ZigbeeSendOptions.Now, ct).ConfigureAwait(false);
            if (read.IsFailure) return null;
            return read.Value!.Any(a => a.Id == 0x0010 && a.Value is IeeeAddress to && to == Info.Address) && read.Value!.Any(a => a.Id == 0 && a.Value is 1L);
        }

        switch (await IsEnrolledAsync().ConfigureAwait(false)) { case true: return null; case null: return "Its sensor does not answer."; }
        var written = await WriteAsync(node, endpoint, IasZone, [new(0x0010, ZclType.IeeeAddress, Info.Address)], ZigbeeSendOptions.Now, ct).ConfigureAwait(false);
        if (written.IsFailure) return $"Its sensor cannot be connected: {written.Error!.Message}";
        await PauseAsync(0.5, ct).ConfigureAwait(false);
        // Some wait for this without asking; the others ask, and get it then.
        await CommandAsync(node, endpoint, IasZone, ZclClusters.SsIasZone.Command("enrollRsp"), new Dictionary<string, object?> { ["enrollrspcode"] = 0, ["zoneid"] = ZoneNumber }, new ZigbeeSendOptions { OnlyNow = true, NoAnswer = true }, ct).ConfigureAwait(false);
        for (var i = 0; i < 20; i++)
        {
            await PauseAsync(0.5, ct).ConfigureAwait(false);
            if (await IsEnrolledAsync().ConfigureAwait(false) == true) return null;
        }
        return "Its sensor was told where to report, but does not confirm it.";
    }

    // Devices that never finish the usual way, and work all the same once their name is known.
    private static bool IsKnownQuirk(ZigbeeNode node)
    {
        var (maker, model) = (node.Product.Manufacturer ?? "", node.Product.Model ?? "");
        if (maker == "HOBEIAN" || (TuyaModel().IsMatch(model) && (TuyaName().IsMatch(maker)))) return Assume(null, 3);
        if (model.StartsWith("lumi.", StringComparison.Ordinal)) return Assume("LUMI", 3);
        if (model == "TERNCY-PP01") return Assume("TERNCY", 3);
        if (model == "Smart Siren") return Assume("AduroSmart Eria", null);
        return QuirkyModel().IsMatch(model) && Assume(null, 3);

        bool Assume(string? name, byte? power)
        {
            if (node.Kind == NodeKind.Unknown) node.Kind = NodeKind.EndDevice;
            node.Product = node.Product with { Manufacturer = node.Product.Manufacturer ?? name, PowerSource = node.Product.PowerSource ?? power };
            return true;
        }
    }

    [GeneratedRegex(@"^TS\d*$")] private static partial Regex TuyaModel();
    [GeneratedRegex("^_TZ.*_.*$|^_TYZB01_.*$")] private static partial Regex TuyaName();
    [GeneratedRegex("^3R.*?Z|^MULTI-MECI--EA01$|^MOT003$|^C-ZB-SEDC$|^C-ZB-SEMO$|^CS-T9C-A0-BG$|^SNZB-01$|^3011$|^ZHOT[12]01")] private static partial Regex QuirkyModel();
}
