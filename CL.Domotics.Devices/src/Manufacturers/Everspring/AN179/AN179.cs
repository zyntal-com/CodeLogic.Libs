using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Cc.Application;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Devices.Views;
using CodeLogic.Core.Results;

namespace CL.Domotics.Devices.Everspring;

/// <summary>Everspring AN179 / HAN02, an on/off switch in the wall.</summary>
public class AN179 : Device
{
    /// <summary>The products, and how to create the device.</summary>
    public static DeviceDefinition CatalogEntry { get; } = new("Everspring AN179 / HAN02 in-wall switch",
        [new(0x0060, 0x0004, 0x0008), new(0x0060, 0x0011, 0x0001), new(0x0060, 0x0011, 0x0002)], () => new AN179());

    /// <summary>Creates the device.</summary>
    public AN179()
    {
        AddFunction(new DeviceFunction("turnOn", "Turn on", TurnOnAsync, "It is on."));
        AddFunction(new DeviceFunction("turnOff", "Turn off", TurnOffAsync, "It is off."));
    }

    /// <inheritdoc/>
    public override DeviceInfo Info { get; } = new()
    {
        Id = "everspring/an179",
        Manufacturer = "Everspring",
        Name = "AN179 / HAN02 in-wall switch",
        Description = "In-wall on/off switch module",
        Icon = "switch",
        Category = "lighting",
        Credits = "Parameters from the zwave-js device database (0x0060/an179.json), MIT license",
    };

    /// <inheritdoc/>
    public override AN179Settings Settings { get; } = new();

    /// <inheritdoc/>
    public override IReadOnlyList<ViewDefinition> Views =>
    [
        new("main", "Switch", Widget.Switch("Power"), Widget.Event("Load and power", new ValueId(CommandClasses.Notification, 0, "Power Management"))),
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
}
