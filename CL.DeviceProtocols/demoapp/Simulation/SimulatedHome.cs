using CL.DeviceProtocols;
using CL.DeviceProtocols.Catalog;
using CL.DeviceProtocols.Home;

namespace DeviceProtocols.Demo.Simulation;

/// <summary>The devices of the simulated house. The Z-Wave ones are real products from the catalogue, with their settings and instructions.</summary>
internal static class SimulatedHome
{
    private static SimulatedDevice Known(string id, Func<SimulatedLink, IEnumerable<IDeviceCapability>> can) =>
        new(CL.DeviceProtocols.Catalog.Catalog.All.First(e => e.Id == id).Create(), can) { Product = id };

    private static IDeviceCapability[] Metered(SimulatedLink l, SimulatedSwitch s, double watts) => [s, new SimulatedMeter(l, s, watts)];
    private static SimulatedDetector Motion(SimulatedLink l) => new(l, StateNames.Motion, "Motion", "Motion", "No motion", "Walk past it", "Stand still");
    private static SimulatedDetector Door(SimulatedLink l) => new(l, StateNames.Door, "Door", "Open", "Closed", "Open the door", "Close the door");
    private static SimulatedDetector Water(SimulatedLink l) => new(l, StateNames.Water, "Water", "Water!", "Dry", "Pour water on it", "Dry it");

    public static (string Address, Func<SimulatedDevice> Make)[] ZWave =>
    [
        ("2", () => Known("fibaro/fgs-223", l => [.. Metered(l, new(l, 1), 42), .. Metered(l, new(l, 2), 18)])),
        ("3", () => Known("telldus/tzwp-102", l => Metered(l, new(l), 95))),
        ("4", () => Known("aeotec/zw100", l => [Motion(l), new SimulatedSensor(l, (StateNames.Temperature, "Temperature", 21.4, "°C", 0.6), (StateNames.Humidity, "Humidity", 44, "%", 3), (StateNames.Illuminance, "Light", 180, "lux", 40)), new SimulatedBattery(l, 100)])),
        ("5", () => Known("danfoss/lc-13", l => [new SimulatedThermostat(l), new SimulatedBattery(l, 12)]) with { Sleeps = true }),
        ("6", () => Known("wintop/mini-keypad-rfid", l => [new SimulatedSlots(l), new SimulatedBattery(l, 78)]) with { Sleeps = true }),
        ("7", () => Known("fibaro/fgr-223", l => [new SimulatedCover(l)])),
        ("8", () => Known("zooz/zen72", l => [new SimulatedDimmer(l), new SimulatedButtons(2, [new(1, "Upper paddle"), new(2, "Lower paddle")]), new SimulatedLinks(l)])),
        ("9", () => Known("everspring/an179", l => [new SimulatedSwitch(l)]) with { IsBroken = true }),
        ("10", () => new(new UnknownDevice(), l => [new SimulatedSwitch(l)]) { Weak = true, Unknown = new() { Name = "Node 10", Description = "Unknown device 0x7777:0x0001:0x0001" } }),
        ("11", () => new(new UnknownDevice(), _ => []) { Unknown = new() { Name = "Node 11" }, Really = () => Known("fibaro/fgwp-101", l => Metered(l, new(l), 30)) }),
    ];

    public static (string Address, Func<SimulatedDevice> Make)[] Zigbee =>
    [
        ("2", () => new(new SampleBulb(), l => [.. Metered(l, new SimulatedDimmer(l), 9), new SimulatedColor(l)]) { Product = SampleBulb.Entry.Id }),
        ("3", () => new(new SampleButton(), l => [new SimulatedButtons(1), new SimulatedBattery(l, 91)]) { Product = SampleButton.Entry.Id, Sleeps = true }),
        ("4", () => new(new SampleMotion(), l => [Motion(l), new SimulatedSensor(l, (StateNames.Temperature, "Temperature", 7.2, "°C", 0.5), (StateNames.Illuminance, "Light", 900, "lux", 120)), new SimulatedBattery(l, 64)]) { Product = SampleMotion.Entry.Id }),
        ("5", () => new(new UnknownDevice(), l => [Door(l), new SimulatedBattery(l, 88)]) { Unknown = new() { Name = "Contact sensor", Category = DeviceCategory.Sensors, Description = "It is in no catalogue, and works all the same." } }),
        ("6", () => new(new UnknownDevice(), l => [new SimulatedLock(l), new SimulatedBattery(l, 55)]) { Unknown = new() { Name = "Gate lock", Category = DeviceCategory.Security } }),
    ];

    /// <summary>A device that joins: what it can do is guessed from what the catalogue says about it.</summary>
    public static SimulatedDevice Make(DeviceEntry? entry, string protocol)
    {
        if (entry is null)
            return new(new UnknownDevice(), protocol == ProtocolNames.Zigbee ? l => [new SimulatedDimmer(l)] : l => [new SimulatedSwitch(l)]) { Unknown = new() { Name = "New device", Description = "Nobody knows it, so it is set up by what it can do." } };
        var device = entry.Create();
        var text = $"{device.Info.Name} {device.Info.Description} {device.Info.Category}";
        bool Says(params string[] words) => words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
        var sleeps = device.Info.Power == PowerSource.Battery || device.Info.Instructions.WakeUp is not null;
        Func<SimulatedLink, IEnumerable<IDeviceCapability>> can =
            Says("keypad", "tag reader") ? l => [new SimulatedSlots(l)]
            : Says("lock") ? l => [new SimulatedLock(l)]
            : Says("thermostat", "radiator", "climate") ? l => [new SimulatedThermostat(l)]
            : Says("shutter", "blind", "shade", "curtain", "garage", "covers") ? l => [new SimulatedCover(l)]
            : Says("motion", "multisensor", "pir") ? l => [Motion(l), new SimulatedSensor(l, (StateNames.Temperature, "Temperature", 20.8, "°C", 0.5))]
            : Says("door", "window", "contact") ? l => [Door(l)]
            : Says("water", "flood", "leak") ? l => [Water(l)]
            : Says("dimmer", "bulb", "lamp", "light", "led") ? l => [new SimulatedDimmer(l)]
            : Says("remote", "button", "scene", "wall controller") ? l => [new SimulatedButtons(Math.Max(device.Info.Buttons.Count, 2), device.Info.Buttons)]
            : Says("sensor", "temperature", "humidity") ? l => [new SimulatedSensor(l, (StateNames.Temperature, "Temperature", 21.0, "°C", 0.5), (StateNames.Humidity, "Humidity", 47, "%", 3))]
            : l => Metered(l, new(l), 60);
        return new(device, l => sleeps ? [.. can(l), new SimulatedBattery(l, 100)] : can(l)) { Product = entry.Id, Sleeps = sleeps };
    }

    /// <summary>Rooms and names, for the first start.</summary>
    public static async Task FurnishAsync(DeviceProtocolsLibrary home)
    {
        if (home.Objects.Count > 0) return;
        async Task<HomeObject> Room(string name, HomeObject? parent = null, string? icon = null)
        {
            var o = (await home.Objects.AddAsync(name, parent)).ValueOrThrow();
            return icon is null ? o : (await home.Objects.SaveAsync(o with { Icon = icon })).ValueOrThrow();
        }
        var house = await Room("House", null, "house");
        var garden = await Room("Garden", null, "tree");
        var (living, kitchen, hall, office) = (await Room("Living room", house, "lamp"), await Room("Kitchen", house, "cup-hot"), await Room("Hall", house, "door-open"), await Room("Office", house, "pc-display"));
        foreach (var (key, name, room) in new (string, string, HomeObject)[]
        {
            ("House/2", "Ceiling and window lights", living), ("House/3", "Coffee machine", kitchen), ("House/4", "Sensor", living), ("House/5", "Radiator", living), ("House/6", "Keypad", hall),
            ("House/7", "Blind", living), ("House/8", "Hall light", hall), ("House/9", "Old wall switch", office), ("House/10", "Desk lamp", office),
            ("Outside/2", "Path light", garden), ("Outside/3", "Bench button", garden), ("Outside/4", "Path sensor", garden), ("Outside/5", "Shed door", garden), ("Outside/6", "Gate", garden),
        })
        {
            if (home.Devices.FirstOrDefault(d => d.Key == key) is not { } device) continue;
            await device.RenameAsync(name);
            await device.MoveAsync(room);
        }
        if (home.Devices.FirstOrDefault(d => d.Key == "House/2") is { } lights)
        {
            await lights.RenameEndpointAsync(1, "Ceiling");
            await lights.RenameEndpointAsync(2, "Window");
        }
    }
}

// Made-up Zigbee products. They look like every other product: only the address of a setting is another one.

internal sealed record SampleConnection(string Model) : DeviceConnection(ProtocolNames.Zigbee);

internal static class Sample
{
    public static readonly Vendor Vendor = new("Sample");
    public static IReadOnlyList<DeviceEntry> All => [SampleBulb.Entry, SampleButton.Entry, SampleMotion.Entry];
}

internal sealed class SampleBulb : Device
{
    public static DeviceEntry Entry { get; } = new("sample/color-bulb", "Sample Colour bulb", () => new SampleBulb(), new SampleConnection("bulb.color"));
    public override DeviceInfo Info { get; } = new()
    {
        Id = "sample/color-bulb", Vendor = Sample.Vendor, Name = "Colour bulb", Description = "Zigbee bulb with colours (made up for the demo)", Category = DeviceCategory.Lighting, Power = PowerSource.Mains,
        Instructions = new() { Add = "Screw it in, and turn it on and off six times. It blinks when it is ready.", Remove = "Turn it on and off six times." }, Status = DeviceClassStatus.Written, Creator = "Demo",
    };
    public override SampleBulbSettings Settings { get; } = new();

    public sealed class SampleBulbSettings : DeviceSettings
    {
        public SampleBulbSettings()
        {
            Add(new DeviceSetting("PowerOnBehaviour", new SimulatedAttribute("onOff/startUpOnOff"))
            {
                Group = SettingGroups.Power, Label = "When the power comes back", Purpose = SettingPurpose.StateAfterPowerFailure, Default = 2, OnlyOptions = true,
                Options = new Dictionary<long, string> { [0] = "Off", [1] = "On", [2] = "As before" },
            });
            Add(new DeviceSetting("Transition", new SimulatedAttribute("level/transitionTime")) { Group = SettingGroups.Lighting, Label = "Speed of dimming", Purpose = SettingPurpose.RampRate, Default = 4, Unit = "tenths of a second", Max = 100, Recommended = new(8, "It looks calmer.") });
        }
    }
}

internal sealed class SampleButton : Device
{
    public static DeviceEntry Entry { get; } = new("sample/button", "Sample Button", () => new SampleButton(), new SampleConnection("button.1"));
    public override DeviceInfo Info { get; } = new()
    {
        Id = "sample/button", Vendor = Sample.Vendor, Name = "Button", Description = "Zigbee button on a battery (made up for the demo)", Category = DeviceCategory.Remotes, Power = PowerSource.Battery,
        Instructions = new() { Add = "Hold the button for five seconds, until its light blinks.", WakeUp = "Press the button once." }, Status = DeviceClassStatus.Written, Creator = "Demo",
    };
}

internal sealed class SampleMotion : Device
{
    public static DeviceEntry Entry { get; } = new("sample/motion", "Sample Motion sensor", () => new SampleMotion(), new SampleConnection("motion.2"));
    public override DeviceInfo Info { get; } = new()
    {
        Id = "sample/motion", Vendor = Sample.Vendor, Name = "Motion sensor", Description = "Zigbee motion sensor (made up for the demo)", Category = DeviceCategory.Sensors, Power = PowerSource.Battery,
        Instructions = new() { Add = "Push a pin into the small hole for five seconds." }, Status = DeviceClassStatus.Written, Creator = "Demo",
    };
    public override SampleMotionSettings Settings { get; } = new();

    public sealed class SampleMotionSettings : DeviceSettings
    {
        public SampleMotionSettings()
        {
            Add(new DeviceSetting("ClearDelay", new SimulatedAttribute("occupancy/delay", 10, 3600)) { Group = SettingGroups.Motion, Label = "No motion after", Purpose = SettingPurpose.MotionClearDelay, Default = 60, Unit = "seconds", Min = 10, Max = 3600 });
            Add(new DeviceSetting("Sensitivity", new SimulatedAttribute("occupancy/sensitivity", 0, 2))
            {
                Group = SettingGroups.Motion, Label = "Sensitivity", Purpose = SettingPurpose.MotionSensitivity, Default = 1, OnlyOptions = true, Options = new Dictionary<long, string> { [0] = "Low", [1] = "Medium", [2] = "High" },
            });
        }
    }
}
