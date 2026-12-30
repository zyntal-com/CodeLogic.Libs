using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;
using CL.DeviceProtocols.Protocols.Zigbee.Zdo;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.Zigbee.Devices;

/// <summary>A device and its place in a Zigbee network.</summary>
public sealed class ZigbeeLink : DeviceLink
{
    // Goes up when more is set up than before, so that devices from an earlier version get it, too.
    private const int SetupVersion = 1;

    internal ZigbeeLink(Network network, ZigbeeDriver driver, ZigbeeNode node, DeviceEntry? entry, Device device)
    {
        (Network, Driver, Node, Entry) = (network, driver, node, entry);
        Part = device.Protocols.OfType<ZigbeePart>().FirstOrDefault() ?? new ZigbeePart();
        Attach(device);
        ((DeviceSection)Part).Attach(device); // the standard one is not known to the device
        Part.Attach(this);
        node.OwnClusters = driver.ManufacturersOf(node).SelectMany(m => m.Clusters).Concat(Part.Clusters).GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.Aggregate(ZclClusters.Get(g.Key), (all, more) => all.With(more)));
    }

    /// <summary>The driver.</summary>
    public ZigbeeDriver Driver { get; }

    /// <summary>The device as the driver knows it.</summary>
    public ZigbeeNode Node { get; }

    /// <summary>What the product needs in Zigbee; one that does nothing for most.</summary>
    public ZigbeePart Part { get; }

    /// <summary>The entry of the catalogue it was created from, or null for an <see cref="UnknownDevice"/>.</summary>
    public DeviceEntry? Entry { get; }

    /// <inheritdoc/>
    public override Network Network { get; }

    /// <inheritdoc/>
    public override string Address => Node.Address.ToString();

    /// <inheritdoc/>
    /// <remarks>Only the few devices that have one with a usual number; the text of the others is in <see cref="ZigbeeProduct.SoftwareBuild"/>.</remarks>
    public override Version? Firmware => Version.TryParse(Node.Product.SoftwareBuild, out var v) ? v : Node.Product.ApplicationVersion is { } a ? new Version(a, Node.Product.StackVersion ?? 0) : null;

    /// <inheritdoc/>
    public override bool IsReady => Node.IsReady;

    /// <inheritdoc/>
    public override DeviceReading Reading => Node.Reading ?? base.Reading;

    /// <inheritdoc/>
    public override PowerSource? Power => Node.Product.PowerSource switch
    {
        1 or 2 or 4 or 5 or 6 => PowerSource.Mains,
        3 => PowerSource.Battery,
        _ => Node.Kind == NodeKind.Router ? PowerSource.Mains : Node.IsSleeping ? PowerSource.Battery : null,
    };

    /// <inheritdoc/>
    public override bool IsOnline => Node.IsOnline;

    /// <inheritdoc/>
    public override bool IsSleeping => Node.IsSleeping;

    /// <inheritdoc/>
    public override bool IsAwake => !Node.IsSleeping || Node.AwakeUntil > Driver.Now;

    /// <inheritdoc/>
    public override DateTimeOffset? LastSeen => Node.LastSeen;

    /// <inheritdoc/>
    public override IEnumerable<IDeviceCapability> Capabilities => ZigbeeCapabilities.Of(this);

    /// <inheritdoc/>
    public override IEnumerable<DeviceFunction> Functions
    {
        get
        {
            // So that a person finds out which one of several lamps it is.
            if (Node.EndpointWith(ZigbeeStandard.Identify) is { } e && !Node.IsSleeping)
                yield return new DeviceFunction("identify", "Show which one it is", async ct =>
                {
                    var r = await Driver.CommandAsync(Node, e.Id, ZigbeeStandard.Identify, ZclClusters.GenIdentify.Command("identify"), new Dictionary<string, object?> { ["identifytime"] = 5 }, null, ct).ConfigureAwait(false);
                    return r.IsFailure ? r.Error! : Result.Success();
                }, "It blinks or makes a sound for a few seconds.");
            if (Node.EndpointWith(ZigbeeStandard.Identify) is { } lamp && Capabilities.OfType<IDimmer>().Any() && !Node.IsSleeping)
                yield return new DeviceFunction("effect", "Play an effect", async (a, ct) =>
                {
                    var r = await Driver.CommandAsync(Node, lamp.Id, ZigbeeStandard.Identify, ZclClusters.GenIdentify.Command("triggerEffect"), new Dictionary<string, object?> { ["effectid"] = a.Whole("effect"), ["effectvariant"] = 0 }, null, ct).ConfigureAwait(false);
                    return r.IsFailure ? r.Error! : new DeviceFunctionResult("It plays the effect.");
                }, new FunctionArgument("effect", ArgumentKind.Number, "Effect") { Options = new Dictionary<long, string> { [0] = "Blink once", [1] = "Breathe", [2] = "Okay", [11] = "Change of channel", [254] = "Finish the effect", [255] = "Stop the effect" } });
        }
    }

    /// <inheritdoc/>
    public override DeviceInfo DescribeUnknown() => new()
    {
        Name = Node.Product.Model ?? $"Device {Node.Address}",
        Vendor = Node.Product.Manufacturer is { } m ? new Vendor(m) : null,
        Description = Node.Product.Model is null ? null : "It is not in the catalogue. What it says about itself is used.",
    };

    /// <inheritdoc/>
    public override async Task<Result> WaitUntilAwakeAsync(CancellationToken cancellationToken)
    {
        if (IsAwake) return Result.Success();
        try { await Node.NextHeard.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Cancelled."); }
        return Result.Success();
    }

    /// <inheritdoc/>
    public override async Task<Result> PingAsync(CancellationToken cancellationToken)
    {
        var endpoint = Node.EndpointWith(0x0000)?.Id ?? Node.Endpoints.FirstOrDefault()?.Id ?? 1;
        var r = await Driver.ReadAsync(Node, endpoint, 0x0000, [0x0000], ZigbeeSendOptions.Now, cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    // ── Settings ────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public override bool Has(SettingAddress address) => address is ZigbeeAddress a && a.KeyOf(Node) is not null;

    /// <inheritdoc/>
    public override object? Read(SettingAddress address) => (address as ZigbeeAddress)?.ValueOf(Node) is not { } value ? null : value is bool b ? b ? 1 : 0 : value is long n && n is >= int.MinValue and <= int.MaxValue ? (int)n : value;

    /// <inheritdoc/>
    public override Task<Result> WriteAsync(DeviceSetting setting, SettingAddress address, object value, CancellationToken cancellationToken) => ((ZigbeeAddress)address).WriteAsync(Driver, Node, value, cancellationToken);

    /// <inheritdoc/>
    public override Task<Result> RefreshAsync(SettingAddress address, CancellationToken cancellationToken) => ((ZigbeeAddress)address).RefreshAsync(Driver, Node, cancellationToken);

    /// <inheritdoc/>
    public override IEnumerable<DeviceSetting> Discover(IReadOnlyList<DeviceSetting> known)
    {
        ArgumentNullException.ThrowIfNull(known);
        var taken = known.SelectMany(s => s.Addresses).OfType<ZigbeeAttribute>().Select(a => (a.Cluster, a.Id)).ToHashSet();
        var names = known.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ZigbeeStandard.SettingsOf(Node).Where(s => s.Addresses[0] is ZigbeeAttribute a && !taken.Contains((a.Cluster, a.Id)) && !names.Contains(s.Name));
    }

    // ── Setting it up ───────────────────────────────────────────────────────

    private string SetupKey => $"{Entry?.Id ?? "unknown"}:{SetupVersion}";

    /// <summary>Whether it was set up with this class.</summary>
    internal bool IsConfigured => Node.ConfiguredFor == SetupKey;

    /// <summary>Tells the device what to report and to whom, and reads how it is.</summary>
    internal async Task<Result> ConfigureAsync(CancellationToken ct)
    {
        Error? notThere = null;
        // One refusal does not matter: not every device has everything of a cluster. One that is gone does.
        bool Go(Error? e)
        {
            if (e is not null && e.Code is DeviceProtocolsErrors.Unreachable or DeviceProtocolsErrors.Timeout or DeviceProtocolsErrors.NotConnected or DeviceProtocolsErrors.Cancelled) notThere = e;
            else if (e is not null) Driver.Log.Debug($"Zigbee: {Node}: {e.Message} {e.Details}");
            return notThere is null;
        }

        foreach (var m in Driver.ManufacturersOf(Node).ToList()) if (!Go((await m.ConfigureAsync(Driver, Node, ct).ConfigureAwait(false)).Error)) return notThere!;

        var quirks = Part.Quirks;
        foreach (var e in Node.Endpoints.Where(e => !quirks.IgnoredEndpoints.Contains(e.Id)).ToList())
        {
            foreach (var cluster in e.Outputs.Where(c => ZigbeeStandard.Controls.Contains(c) && !e.Inputs.Contains(c)))
                if (!Go((await Driver.BindAsync(Node, e.Id, cluster, ct).ConfigureAwait(false)).Error)) return notThere!;
            foreach (var cluster in e.Inputs.Where(c => !quirks.IgnoredClusters.Contains(c)))
            {
                if (!ZigbeeStandard.Clusters.TryGetValue(cluster, out var standard)) continue;
                var own = Part.Reports.Where(r => r.Source.Cluster == cluster).Select(r => r.Source.Id).ToHashSet();
                var reports = standard.Reports.Where(r => !own.Contains(r.Id)).ToList();
                if (reports.Count > 0 && !await ReportAsync(e.Id, cluster, reports, null).ConfigureAwait(false)) return notThere!;
                List<ushort> reads = [.. standard.Reports.Select(r => r.Id), .. standard.Reads];
                if (reads.Count > 0 && !Go((await Driver.ReadAsync(Node, e.Id, cluster, reads, ZigbeeSendOptions.Now, ct).ConfigureAwait(false)).Error)) return notThere!;
            }
        }

        foreach (var group in Part.Reports.Select(r => (Report: r, Key: r.Source.KeyOf(Node))).Where(r => r.Key is not null).GroupBy(r => (r.Key!.Value.Endpoint, r.Report.Source.Cluster, r.Report.Source.Manufacturer)).ToList())
            if (!await ReportAsync(group.Key.Endpoint, group.Key.Cluster, [.. group.Select(r => new ReportingRecord(r.Report.Source.Id, r.Report.Source.Type, r.Report.MinSeconds, r.Report.MaxSeconds, r.Report.Change))], group.Key.Manufacturer).ConfigureAwait(false)) return notThere!;

        foreach (var s in Part.Parts<ZigbeeSetup>().Where(s => s.Source.KeyOf(Node) is not null).ToList())
            if (!Go((await Driver.WriteAsync(Node, s.Source.KeyOf(Node)!.Value.Endpoint, s.Source.Cluster, [new(s.Source.Id, s.Source.Type, s.Value)], new ZigbeeSendOptions { OnlyNow = true, Manufacturer = s.Source.Manufacturer }, ct).ConfigureAwait(false)).Error)) return notThere!;

        // What only this product has: its settings, and what it measures.
        var addresses = Device.Settings.Known.Where(s => !s.IsWriteOnly).Select(s => s.Address).Concat(Part.Parts<ZigbeeReading>().Select(r => r.Source)).Concat(Part.Parts<ZigbeeDetection>().Select(d => d.Source)).OfType<ZigbeeAttribute>()
            .Where(a => a.KeyOf(Node) is not null).GroupBy(a => (a.KeyOf(Node)!.Value.Endpoint, a.Cluster, a.Manufacturer)).ToList();
        foreach (var group in addresses)
            if (!Go((await Driver.ReadAsync(Node, group.Key.Endpoint, group.Key.Cluster, [.. group.Select(a => a.Id).Distinct()], new ZigbeeSendOptions { OnlyNow = true, Manufacturer = group.Key.Manufacturer }, ct).ConfigureAwait(false)).Error)) return notThere!;
        foreach (var m in Driver.ManufacturersOf(Node).ToList()) if (!Go((await m.RefreshAsync(Driver, Node, ct).ConfigureAwait(false)).Error)) return notThere!;

        try { await Part.ConfigureAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException) { return Error.Internal(DeviceProtocolsErrors.DeviceFailed, $"{Device.Info.FullName}: {ex.Message}"); }
        Node.ConfiguredFor = SetupKey;
        return Result.Success();

        async Task<bool> ReportAsync(byte endpoint, ushort cluster, IReadOnlyList<ReportingRecord> reports, ushort? manufacturer) =>
            Go((await Driver.BindAsync(Node, endpoint, cluster, ct).ConfigureAwait(false)).Error)
            && Go((await Driver.ConfigureReportingAsync(Node, endpoint, cluster, reports, new ZigbeeSendOptions { OnlyNow = true, Manufacturer = manufacturer }, ct).ConfigureAwait(false)).Error);
    }

    /// <summary>Reads again how it is: what changes, but not its settings.</summary>
    internal async Task<Result> RefreshStatesAsync(CancellationToken ct)
    {
        foreach (var e in Node.Endpoints.Where(e => !Part.Quirks.IgnoredEndpoints.Contains(e.Id)).ToList())
            foreach (var cluster in e.Inputs.Where(c => !Part.Quirks.IgnoredClusters.Contains(c)))
            {
                if (!ZigbeeStandard.Clusters.TryGetValue(cluster, out var standard) || standard.Reports.Count == 0) continue;
                var read = await Driver.ReadAsync(Node, e.Id, cluster, [.. standard.Reports.Select(r => r.Id)], null, ct).ConfigureAwait(false);
                if (read.IsFailure && read.Error!.Code != DeviceProtocolsErrors.NotSupported) return read.Error!;
            }
        foreach (var group in Part.Parts<ZigbeeReading>().Select(r => r.Source).Concat(Part.Parts<ZigbeeDetection>().Select(d => d.Source)).OfType<ZigbeeAttribute>().Where(a => a.KeyOf(Node) is not null)
            .GroupBy(a => (a.KeyOf(Node)!.Value.Endpoint, a.Cluster, a.Manufacturer)).ToList())
        {
            var read = await Driver.ReadAsync(Node, group.Key.Endpoint, group.Key.Cluster, [.. group.Select(a => a.Id).Distinct()], new ZigbeeSendOptions { Manufacturer = group.Key.Manufacturer }, ct).ConfigureAwait(false);
            if (read.IsFailure && read.Error!.Code != DeviceProtocolsErrors.NotSupported) return read.Error!;
        }
        foreach (var m in Driver.ManufacturersOf(Node).ToList()) if (await m.RefreshAsync(Driver, Node, ct).ConfigureAwait(false) is { IsFailure: true } r) return r;
        return Result.Success();
    }
}
