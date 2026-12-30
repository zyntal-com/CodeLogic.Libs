using System.Globalization;
using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Management;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Devices;

/// <summary>The contracts of <see cref="IDeviceCapability"/> as the Z-Wave specification has them, for any device.</summary>
internal static class ZWaveCapabilities
{
    /// <summary>What an endpoint of a node can do, by its command classes.</summary>
    public static IEnumerable<IDeviceCapability> Of(ZWaveLink link, byte endpoint)
    {
        var node = link.Node;
        bool Has(CommandClasses cc) => node.Supports(cc, endpoint);
        if (Has(CommandClasses.WindowCovering) && WindowCover.ParameterOf(node, endpoint) is { } parameter) yield return new WindowCover(link, endpoint, parameter);
        else if (Has(CommandClasses.MultilevelSwitch))
        {
            if (IsMotor(node, endpoint)) yield return new MotorCover(link, endpoint);
            else yield return new Dimmer(link, endpoint);
        }
        else if (Has(CommandClasses.BinarySwitch)) yield return KeepsStatus(node, endpoint) ? new Status(link, endpoint) : new OnOff(link, endpoint);
        if (Has(CommandClasses.BarrierOperator)) yield return new Barrier(link, endpoint);
        if (Has(CommandClasses.ColorSwitch)) yield return new ColorLight(link, endpoint);
        if (Has(CommandClasses.ThermostatSetpoint)) yield return new Thermostat(link, endpoint);
        if (Has(CommandClasses.DoorLock)) yield return new DoorLock(link, endpoint);
        else if (Has(CommandClasses.Lock)) yield return new SimpleLock(link, endpoint);
        if (Has(CommandClasses.SoundSwitch)) yield return new Siren(link, endpoint);
        if (Has(CommandClasses.Meter)) yield return new Meter(link, endpoint);
        if (Has(CommandClasses.MultilevelSensor)) yield return new Sensor(link, endpoint);
        if (Has(CommandClasses.BinarySensor) || Has(CommandClasses.Notification))
        {
            var detector = new Detector(link, endpoint);
            if (detector.Detections.Count > 0) yield return detector;
        }
        if (Has(CommandClasses.CentralScene)) yield return new Buttons(link, endpoint);
        else if (endpoint == 0 && IsKeypad(node)) yield return new Keypad(link);
        if (Has(CommandClasses.Battery)) yield return new Battery(link, endpoint);
        if (Has(CommandClasses.Indicator) && node.GetMetadata(IndicatorCc.Identify(endpoint)) is not null) yield return new Identifier(link, endpoint);
        if (link.Driver.GetAssociationGroups(node.Id, endpoint).Count > 0) yield return new Links(link, endpoint);
        if (endpoint == 0 && Has(CommandClasses.FirmwareUpdateMetaData) && link.Driver.GetFirmwareUpdateCapabilitiesCached(node.Id).FirmwareUpgradable)
            yield return new FirmwareUpdate(link);
    }

    // Notification type Access Control, and what a keypad says with it.
    internal const byte AccessControl = 6, KeypadLock = 5, KeypadUnlock = 6;

    /// <summary>The numbers of the keys of a keypad, as buttons.</summary>
    internal const int AwayKey = 1, HomeKey = 2;

    /// <summary>Whether a node takes tags or codes, and has no lock that they work.</summary>
    internal static bool IsKeypad(ZWaveNode node) => (node.Supports(CommandClasses.UserCode) || node.Supports(CommandClasses.UserCredential))
        && !node.Supports(CommandClasses.DoorLock) && !node.Supports(CommandClasses.Lock);

    /// <summary>
    /// Whether Binary Switch is no switch but something the device only remembers, e.g. a keypad that shows whether the alarm is armed. Two things must be so: it sleeps, and
    /// what sleeps could not switch when it is told to; and it says itself that it is something else than a switch (generic classes 0x10 to 0x13).
    /// </summary>
    private static bool KeepsStatus(ZWaveNode node, byte endpoint) => node.IsSleeping
        && ((endpoint == 0 ? null : node.GetValue(MultiChannelCc.EndpointDeviceClass(endpoint)) as DeviceClass?) ?? node.DeviceClass) is { Generic: not (0x10 or 0x11 or 0x12 or 0x13) };

    // Multilevel Switch devices with a motor: generic class 0x11, specific class 3 and 5 to 7.
    private static bool IsMotor(ZWaveNode node, byte endpoint) =>
        (endpoint == 0 ? node.DeviceClass : node.GetValue(MultiChannelCc.EndpointDeviceClass(endpoint)) as DeviceClass?)
            is { Generic: 0x11, Specific: 0x03 or 0x05 or 0x06 or 0x07 };

    private static Error Invalid(string message) => Error.Validation(DeviceProtocolsErrors.Invalid, message);

    // Z-Wave levels go from 0 to 99.
    private static int? ToPercent(object? value) => Number(value) is { } v ? v switch { >= 99 => 100, < 0 => 0, _ => (int)v } : null;
    private static int FromPercent(int percent) => Math.Min(percent, 99);

    private static double? Number(object? value) => value switch
    {
        null or string or bool => null,
        ThermostatSetpointValue s => s.Value,
        IConvertible c => c.ToDouble(CultureInfo.InvariantCulture),
        _ => null,
    };

    private abstract class Part(ZWaveLink link, byte endpoint)
    {
        /// <summary>The value that says how it is, or null.</summary>
        protected virtual ValueId? Main => null;
        public byte Endpoint => endpoint;
        public DateTimeOffset? UpdatedAt => Main is { } id ? UpdatedOf(id) : null;
        protected ZWaveLink Link => link;
        protected Device Device => link.Device;
        protected ZWaveNode Node => link.Node;
        protected DateTimeOffset? UpdatedOf(ValueId id) => Node.GetState(id) is { } s && s.UpdatedAt != DateTimeOffset.MinValue ? s.UpdatedAt : null;

        protected Task<Result> SetAsync(ValueId id, object value, CancellationToken ct, Duration? duration = null) =>
            link.Driver.SetValueAsync(Node.Id, id, value, duration is null ? null : new ValueSetOptions { TransitionDuration = duration }, ct);

        protected async Task<Result> SendAsync(CommandClass command, CancellationToken ct)
        {
            command.NodeId = Node.Id;
            command.EndpointIndex = endpoint;
            var r = await link.Driver.SendCommandAsync(command, null, ct).ConfigureAwait(false);
            return r.IsFailure ? r.Error! : Result.Success();
        }

        protected IEnumerable<ValueId> Ids(CommandClasses cc) => Node.Values.Keys.Concat(Node.Metadata.Keys)
            .Where(k => k.CommandClass == cc && k.Endpoint == endpoint).Distinct()
            .OrderBy(k => k.Property, StringComparer.Ordinal).ThenBy(k => k.PropertyKey, StringComparer.Ordinal);

        protected Reading Read(ValueId id)
        {
            var m = Node.GetMetadata(id);
            return new Reading(ZWaveStates.NameOf(id), m?.Label ?? id.Property, Number(Node.GetValue(id)), m?.Unit, UpdatedOf(id));
        }
    }

    private sealed class Identifier(ZWaveLink link, byte endpoint) : Part(link, endpoint), IIdentify
    {
        public Task<Result> IdentifyAsync(CancellationToken cancellationToken = default) => SetAsync(IndicatorCc.Identify(Endpoint), true, cancellationToken);
    }

    private sealed class FirmwareUpdate(ZWaveLink link) : Part(link, 0), IFirmwareUpdate
    {
        public async Task<Result> UpdateAsync(string fileName, byte[] content, byte? target = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            var image = FirmwareFile.Load(fileName, content);
            if (image.IsFailure) return image.Error!;
            var node = Node;
            void Report(ZWaveNode of, FirmwareUpdateProgress p)
            {
                if (of == node) progress?.Report(p.Progress);
            }
            Link.Driver.FirmwareUpdateProgressed += Report;
            try
            {
                var done = await Link.Driver.UpdateFirmwareAsync(node.Id, image.Value! with { FirmwareTarget = target ?? image.Value!.FirmwareTarget }, null, cancellationToken).ConfigureAwait(false);
                if (done.IsFailure) return done.Error!;
                return done.Value!.Success ? Result.Success()
                    : Error.Internal(DeviceProtocolsErrors.DeviceFailed, $"The device did not take the firmware: {done.Value.Status}.");
            }
            finally
            {
                Link.Driver.FirmwareUpdateProgressed -= Report;
            }
        }
    }

    private sealed class Links(ZWaveLink link, byte endpoint) : Part(link, endpoint), ILinks
    {
        public IReadOnlyList<LinkGroup> Groups =>
            [.. Link.Driver.GetAssociationGroups(Node.Id, Endpoint).Select(g =>
            {
                var known = Link.Part.Associations.FirstOrDefault(a => a.Group == g.Group && a.Endpoint == Endpoint);
                var lifeline = known?.IsLifeline ?? (g.Group == 1 && Node.Supports(CommandClasses.ZWavePlusInfo));
                var label = known?.Label ?? g.Name ?? (lifeline ? "Lifeline" : $"Group {g.Group}");
                return new LinkGroup(g.Group, label, g.MaxDestinations > 0 ? g.MaxDestinations : known?.MaxNodes ?? 0, lifeline,
                    [.. g.Destinations.Select(TargetOf)]);
            })];

        private LinkTarget TargetOf(AssociationDestination d)
        {
            Device? device = null;
            if (d.NodeId != Link.Driver.Context.OwnNodeId && Link.Driver.Nodes.TryGetValue(d.NodeId, out var node)) device = Link.Driver.GetDevice(node);
            var name = d.NodeId == Link.Driver.Context.OwnNodeId ? "This controller" : device?.Name ?? $"Node {d.NodeId}";
            if (device is not null && d.Endpoint is > 0 and { } e) name = $"{name}, {device.NameOfEndpoint(e)}";
            return new LinkTarget(d.NodeId.ToString(CultureInfo.InvariantCulture), device, d.Endpoint, name);
        }

        private Result<AssociationDestination> DestinationOf(Device target, byte? targetEndpoint)
        {
            ArgumentNullException.ThrowIfNull(target);
            return target.Link is ZWaveLink other && ReferenceEquals(other.Driver, Link.Driver) && other.Node.Id <= AssociationCc.MaxNodeId
                ? new AssociationDestination((byte)other.Node.Id, targetEndpoint)
                : Error.Validation(DeviceProtocolsErrors.Invalid, $"{Device.Name} can only control devices of its own Z-Wave network.");
        }

        public Result CanLink(int group, Device target, byte? targetEndpoint = null)
        {
            var destination = DestinationOf(target, targetEndpoint);
            if (destination.IsFailure) return destination.Error!;
            var check = Link.Driver.CheckAssociation(Node.Id, Endpoint, group, destination.Value!);
            if (check.IsFailure) return check.Error!;
            return check.Value == AssociationCheck.Ok
                ? Result.Success()
                : Error.Validation(DeviceProtocolsErrors.Invalid, $"{Device.Name} cannot control {target.Name}: {ZWaveDriver.Why(check.Value)}");
        }

        public async Task<Result> LinkAsync(int group, Device target, byte? targetEndpoint = null, CancellationToken cancellationToken = default)
        {
            var destination = DestinationOf(target, targetEndpoint);
            if (destination.IsFailure) return destination.Error!;
            return await Link.Driver.AddAssociationsAsync(Node.Id, Endpoint, group, [destination.Value!], cancellationToken).ConfigureAwait(false);
        }

        public async Task<Result> UnlinkAsync(int group, LinkTarget target, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(target);
            if (!byte.TryParse(target.Address, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                return Error.Validation(DeviceProtocolsErrors.Invalid, $"\"{target.Address}\" is no Z-Wave node.");
            return await Link.Driver.RemoveAssociationsAsync(Node.Id, Endpoint, group, [new AssociationDestination(id, target.Endpoint)], cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private sealed class OnOff(ZWaveLink link, byte endpoint) : Part(link, endpoint), ISwitch
    {
        protected override ValueId? Main => BinarySwitchCc.CurrentValue(Endpoint);
        public bool? IsOn => Node.GetValue(BinarySwitchCc.CurrentValue(Endpoint)) as bool?;
        public Task<Result> TurnOnAsync(CancellationToken cancellationToken = default) => SetAsync(BinarySwitchCc.TargetValue(Endpoint), true, cancellationToken);
        public Task<Result> TurnOffAsync(CancellationToken cancellationToken = default) => SetAsync(BinarySwitchCc.TargetValue(Endpoint), false, cancellationToken);
    }

    private sealed class Status(ZWaveLink link, byte endpoint) : Part(link, endpoint), IStatus
    {
        private readonly StatusText _text = link.Part.StatusText;
        protected override ValueId? Main => BinarySwitchCc.CurrentValue(Endpoint);
        public string Name => _text.Name;
        public string ActiveText => _text.Active;
        public string InactiveText => _text.Inactive;
        public bool? IsActive => Node.GetValue(BinarySwitchCc.CurrentValue(Endpoint)) as bool?;
        public Task<Result> SetAsync(bool active, CancellationToken cancellationToken = default) => SetAsync(BinarySwitchCc.TargetValue(Endpoint), active, cancellationToken);
    }

    private sealed class Dimmer(ZWaveLink link, byte endpoint) : Part(link, endpoint), IDimmer
    {
        protected override ValueId? Main => MultilevelSwitchCc.CurrentValue(Endpoint);
        public int? Level => ToPercent(Node.GetValue(MultilevelSwitchCc.CurrentValue(Endpoint)));
        public bool? IsOn => Level is { } l ? l > 0 : null;

        // 255: the level it had before.
        public Task<Result> TurnOnAsync(CancellationToken cancellationToken = default) => SetAsync(MultilevelSwitchCc.TargetValue(Endpoint), 255, cancellationToken);
        public Task<Result> TurnOffAsync(CancellationToken cancellationToken = default) => SetAsync(MultilevelSwitchCc.TargetValue(Endpoint), 0, cancellationToken);
        public Task<Result> SetLevelAsync(int level, TimeSpan? duration = null, CancellationToken cancellationToken = default) => level is < 0 or > 100
            ? Task.FromResult<Result>(Invalid($"The level must be between 0 and 100, got {level}."))
            : SetAsync(MultilevelSwitchCc.TargetValue(Endpoint), FromPercent(level), cancellationToken, duration is { } d ? Duration.FromTime(d) : null);
    }

    private sealed class MotorCover(ZWaveLink link, byte endpoint) : Part(link, endpoint), ICover
    {
        protected override ValueId? Main => MultilevelSwitchCc.CurrentValue(Endpoint);
        public int? Position => ToPercent(Node.GetValue(MultilevelSwitchCc.CurrentValue(Endpoint)));
        public Task<Result> OpenAsync(CancellationToken cancellationToken = default) => SetPositionAsync(100, cancellationToken);
        public Task<Result> CloseAsync(CancellationToken cancellationToken = default) => SetPositionAsync(0, cancellationToken);
        public Task<Result> StopAsync(CancellationToken cancellationToken = default) => SendAsync(new MultilevelSwitchStopLevelChange(), cancellationToken);
        public Task<Result> SetPositionAsync(int position, CancellationToken cancellationToken = default) => position is < 0 or > 100
            ? Task.FromResult<Result>(Invalid($"The position must be between 0 and 100, got {position}."))
            : SetAsync(MultilevelSwitchCc.TargetValue(Endpoint), FromPercent(position), cancellationToken);
    }

    private sealed class WindowCover(ZWaveLink link, byte endpoint, int parameter) : Part(link, endpoint), ICover
    {
        // The bottom edge first, then the other edges; the angle of slats only when there is nothing else.
        private static readonly int[] Preferred = [13, 11, 1, 3, 5, 7, 9, 15, 17, 19, 21, 23];

        public static int? ParameterOf(ZWaveNode node, byte endpoint)
        {
            if (node.GetValue(WindowCoveringCc.SupportedParameters(endpoint)) is not System.Collections.IEnumerable all) return null;
            var numbers = all.Cast<object>().Select(o => Convert.ToInt32(o, CultureInfo.InvariantCulture)).ToHashSet();
            return Preferred.Where(numbers.Contains).Cast<int?>().FirstOrDefault()
                ?? Preferred.Select(p => p - 1).Where(numbers.Contains).Cast<int?>().FirstOrDefault();
        }

        protected override ValueId? Main => WindowCoveringCc.CurrentValue(parameter, Endpoint);
        private bool HasPosition => WindowCoveringCc.HasPosition(parameter);

        public int? Position => ToPercent(Node.GetValue(WindowCoveringCc.CurrentValue(parameter, Endpoint)));
        public Task<Result> OpenAsync(CancellationToken cancellationToken = default) => MoveAsync(true, cancellationToken);
        public Task<Result> CloseAsync(CancellationToken cancellationToken = default) => MoveAsync(false, cancellationToken);
        public Task<Result> StopAsync(CancellationToken cancellationToken = default) => SetAsync(WindowCoveringCc.LevelChangeUp(parameter, Endpoint), false, cancellationToken);
        public Task<Result> SetPositionAsync(int position, CancellationToken cancellationToken = default) =>
            position is < 0 or > 100 ? Task.FromResult<Result>(Invalid($"The position must be between 0 and 100, got {position}."))
            : !HasPosition ? Task.FromResult<Result>(Error.Conflict(DeviceProtocolsErrors.NotSupported, "This cover does not know its position; it can only open, close and stop."))
            : SetAsync(WindowCoveringCc.TargetValue(parameter, Endpoint), FromPercent(position), cancellationToken);

        private Task<Result> MoveAsync(bool open, CancellationToken ct) => HasPosition ? SetPositionAsync(open ? 100 : 0, ct)
            : SetAsync(open ? WindowCoveringCc.LevelChangeUp(parameter, Endpoint) : WindowCoveringCc.LevelChangeDown(parameter, Endpoint), true, ct);
    }

    private sealed class Barrier(ZWaveLink link, byte endpoint) : Part(link, endpoint), ICover
    {
        protected override ValueId? Main => BarrierOperatorCc.CurrentState(Endpoint);

        // The state is 0 (closed) or 255 (open), and others while it moves.
        public int? Position => ToPercent(Node.GetValue(BarrierOperatorCc.Position(Endpoint)))
            ?? Number(Node.GetValue(BarrierOperatorCc.CurrentState(Endpoint))) switch { 0 => 0, 255 => 100, _ => null };
        public Task<Result> OpenAsync(CancellationToken cancellationToken = default) => SetAsync(BarrierOperatorCc.TargetState(Endpoint), 255, cancellationToken);
        public Task<Result> CloseAsync(CancellationToken cancellationToken = default) => SetAsync(BarrierOperatorCc.TargetState(Endpoint), 0, cancellationToken);
        public Task<Result> StopAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<Result>(Error.Conflict(DeviceProtocolsErrors.NotSupported, "This door cannot be stopped from here."));
        public Task<Result> SetPositionAsync(int position, CancellationToken cancellationToken = default) => position switch
        {
            0 => CloseAsync(cancellationToken),
            100 => OpenAsync(cancellationToken),
            _ => Task.FromResult<Result>(Error.Conflict(DeviceProtocolsErrors.NotSupported, "This door can only be opened (100) and closed (0).")),
        };
    }

    private sealed class ColorLight(ZWaveLink link, byte endpoint) : Part(link, endpoint), IColorLight
    {
        public string? Color => Node.GetValue(ColorSwitchCc.HexColorValue(Endpoint)) as string;

        public Task<Result> SetColorAsync(string color, CancellationToken cancellationToken = default)
        {
            var hex = color?.TrimStart('#');
            return hex is not { Length: 6 } || !hex.All(char.IsAsciiHexDigit)
                ? Task.FromResult<Result>(Invalid($"A colour is six hexadecimal digits, e.g. ff8800, got \"{color}\"."))
                : SetAsync(ColorSwitchCc.HexColorValue(Endpoint), hex, cancellationToken);
        }
    }

    private sealed class Thermostat(ZWaveLink link, byte endpoint) : Part(link, endpoint), IThermostat
    {
        // Setpoints have the number of their mode (heat 1, cool 2, energy saving 11 ...). Another mode uses the first one.
        private ValueId Setpoint
        {
            get
            {
                var all = Ids(CommandClasses.ThermostatSetpoint).Where(k => k.Property == "setpoint").ToList();
                var ofMode = Mode is { } m ? ThermostatSetpointCc.Setpoint((int)m, Endpoint) : default;
                var heating = ThermostatSetpointCc.Setpoint(1, Endpoint);
                return all.Contains(ofMode) ? ofMode : all.Count == 0 || all.Contains(heating) ? heating : all[0];
            }
        }

        protected override ValueId? Main => Setpoint;
        private ValueMetadata? Metadata => Node.GetMetadata(Setpoint);

        public double? Temperature => Number(Node.GetValue(MultilevelSensorCc.SensorValue(1, Endpoint)) ?? Node.GetValue(MultilevelSensorCc.SensorValue(1)));
        public double? TargetTemperature => Number(Node.GetValue(Setpoint));
        public string? Unit => Metadata?.Unit;
        public double? Min => Metadata?.Min;
        public double? Max => Metadata?.Max;
        public long? Mode => (long?)Number(Node.GetValue(ThermostatModeCc.Mode(Endpoint)));
        public IReadOnlyDictionary<long, string> Modes => Node.GetMetadata(ThermostatModeCc.Mode(Endpoint))?.States ?? new Dictionary<long, string>();

        public Task<Result> SetTemperatureAsync(double temperature, CancellationToken cancellationToken = default) =>
            temperature < Min || temperature > Max || !double.IsFinite(temperature)
                ? Task.FromResult<Result>(Invalid(string.Create(CultureInfo.InvariantCulture, $"The temperature must be between {Min} and {Max}, got {temperature}.")))
                : SetAsync(Setpoint, temperature, cancellationToken);

        public Task<Result> SetModeAsync(long mode, CancellationToken cancellationToken = default) => Modes.ContainsKey(mode)
            ? SetAsync(ThermostatModeCc.Mode(Endpoint), (int)mode, cancellationToken)
            : Task.FromResult<Result>(Invalid(Modes.Count == 0 ? "This thermostat has no modes." : $"The thermostat has no mode {mode}."));
    }

    private sealed class DoorLock(ZWaveLink link, byte endpoint) : Part(link, endpoint), ILock
    {
        protected override ValueId? Main => DoorLockCc.CurrentMode(Endpoint);
        public bool? IsLocked => Node.GetValue(DoorLockCc.CurrentMode(Endpoint)) is { } v
            ? Convert.ToInt32(v, CultureInfo.InvariantCulture) switch { 0xFF => true, 0xFE => null, _ => false } : null;
        public Task<Result> LockAsync(CancellationToken cancellationToken = default) => SetAsync(DoorLockCc.TargetMode(Endpoint), 0xFF, cancellationToken);
        public Task<Result> UnlockAsync(CancellationToken cancellationToken = default) => SetAsync(DoorLockCc.TargetMode(Endpoint), 0x00, cancellationToken);
    }

    private sealed class SimpleLock(ZWaveLink link, byte endpoint) : Part(link, endpoint), ILock
    {
        public bool? IsLocked => Node.GetValue(LockCc.Locked(Endpoint)) as bool?;
        public Task<Result> LockAsync(CancellationToken cancellationToken = default) => SetAsync(LockCc.Locked(Endpoint), true, cancellationToken);
        public Task<Result> UnlockAsync(CancellationToken cancellationToken = default) => SetAsync(LockCc.Locked(Endpoint), false, cancellationToken);
    }

    private sealed class Siren(ZWaveLink link, byte endpoint) : Part(link, endpoint), ISiren
    {
        public IReadOnlyDictionary<long, string> Tones => Ids(CommandClasses.SoundSwitch).Where(k => k.Property == "toneName" && k.PropertyKey is not null)
            .Select(k => (Tone: long.Parse(k.PropertyKey!, CultureInfo.InvariantCulture), Name: Node.GetValue(k) as string)).OrderBy(t => t.Tone)
            .ToDictionary(t => t.Tone, t => t.Name ?? $"Tone {t.Tone}");
        public bool? IsPlaying => Number(Node.GetValue(SoundSwitchCc.ToneIdValue(Endpoint))) is { } t ? t > 0 : null;

        // 255: the default tone.
        public Task<Result> PlayAsync(int? tone = null, CancellationToken cancellationToken = default) => tone is < 1 or > 255
            ? Task.FromResult<Result>(Invalid($"There is no tone {tone}."))
            : SetAsync(SoundSwitchCc.ToneIdValue(Endpoint), tone ?? 255, cancellationToken);
        public Task<Result> StopAsync(CancellationToken cancellationToken = default) => SetAsync(SoundSwitchCc.ToneIdValue(Endpoint), 0, cancellationToken);
    }

    private sealed class Meter(ZWaveLink link, byte endpoint) : Part(link, endpoint), IMeter
    {
        // By unit. A second value with the same unit (e.g. produced instead of consumed) keeps its long name.
        public IReadOnlyList<Reading> Readings
        {
            get
            {
                var seen = new HashSet<string?>();
                return [.. Ids(CommandClasses.Meter).Where(k => k.Property == "value").Select(Read).Select(r => r with { State = seen.Add(r.Unit) && ZWaveStates.OfUnit(r.Unit) is { } name ? name : ZWaveStates.Camel(r.Name) })];
            }
        }
        public double? Power => Readings.FirstOrDefault(r => r.Unit == "W")?.Value;
        public double? Energy => Readings.FirstOrDefault(r => r.Unit == "kWh")?.Value;
        public Task<Result> ResetAsync(CancellationToken cancellationToken = default) => Node.GetValue(MeterCc.SupportsReset(Endpoint)) is true
            ? SetAsync(MeterCc.ResetAll(Endpoint), true, cancellationToken)
            : Task.FromResult<Result>(Error.Conflict(DeviceProtocolsErrors.NotSupported, "This meter cannot be set to zero."));
    }

    private sealed class Sensor(ZWaveLink link, byte endpoint) : Part(link, endpoint), ISensor
    {
        public IReadOnlyList<Reading> Readings =>
            [.. Ids(CommandClasses.MultilevelSensor).Where(k => !k.Property.StartsWith("supported", StringComparison.Ordinal)).Select(Read)];
    }

    private sealed class Detector(ZWaveLink link, byte endpoint) : Part(link, endpoint), IDetector
    {
        // A closed door is a state of its own, not "idle".
        private const int DoorClosed = 0x17;

        // "Any" says the same as the others together, and nothing about what it is.
        public IReadOnlyList<Detection> Detections => All() is var all && all.Any(d => d.State != ZWaveStates.Any) ? [.. all.Where(d => d.State != ZWaveStates.Any)] : all;

        private List<Detection> All() =>
        [
            .. Ids(CommandClasses.BinarySensor).Where(k => k.Property != "supportedSensorTypes")
                .Select(k => new Detection(ZWaveStates.NameOf(k), Node.GetMetadata(k)?.Label ?? k.Property, Node.GetValue(k) as bool?, null, UpdatedOf(k))),
            .. Ids(CommandClasses.Notification).Where(k => k.PropertyKey is not null && Node.GetMetadata(k)?.States is { Count: > 0 }).Select(OfState),
        ];

        private Detection OfState(ValueId id)
        {
            var m = Node.GetMetadata(id)!;
            var value = (long?)Number(Node.GetValue(id));
            var isDoor = id.Property == "Access Control" && id.PropertyKey!.StartsWith("Door state", StringComparison.Ordinal);
            return new Detection(ZWaveStates.NameOf(id), m.Label ?? id.PropertyKey!, value is { } v ? isDoor ? v != DoorClosed : v != 0 : null,
                value is { } s ? m.States!.GetValueOrDefault(s) : null, UpdatedOf(id));
        }
    }

    private sealed class Buttons(ZWaveLink link, byte endpoint) : Part(link, endpoint), IButtons
    {
        IReadOnlyList<DeviceButton> IButtons.Buttons
        {
            get
            {
                var known = Device.Info.Buttons;
                var count = (int?)Number(Node.GetValue(CentralSceneCc.SceneCount(Endpoint))) ?? known.Select(b => b.Number).DefaultIfEmpty().Max();
                return [.. Enumerable.Range(1, count).Select(n => known.FirstOrDefault(b => b.Number == n) ?? new DeviceButton(n, $"Button {n}"))];
            }
        }
    }

    // A tag or code is used together with a key; the names are those on most keypads.
    private sealed class Keypad(ZWaveLink link) : Part(link, 0), IButtons
    {
        private static readonly DeviceButton[] Standard = [new(AwayKey, "Away", "Used with a tag or code when people leave: lock, or arm."), new(HomeKey, "Home", "Used with a tag or code when people come home: unlock, or disarm.")];
        public bool NeedsCode => true;
        IReadOnlyList<DeviceButton> IButtons.Buttons => Device.Info.Buttons is { Count: > 0 } known ? known : Standard;
    }

    private sealed class Battery(ZWaveLink link, byte endpoint) : Part(link, endpoint), IBattery
    {
        protected override ValueId? Main => BatteryCc.Level(Endpoint);
        public int? Level => (int?)Number(Node.GetValue(BatteryCc.Level(Endpoint)));
        public bool? IsLow => Node.GetValue(BatteryCc.IsLow(Endpoint)) as bool?;
    }
}

/// <summary>Which state a value of a sensor is.</summary>
internal static class ZWaveStates
{
    /// <summary>A Binary Sensor that does not say what it detects.</summary>
    public const string Any = "any";

    // Several command classes can tell the same: Binary Sensor and Notification for motion.
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Air temperature"] = StateNames.Temperature,
        ["Door/Window"] = StateNames.Door,
        ["CO"] = StateNames.CarbonMonoxide,
        ["CO2"] = StateNames.CarbonDioxide,
        ["Home Security/Motion sensor status"] = StateNames.Motion,
        ["Home Security/Cover status"] = StateNames.Tamper,
        ["Access Control/Door state"] = StateNames.Door,
        ["Water Alarm/Sensor status"] = StateNames.Water,
        ["Smoke Alarm/Sensor status"] = StateNames.Smoke,
        ["CO Alarm/Sensor status"] = StateNames.CarbonMonoxide,
        ["CO2 Alarm/Sensor status"] = StateNames.CarbonDioxide,
        ["Heat Alarm/Heat sensor status"] = StateNames.Heat,
    };

    public static string NameOf(ValueId id)
    {
        // The key of a notification is its variable; those of other values say how they were measured.
        var source = id is { CommandClass: CommandClasses.Notification, PropertyKey: { } variable } ? $"{id.Property}/{variable}" : id.Property;
        return Known.GetValueOrDefault(source) ?? Camel(source);
    }

    public static string? OfUnit(string? unit) => unit switch { "W" => StateNames.Power, "kWh" => StateNames.Energy, "V" => StateNames.Voltage, "A" => StateNames.Current, _ => null };

    /// <summary>"Relative humidity" as "relativeHumidity".</summary>
    public static string Camel(string text)
    {
        var s = new System.Text.StringBuilder();
        var up = false;
        foreach (var ch in text)
        {
            if (!char.IsAsciiLetterOrDigit(ch)) { up = s.Length > 0; continue; }
            s.Append(up ? char.ToUpperInvariant(ch) : s.Length == 0 ? char.ToLowerInvariant(ch) : ch);
            up = false;
        }
        return s.Length == 0 ? "value" : s.ToString();
    }
}
