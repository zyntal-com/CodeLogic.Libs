using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Application;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Devices.Views;

namespace CL.Domotics.Devices.Aeotec;

/// <summary>Aeotec MultiSensor 6 (ZW100): motion, temperature, humidity, light, UV and vibration.</summary>
public class MultiSensor6 : Device
{
    private static readonly ValueId MotionValue = BinarySensorCc.State(BinarySensorCc.AnyType);
    private static readonly ValueId MotionStatus = new(CommandClasses.Notification, 0, "Home Security", "Motion sensor status");

    /// <summary>The products, and how to create the device.</summary>
    public static DeviceDefinition CatalogEntry { get; } = new("Aeotec MultiSensor 6 (ZW100)",
        [new(0x0086, 0x0002, 0x0064), new(0x0086, 0x0102, 0x0064), new(0x0086, 0x0202, 0x0064), new(0x0086, 0x0302, 0x0064), new(0x0086, 0x1A02, 0x0064)],
        () => new MultiSensor6());

    /// <summary>Creates the device.</summary>
    public MultiSensor6()
    {
        Lifeline(1, maxNodes: 5);
        Association(2, "Group 2", maxNodes: 5);
        Association(3, "Group 3", maxNodes: 5);
    }

    /// <inheritdoc/>
    public override DeviceInfo Info { get; } = new()
    {
        Id = "aeotec/zw100-multisensor-6",
        Manufacturer = "Aeotec",
        Name = "MultiSensor 6 (ZW100)",
        Description = "Motion, temperature, humidity, light, UV and vibration sensor",
        Icon = "sensor",
        Category = "sensors",
        Credits = "Parameters from the zwave-js device database (0x0086/zw100.json), MIT license",
        Notes =
        [
            "In its default configuration the sensor sends Basic Set for motion instead of Binary Sensor reports; they are read as motion. The setting MotionReportType selects the report type.",
            "Some queries take up to 2 s when reports are disabled (zwave-js reportTimeout 2000).",
            "Optimized settings: motion as Binary Sensor reports, every reading in the timed lifeline reports every 10 minutes, configuration unlocked. The sensor sleeps on battery: settings are sent at its next wake-up (press the button on the back to wake it).",
        ],
    };

    /// <inheritdoc/>
    public override MultiSensor6Settings Settings { get; } = new();

    /// <summary>With its factory settings the sensor sends Basic Set for motion.</summary>
    public override DeviceQuirks Quirks { get; } = new() { BasicSet = BasicSetMeaning.BinarySensor, ReportTimeout = TimeSpan.FromSeconds(2) };

    /// <inheritdoc/>
    public override IReadOnlyList<ViewDefinition> Views =>
    [
        new("main", "Sensors",
            Widget.BinarySensor("Motion", MotionValue),
            Widget.BinarySensor("Motion", MotionStatus, 8),
            Widget.BinarySensor("Tamper", new ValueId(CommandClasses.Notification, 0, "Home Security", "Cover status"), 3),
            Widget.Sensor("Temperature", MultilevelSensorCc.SensorValue(1)),
            Widget.Sensor("Humidity", MultilevelSensorCc.SensorValue(5), "%"),
            Widget.Sensor("Light", MultilevelSensorCc.SensorValue(3), "lux"),
            Widget.Sensor("UV index", MultilevelSensorCc.SensorValue(27)),
            Widget.Battery),
        ViewDefinition.Settings,
    ];

    /// <summary>Whether it sees motion, or null when it is not known.</summary>
    public bool? HasMotion => Read<bool?>(MotionValue) ?? (Read<int?>(MotionStatus) is { } status ? status == 8 : null);

    /// <summary>The temperature in the unit of the sensor, or null when it is not known.</summary>
    public double? Temperature => Read<double?>(MultilevelSensorCc.SensorValue(1));

    /// <summary>The relative humidity in percent, or null when it is not known.</summary>
    public double? Humidity => Read<double?>(MultilevelSensorCc.SensorValue(5));

    /// <summary>The light in lux, or null when it is not known.</summary>
    public double? Illuminance => Read<double?>(MultilevelSensorCc.SensorValue(3));

    /// <summary>The UV index, or null when it is not known.</summary>
    public double? Ultraviolet => Read<double?>(MultilevelSensorCc.SensorValue(27));
}
