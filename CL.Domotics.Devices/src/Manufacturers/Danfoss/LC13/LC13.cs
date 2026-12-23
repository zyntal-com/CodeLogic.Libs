using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Management;
using CL.Domotics.Protocols.ZWave.Cc.Specialized;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Devices.Views;
using CodeLogic.Core.Results;

namespace CL.Domotics.Devices.Danfoss;

/// <summary>Danfoss LC-13 Living Connect, a radiator thermostat on batteries.</summary>
public class LC13 : Device
{
    private static readonly ValueId Heating = ThermostatSetpointCc.Setpoint(1);

    /// <summary>The products, and how to create the device.</summary>
    public static DeviceDefinition CatalogEntry { get; } = new("Danfoss LC-13 Living Connect",
        [new(0x0002, 0x0005, 0x0004), new(0x0002, 0x8005, 0x0001), new(0x0002, 0x8005, 0x0002)], () => new LC13());

    /// <summary>Creates the device.</summary>
    public LC13()
    {
        Lifeline(1, maxNodes: 1, "Target for Wakeup and Override Notifications");

        // Thermostat Setpoint version 2 cannot report what is supported: only heating, 4 to 28 °C.
        Preset(ThermostatSetpointCc.SupportedSetpointTypes(), (IReadOnlyList<int>)[1]);
        Describe(Heating, m => m with { Min = 4, Max = 28, Unit = "°C" });

        // Without these at every wake-up the thermostat thinks that it lost the controller, and shows E5.
        ReadAtWakeUp(BatteryCc.Level(), Heating);

        AddFunction(new DeviceFunction("setTemperature", "Set the temperature", async (args, ct) =>
        {
            var r = await SetTemperatureAsync(args.Number("temperature")!.Value, ct).ConfigureAwait(false);
            return r.IsFailure ? r.Error! : new DeviceFunctionResult("The temperature is set.");
        }, new FunctionArgument("temperature", ArgumentKind.Number, "Temperature") { Min = 4, Max = 28, Unit = "°C" }));
    }

    /// <inheritdoc/>
    public override DeviceInfo Info { get; } = new()
    {
        Id = "danfoss/lc-13",
        Manufacturer = "Danfoss",
        Name = "LC-13 Living Connect",
        Description = "Battery radiator thermostat",
        Icon = "radiator",
        Category = "climate",
        Credits = "Parameters from the zwave-js device database (0x0002/lc-13.json), MIT license",
        Notes =
        [
            "Unless the battery level and the heating setpoint are queried at every wake-up, the thermostat thinks it lost the controller and shows E5.",
            "Thermostat Setpoint V2 cannot report the supported range: the device uses 4-28 °C and only the heating setpoint.",
        ],
    };

    /// <inheritdoc/>
    public override LC13Settings Settings { get; } = new();

    /// <inheritdoc/>
    public override IReadOnlyList<ViewDefinition> Views =>
    [
        new("main", "Radiator",
            Widget.Thermostat("Heating", Heating, "The thermostat sleeps: a new setpoint is sent at its next wake-up (up to the wake-up interval)."),
            Widget.Battery),
    ];

    /// <summary>The temperature it is set to, in °C, or null when it is not known.</summary>
    public double? TargetTemperature => Read<double?>(Heating);

    /// <summary>Sets the temperature. The thermostat gets it at its next wake-up.</summary>
    /// <param name="celsius">4 to 28 °C.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public Task<Result> SetTemperatureAsync(double celsius, CancellationToken cancellationToken = default) => WriteAsync(Heating, celsius, cancellationToken);
}
