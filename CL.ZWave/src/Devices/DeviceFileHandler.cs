using System.Text.Json;
using CL.ZWave.Cc;
using CL.ZWave.Cc.Application;
using CL.ZWave.Core;
using CL.ZWave.Devices.Features;
using CL.ZWave.Devices.Files;

namespace CL.ZWave.Devices;

/// <summary>
/// The <see cref="DeviceHandler"/> that applies a device file to a node: interview adjustments, parameter metadata,
/// value overrides and presets, wake-up queries, and the file's features. Created by the driver for nodes that match a
/// file in <see cref="Driver.ZWaveDriverOptions.DeviceRepository"/>.
/// </summary>
public sealed class DeviceFileHandler : DeviceHandler
{
    private readonly Dictionary<string, DeviceFeature> _features = new(StringComparer.Ordinal);
    private readonly HashSet<ValueId> _presets;

    /// <summary>Creates the handler.</summary>
    /// <param name="entry">The device file and its app file.</param>
    public DeviceFileHandler(DeviceEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Entry = entry;
        _presets = [.. entry.Device.Values.Where(v => v.Preset is not null).Select(v => v.Value)];
        foreach (var config in entry.Device.Features)
        {
            if (FeatureRegistry.TryGet(config.Type, out var type)) _features[config.Id] = type.Create(config);
        }
    }

    /// <summary>The definition the driver uses for a file (name and products).</summary>
    public static DeviceDefinition DefinitionOf(DeviceEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new DeviceDefinition($"{entry.Device.Manufacturer} {entry.Device.Name} ({entry.Device.Id})",
            [.. entry.Device.Match.Select(m => new DeviceMatch(m.ManufacturerId, m.ProductType, m.ProductId))],
            () => new DeviceFileHandler(entry));
    }

    /// <summary>The device file and its app file.</summary>
    public DeviceEntry Entry { get; }

    /// <summary>The driver-side file.</summary>
    public DeviceFile File => Entry.Device;

    /// <summary>The node's firmware version (Version CC, firmware 0), or null when not known yet.</summary>
    public static Version? FirmwareOf(Nodes.ZWaveNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.GetValue(new ValueId(CommandClasses.Version, 0, "firmwareVersions")) is IEnumerable<string> versions
            && versions.FirstOrDefault() is { } first && Version.TryParse(first, out var v) ? v : null;
    }

    /// <summary>The file's parameters for the node's firmware.</summary>
    public IEnumerable<DeviceParameter> Parameters => File.ParametersFor(FirmwareOf(Node));

    /// <summary>The features, by ID.</summary>
    public IReadOnlyDictionary<string, DeviceFeature> Features => _features;

    /// <summary>The feature with this ID as <typeparamref name="T"/>, or null.</summary>
    public T? GetFeature<T>(string id) where T : DeviceFeature => _features.GetValueOrDefault(id) as T;

    /// <inheritdoc/>
    public override IReadOnlyList<int>? LifelineGroups =>
        File.Associations.Any(a => a.Lifeline) ? [.. File.Associations.Where(a => a.Lifeline).Select(a => a.Group)] : null;

    /// <inheritdoc/>
    public override UserCodeAction? UserCodes => File.Interview.UserCodes;

    /// <inheritdoc/>
    public override bool IsPreset(ValueId id) => _presets.Contains(id);

    /// <inheritdoc/>
    protected override void OnAttached()
    {
        foreach (var v in File.Values.Where(v => v.Preset is { } p && Node.GetValue(v.Value) is null))
            Driver.StoreValue(Node, new ValueUpdate(v.Value, ToValue(v.Preset!.Value)));
        ApplyMetadata();
        foreach (var feature in _features.Values) feature.Attach(Driver, Node);
    }

    /// <inheritdoc/>
    public override IReadOnlyList<ValueUpdate>? MapValues(CommandClass command) =>
        File.Compat.BasicSet is { } mapping ? Compat.BasicSetMapper.Map(Node, command, mapping) : null;

    /// <inheritdoc/>
    public override void OnSendingCommand(CommandClass command)
    {
        if (File.Compat.FloatEncoding is { } encoding) Compat.FloatEncodingOverride.Apply(command, encoding);
    }

    /// <inheritdoc/>
    public override bool UseSupervision => File.Compat.Supervision;

    /// <inheritdoc/>
    public override bool SkipInterview(CommandClasses cc, byte endpoint) => File.Interview.Skip.Contains(cc);

    /// <inheritdoc/>
    public override async Task OnInterviewCompleteAsync(CancellationToken cancellationToken)
    {
        ApplyMetadata();
        if (File.Interview.ReadParameters && Node.Supports(CommandClasses.Configuration, 0))
        {
            await ReadParametersAsync(cancellationToken).ConfigureAwait(false);
            ApplyMetadata(); // the reports store their own metadata
        }
        foreach (var feature in _features.Values)
        {
            try
            {
                await feature.OnInterviewCompleteAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                Driver.Logger.Error($"Z-Wave: feature \"{feature.Id}\" of node {Node.Id} failed after the interview", ex);
            }
        }
    }

    /// <inheritdoc/>
    public override CcDefinition? GetDefinition(CommandClasses cc) =>
        _features.Values.Select(f => f.GetDefinition(cc)).FirstOrDefault(d => d is not null);

    /// <inheritdoc/>
    public override bool OnCommandReceived(CommandClass command)
    {
        var handled = false;
        foreach (var feature in _features.Values) handled |= feature.OnCommandReceived(command);
        return handled;
    }

    /// <inheritdoc/>
    public override void OnWakeUp()
    {
        foreach (var feature in _features.Values) feature.OnWakeUp();
        if (File.QueryOnWakeup.Count == 0 || Node.InterviewStage != Nodes.InterviewStage.Complete) return;
        // Polled in the background: the sends are queued for the node while it is awake.
        _ = Task.Run(async () =>
        {
            foreach (var id in File.QueryOnWakeup)
            {
                var r = await Driver.PollValueAsync(Node.Id, id).ConfigureAwait(false);
                if (r.IsFailure) Driver.Logger.Debug($"Z-Wave: node {Node.Id}: wake-up query of {id} failed: {r.Error!.Message}");
            }
        });
    }

    /// <summary>Applies parameter metadata and value overrides from the file (after anything the interview stored).</summary>
    private void ApplyMetadata()
    {
        var infos = new Dictionary<int, ConfigurationParameterInfo>();
        if (Node.GetValue(ConfigurationCc.ParameterInfoValue()) is IReadOnlyDictionary<int, ConfigurationParameterInfo> known)
        {
            foreach (var (k, v) in known) infos[k] = v;
        }
        foreach (var group in Parameters.GroupBy(p => p.Number))
        {
            foreach (var p in group) Node.SetMetadata(p.ValueId, MetadataOf(p));
            var whole = group.FirstOrDefault(p => p.BitMask is null);
            var masks = group.Where(p => p.BitMask is not null).Select(p => p.BitMask!.Value).ToList();
            if (!infos.ContainsKey(group.Key))
            {
                var unsigned = whole?.Unsigned ?? true;
                infos[group.Key] = new ConfigurationParameterInfo(group.Key, whole?.Size ?? group.First().Size,
                    unsigned ? ConfigValueFormat.UnsignedInteger : ConfigValueFormat.SignedInteger,
                    group.Any(p => p.Advanced), null, null, masks);
            }
        }
        if (infos.Count > 0) Driver.StoreValue(Node, new ValueUpdate(ConfigurationCc.ParameterInfoValue(), infos));
        foreach (var v in File.Values.Where(v => v.Metadata is not null))
            Node.SetMetadata(v.Value, v.Metadata!.ApplyTo(Node.GetMetadata(v.Value)));
    }

    /// <summary>The value metadata of a parameter.</summary>
    public static ValueMetadata MetadataOf(DeviceParameter p)
    {
        ArgumentNullException.ThrowIfNull(p);
        var (lo, hi) = DeviceFileReader.Range(p.Size, p.Unsigned);
        return new ValueMetadata
        {
            Kind = ValueKind.Number,
            Readable = !p.WriteOnly,
            Writeable = !p.ReadOnly,
            Label = p.Label,
            Description = p.Description,
            Min = p.Min ?? (p.BitMask is null ? lo : 0),
            Max = p.Max ?? (p.BitMask is null ? hi : null),
            Unit = p.Unit,
            States = p.Options.Count == 0 ? null : p.Options.ToDictionary(o => o.Value, o => o.Label),
            AllowManualEntry = !p.ReadOnly && p.AllowManualEntry,
            Default = p.Default,
        };
    }

    /// <summary>Reads the file's parameters the device has no value for (read-only Configuration Gets).</summary>
    private async Task ReadParametersAsync(CancellationToken ct)
    {
        foreach (var group in Parameters.Where(p => !p.WriteOnly).GroupBy(p => p.Number))
        {
            var whole = ConfigurationCc.ParamValue(group.Key);
            var partials = group.Where(p => p.BitMask is not null).ToList();
            var known = partials.Count > 0 ? partials.All(p => Node.GetValue(p.ValueId) is not null) : Node.GetValue(whole) is not null;
            if (known) continue;
            var r = await Driver.PollValueAsync(Node.Id, whole, ct).ConfigureAwait(false);
            if (r.IsFailure)
            {
                Driver.Logger.Debug($"Z-Wave: node {Node.Id}: reading parameter {group.Key} failed: {r.Error!.Message}");
                continue;
            }
            if (r.Value is null) continue;
            var raw = Convert.ToInt64(r.Value, System.Globalization.CultureInfo.InvariantCulture);
            var info = group.FirstOrDefault(p => p.BitMask is null) ?? group.First();
            var value = info.Unsigned && raw < 0 ? raw & ((1L << (8 * info.Size)) - 1) : raw;
            if (value != raw) Driver.StoreValue(Node, new ValueUpdate(whole, value));
            foreach (var p in partials)
            {
                var mask = p.BitMask!.Value;
                var shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
                Driver.StoreValue(Node, new ValueUpdate(p.ValueId, (value & mask) >> shift));
            }
        }
    }

    /// <summary>Converts a preset from JSON to the value types the interviewers store.</summary>
    /// <summary>
    /// The settings the file recommends for this node (parameters for its firmware, and values of CCs it supports),
    /// each with its current value and whether it is in place.
    /// </summary>
    public IReadOnlyList<RecommendedSetting> Recommendations
    {
        get
        {
            var list = new List<RecommendedSetting>();
            foreach (var p in Parameters.Where(p => p.Recommended is not null))
                list.Add(Setting(p.ValueId, p.Label, p.Recommended!, p.Number));
            foreach (var v in File.Values.Where(v => v.Recommended is not null && Node.Supports(v.Value.CommandClass, v.Value.Endpoint)))
                list.Add(Setting(v.Value, Node.GetMetadata(v.Value)?.Label ?? Words(v.Value.Property), v.Recommended!, null));
            return list;
        }
    }

    /// <summary>"wakeUpInterval" → "Wake up interval", for values without a label.</summary>
    private static string Words(string property)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in property)
        {
            if (char.IsUpper(c) && sb.Length > 0) sb.Append(' ').Append(char.ToLowerInvariant(c));
            else sb.Append(sb.Length == 0 ? char.ToUpperInvariant(c) : c);
        }
        return sb.ToString();
    }

    private RecommendedSetting Setting(ValueId id, string label, Recommendation r, int? parameter)
    {
        var current = Node.GetValue(id);
        var recommended = ToValue(r.Value);
        return new RecommendedSetting(id, label, parameter, current, recommended, r.Reason, Same(current, recommended));
    }

    private static bool Same(object? a, object? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a is IConvertible && b is IConvertible && a is not string && b is not string && a is not bool && b is not bool)
        {
            try
            {
                return Convert.ToDouble(a, System.Globalization.CultureInfo.InvariantCulture) == Convert.ToDouble(b, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                return false;
            }
        }
        return Equals(a, b);
    }

    /// <summary>
    /// Writes every recommended setting that is not in place yet. Partial parameters of one number are written one
    /// after the other; the rest at once, so a sleeping device gets them all at its next wake-up.
    /// </summary>
    /// <param name="cancellationToken">Cancels waiting (commands not sent yet are dropped).</param>
    /// <returns>One result per setting written (none when everything is in place).</returns>
    public async Task<IReadOnlyList<RecommendedResult>> ApplyRecommendedAsync(CancellationToken cancellationToken = default)
    {
        var pending = Recommendations.Where(r => !r.Applied).ToList();
        var groups = pending.GroupBy(r => r.Parameter is { } n ? $"p{n}" : r.Value.ToString());
        var results = await Task.WhenAll(groups.Select(async g =>
        {
            var done = new List<RecommendedResult>();
            // Bit fields are written as part of the whole parameter: read it first when a field is not known yet.
            if (g.First().Parameter is { } number && g.Any(r => r.Value.PropertyKey is not null)
                && Parameters.Any(p => p.Number == number && p.BitMask is not null && Node.GetValue(p.ValueId) is null))
            {
                var read = await Driver.PollValueAsync(Node.Id, ConfigurationCc.ParamValue(number), cancellationToken).ConfigureAwait(false);
                if (read.IsFailure) return [.. g.Select(r => new RecommendedResult(r.Value, r.Label, false, $"Parameter {number} could not be read first: {read.Error!.Message}"))];
            }
            foreach (var r in g)
            {
                var set = await Driver.SetValueAsync(Node.Id, r.Value, r.Recommended, null, cancellationToken).ConfigureAwait(false);
                done.Add(new RecommendedResult(r.Value, r.Label, set.IsSuccess, set.Error?.Message));
            }
            return done;
        })).ConfigureAwait(false);
        return [.. results.SelectMany(x => x)];
    }

    internal static object? ToValue(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number when e.TryGetInt32(out var i) => i,
        JsonValueKind.Number when e.TryGetInt64(out var l) => l,
        JsonValueKind.Number => e.GetDouble(),
        JsonValueKind.Array when e.EnumerateArray().All(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out _)) =>
            (IReadOnlyList<int>)[.. e.EnumerateArray().Select(x => x.GetInt32())],
        JsonValueKind.Array => (IReadOnlyList<object?>)[.. e.EnumerateArray().Select(ToValue)],
        _ => null,
    };
}

/// <summary>A recommended setting of a node and its state.</summary>
/// <param name="Value">The value.</param>
/// <param name="Label">Label.</param>
/// <param name="Parameter">Configuration parameter number, or null for other values.</param>
/// <param name="Current">The node's current value, or null when not known.</param>
/// <param name="Recommended">The recommended value.</param>
/// <param name="Reason">Why.</param>
/// <param name="Applied">Whether the current value is the recommended one.</param>
public sealed record RecommendedSetting(ValueId Value, string Label, int? Parameter, object? Current, object? Recommended, string Reason, bool Applied);

/// <summary>The outcome of writing one recommended setting.</summary>
/// <param name="Value">The value.</param>
/// <param name="Label">Label.</param>
/// <param name="Success">Whether the device took it.</param>
/// <param name="Error">The error message, when it failed.</param>
public sealed record RecommendedResult(ValueId Value, string Label, bool Success, string? Error);
