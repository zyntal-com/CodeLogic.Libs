using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using System.Globalization;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Devices;

/// <summary>A device and its Z-Wave node.</summary>
public sealed class ZWaveLink : DeviceLink
{
    internal ZWaveLink(ZWaveDriver driver, ZWaveNode node, DeviceEntry? entry, Device device)
    {
        (Driver, Node, Entry) = (driver, node, entry);
        Part = device.Protocols.OfType<ZWavePart>().FirstOrDefault() ?? new ZWavePart();
        Attach(device);
        ((DeviceSection)Part).Attach(device); // the standard one is not known to the device
        Part.Attach(this);
        DescribeParameters();
        Part.ApplyDescriptions();
    }

    /// <summary>The driver.</summary>
    public ZWaveDriver Driver { get; }

    /// <summary>The node.</summary>
    public ZWaveNode Node { get; }

    /// <summary>What the product needs in Z-Wave; one that does nothing for most.</summary>
    public ZWavePart Part { get; }

    /// <summary>The entry of the catalogue it was created from, or null for an <see cref="UnknownDevice"/>.</summary>
    public DeviceEntry? Entry { get; }

    /// <inheritdoc/>
    public override Network Network => Driver.Options.Network ?? throw new InvalidOperationException("The driver does not belong to a network.");

    /// <inheritdoc/>
    public override string Address => Node.Id.ToString(CultureInfo.InvariantCulture);

    /// <inheritdoc/>
    public override Version? Firmware => Part.Traits.Firmware;

    /// <inheritdoc/>
    public override bool IsReady => Node.IsReady;

    /// <inheritdoc/>
    public override DeviceReading Reading => Node.Reading is { } r && (r.IsRunning || r.State == ReadingState.Failed || Node.IsReady) ? r : base.Reading;

    /// <inheritdoc/>
    /// <remarks>Only what has the mains can listen all the time. One that listens in short intervals (FLiRS) has a battery, too.</remarks>
    public override PowerSource? Power => Node.Protocol is not { } p ? null : p.IsListening ? PowerSource.Mains : PowerSource.Battery;

    /// <inheritdoc/>
    public override bool IsOnline => Node.Status != NodeStatus.Dead;

    /// <inheritdoc/>
    public override bool IsSleeping => Node.IsSleeping;

    /// <inheritdoc/>
    public override bool IsAwake => !Node.IsSleeping || Node.Status == NodeStatus.Awake;

    /// <inheritdoc/>
    public override DateTimeOffset? LastSeen => Node.LastSeen;

    /// <inheritdoc/>
    public override bool KeepsRoot => Part.Quirks.KeepsRootValues;

    /// <inheritdoc/>
    public override IEnumerable<IDeviceCapability> Capabilities =>
        Part.Features.OfType<IDeviceCapability>().Concat(((byte[])[0, .. Node.EndpointIndexes]).SelectMany(e => ZWaveCapabilities.Of(this, e)));

    /// <inheritdoc/>
    public override IEnumerable<DeviceFunction> Functions => Part.Functions;

    /// <inheritdoc/>
    public override DeviceInfo DescribeUnknown() => new()
    {
        Name = $"Node {Node.Id}",
        Description = DeviceId.Of(Node) is { } id ? $"Unknown device {id}" : null,
        Power = Node.IsSleeping ? PowerSource.Battery : null,
    };

    /// <inheritdoc/>
    public override Task<Result> WaitUntilAwakeAsync(CancellationToken cancellationToken) => IsAwake
        ? Task.FromResult(Result.Success())
        : Driver.WaitForWakeUpAsync(Node, cancellationToken);

    /// <inheritdoc/>
    public override async Task<Result> PingAsync(CancellationToken cancellationToken) => await Driver.PingNodeAsync(Node.Id, cancellationToken).ConfigureAwait(false)
        ? Result.Success() : Error.Unavailable(DeviceProtocolsErrors.Unreachable, $"{Device.Name} does not answer.");

    // ── Settings ────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public override bool Has(SettingAddress address) => address switch
    {
        ZWaveParameter p => p.AppliesTo(Part.Traits),
        ZWaveValue v => Node.Supports(v.Id.CommandClass, v.Id.Endpoint),
        _ => false,
    };

    /// <inheritdoc/>
    public override object? Read(SettingAddress address) => Node.GetValue(IdOf(address));

    /// <inheritdoc/>
    public override async Task<Result> WriteAsync(DeviceSetting setting, SettingAddress address, object value, CancellationToken cancellationToken)
    {
        // A part is written with the whole parameter: read that first when another part is not known yet.
        if (address is ZWaveParameter { BitMask: not null } part && Parameters().Any(p => p.Address is { BitMask: not null } a && a.Group.Equals(part.Group) && Read(a) is null))
        {
            var read = await Driver.PollValueAsync(Node.Id, ConfigurationCc.ParamValue(part.Number, null, part.Endpoint), cancellationToken).ConfigureAwait(false);
            if (read.IsFailure) return Error.Unavailable(DeviceProtocolsErrors.Unreachable, $"Parameter {part.Number} could not be read first: {read.Error!.Message}").WithInner(read.Error);
        }
        return await Driver.SetValueAsync(Node.Id, IdOf(address), value, null, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public override async Task<Result> RefreshAsync(SettingAddress address, CancellationToken cancellationToken)
    {
        var id = address is ZWaveParameter p ? ConfigurationCc.ParamValue(p.Number, null, p.Endpoint) : IdOf(address);
        var r = await Driver.PollValueAsync(Node.Id, id, cancellationToken).ConfigureAwait(false);
        return r.IsFailure ? r.Error! : Result.Success();
    }

    private static ValueId IdOf(SettingAddress address) => address switch
    {
        ZWaveParameter p => p.Id,
        ZWaveValue v => v.Id,
        _ => throw new ArgumentException($"{address.GetType().Name} is not an address in Z-Wave.", nameof(address)),
    };

    // The parameters of the class that this version of the device has.
    private List<(DeviceSetting Setting, ZWaveParameter Address)> Parameters() =>
        [.. Device.Settings.Known.Select(s => (s, s.Address)).Where(x => x.Address is ZWaveParameter).Select(x => (x.s, (ZWaveParameter)x.Address!))];

    /// <inheritdoc/>
    public override IEnumerable<DeviceSetting> Discover(IReadOnlyList<DeviceSetting> known)
    {
        ArgumentNullException.ThrowIfNull(known);
        // How often a sleeping device wakes up: a setting of every device that has it, unless its class already offers it.
        if (Node.IsSleeping && Node.Supports(CommandClasses.WakeUp) && !known.Any(s => s.Address is ZWaveValue v && v.Id == WakeUpCc.WakeUpInterval))
        {
            var wake = Node.GetMetadata(WakeUpCc.WakeUpInterval);
            yield return new DeviceSetting("WakeUpInterval", new ZWaveValue(WakeUpCc.WakeUpInterval))
            {
                Group = SettingGroups.General,
                Label = "Wake up interval",
                Description = "Seconds between wake-ups. Changes and readings wait for the next one.",
                Unit = "seconds",
                Min = (long?)wake?.Min,
                Max = (long?)wake?.Max,
            };
        }
        var numbers = known.Select(s => s.Address).OfType<ZWaveParameter>().Where(p => p.Endpoint == 0).Select(p => p.Number).ToHashSet();
        var ids = Node.Metadata.Keys.Concat(Node.Values.Keys).Distinct()
            .Where(k => k.CommandClass == CommandClasses.Configuration && k.Endpoint == 0 && int.TryParse(k.Property, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            .Select(k => (Id: k, Number: int.Parse(k.Property, CultureInfo.InvariantCulture), Mask: long.TryParse(k.PropertyKey, NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? m : (long?)null))
            .Where(k => !numbers.Contains(k.Number)).ToList();
        var infos = Node.GetValue(ConfigurationCc.ParameterInfoValue()) as IReadOnlyDictionary<int, ConfigurationParameterInfo>;
        foreach (var (id, number, mask) in ids.OrderBy(k => k.Number).ThenBy(k => k.Mask))
        {
            if (mask is null && ids.Any(k => k.Number == number && k.Mask is not null)) continue; // its parts are settings
            var m = Node.GetMetadata(id);
            var info = infos?.GetValueOrDefault(number);
            yield return new DeviceSetting(mask is null ? $"Parameter{number}" : $"Parameter{number}_{mask:X}",
                new ZWaveParameter(number, info?.ValueSize is > 0 and <= 4 and var size ? size : 4, mask) { IsUnsigned = info?.Format is not null and not ConfigValueFormat.SignedInteger })
            {
                Group = SettingGroups.FromMetadata(m?.Label, m?.Unit),
                Label = m?.Label ?? $"Parameter {number}",
                Description = m?.Description,
                Min = (long?)m?.Min,
                Max = (long?)m?.Max,
                Unit = m?.Unit,
                IsReadOnly = m?.Writeable == false,
                IsWriteOnly = m?.Readable == false,
                Options = m?.States ?? new Dictionary<long, string>(),
                OnlyOptions = m is { AllowManualEntry: false, States.Count: > 0 },
            };
        }
    }

    internal static ValueMetadata MetadataOf(DeviceSetting s, ZWaveParameter p)
    {
        var whole = ZWaveParameter.RangeOf(p.Size, p.IsUnsigned);
        return new ValueMetadata
        {
            Kind = ValueKind.Number,
            Readable = !s.IsWriteOnly,
            Writeable = !s.IsReadOnly,
            Label = s.Label,
            Description = s.Description,
            Min = s.Allowed.Count > 0 ? s.Allowed.Min(a => a.From) : s.Min ?? (p.BitMask is null ? whole.Min : p.Range!.Value.Min),
            Max = s.Allowed.Count > 0 ? s.Allowed.Max(a => a.To) : s.Max ?? (p.BitMask is null ? whole.Max : null),
            Unit = s.Unit,
            States = s.Options.Count == 0 ? null : s.Options,
            AllowManualEntry = !s.IsReadOnly && !s.OnlyOptions,
            Default = s.Default,
        };
    }

    // Tells the driver what the parameters are: labels and ranges, and the size and parts it needs for writing.
    private void DescribeParameters()
    {
        foreach (var endpoint in Parameters().GroupBy(p => p.Address.Endpoint).ToList())
        {
            var infoId = ConfigurationCc.ParameterInfoValue(endpoint.Key);
            var infos = new Dictionary<int, ConfigurationParameterInfo>();
            var changed = false;
            if (Node.GetValue(infoId) is IReadOnlyDictionary<int, ConfigurationParameterInfo> known)
            {
                foreach (var (k, v) in known) infos[k] = v;
            }
            foreach (var group in endpoint.GroupBy(p => p.Address.Number))
            {
                foreach (var (s, p) in group) Node.SetMetadata(p.Id, MetadataOf(s, p));
                // What the class says counts, also over what was stored before: the firmware may be known only now, or be a new one,
                // and it decides which parts a parameter has. Parts that are left out here would be written as 0.
                var whole = group.Select(p => p.Address).FirstOrDefault(p => p.BitMask is null);
                var parts = group.Select(p => p.Address).Where(p => p.BitMask is not null).ToList();
                var info = new ConfigurationParameterInfo(group.Key, (whole ?? group.First().Address).Size,
                    whole?.IsUnsigned ?? true ? ConfigValueFormat.UnsignedInteger : ConfigValueFormat.SignedInteger,
                    group.Any(p => p.Setting.IsAdvanced), null, null, [.. parts.Select(p => p.BitMask!.Value)])
                {
                    SignedBitMasks = [.. parts.Where(p => p.IsSignedPart).Select(p => p.BitMask!.Value)],
                };
                if (infos.TryGetValue(group.Key, out var before))
                {
                    if (Same(before, info)) continue;
                    info = info with { NoBulkSupport = before.NoBulkSupport, RequiresReInclusion = before.RequiresReInclusion };
                }
                infos[group.Key] = info;
                changed = true;
            }
            if (changed) Driver.StoreValue(Node, new ValueUpdate(infoId, infos));
        }
    }

    private static bool Same(ConfigurationParameterInfo a, ConfigurationParameterInfo b) =>
        a.ValueSize == b.ValueSize && a.Format == b.Format && a.IsAdvanced == b.IsAdvanced
        && a.BitMasks.SequenceEqual(b.BitMasks) && a.SignedBitMasks.SequenceEqual(b.SignedBitMasks);

    // With the firmware: another one can have other settings, and other parts of a parameter.
    private string SettingsKey => $"{Device.Info.Id}:{Device.Settings.Defined.Count}:{Firmware}";

    /// <summary>
    /// Whether the class has settings that were never read: the device was read before the class was known, e.g. before an
    /// update of the package that brought it.
    /// </summary>
    internal bool HasUnreadSettings => Part.ReadsSettings && Device.Settings.Defined.Count > 0 && Node.Supports(CommandClasses.Configuration, 0) && Node.SettingsReadFor != SettingsKey;

    // Reads the parameters that have no value yet. Those without an answer are asked for once more at the end: one can get lost on
    // the radio. Not when the device answered none of them.
    internal async Task ReadSettingsAsync(MessagePriority priority, CancellationToken cancellationToken)
    {
        var (read, failed) = await ReadMissingAsync(priority, cancellationToken).ConfigureAwait(false);
        if (failed > 0 && read > 0) await ReadMissingAsync(priority, cancellationToken).ConfigureAwait(false);
        Describe(); // the reports store their own metadata
        // Not when the device did not answer at all, or the work was stopped: then they are read at a later start.
        if (!cancellationToken.IsCancellationRequested && (read > 0 || failed == 0)) Node.SettingsReadFor = SettingsKey;
    }

    private async Task<(int Read, int Failed)> ReadMissingAsync(MessagePriority priority, CancellationToken ct)
    {
        var options = new SendCommandOptions { Priority = priority };
        var (read, failed) = (0, 0);
        foreach (var group in Parameters().Where(p => !p.Setting.IsWriteOnly).Select(p => p.Address).GroupBy(p => (p.Endpoint, p.Number)).ToList())
        {
            var whole = ConfigurationCc.ParamValue(group.Key.Number, null, group.Key.Endpoint);
            var parts = group.Where(p => p.BitMask is not null).ToList();
            if (parts.Count > 0 ? parts.All(p => Read(p) is not null) : Node.GetValue(whole) is not null) continue;
            var r = await Driver.PollValueAsync(Node.Id, whole, options, ct).ConfigureAwait(false);
            if (r.IsFailure)
            {
                Driver.Logger.Debug($"Z-Wave: node {Node.Id}: reading parameter {group.Key.Number} failed: {r.Error!.Message}");
                failed++;
                continue;
            }
            read++;
            if (r.Value is null) continue;
            var raw = Convert.ToInt64(r.Value, CultureInfo.InvariantCulture);
            var one = group.FirstOrDefault(p => p.BitMask is null) ?? group.First();
            var value = one.IsUnsigned && raw < 0 ? raw & ((1L << (8 * one.Size)) - 1) : raw;
            if (value != raw) Driver.StoreValue(Node, new ValueUpdate(whole, value));
            foreach (var p in parts) Driver.StoreValue(Node, new ValueUpdate(p.Id, ConfigurationCc.ParsePartial(value, p.BitMask!.Value, p.IsSignedPart)));
        }
        return (read, failed);
    }

    // ── What the driver tells ───────────────────────────────────────────────

    private void Describe()
    {
        DescribeParameters();
        Part.ApplyDescriptions();
    }

    /// <summary>The IDs are known, or the firmware is now.</summary>
    internal void OnTraitsKnown()
    {
        Part.ApplyPresets();
        Describe();
    }

    internal bool MatchesFirmware(Version? firmware) => Entry?.Connections.OfType<ZWaveConnection>().Any(c => c.MatchesFirmware(firmware)) == true;

    // The features see it too, whatever the class does with it.
    internal bool OnCommandReceived(CommandClass command)
    {
        var handled = Part.OnCommandReceived(command);
        foreach (var feature in Part.Features) handled |= feature.OnCommandReceived(command);
        return handled;
    }

    internal async Task OnInterviewCompleteAsync(CancellationToken cancellationToken)
    {
        Describe();
        if (Part.ReadsSettings && Node.Supports(CommandClasses.Configuration, 0)) await ReadSettingsAsync(MessagePriority.Normal, cancellationToken).ConfigureAwait(false);
        foreach (var (what, run) in Part.Features.Select(f => (f.Id, (Func<CancellationToken, Task>)f.OnInterviewCompleteAsync)).Append(("the device", Part.OnInterviewCompleteAsync)))
        {
            try { await run(cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                Driver.Logger.Error($"Z-Wave: \"{what}\" of node {Node.Id} failed after the interview", ex);
            }
        }
    }

    internal void OnWakeUp()
    {
        foreach (var feature in Part.Features) feature.OnWakeUp();
        Part.OnWakeUp();
        if (Part.ReadsAtWakeUp.Count == 0 || Node.InterviewStage != InterviewStage.Complete) return;
        // In the background: the commands are queued for the node while it is awake.
        _ = Task.Run(async () =>
        {
            foreach (var id in Part.ReadsAtWakeUp)
            {
                var r = await Driver.PollValueAsync(Node.Id, id).ConfigureAwait(false);
                if (r.IsFailure) Driver.Logger.Debug($"Z-Wave: node {Node.Id}: reading {id} at the wake-up failed: {r.Error!.Message}");
            }
        });
    }
}
