using System.Globalization;
using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Application;
using CL.Domotics.Protocols.ZWave.Cc.Encapsulation;
using CL.Domotics.Protocols.ZWave.Cc.Management;
using CL.Domotics.Protocols.ZWave.Cc.Specialized;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Nodes;
using CodeLogic.Core.Results;

namespace CL.Domotics.Protocols.ZWave.Devices;

/// <summary>The contracts of <see cref="IDeviceCapability"/> as the Z-Wave specification has them, for any device.</summary>
internal static class GenericCapabilities
{
    /// <summary>What an endpoint of a node can do, by its command classes.</summary>
    public static IEnumerable<IDeviceCapability> Of(Device device, byte endpoint)
    {
        var node = device.Node;
        bool Has(CommandClasses cc) => node.Supports(cc, endpoint);
        if (Has(CommandClasses.WindowCovering) && WindowCover.ParameterOf(node, endpoint) is { } parameter) yield return new WindowCover(device, endpoint, parameter);
        else if (Has(CommandClasses.MultilevelSwitch))
        {
            if (IsMotor(node, endpoint)) yield return new MotorCover(device, endpoint);
            else yield return new Dimmer(device, endpoint);
        }
        else if (Has(CommandClasses.BinarySwitch)) yield return new OnOff(device, endpoint);
        if (Has(CommandClasses.BarrierOperator)) yield return new Barrier(device, endpoint);
        if (Has(CommandClasses.ColorSwitch)) yield return new ColorLight(device, endpoint);
        if (Has(CommandClasses.ThermostatSetpoint)) yield return new Thermostat(device, endpoint);
        if (Has(CommandClasses.DoorLock)) yield return new DoorLock(device, endpoint);
        else if (Has(CommandClasses.Lock)) yield return new SimpleLock(device, endpoint);
        if (Has(CommandClasses.SoundSwitch)) yield return new Siren(device, endpoint);
        if (Has(CommandClasses.Meter)) yield return new Meter(device, endpoint);
        if (Has(CommandClasses.MultilevelSensor)) yield return new Sensor(device, endpoint);
        if (Has(CommandClasses.BinarySensor) || Has(CommandClasses.Notification))
        {
            var detector = new Detector(device, endpoint);
            if (detector.Detections.Count > 0) yield return detector;
        }
        if (Has(CommandClasses.CentralScene)) yield return new Buttons(device, endpoint);
        if (Has(CommandClasses.Battery)) yield return new Battery(device, endpoint);
    }

    // Multilevel Switch devices with a motor: generic class 0x11, specific class 3 and 5 to 7.
    private static bool IsMotor(ZWaveNode node, byte endpoint) =>
        (endpoint == 0 ? node.DeviceClass : node.GetValue(MultiChannelCc.EndpointDeviceClass(endpoint)) as DeviceClass?)
            is { Generic: 0x11, Specific: 0x03 or 0x05 or 0x06 or 0x07 };

    private static Error Invalid(string message) => Error.Validation(ZWaveErrors.PayloadInvalid, message);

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

    /// <summary>A contract that follows from command classes.</summary>
    internal interface IPart
    {
        /// <summary>The value that says how it is, or null.</summary>
        ValueId? Main { get; }
    }

    private abstract class Part(Device device, byte endpoint) : IPart
    {
        public virtual ValueId? Main => null;
        public byte Endpoint => endpoint;
        protected Device Device => device;
        protected ZWaveNode Node => device.Node;

        protected Task<Result> SetAsync(ValueId id, object value, CancellationToken ct, Duration? duration = null) =>
            device.DriverOfNode.SetValueAsync(Node.Id, id, value, duration is null ? null : new ValueSetOptions { TransitionDuration = duration }, ct);

        protected async Task<Result> SendAsync(CommandClass command, CancellationToken ct)
        {
            command.NodeId = Node.Id;
            command.EndpointIndex = endpoint;
            var r = await device.DriverOfNode.SendCommandAsync(command, null, ct).ConfigureAwait(false);
            return r.IsFailure ? r.Error! : Result.Success();
        }

        protected IEnumerable<ValueId> Ids(CommandClasses cc) => Node.Values.Keys.Concat(Node.Metadata.Keys)
            .Where(k => k.CommandClass == cc && k.Endpoint == endpoint).Distinct()
            .OrderBy(k => k.Property, StringComparer.Ordinal).ThenBy(k => k.PropertyKey, StringComparer.Ordinal);

        protected Reading Read(ValueId id)
        {
            var m = Node.GetMetadata(id);
            return new Reading(id, m?.Label ?? id.Property, Number(Node.GetValue(id)), m?.Unit);
        }
    }

    private sealed class OnOff(Device device, byte endpoint) : Part(device, endpoint), ISwitch
    {
        public override ValueId? Main => BinarySwitchCc.CurrentValue(Endpoint);
        public bool? IsOn => Node.GetValue(BinarySwitchCc.CurrentValue(Endpoint)) as bool?;
        public Task<Result> TurnOnAsync(CancellationToken cancellationToken = default) => SetAsync(BinarySwitchCc.TargetValue(Endpoint), true, cancellationToken);
        public Task<Result> TurnOffAsync(CancellationToken cancellationToken = default) => SetAsync(BinarySwitchCc.TargetValue(Endpoint), false, cancellationToken);
    }

    private sealed class Dimmer(Device device, byte endpoint) : Part(device, endpoint), IDimmer
    {
        public override ValueId? Main => MultilevelSwitchCc.CurrentValue(Endpoint);
        public int? Level => ToPercent(Node.GetValue(MultilevelSwitchCc.CurrentValue(Endpoint)));
        public bool? IsOn => Level is { } l ? l > 0 : null;

        // 255: the level it had before.
        public Task<Result> TurnOnAsync(CancellationToken cancellationToken = default) => SetAsync(MultilevelSwitchCc.TargetValue(Endpoint), 255, cancellationToken);
        public Task<Result> TurnOffAsync(CancellationToken cancellationToken = default) => SetAsync(MultilevelSwitchCc.TargetValue(Endpoint), 0, cancellationToken);
        public Task<Result> SetLevelAsync(int level, TimeSpan? duration = null, CancellationToken cancellationToken = default) => level is < 0 or > 100
            ? Task.FromResult<Result>(Invalid($"The level must be between 0 and 100, got {level}."))
            : SetAsync(MultilevelSwitchCc.TargetValue(Endpoint), FromPercent(level), cancellationToken, duration is { } d ? Duration.FromTime(d) : null);
    }

    private sealed class MotorCover(Device device, byte endpoint) : Part(device, endpoint), ICover
    {
        public override ValueId? Main => MultilevelSwitchCc.CurrentValue(Endpoint);
        public int? Position => ToPercent(Node.GetValue(MultilevelSwitchCc.CurrentValue(Endpoint)));
        public Task<Result> OpenAsync(CancellationToken cancellationToken = default) => SetPositionAsync(100, cancellationToken);
        public Task<Result> CloseAsync(CancellationToken cancellationToken = default) => SetPositionAsync(0, cancellationToken);
        public Task<Result> StopAsync(CancellationToken cancellationToken = default) => SendAsync(new MultilevelSwitchStopLevelChange(), cancellationToken);
        public Task<Result> SetPositionAsync(int position, CancellationToken cancellationToken = default) => position is < 0 or > 100
            ? Task.FromResult<Result>(Invalid($"The position must be between 0 and 100, got {position}."))
            : SetAsync(MultilevelSwitchCc.TargetValue(Endpoint), FromPercent(position), cancellationToken);
    }

    private sealed class WindowCover(Device device, byte endpoint, int parameter) : Part(device, endpoint), ICover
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

        public override ValueId? Main => WindowCoveringCc.CurrentValue(parameter, Endpoint);
        private bool HasPosition => WindowCoveringCc.HasPosition(parameter);

        public int? Position => ToPercent(Node.GetValue(WindowCoveringCc.CurrentValue(parameter, Endpoint)));
        public Task<Result> OpenAsync(CancellationToken cancellationToken = default) => MoveAsync(true, cancellationToken);
        public Task<Result> CloseAsync(CancellationToken cancellationToken = default) => MoveAsync(false, cancellationToken);
        public Task<Result> StopAsync(CancellationToken cancellationToken = default) => SetAsync(WindowCoveringCc.LevelChangeUp(parameter, Endpoint), false, cancellationToken);
        public Task<Result> SetPositionAsync(int position, CancellationToken cancellationToken = default) =>
            position is < 0 or > 100 ? Task.FromResult<Result>(Invalid($"The position must be between 0 and 100, got {position}."))
            : !HasPosition ? Task.FromResult<Result>(Error.Conflict(ZWaveErrors.NotSupported, "This cover does not know its position; it can only open, close and stop."))
            : SetAsync(WindowCoveringCc.TargetValue(parameter, Endpoint), FromPercent(position), cancellationToken);

        private Task<Result> MoveAsync(bool open, CancellationToken ct) => HasPosition ? SetPositionAsync(open ? 100 : 0, ct)
            : SetAsync(open ? WindowCoveringCc.LevelChangeUp(parameter, Endpoint) : WindowCoveringCc.LevelChangeDown(parameter, Endpoint), true, ct);
    }

    private sealed class Barrier(Device device, byte endpoint) : Part(device, endpoint), ICover
    {
        public override ValueId? Main => BarrierOperatorCc.CurrentState(Endpoint);

        // The state is 0 (closed) or 255 (open), and others while it moves.
        public int? Position => ToPercent(Node.GetValue(BarrierOperatorCc.Position(Endpoint)))
            ?? Number(Node.GetValue(BarrierOperatorCc.CurrentState(Endpoint))) switch { 0 => 0, 255 => 100, _ => null };
        public Task<Result> OpenAsync(CancellationToken cancellationToken = default) => SetAsync(BarrierOperatorCc.TargetState(Endpoint), 255, cancellationToken);
        public Task<Result> CloseAsync(CancellationToken cancellationToken = default) => SetAsync(BarrierOperatorCc.TargetState(Endpoint), 0, cancellationToken);
        public Task<Result> StopAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<Result>(Error.Conflict(ZWaveErrors.NotSupported, "This door cannot be stopped from here."));
        public Task<Result> SetPositionAsync(int position, CancellationToken cancellationToken = default) => position switch
        {
            0 => CloseAsync(cancellationToken),
            100 => OpenAsync(cancellationToken),
            _ => Task.FromResult<Result>(Error.Conflict(ZWaveErrors.NotSupported, "This door can only be opened (100) and closed (0).")),
        };
    }

    private sealed class ColorLight(Device device, byte endpoint) : Part(device, endpoint), IColorLight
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

    private sealed class Thermostat(Device device, byte endpoint) : Part(device, endpoint), IThermostat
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

        public override ValueId? Main => Setpoint;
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

    private sealed class DoorLock(Device device, byte endpoint) : Part(device, endpoint), ILock
    {
        public override ValueId? Main => DoorLockCc.CurrentMode(Endpoint);
        public bool? IsLocked => Node.GetValue(DoorLockCc.CurrentMode(Endpoint)) is { } v
            ? Convert.ToInt32(v, CultureInfo.InvariantCulture) switch { 0xFF => true, 0xFE => null, _ => false } : null;
        public Task<Result> LockAsync(CancellationToken cancellationToken = default) => SetAsync(DoorLockCc.TargetMode(Endpoint), 0xFF, cancellationToken);
        public Task<Result> UnlockAsync(CancellationToken cancellationToken = default) => SetAsync(DoorLockCc.TargetMode(Endpoint), 0x00, cancellationToken);
    }

    private sealed class SimpleLock(Device device, byte endpoint) : Part(device, endpoint), ILock
    {
        public bool? IsLocked => Node.GetValue(LockCc.Locked(Endpoint)) as bool?;
        public Task<Result> LockAsync(CancellationToken cancellationToken = default) => SetAsync(LockCc.Locked(Endpoint), true, cancellationToken);
        public Task<Result> UnlockAsync(CancellationToken cancellationToken = default) => SetAsync(LockCc.Locked(Endpoint), false, cancellationToken);
    }

    private sealed class Siren(Device device, byte endpoint) : Part(device, endpoint), ISiren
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

    private sealed class Meter(Device device, byte endpoint) : Part(device, endpoint), IMeter
    {
        public IReadOnlyList<Reading> Readings => [.. Ids(CommandClasses.Meter).Where(k => k.Property == "value").Select(Read)];
        public double? Power => Readings.FirstOrDefault(r => r.Unit == "W")?.Value;
        public double? Energy => Readings.FirstOrDefault(r => r.Unit == "kWh")?.Value;
        public Task<Result> ResetAsync(CancellationToken cancellationToken = default) => Node.GetValue(MeterCc.SupportsReset(Endpoint)) is true
            ? SetAsync(MeterCc.ResetAll(Endpoint), true, cancellationToken)
            : Task.FromResult<Result>(Error.Conflict(ZWaveErrors.NotSupported, "This meter cannot be set to zero."));
    }

    private sealed class Sensor(Device device, byte endpoint) : Part(device, endpoint), ISensor
    {
        public IReadOnlyList<Reading> Readings =>
            [.. Ids(CommandClasses.MultilevelSensor).Where(k => !k.Property.StartsWith("supported", StringComparison.Ordinal)).Select(Read)];
    }

    private sealed class Detector(Device device, byte endpoint) : Part(device, endpoint), IDetector
    {
        // A closed door is a state of its own, not "idle".
        private const int DoorClosed = 0x17;

        public IReadOnlyList<Detection> Detections =>
        [
            .. Ids(CommandClasses.BinarySensor).Where(k => k.Property != "supportedSensorTypes")
                .Select(k => new Detection(k, Node.GetMetadata(k)?.Label ?? k.Property, Node.GetValue(k) as bool?, null)),
            .. Ids(CommandClasses.Notification).Where(k => k.PropertyKey is not null && Node.GetMetadata(k)?.States is { Count: > 0 }).Select(OfState),
        ];

        private Detection OfState(ValueId id)
        {
            var m = Node.GetMetadata(id)!;
            var value = (long?)Number(Node.GetValue(id));
            var isDoor = id.Property == "Access Control" && id.PropertyKey!.StartsWith("Door state", StringComparison.Ordinal);
            return new Detection(id, m.Label ?? id.PropertyKey!, value is { } v ? isDoor ? v != DoorClosed : v != 0 : null,
                value is { } s ? m.States!.GetValueOrDefault(s) : null);
        }
    }

    private sealed class Buttons(Device device, byte endpoint) : Part(device, endpoint), IButtons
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

    private sealed class Battery(Device device, byte endpoint) : Part(device, endpoint), IBattery
    {
        public override ValueId? Main => BatteryCc.Level(Endpoint);
        public int? Level => (int?)Number(Node.GetValue(BatteryCc.Level(Endpoint)));
        public bool? IsLow => Node.GetValue(BatteryCc.IsLow(Endpoint)) as bool?;
    }
}
