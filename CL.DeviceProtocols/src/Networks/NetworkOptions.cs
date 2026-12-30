using System.Globalization;
using System.Reflection;
using System.Text.Json;
using CodeLogic.Core.Configuration;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols;

/// <summary>Something that can be set for a network, with its value: enough for an application to make a form of it.</summary>
/// <param name="Field">Its name, kind, limits and texts, as for a function.</param>
/// <param name="Group">What it belongs to, e.g. "Behaviour".</param>
/// <param name="Value">What it is now; a choice is its number.</param>
public sealed record NetworkOption(FunctionArgument Field, string Group, object? Value);

public sealed partial class DeviceProtocolsLibrary
{
    /// <summary>What can be set for a network: what every network has, and what only its protocol has. The name, the protocol and the connection are not in it.</summary>
    /// <param name="network">The network, in any case.</param>
    public Result<IReadOnlyList<NetworkOption>> Options(string network) => ConfigOf(network) is not { } c ? NoNetwork(network)
        : Result<IReadOnlyList<NetworkOption>>.Success([.. OptionSet.Of(c, ProtocolOf(c)).Select(o => o.Describe())]);

    /// <summary>
    /// Changes some of <see cref="Options"/>, saves them, and starts the network again with them. What is not given stays. When a value is not valid,
    /// nothing is changed.
    /// </summary>
    /// <param name="network">The network, in any case.</param>
    /// <param name="values">The new values by name.</param>
    public async Task<Result> SetOptionsAsync(string network, DeviceArguments values)
    {
        ArgumentNullException.ThrowIfNull(values);
        await _changing.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_context is not { } context || _config is not { } now) return NotStarted();
            if (ConfigOf(network) is not { } old) return NoNetwork(network);
            var config = JsonSerializer.Deserialize<NetworkConfig>(JsonSerializer.Serialize(old))!; // the running one is not touched
            var all = OptionSet.Of(config, ProtocolOf(config));
            foreach (var (name, value) in values)
            {
                if (all.FirstOrDefault(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } option) return Error.Validation(DeviceProtocolsErrors.Invalid, $"There is no option \"{name}\".").WithDetails(name);
                if (new DeviceArguments { [option.Name] = value }.Check([option.Describe().Field]) is { } wrong) return wrong;
                option.Set(value);
            }
            var protocol = ProtocolOf(config)!;
            var next = With(now, [.. now.Networks.Select(n => ReferenceEquals(n, old) ? config : n)]);
            if (protocol.Check(config, "").Concat(next.Validate().FieldErrors).ToList() is [var first, ..]) return Error.Validation(DeviceProtocolsErrors.Invalid, first.Message).WithDetails(first.Path.TrimStart('.'));

            if (await SaveAsync(context, next).ConfigureAwait(false) is { } problem) return problem;
            if (!_networks.TryGetValue(config.Name, out var running)) return Result.Success();
            // The port can only be open once, so the old one goes first.
            await running.DisposeAsync().ConfigureAwait(false);
            var made = Make(protocol, config, context);
            if (made.IsFailure) return made.Error!;
            _networks = new(_networks, StringComparer.OrdinalIgnoreCase) { [config.Name] = made.Value! };
            context.Events.Publish(new NetworkAddedEvent(made.Value!));
            var started = await made.Value!.StartAsync().ConfigureAwait(false);
            if (started.IsFailure) context.Logger.Warning($"{Manifest.Name}: the network '{config.Name}' is not there yet ({started.Error!.Message}). It is looked for in the background.");
            return Result.Success();
        }
        finally { _changing.Release(); }
    }

    private NetworkConfig? ConfigOf(string network) => _config?.Networks.FirstOrDefault(n => n?.Name.Equals(network, StringComparison.OrdinalIgnoreCase) == true);

    private static Error NoNetwork(string network) => Error.NotFound(DeviceProtocolsErrors.NetworkNotFound, $"There is no network \"{network}\".");
}

/// <summary>One property of the configuration of a network, from its <see cref="ConfigFieldAttribute"/>.</summary>
internal sealed class OptionSet(object owner, PropertyInfo property, ConfigFieldAttribute about)
{
    // Those say which network it is; the guide asks for them.
    private static readonly HashSet<string> Fixed = [nameof(NetworkConfig.Name), nameof(NetworkConfig.Protocol), nameof(NetworkConfig.Enabled), nameof(NetworkConfig.Port), nameof(NetworkConfig.TcpHost), nameof(NetworkConfig.TcpPort)];

    public string Name { get; } = JsonNamingPolicy.CamelCase.ConvertName(property.Name);

    /// <summary>The options of the network and of the part of its protocol.</summary>
    public static List<OptionSet> Of(NetworkConfig config, IProtocol? protocol) =>
        [.. Of(config).Where(o => !Fixed.Contains(o.Property)), .. (protocol?.SectionOf(config) is { } section ? Of(section) : []).OrderBy(o => o.Order)];

    private string Property => property.Name;
    private int Order => about.Order;

    private static IEnumerable<OptionSet> Of(object owner) =>
        owner.GetType().GetProperties().Select(p => (Property: p, Field: p.GetCustomAttribute<ConfigFieldAttribute>())).Where(x => x.Field is not null && x.Property is { CanWrite: true } && (x.Property.PropertyType == typeof(string) || x.Property.PropertyType.IsPrimitive || x.Property.PropertyType.IsEnum)).Select(x => new OptionSet(owner, x.Property, x.Field!));

    public NetworkOption Describe()
    {
        var type = property.PropertyType;
        var value = property.GetValue(owner);
        var kind = type == typeof(bool) ? ArgumentKind.Flag : type == typeof(string) ? ArgumentKind.Text : ArgumentKind.Number;
        return new NetworkOption(new FunctionArgument(Name, kind, about.Label ?? property.Name)
        {
            Description = about.Description, IsSecret = about.Secret, IsOptional = kind == ArgumentKind.Text,
            Options = type.IsEnum ? Enum.GetValuesAsUnderlyingType(type).Cast<object>().ToDictionary(v => Convert.ToInt64(v, CultureInfo.InvariantCulture), v => Enum.GetName(type, v)!) : new Dictionary<long, string>(),
        }, about.Group ?? "", type.IsEnum ? Convert.ToInt64(value, CultureInfo.InvariantCulture) : value);
    }

    public void Set(object? value)
    {
        var arguments = new DeviceArguments { [Name] = value };
        var type = property.PropertyType;
        property.SetValue(owner, type == typeof(bool) ? arguments.Flag(Name) : type == typeof(string) ? arguments.Text(Name) ?? "" : type.IsEnum ? Enum.ToObject(type, arguments.Whole(Name)!.Value) : Convert.ChangeType(arguments.Number(Name)!.Value, type, CultureInfo.InvariantCulture));
    }
}
