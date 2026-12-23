using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using CL.ZWave.Cc;
using CL.ZWave.Core;
using CL.ZWave.Devices.Files;
using CL.ZWave.Driver;
using CL.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.ZWave.Devices.Features;

/// <summary>A problem in a feature's settings; <paramref name="Field"/> is relative to the feature entry.</summary>
/// <param name="Field">Field path inside the entry, or null for the entry itself.</param>
/// <param name="Message">What is wrong.</param>
public sealed record FeatureMessage(string? Field, string Message);

/// <summary>
/// A generic feature type that device files can use (<c>"features": [ { "type": "...", "id": "...", ... } ]</c>).
/// One type serves every device with the same behaviour; the file only supplies the settings.
/// </summary>
public interface IDeviceFeatureType
{
    /// <summary>The name used in device files, e.g. <c>credentialSlots</c>.</summary>
    string Name { get; }

    /// <summary>Checks the settings of an entry (the whole entry, including type and id).</summary>
    IEnumerable<FeatureMessage> Validate(JsonElement settings);

    /// <summary>Creates the feature for one node; <paramref name="config"/> passed <see cref="Validate"/>.</summary>
    DeviceFeature Create(DeviceFeatureConfig config);
}

/// <summary>Something a feature reported, e.g. a keypad that read a tag.</summary>
/// <param name="Node">The node.</param>
/// <param name="Feature">The feature ID.</param>
/// <param name="Name">The event name, defined by the feature type.</param>
/// <param name="Data">Event data, or null.</param>
public sealed record FeatureEventArgs(ZWaveNode Node, string Feature, string Name, object? Data);

/// <summary>Result of a feature action, for applications: a message and optional data.</summary>
/// <param name="Message">Text for the user.</param>
/// <param name="Data">Data, e.g. the learned credential.</param>
public sealed record FeatureActionResult(string Message, object? Data = null);

/// <summary>
/// A feature attached to one node. Override what the behaviour needs; actions are what applications can run (the
/// app file's widgets list them), and <see cref="State"/> is what views show.
/// </summary>
public abstract class DeviceFeature
{
    private ZWaveDriver? _driver;
    private ZWaveNode? _node;

    /// <summary>Creates the feature.</summary>
    /// <param name="config">Its entry in the device file.</param>
    protected DeviceFeature(DeviceFeatureConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Config = config;
    }

    /// <summary>The entry in the device file.</summary>
    public DeviceFeatureConfig Config { get; }

    /// <summary>The ID from the device file.</summary>
    public string Id => Config.Id;

    /// <summary>The driver.</summary>
    protected ZWaveDriver Driver => _driver ?? throw new InvalidOperationException("The feature is not attached to a node.");

    /// <summary>The node.</summary>
    public ZWaveNode Node => _node ?? throw new InvalidOperationException("The feature is not attached to a node.");

    internal void Attach(ZWaveDriver driver, ZWaveNode node)
    {
        _driver = driver;
        _node = node;
        OnAttached();
    }

    /// <summary>
    /// Reports an event: raised as <see cref="ZWaveDriver.FeatureEvent"/> and, with the library, published as
    /// <c>ZWaveFeatureEvent</c>.
    /// </summary>
    protected void RaiseEvent(string name, object? data = null)
    {
        if (_driver is { } d && _node is { } n) d.RaiseFeatureEvent(new FeatureEventArgs(n, Id, name, data));
    }

    /// <summary>Called once the feature belongs to its node.</summary>
    protected virtual void OnAttached() { }

    /// <summary>
    /// How a command class works on this device, when it is not the standard way (see <see cref="DeviceHandler.GetDefinition"/>).
    /// The first feature of a file that returns one decides.
    /// </summary>
    /// <param name="cc">The command class.</param>
    public virtual CcDefinition? GetDefinition(CommandClasses cc) => null;

    /// <summary>Called for each received command; return true to keep it out of the generic value handling.</summary>
    public virtual bool OnCommandReceived(CommandClass command) => false;

    /// <summary>Called after the interview, while the node is still awake.</summary>
    public virtual Task OnInterviewCompleteAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Called when the node wakes up.</summary>
    public virtual void OnWakeUp() { }

    /// <summary>The actions applications can run.</summary>
    public virtual IReadOnlyList<string> Actions => [];

    /// <summary>The state views show (e.g. the slots), or null.</summary>
    public virtual object? State => null;

    /// <summary>Runs an action.</summary>
    /// <param name="action">One of <see cref="Actions"/>.</param>
    /// <param name="arguments">Arguments as JSON (an object), or null.</param>
    /// <param name="cancellationToken">Cancels the action.</param>
    public virtual Task<Result<FeatureActionResult>> InvokeAsync(string action, JsonElement? arguments, CancellationToken cancellationToken = default) =>
        Task.FromResult<Result<FeatureActionResult>>(Error.Validation(ZWaveErrors.PayloadInvalid, $"Feature '{Id}' has no action '{action}'."));
}

/// <summary>
/// The feature types device files can use. The built-in ones are registered; applications can add their own
/// generic types with <see cref="Register"/> before loading device files.
/// </summary>
public static class FeatureRegistry
{
    private static readonly Dictionary<string, IDeviceFeatureType> Types = new(StringComparer.Ordinal)
    {
        [CredentialSlotsFeature.TypeName] = new CredentialSlotsFeature.Type(),
    };
    private static readonly Lock Gate = new();

    /// <summary>The registered type names.</summary>
    public static IReadOnlyList<string> Names
    {
        get
        {
            lock (Gate) return [.. Types.Keys.Order(StringComparer.Ordinal)];
        }
    }

    /// <summary>Registers (or replaces) a feature type.</summary>
    public static void Register(IDeviceFeatureType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        lock (Gate) Types[type.Name] = type;
    }

    /// <summary>Finds a feature type by name.</summary>
    public static bool TryGet(string name, [NotNullWhen(true)] out IDeviceFeatureType? type)
    {
        lock (Gate) return Types.TryGetValue(name, out type);
    }
}

/// <summary>Helpers for reading feature settings and action arguments.</summary>
public static class FeatureJson
{
    /// <summary>An integer property, or <paramref name="fallback"/>.</summary>
    public static long Long(JsonElement e, string name, long fallback) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : fallback;

    /// <summary>A bool property, or <paramref name="fallback"/>.</summary>
    public static bool Bool(JsonElement e, string name, bool fallback) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

    /// <summary>A string property, or null.</summary>
    public static string? String(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>An object property, or an undefined element.</summary>
    public static JsonElement Object(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;

    /// <summary>Messages for properties of <paramref name="e"/> not in <paramref name="known"/>.</summary>
    public static IEnumerable<FeatureMessage> Unknown(JsonElement e, string? prefix, params string[] known)
    {
        if (e.ValueKind != JsonValueKind.Object) yield break;
        foreach (var p in e.EnumerateObject())
        {
            if (!known.Contains(p.Name, StringComparer.Ordinal))
                yield return new FeatureMessage(prefix is null ? p.Name : $"{prefix}.{p.Name}", $"Unknown field. Known: {string.Join(", ", known)}.");
        }
    }
}
