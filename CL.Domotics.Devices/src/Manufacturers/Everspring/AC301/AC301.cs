using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Application;
using CL.Domotics.Protocols.ZWave.Cc.Specialized;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Devices.Views;
using CodeLogic.Core.Results;

namespace CL.Domotics.Devices.Everspring;

/// <summary>Everspring AC301, a radiator valve; also sold as Popp and Stella Z.</summary>
public class AC301 : Device
{
    private static readonly ValueId Heating = ThermostatSetpointCc.Setpoint(1);
    private static readonly ValueId EnergySaving = ThermostatSetpointCc.Setpoint(11);

    /// <summary>The products, and how to create the device.</summary>
    public static DeviceDefinition CatalogEntry { get; } = new("Everspring AC301 radiator valve", [new(0x0060, 0x0015, 0x0001)], () => new AC301());

    /// <summary>Creates the device.</summary>
    public AC301()
    {
        Lifeline(1, maxNodes: 1);
        AddFunction(new DeviceFunction("setTemperature", "Set the temperature", async (args, ct) =>
        {
            var r = await SetTemperatureAsync(args.Number("temperature")!.Value, ct).ConfigureAwait(false);
            return r.IsFailure ? r.Error! : new DeviceFunctionResult("The temperature is set.");
        }, new FunctionArgument("temperature", ArgumentKind.Number, "Temperature") { Min = 5, Max = 35, Unit = "°C" }));
    }

    /// <inheritdoc/>
    public override DeviceInfo Info { get; } = new()
    {
        Id = "everspring/ac301",
        Manufacturer = "Everspring",
        Name = "AC301 radiator valve",
        Description = "Thermostatic radiator valve (also sold as Popp / Stella Z)",
        Icon = "radiator",
        Category = "climate",
        Credits = "Parameters from the zwave-js device database (0x0060/ac301.json), MIT license",
        Notes =
        [
            "Only accepts setpoints encoded with precision 1 in two bytes, and answers Supervision wrongly. Both are taken care of.",
            "The valve is a FLiRS device (it listens every second): commands reach it at once, without waiting for a wake-up.",
        ],
    };

    /// <inheritdoc/>
    public override AC301Settings Settings { get; } = new();

    /// <inheritdoc/>
    public override DeviceQuirks Quirks { get; } = new() { Numbers = new(Precision: 1, Size: 2) };

    /// <inheritdoc/>
    public override bool UseSupervision => false;

    /// <inheritdoc/>
    public override IReadOnlyList<ViewDefinition> Views =>
    [
        new("main", "Radiator", Widget.Thermostat("Heating", Heating), Widget.Slider("Energy save setpoint", EnergySaving), Widget.Battery),
        ViewDefinition.Settings,
    ];

    /// <summary>The room temperature in °C, or null when it is not known.</summary>
    public double? Temperature => Read<double?>(MultilevelSensorCc.SensorValue(1));

    /// <summary>The temperature it is set to, in °C, or null when it is not known.</summary>
    public double? TargetTemperature => Read<double?>(Heating);

    /// <summary>Sets the temperature.</summary>
    /// <param name="celsius">The temperature in °C.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public Task<Result> SetTemperatureAsync(double celsius, CancellationToken cancellationToken = default) => WriteAsync(Heating, celsius, cancellationToken);

    /// <summary>Sets the temperature for energy saving.</summary>
    /// <param name="celsius">The temperature in °C.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public Task<Result> SetEnergySavingTemperatureAsync(double celsius, CancellationToken cancellationToken = default) =>
        WriteAsync(EnergySaving, celsius, cancellationToken);
}
