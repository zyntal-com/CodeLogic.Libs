using CL.DeviceProtocols.Guides;
using CL.DeviceProtocols.Home;
using CodeLogic.Core.Events;

namespace CL.DeviceProtocols;

// What happens in every network, whatever protocol it has. All of them are published on the event bus.

/// <summary>A network was added while the library runs (<see cref="DeviceProtocolsLibrary.AddNetworkAsync"/>). It is connected next.</summary>
/// <param name="Network">The network.</param>
public sealed record NetworkAddedEvent(Network Network) : IEvent;

/// <summary>A network was removed while the library runs (<see cref="DeviceProtocolsLibrary.RemoveNetworkAsync"/>).</summary>
/// <param name="Name">What it was called.</param>
public sealed record NetworkRemovedEvent(string Name) : IEvent;

/// <summary>A network is connected.</summary>
/// <param name="Network">The network.</param>
public sealed record NetworkConnectedEvent(Network Network) : IEvent;

/// <summary>A network lost its connection. It is looked for in the background.</summary>
/// <param name="Network">The network.</param>
/// <param name="Reason">Why.</param>
public sealed record NetworkLostEvent(Network Network, string Reason) : IEvent;

/// <summary>A device was added. It is read now; <see cref="DeviceReadyEvent"/> tells when it can be used.</summary>
/// <param name="Device">The device.</param>
public sealed record DeviceAddedEvent(Device Device) : IEvent;

/// <summary>A device was removed.</summary>
/// <param name="Network">The network it was in.</param>
/// <param name="Address">Its number or address.</param>
/// <param name="Name">What it was called.</param>
public sealed record DeviceRemovedEvent(Network Network, string Address, string Name) : IEvent;

/// <summary>A device was read completely, and can be used.</summary>
/// <param name="Device">The device.</param>
public sealed record DeviceReadyEvent(Device Device) : IEvent;

/// <summary>Reading a device got further, stopped or is done (<see cref="Network.ReadDevices"/>). It may be known now which product it is.</summary>
/// <param name="Device">The device.</param>
/// <param name="Reading">How far it is.</param>
public sealed record DeviceReadingEvent(Device Device, DeviceReading Reading) : IEvent;

/// <summary>A device answers again, or does not answer any more.</summary>
/// <param name="Device">The device.</param>
/// <param name="IsOnline">Whether it answers.</param>
public sealed record DeviceOnlineEvent(Device Device, bool IsOnline) : IEvent;

/// <summary>A device got another name, or was put in another object of the home.</summary>
/// <param name="Device">The device.</param>
public sealed record DeviceRenamedEvent(Device Device) : IEvent;

/// <summary>A state of a device changed: a lamp went on, a door was opened, it got warmer.</summary>
/// <param name="Device">The device.</param>
/// <param name="State">The state as it is now.</param>
/// <param name="Previous">The value before, or null when it was not known.</param>
public sealed record StateChangedEvent(Device Device, DeviceState State, object? Previous) : IEvent;

/// <summary>What was done with a button.</summary>
public enum ButtonAction
{
    /// <summary>Pressed, once or several times in a row.</summary>
    Pressed,
    /// <summary>Held down.</summary>
    Held,
    /// <summary>Let go after it was held.</summary>
    Released,
    /// <summary>A switch that turns on.</summary>
    On,
    /// <summary>A switch that turns off.</summary>
    Off,
}

/// <summary>A button of a remote or a wall switch was used.</summary>
/// <param name="Device">The device.</param>
/// <param name="Button">The button.</param>
/// <param name="Action">What was done with it.</param>
/// <param name="Presses">How often it was pressed in a row; 0 when it was not pressed.</param>
public sealed record ButtonEvent(Device Device, DeviceButton Button, ButtonAction Action, int Presses) : IEvent
{
    /// <summary>The slot of the tag or code it was used with (<see cref="ICodeSlots"/>), or null.</summary>
    public int? Slot { get; init; }
}

/// <summary>A device told something else that is neither a state nor a button, e.g. that a tag was used.</summary>
/// <param name="Device">The device.</param>
/// <param name="Name">What happened, in code.</param>
/// <param name="Data">The details, or null.</param>
public sealed record DeviceNoticeEvent(Device Device, string Name, object? Data) : IEvent;

/// <summary>A function that waited for a sleeping device (<see cref="Device.RunAsync"/>) was done, or failed.</summary>
/// <param name="Device">The device.</param>
/// <param name="Function">The function.</param>
/// <param name="Success">Whether it worked.</param>
/// <param name="Message">What to tell.</param>
public sealed record FunctionFinishedEvent(Device Device, string Function, bool Success, string Message) : IEvent;

/// <summary>Who a device controls directly changed (<see cref="ILinks"/>).</summary>
/// <param name="Device">The device.</param>
public sealed record LinksChangedEvent(Device Device) : IEvent;

/// <summary>Something about the objects of the home changed (<see cref="HomeObjects"/>).</summary>
public sealed record ObjectsChangedEvent : IEvent;

/// <summary>A guide has a new step, or something in it changed.</summary>
/// <param name="Run">The guide.</param>
/// <param name="Step">The step.</param>
public sealed record GuideStepEvent(GuideRun Run, GuideStep Step) : IEvent;
