using CL.DeviceProtocols.Protocols.Zigbee.Driver;
using CL.DeviceProtocols.Protocols.Zigbee.Zcl;
using CodeLogic.Core.Results;
using S = CL.DeviceProtocols.Protocols.Zigbee.Devices.ZigbeeStandard;

namespace CL.DeviceProtocols.Protocols.Zigbee.Devices;

/// <summary>
/// The contracts of <see cref="IDeviceCapability"/>: what a product has in places of its own (<see cref="ZigbeePart"/>), and what follows from the clusters of the
/// standard, for any device. The endpoint is only told when several do the same.
/// </summary>
internal static class ZigbeeCapabilities
{
    /// <summary>What a device can do.</summary>
    public static IReadOnlyList<IDeviceCapability> Of(ZigbeeLink link)
    {
        var (node, part, quirks) = (link.Node, link.Part, link.Part.Quirks);
        var endpoints = node.Endpoints.Where(e => !quirks.IgnoredEndpoints.Contains(e.Id)).ToList();
        IEnumerable<byte> With(ushort cluster) => quirks.IgnoredClusters.Contains(cluster) ? [] : endpoints.Where(e => e.Inputs.Contains(cluster)).Select(e => e.Id);
        List<IDeviceCapability> all = [];
        // Of a kind that only one endpoint has, the endpoint is the device.
        void Add(IEnumerable<byte> with, Func<byte, byte, IDeviceCapability?> make)
        {
            var list = with.ToList();
            foreach (var e in list) if (make(e, list.Count > 1 ? e : (byte)0) is { } c) all.Add(c);
        }

        // Switches, lamps and dimmers
        foreach (var d in part.Parts<ZigbeeDimmer>()) all.Add(new OwnDimmer(link, d));
        foreach (var s in part.Parts<ZigbeeSwitch>()) all.Add(new OwnSwitch(link, s));
        var hasCover = part.Parts<ZigbeeCover>().Any() || With(S.Covering).Any();
        var hasLock = With(S.DoorLock).Any();
        if (all.Count == 0 && !hasLock) Add(With(S.OnOff).Where(e => !(hasCover && !With(S.Level).Contains(e))), (e, shown) => IsDimmer(node, e, quirks) ? new Dimmer(link, e, shown) : new OnOff(link, e, shown));
        Add(With(S.Color).Where(e => HasColor(node, e)), (e, shown) => new ColorLight(link, e, shown));
        Add(With(S.Color).Where(e => HasWhite(node, e)), (e, shown) => new WhiteLight(link, e, shown));

        // Covers, locks, thermostats and sirens
        foreach (var c in part.Parts<ZigbeeCover>()) all.Add(new OwnCover(link, c));
        if (!part.Parts<ZigbeeCover>().Any()) Add(With(S.Covering), (e, shown) => new Cover(link, e, shown));
        foreach (var l in part.Parts<ZigbeeLock>()) all.Add(new OwnLock(link, l));
        if (!part.Parts<ZigbeeLock>().Any()) Add(With(S.DoorLock), (e, shown) => new DoorLock(link, e, shown));
        foreach (var t in part.Parts<ZigbeeThermostat>()) all.Add(new OwnThermostat(link, t));
        if (!part.Parts<ZigbeeThermostat>().Any()) Add(With(S.Thermostat), (e, shown) => new Thermostat(link, e, shown));
        Add(With(S.Warning), (e, shown) => new Siren(link, e, shown));

        // What it measures and detects: together for the device, except what several endpoints have.
        var readings = part.Parts<ZigbeeReading>().Select(r => (r.Endpoint, Reading: ReadingOf(node, r))).ToList();
        var own = readings.Select(r => r.Reading.State).ToHashSet();
        readings.AddRange(Shown(endpoints.SelectMany(e => StandardReadings(node, e.Id, c => With(c).Contains(e.Id))).Where(r => !own.Contains(r.Reading.State)).ToList(), r => r.Item.State).Select(r => (r.Endpoint, Reading: r.Item)));
        foreach (var g in readings.GroupBy(r => (r.Endpoint, IsMeter: IsMeter(r.Reading.State))).OrderBy(g => g.Key.Endpoint))
        {
            IReadOnlyList<Reading> list = [.. g.Select(r => r.Reading)];
            all.Add(g.Key.IsMeter ? new Meter(g.Key.Endpoint, list) : new Sensor(g.Key.Endpoint, list));
        }
        var detections = part.Parts<ZigbeeDetection>().Select(d => (d.Endpoint, Detection: DetectionOf(node, d))).ToList();
        own = [.. detections.Select(d => d.Detection.State)];
        detections.AddRange(Shown(endpoints.SelectMany(e => StandardDetections(node, e.Id, c => With(c).Contains(e.Id), quirks)).Where(d => !own.Contains(d.Detection.State)).ToList(), d => d.Item.State).Select(d => (d.Endpoint, Detection: d.Item)));
        foreach (var g in detections.GroupBy(d => d.Endpoint).OrderBy(g => g.Key)) all.Add(new Detector(g.Key, [.. g.Select(d => d.Detection)]));

        // Buttons and the battery
        var buttons = link.Device.Info.Buttons.Count > 0 ? link.Device.Info.Buttons : link.Driver.ManufacturersOf(node).Aggregate(ZigbeeButtons.Of(node), (all, m) => m.ButtonsOf(node, all));
        if (buttons.Count > 0) all.Add(new Buttons(buttons));
        if (part.Parts<ZigbeeBattery>().FirstOrDefault() is { } battery) all.Add(new OwnBattery(node, battery));
        else if (With(S.Power).FirstOrDefault() is > 0 and var with && link.Power != PowerSource.Mains) all.Add(new Battery(node, with, quirks));
        else if (node.IsSleeping && With(S.Zone).FirstOrDefault() is > 0 and var zone) all.Add(new Battery(node, zone, quirks));
        return all;
    }

    private static IEnumerable<(byte Endpoint, T Item)> Shown<T>(List<(byte Endpoint, T Item)> all, Func<(byte Endpoint, T Item), string> state)
    {
        var several = all.GroupBy(state).Where(g => g.Select(x => x.Endpoint).Distinct().Count() > 1).Select(g => g.Key).ToHashSet();
        return all.Select(x => (several.Contains(state(x)) ? x.Endpoint : (byte)0, x.Item));
    }

    // Device IDs of the profiles Home Automation and Light Link that are lamps or dimmers. Plugs often name the level, too, and cannot do anything with it.
    private static bool IsDimmer(ZigbeeNode node, byte endpoint, ZigbeeQuirks quirks) => node.Endpoint(endpoint) is { } e && e.Inputs.Contains(S.Level)
        && (quirks.IsDimmer ?? (e.Inputs.Contains(S.Color) || e.DeviceId is 0x0101 or 0x0102 or 0x010C or 0x010D or 0x0110 or 0x0100 or 0x0200 or 0x0210 or 0x0220 or 0x0003 or 0x0004 or 0x0104));

    private static bool HasColor(ZigbeeNode node, byte e) => Number(node, e, S.Color, 0x400A) is { } can ? ((int)can & 0b1001) != 0 : node.Endpoint(e)!.DeviceId is not (0x010C or 0x0220) && Raw(node, e, S.Color, 0x0003) is not null;
    private static bool HasWhite(ZigbeeNode node, byte e) => Number(node, e, S.Color, 0x400A) is { } can ? ((int)can & 0b10000) != 0 : Raw(node, e, S.Color, 0x0007) is not null;

    private static object? Raw(ZigbeeNode node, byte e, ushort cluster, ushort id) => node.Value(new ValueKey(e, cluster, id))?.Value;
    private static double? Number(ZigbeeNode node, byte e, ushort cluster, ushort id) => ZigbeeAddress.ToNumber(Raw(node, e, cluster, id));
    private static Error Invalid(string message) => Error.Validation(DeviceProtocolsErrors.Invalid, message);
    private static Error CannotDo(string message) => Error.Conflict(DeviceProtocolsErrors.NotSupported, message);
    private static Task<Result> Fail(Error error) => Task.FromResult<Result>(error);

    // ── Reading values ──────────────────────────────────────────────────────

    private static bool IsMeter(string state) => state is StateNames.Power or StateNames.Energy or StateNames.Voltage or StateNames.Current or "producedEnergy" or "powerFactor" or "frequency" or "apparentPower" or "reactivePower"
        || state.StartsWith("power", StringComparison.Ordinal) || state.StartsWith("current", StringComparison.Ordinal) || state.StartsWith("voltage", StringComparison.Ordinal) || state.StartsWith("energy", StringComparison.Ordinal);

    private static Reading ReadingOf(ZigbeeNode node, ZigbeeReading r) => new(r.State, r.Label, r.Convert(r.Source.NumberOf(node)), r.Unit, At(node, r.Source.KeyOf(node))) { Options = r.Options };

    private static Detection DetectionOf(ZigbeeNode node, ZigbeeDetection d) => new(d.State, d.Label, d.Source.NumberOf(node) is { } n ? n == d.Active != d.IsInverted : null, null, At(node, d.Source.KeyOf(node)));

    private static DateTimeOffset? At(ZigbeeNode node, ValueKey? key) => key is { } k ? node.Value(k)?.At : null;

    private static IEnumerable<(byte Endpoint, Reading Reading)> StandardReadings(ZigbeeNode node, byte e, Func<ushort, bool> has)
    {
        (byte, Reading) Make(string state, string label, ushort cluster, ushort id, string? unit, Func<double, double> convert) =>
            (e, new Reading(state, label, Number(node, e, cluster, id) is { } n ? Math.Round(convert(n), 3) : null, unit, At(node, new ValueKey(e, cluster, id))));

        if (has(S.Temperature)) yield return Make(StateNames.Temperature, "Temperature", S.Temperature, 0, "°C", n => n / 100);
        if (has(S.Humidity)) yield return Make(StateNames.Humidity, "Humidity", S.Humidity, 0, "%", n => n / 100);
        if (has(S.Pressure)) yield return Make("pressure", "Air pressure", S.Pressure, 0, "hPa", n => n);
        // On a scale where ten times the light is 10,000 more.
        if (has(S.Illuminance)) yield return Make(StateNames.Illuminance, "Light", S.Illuminance, 0, "lx", n => n <= 0 ? 0 : Math.Round(Math.Pow(10, (n - 1) / 10000)));
        if (has(S.Flow)) yield return Make("flow", "Flow", S.Flow, 0, "m³/h", n => n / 10);
        if (has(S.SoilMoisture)) yield return Make("soilMoisture", "Soil moisture", S.SoilMoisture, 0, "%", n => n / 100);
        if (has(S.LeafWetness)) yield return Make("leafWetness", "Leaf wetness", S.LeafWetness, 0, "%", n => n / 100);
        if (has(S.CarbonDioxide)) yield return Make("carbonDioxideLevel", "Carbon dioxide", S.CarbonDioxide, 0, "ppm", n => Math.Floor(n * 1_000_000));
        if (has(S.CarbonMonoxide)) yield return Make("carbonMonoxideLevel", "Carbon monoxide", S.CarbonMonoxide, 0, "ppm", n => n * 1_000_000);
        if (has(S.Pm25)) yield return Make("pm25", "Fine dust (PM2.5)", S.Pm25, 0, "µg/m³", n => n);
        if (has(S.Formaldehyde)) yield return Make("formaldehyde", "Formaldehyde", S.Formaldehyde, 0, "ppm", n => n * 1_000_000);

        // Factors are 1 until they are known; 0 is not a factor.
        double Factor(ushort cluster, ushort times, ushort by) => (Number(node, e, cluster, times) is > 0 and var t ? t : 1) / (Number(node, e, cluster, by) is > 0 and var d ? d : 1);
        var electrical = has(S.Electrical);
        var knowsPower = electrical && Raw(node, e, S.Electrical, 0x050B) is not null;
        if (knowsPower) yield return Make(StateNames.Power, "Power", S.Electrical, 0x050B, "W", n => n * Factor(S.Electrical, 0x0604, 0x0605));
        if (has(S.Metering))
        {
            if (!knowsPower && Raw(node, e, S.Metering, 0x0400) is not null) yield return Make(StateNames.Power, "Power", S.Metering, 0x0400, "W", n => n * Factor(S.Metering, 0x0301, 0x0302) * 1000);
            yield return Make(StateNames.Energy, "Energy", S.Metering, 0x0000, "kWh", n => n * Factor(S.Metering, 0x0301, 0x0302));
        }
        if (electrical && Raw(node, e, S.Electrical, 0x0505) is not null) yield return Make(StateNames.Voltage, "Voltage", S.Electrical, 0x0505, "V", n => n * Factor(S.Electrical, 0x0600, 0x0601));
        if (electrical && Raw(node, e, S.Electrical, 0x0508) is not null) yield return Make(StateNames.Current, "Current", S.Electrical, 0x0508, "A", n => n * Factor(S.Electrical, 0x0602, 0x0603));
    }

    private static IEnumerable<(byte Endpoint, Detection Detection)> StandardDetections(ZigbeeNode node, byte e, Func<ushort, bool> has, ZigbeeQuirks quirks)
    {
        if (has(S.Occupancy)) yield return (e, new Detection(StateNames.Motion, "Motion", Number(node, e, S.Occupancy, 0) is { } o ? ((int)o & 1) != 0 : null, null, At(node, new ValueKey(e, S.Occupancy, 0))));
        if (!has(S.Zone)) yield break;
        var status = Number(node, e, S.Zone, 0x0002) is { } s ? (int?)s : null;
        var at = At(node, new ValueKey(e, S.Zone, 0x0002));
        var (state, label) = quirks.Zone is { } known ? (known, ZoneLabel(known)) : Number(node, e, S.Zone, 0x0001) switch
        {
            0x000D => (StateNames.Motion, "Motion"), 0x0015 => (StateNames.Door, "Door"), 0x0028 => (StateNames.Smoke, "Smoke"), 0x002A => (StateNames.Water, "Water"),
            0x002B => (StateNames.CarbonMonoxide, "Gas"), 0x002D => ("vibration", "Vibration"), 0x0226 => ("glassBreak", "Broken glass"), 0x002C => ("emergency", "Emergency"),
            0x010F or 0x0115 or 0x021D or 0x0225 => (null!, ""), // remotes, keypads and sirens: they have nothing to detect
            _ => ("alarm", "Alarm"),
        };
        // One of the two alarms is used, and it depends on the maker which one.
        if (state is not null) yield return (e, new Detection(state, label, status is { } a ? (a & 0b11) != 0 : null, null, at));
        if (status is { } t && (state is not null || (t & 0b100) != 0)) yield return (e, new Detection(StateNames.Tamper, "Tampering", (t & 0b100) != 0, null, at));
    }

    private static string ZoneLabel(string state) => state switch
    {
        StateNames.CarbonMonoxide => "Carbon monoxide", "vibration" => "Vibration", "gas" => "Gas", "alarm" => "Alarm", _ => char.ToUpperInvariant(state[0]) + state[1..],
    };

    // ── The contracts of the standard ───────────────────────────────────────

    private abstract class Part(ZigbeeLink link, byte real, byte shown)
    {
        public byte Endpoint => shown;
        public virtual DateTimeOffset? UpdatedAt => At(Node, new ValueKey(real, MainCluster, MainId));
        protected abstract ushort MainCluster { get; }
        protected virtual ushort MainId => 0;
        protected ZigbeeNode Node => link.Node;
        protected ZigbeeQuirks Quirks => link.Part.Quirks;
        protected double? Number(ushort cluster, ushort id) => ZigbeeCapabilities.Number(Node, real, cluster, id);

        /// <summary>Sends a command, and notes what follows from it: many devices report it late, or never.</summary>
        protected async Task<Result> SendAsync(ZclCluster cluster, string command, Dictionary<string, object?>? values, CancellationToken ct, params (ushort Cluster, ushort Id, object? Value)[] then)
        {
            var sent = await link.Driver.CommandAsync(Node, real, cluster.Id, cluster.Command(command), values, Quirks.NoAnswers ? new ZigbeeSendOptions { NoAnswer = true } : null, ct).ConfigureAwait(false);
            if (sent.IsFailure) return sent.Error!;
            if (sent.Value?.Number("status") is > 0 and var status) return Error.Conflict(ZigbeeErrors.StatusNotOk, $"The device refused it ({(ZclStatus)status}).");
            if (then.Length > 0) link.Driver.Store(Node, then.Select(t => (new ValueKey(real, t.Cluster, t.Id), t.Value)), false);
            return Result.Success();
        }

        protected Task<Result> WriteAsync(ushort cluster, ushort id, ZclType type, object value, CancellationToken ct) => link.Driver.WriteAsync(Node, real, cluster, [new(id, type, value)], null, ct);
    }

    private class OnOff(ZigbeeLink link, byte real, byte shown) : Part(link, real, shown), ISwitch
    {
        protected override ushort MainCluster => S.OnOff;
        public bool? IsOn => Number(S.OnOff, 0) is { } n ? n != 0 : null;
        public Task<Result> TurnOnAsync(CancellationToken cancellationToken = default) => SendAsync(ZclClusters.GenOnOff, "on", null, cancellationToken, (S.OnOff, 0, true));
        public Task<Result> TurnOffAsync(CancellationToken cancellationToken = default) => SendAsync(ZclClusters.GenOnOff, "off", null, cancellationToken, (S.OnOff, 0, false));
    }

    private sealed class Dimmer(ZigbeeLink link, byte real, byte shown) : OnOff(link, real, shown), IDimmer
    {
        // It keeps its brightness while it is off; for people that is 0.
        public int? Level => IsOn == false ? 0 : Number(S.Level, 0) is { } n ? n <= 0 ? 0 : Math.Clamp((int)Math.Round(n / 2.54), 1, 100) : null;

        public Task<Result> SetLevelAsync(int level, TimeSpan? duration = null, CancellationToken cancellationToken = default)
        {
            if (level is < 0 or > 100) return Fail(Invalid($"The level must be between 0 and 100, got {level}."));
            // Dimmed to 0 it would come back that dark.
            if (level == 0 && duration is null) return TurnOffAsync(cancellationToken);
            var raw = (long)Math.Round(level * 2.54);
            return SendAsync(ZclClusters.GenLevelCtrl, "moveToLevelWithOnOff", new() { ["level"] = raw, ["transtime"] = Tenths(duration) }, cancellationToken, (S.Level, 0, raw), (S.OnOff, 0, raw > 0));
        }
    }

    private static int Tenths(TimeSpan? duration) => (int)Math.Clamp((duration ?? TimeSpan.Zero).TotalSeconds * 10, 0, 65534);

    private sealed class ColorLight(ZigbeeLink link, byte real, byte shown) : Part(link, real, shown), IColorLight
    {
        protected override ushort MainCluster => S.Color;
        protected override ushort MainId => 3;
        private bool HasXy => Number(S.Color, 0x400A) is not { } can || ((int)can & 8) != 0;

        public string? Color => Number(S.Color, 8) == 2 ? null
            : HasXy ? Number(S.Color, 3) is { } x && Number(S.Color, 4) is { } y ? ColorMath.FromXy(x / 65536, y / 65536) : null
            : Number(S.Color, 0) is { } h && Number(S.Color, 1) is { } s ? ColorMath.FromHs(h / 254, s / 254) : null;

        public Task<Result> SetColorAsync(string color, CancellationToken cancellationToken = default)
        {
            if (ColorMath.Parse(color) is not { } c) return Fail(Invalid($"A colour is six hexadecimal digits, e.g. ff8800, got \"{color}\"."));
            if (!HasXy)
            {
                var (h, s) = ColorMath.ToHs(c);
                long hue = (long)Math.Round(h * 254), saturation = (long)Math.Round(s * 254);
                return SendAsync(ZclClusters.LightingColorCtrl, "moveToHueAndSaturation", new() { ["hue"] = hue, ["saturation"] = saturation, ["transtime"] = 0 }, cancellationToken, (S.Color, 0, hue), (S.Color, 1, saturation), (S.Color, 8, 0L));
            }
            var (x, y) = ColorMath.ToXy(c);
            long rawX = (long)Math.Round(x * 65535), rawY = (long)Math.Round(y * 65535);
            return SendAsync(ZclClusters.LightingColorCtrl, "moveToColor", new() { ["colorx"] = rawX, ["colory"] = rawY, ["transtime"] = 0 }, cancellationToken, (S.Color, 3, rawX), (S.Color, 4, rawY), (S.Color, 8, 1L));
        }
    }

    private sealed class WhiteLight(ZigbeeLink link, byte real, byte shown) : Part(link, real, shown), IWhiteLight
    {
        protected override ushort MainCluster => S.Color;
        protected override ushort MainId => 7;
        private static int? Kelvin(double? mired) => mired is > 0 and < 65279 ? (int)Math.Round(1_000_000 / mired.Value) : null;
        public int? ColorTemperature => Number(S.Color, 8) is 0 or 1 ? null : Kelvin(Number(S.Color, 7));
        public int? Warmest => Kelvin(Number(S.Color, 0x400C));
        public int? Coldest => Kelvin(Number(S.Color, 0x400B));

        public Task<Result> SetColorTemperatureAsync(int kelvin, CancellationToken cancellationToken = default)
        {
            if (kelvin is < 1000 or > 20000) return Fail(Invalid($"The colour temperature must be between 1000 and 20000 K, got {kelvin}."));
            var mired = Math.Round(1_000_000.0 / kelvin);
            if (Number(S.Color, 0x400B) is > 0 and var cold) mired = Math.Max(mired, cold);
            if (Number(S.Color, 0x400C) is > 0 and < 65279 and var warm) mired = Math.Min(mired, warm);
            return SendAsync(ZclClusters.LightingColorCtrl, "moveToColorTemp", new() { ["colortemp"] = (long)mired, ["transtime"] = 0 }, cancellationToken, (S.Color, 7, (long)mired), (S.Color, 8, 2L));
        }
    }

    private sealed class Cover(ZigbeeLink link, byte real, byte shown) : Part(link, real, shown), ICover
    {
        protected override ushort MainCluster => S.Covering;
        protected override ushort MainId => 8;
        // For Zigbee 100 is closed. Some makers see it the other way round.
        private double Turn(double p) => Quirks.IsCoverInverted ? p : 100 - p;
        public int? Position => Number(S.Covering, 8) is >= 0 and <= 100 and var p ? (int)Turn(p) : null;
        public Task<Result> OpenAsync(CancellationToken cancellationToken = default) => SendAsync(ZclClusters.ClosuresWindowCovering, "upOpen", null, cancellationToken);
        public Task<Result> CloseAsync(CancellationToken cancellationToken = default) => SendAsync(ZclClusters.ClosuresWindowCovering, "downClose", null, cancellationToken);
        public Task<Result> StopAsync(CancellationToken cancellationToken = default) => SendAsync(ZclClusters.ClosuresWindowCovering, "stop", null, cancellationToken);
        public Task<Result> SetPositionAsync(int position, CancellationToken cancellationToken = default) => position is < 0 or > 100
            ? Fail(Invalid($"The position must be between 0 and 100, got {position}."))
            : SendAsync(ZclClusters.ClosuresWindowCovering, "goToLiftPercentage", new() { ["percentageliftvalue"] = (long)Turn(position) }, cancellationToken);
    }

    private sealed class DoorLock(ZigbeeLink link, byte real, byte shown) : Part(link, real, shown), ILock
    {
        protected override ushort MainCluster => S.DoorLock;
        public bool? IsLocked => Number(S.DoorLock, 0) switch { 1 => true, 2 => false, _ => null };
        // It reports the new state itself, when the bolt has moved.
        public Task<Result> LockAsync(CancellationToken cancellationToken = default) => SendAsync(ZclClusters.ClosuresDoorLock, "lockDoor", new() { ["pincodevalue"] = "" }, cancellationToken);
        public Task<Result> UnlockAsync(CancellationToken cancellationToken = default) => SendAsync(ZclClusters.ClosuresDoorLock, "unlockDoor", new() { ["pincodevalue"] = "" }, cancellationToken);
    }

    private sealed class Thermostat(ZigbeeLink link, byte real, byte shown) : Part(link, real, shown), IThermostat
    {
        private const ushort Heating = 0x0012, Cooling = 0x0011;
        protected override ushort MainCluster => S.Thermostat;
        protected override ushort MainId => Setpoint;
        // Only what cools and does not heat has just the other one.
        private ushort Setpoint => Mode == 3 || (Number(S.Thermostat, Heating) is null && Number(S.Thermostat, Cooling) is not null) ? Cooling : Heating;
        private double? Degrees(ushort id) => Number(S.Thermostat, id) / 100;

        public double? Temperature => Degrees(0x0000);
        public double? TargetTemperature => Degrees(Setpoint);
        public string Unit => "°C";
        public double? Min => Degrees(0x0015) ?? Degrees(0x0003);
        public double? Max => Degrees(0x0016) ?? Degrees(0x0004);
        public long? Mode => (long?)Number(S.Thermostat, 0x001C);
        public IReadOnlyDictionary<long, string> Modes => Quirks.ThermostatModes ?? (Mode is null ? [] : Number(S.Thermostat, 0x001B) switch
        {
            0 or 1 => new Dictionary<long, string> { [0] = "Off", [3] = "Cool" },
            4 or 5 => new Dictionary<long, string> { [0] = "Off", [1] = "Auto", [3] = "Cool", [4] = "Heat" },
            _ => new Dictionary<long, string> { [0] = "Off", [4] = "Heat" },
        });

        public Task<Result> SetTemperatureAsync(double temperature, CancellationToken cancellationToken = default) => temperature < Min || temperature > Max || !double.IsFinite(temperature)
            ? Fail(Invalid(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The temperature must be between {Min} and {Max}, got {temperature}.")))
            : WriteAsync(S.Thermostat, Setpoint, ZclType.Int16, (long)Math.Round(temperature * 100), cancellationToken);

        public Task<Result> SetModeAsync(long mode, CancellationToken cancellationToken = default) => Modes.ContainsKey(mode)
            ? WriteAsync(S.Thermostat, 0x001C, ZclType.Enum8, mode, cancellationToken)
            : Fail(Invalid(Modes.Count == 0 ? "This thermostat has no modes." : $"The thermostat has no mode {mode}."));
    }

    private sealed class Siren(ZigbeeLink link, byte real, byte shown) : Part(link, real, shown), ISiren
    {
        private const int Seconds = 60;
        private const ushort Playing = 0xFFFD; // no attribute: the device does not tell it, so it is noted here
        private readonly ZigbeeLink _link = link;
        protected override ushort MainCluster => S.Warning;
        protected override ushort MainId => Playing;
        public IReadOnlyDictionary<long, string> Tones { get; } = new Dictionary<long, string> { [1] = "Burglar", [2] = "Fire", [3] = "Emergency", [4] = "Police panic", [5] = "Fire panic", [6] = "Emergency panic" };
        public bool? IsPlaying => Number(S.Warning, Playing) is not { } p ? null : p > 0 && _link.Driver.Now - UpdatedAt < TimeSpan.FromSeconds(Seconds);

        public Task<Result> PlayAsync(int? tone = null, CancellationToken cancellationToken = default) => tone is < 1 or > 6 ? Fail(Invalid($"There is no tone {tone}."))
            // The tone, the light on, and as loud as it can.
            : SendAsync(ZclClusters.SsIasWd, "startWarning", new() { ["startwarninginfo"] = (tone ?? 1) << 4 | 1 << 2 | 3, ["warningduration"] = Seconds, ["strobedutycycle"] = 50, ["strobelevel"] = 1 }, cancellationToken, (S.Warning, Playing, (long)(tone ?? 1)));
        public Task<Result> StopAsync(CancellationToken cancellationToken = default) =>
            SendAsync(ZclClusters.SsIasWd, "startWarning", new() { ["startwarninginfo"] = 0, ["warningduration"] = 0, ["strobedutycycle"] = 0, ["strobelevel"] = 0 }, cancellationToken, (S.Warning, Playing, 0L));
    }

    private sealed class Sensor(byte endpoint, IReadOnlyList<Reading> readings) : ISensor
    {
        public byte Endpoint => endpoint;
        public IReadOnlyList<Reading> Readings => readings;
    }

    private sealed class Meter(byte endpoint, IReadOnlyList<Reading> readings) : IMeter
    {
        public byte Endpoint => endpoint;
        public IReadOnlyList<Reading> Readings => readings;
        public double? Power => readings.FirstOrDefault(r => r.State == StateNames.Power)?.Value;
        public double? Energy => readings.FirstOrDefault(r => r.State == StateNames.Energy)?.Value;
        // Zigbee has no command for it.
        public Task<Result> ResetAsync(CancellationToken cancellationToken = default) => Fail(CannotDo("This meter cannot be set to zero."));
    }

    private sealed class Detector(byte endpoint, IReadOnlyList<Detection> detections) : IDetector
    {
        public byte Endpoint => endpoint;
        public IReadOnlyList<Detection> Detections => detections;
    }

    private sealed class Buttons(IReadOnlyList<DeviceButton> buttons) : IButtons
    {
        public byte Endpoint => 0;
        IReadOnlyList<DeviceButton> IButtons.Buttons => buttons;
    }

    private sealed class Battery(ZigbeeNode node, byte real, ZigbeeQuirks quirks) : IBattery
    {
        public byte Endpoint => 0;
        public DateTimeOffset? UpdatedAt => At(node, new ValueKey(real, S.Power, 0x0021)) ?? At(node, new ValueKey(real, S.Power, 0x0020));
        public int? Level => quirks.Battery is { } curve ? Number(node, real, S.Power, 0x0020) is > 0 and var v ? curve.LevelAt((int)(v * 100)) : null
            : Number(node, real, S.Power, 0x0021) is { } p ? (int)Math.Clamp(Math.Round(quirks.IsBatteryWhole ? p : p / 2), 0, 100) : null;
        // The sensor says it, too.
        public bool? IsLow => node.Endpoints.Select(e => Number(node, e.Id, S.Zone, 0x0002)).FirstOrDefault(s => s is not null) is { } status ? ((int)status & 8) != 0 : null;
    }

    // ── What a product has in places of its own ─────────────────────────────

    private abstract class Own(ZigbeeLink link)
    {
        protected ZigbeeNode Node => link.Node;
        protected Task<Result> SetAsync(ZigbeeAddress where, object value, CancellationToken ct) => where.WriteAsync(link.Driver, link.Node, value, ct);
        protected bool? IsOnAt(ZigbeeSwitch s) => s.Source.NumberOf(Node) is { } n ? n == s.On : null;
    }

    private class OwnSwitch(ZigbeeLink link, ZigbeeSwitch at) : Own(link), ISwitch
    {
        public byte Endpoint => at.Endpoint;
        public DateTimeOffset? UpdatedAt => At(Node, at.Source.KeyOf(Node));
        public bool? IsOn => IsOnAt(at);
        public Task<Result> TurnOnAsync(CancellationToken cancellationToken = default) => SetAsync(at.Source, at.On, cancellationToken);
        public Task<Result> TurnOffAsync(CancellationToken cancellationToken = default) => SetAsync(at.Source, at.Off, cancellationToken);
    }

    private sealed class OwnDimmer(ZigbeeLink link, ZigbeeDimmer at) : OwnSwitch(link, at.Switch), IDimmer
    {
        public int? Level => IsOn == false ? 0 : at.Level.NumberOf(Node) is { } n ? n <= 0 ? 0 : Math.Clamp((int)Math.Round(n * 100 / at.Max), 1, 100) : null;

        public async Task<Result> SetLevelAsync(int level, TimeSpan? duration = null, CancellationToken cancellationToken = default)
        {
            if (level is < 0 or > 100) return Invalid($"The level must be between 0 and 100, got {level}.");
            if (level == 0) return await TurnOffAsync(cancellationToken).ConfigureAwait(false);
            var set = await SetAsync(at.Level, (long)Math.Round(level * at.Max / 100.0), cancellationToken).ConfigureAwait(false);
            return set.IsFailure || IsOn == true ? set : await TurnOnAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class OwnCover(ZigbeeLink link, ZigbeeCover at) : Own(link), ICover
    {
        private double Turn(double p) => at.IsInverted ? 100 - p : p;
        public byte Endpoint => at.Endpoint;
        public DateTimeOffset? UpdatedAt => At(Node, (at.Reported ?? at.Position)?.KeyOf(Node));
        public int? Position => (at.Reported ?? at.Position)?.NumberOf(Node) is >= 0 and <= 100 and var p ? (int)Turn(p) : null;
        public Task<Result> OpenAsync(CancellationToken cancellationToken = default) => at.Command is { } c ? SetAsync(c, at.Open, cancellationToken) : SetPositionAsync(100, cancellationToken);
        public Task<Result> CloseAsync(CancellationToken cancellationToken = default) => at.Command is { } c ? SetAsync(c, at.Close, cancellationToken) : SetPositionAsync(0, cancellationToken);
        public Task<Result> StopAsync(CancellationToken cancellationToken = default) => at is { Command: { } c, Stop: { } stop } ? SetAsync(c, stop, cancellationToken) : Fail(CannotDo("This cover cannot be stopped from here."));
        public Task<Result> SetPositionAsync(int position, CancellationToken cancellationToken = default) => position is < 0 or > 100 ? Fail(Invalid($"The position must be between 0 and 100, got {position}."))
            : at.Position is { } where ? SetAsync(where, (long)Turn(position), cancellationToken)
            : position == 100 ? OpenAsync(cancellationToken) : position == 0 ? CloseAsync(cancellationToken) : Fail(CannotDo("This cover can only be opened (100) and closed (0)."));
    }

    private sealed class OwnLock(ZigbeeLink link, ZigbeeLock at) : Own(link), ILock
    {
        public byte Endpoint => 0;
        public DateTimeOffset? UpdatedAt => At(Node, at.Source.KeyOf(Node));
        public bool? IsLocked => at.Source.NumberOf(Node) is { } n ? n == at.Locked : null;
        public Task<Result> LockAsync(CancellationToken cancellationToken = default) => SetAsync(at.Source, at.Locked, cancellationToken);
        public Task<Result> UnlockAsync(CancellationToken cancellationToken = default) => SetAsync(at.Source, at.Unlocked, cancellationToken);
    }

    private sealed class OwnThermostat(ZigbeeLink link, ZigbeeThermostat at) : Own(link), IThermostat
    {
        public byte Endpoint => 0;
        public DateTimeOffset? UpdatedAt => At(Node, at.Target.KeyOf(Node));
        public double? Temperature => at.Measured is { } m ? m.Convert(m.Source.NumberOf(Node)) : null;
        public double? TargetTemperature => at.Target.NumberOf(Node) / at.TargetDivisor;
        public string Unit => "°C";
        public double? Min => at.Min;
        public double? Max => at.Max;
        public long? Mode => (long?)at.Mode?.NumberOf(Node);
        public IReadOnlyDictionary<long, string> Modes => at.Modes;

        public async Task<Result> SetTemperatureAsync(double temperature, CancellationToken cancellationToken = default)
        {
            if (temperature < Min || temperature > Max || !double.IsFinite(temperature)) return Invalid(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The temperature must be between {Min} and {Max}, got {temperature}."));
            return await SetAsync(at.Target, (long)Math.Round(temperature * at.TargetDivisor), cancellationToken).ConfigureAwait(false);
        }

        public Task<Result> SetModeAsync(long mode, CancellationToken cancellationToken = default) => at.Mode is { } where && Modes.ContainsKey(mode) ? SetAsync(where, mode, cancellationToken)
            : Fail(Invalid(Modes.Count == 0 ? "This thermostat has no modes." : $"The thermostat has no mode {mode}."));
    }

    private sealed class OwnBattery(ZigbeeNode node, ZigbeeBattery at) : IBattery
    {
        public byte Endpoint => 0;
        public DateTimeOffset? UpdatedAt => At(node, (at.Level?.Source ?? at.Low?.Source)?.KeyOf(node));
        public int? Level => at.Level is { } l && l.Convert(l.Source.NumberOf(node)) is { } n ? at.Curve is { } curve ? n > 0 ? curve.LevelAt((int)n) : null : (int)Math.Clamp(Math.Round(n), 0, 100) : null;
        public bool? IsLow => at.Low is { } low ? DetectionOf(node, low).IsActive : null;
    }
}
