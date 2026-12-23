using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Application;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Devices.Views;
using CodeLogic.Core.Results;

namespace CL.Domotics.Devices.Telldus;

/// <summary>Telldus TZWP-102, an on/off plug that measures power and energy.</summary>
public class TZWP102 : Device
{
    // Electric meter, consumed: the key holds meter type, rate and scale.
    private static readonly ValueId PowerValue = new(CommandClasses.Meter, 0, "value", "66049");
    private static readonly ValueId EnergyValue = new(CommandClasses.Meter, 0, "value", "65537");
    private static readonly ValueId CurrentValue = new(CommandClasses.Meter, 0, "value", "66817");
    private static readonly ValueId VoltageValue = new(CommandClasses.Meter, 0, "value", "66561");

    /// <summary>The products, and how to create the device.</summary>
    public static DeviceDefinition CatalogEntry { get; } = new("Telldus TZWP-102 plug-in switch", [new(0x0176, 0x0003, 0x0003)], () => new TZWP102());

    /// <summary>Creates the device.</summary>
    public TZWP102()
    {
        AddFunction(new DeviceFunction("turnOn", "Turn on", TurnOnAsync, "It is on."));
        AddFunction(new DeviceFunction("turnOff", "Turn off", TurnOffAsync, "It is off."));
        AddFunction(new DeviceFunction("resetEnergy", "Reset the energy counter", ResetEnergyAsync, "The energy counter is reset."));
    }

    /// <inheritdoc/>
    public override DeviceInfo Info { get; } = new()
    {
        Id = "telldus/tzwp-102",
        Manufacturer = "Telldus",
        Name = "TZWP-102 plug-in switch",
        Description = "Plug-in on/off switch with power and energy metering",
        Icon = "plug",
        Category = "energy",
        Credits = "Parameters from the zwave-js device database (0x0176/tzwp-102.json), MIT license",
    };

    /// <inheritdoc/>
    public override TZWP102Settings Settings { get; } = new();

    /// <inheritdoc/>
    public override IReadOnlyList<ViewDefinition> Views =>
    [
        new("main", "Plug",
            Widget.Switch("Power"),
            Widget.Meter("Power", PowerValue, "W"),
            Widget.Meter("Energy", EnergyValue, "kWh"),
            Widget.Meter("Current", CurrentValue, "A"),
            Widget.Meter("Voltage", VoltageValue, "V"),
            Widget.Button("Reset energy counter", "resetEnergy")),
        ViewDefinition.Settings,
    ];

    /// <summary>Whether it is on, or null when it is not known.</summary>
    public bool? IsOn => Read<bool?>(BinarySwitchCc.CurrentValue());

    /// <summary>Switches it on.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public Task<Result> TurnOnAsync(CancellationToken cancellationToken = default) => WriteAsync(BinarySwitchCc.TargetValue(), true, cancellationToken);

    /// <summary>Switches it off.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public Task<Result> TurnOffAsync(CancellationToken cancellationToken = default) => WriteAsync(BinarySwitchCc.TargetValue(), false, cancellationToken);

    /// <summary>The power in W, or null when it is not known.</summary>
    public double? Power => Read<double?>(PowerValue);

    /// <summary>The energy used in kWh, or null when it is not known.</summary>
    public double? Energy => Read<double?>(EnergyValue);

    /// <summary>The current in A, or null when it is not known.</summary>
    public double? Current => Read<double?>(CurrentValue);

    /// <summary>The voltage in V, or null when it is not known.</summary>
    public double? Voltage => Read<double?>(VoltageValue);

    /// <summary>Sets the energy counter to zero.</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public Task<Result> ResetEnergyAsync(CancellationToken cancellationToken = default) =>
        WriteAsync(new ValueId(CommandClasses.Meter, 0, "reset"), true, cancellationToken);
}
