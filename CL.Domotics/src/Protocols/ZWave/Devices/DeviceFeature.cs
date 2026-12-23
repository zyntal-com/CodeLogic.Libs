using CL.Domotics.Protocols.ZWave.Cc;
using CL.Domotics.Protocols.ZWave.Core;
using CL.Domotics.Protocols.ZWave.Driver;
using CL.Domotics.Protocols.ZWave.Nodes;

namespace CL.Domotics.Protocols.ZWave.Devices;

/// <summary>
/// A part of a device with a behaviour of its own, that several devices can have, e.g. slots for tags. A device adds it in its
/// constructor with <c>AddFeature</c>.
/// </summary>
/// <param name="id">Its ID on the device, e.g. "slots".</param>
public abstract class DeviceFeature(string id)
{
    private Device? _device;

    /// <summary>Its ID on the device.</summary>
    public string Id => id;

    /// <summary>The device.</summary>
    public Device Device => _device ?? throw new InvalidOperationException($"\"{id}\" does not belong to a node yet.");

    /// <summary>The node.</summary>
    public ZWaveNode Node => Device.Node;

    /// <summary>The driver.</summary>
    protected ZWaveDriver Driver => Device.DriverOfNode;

    /// <summary>What it can do; the device offers these as its own.</summary>
    public virtual IReadOnlyList<DeviceFunction> Functions => [];

    /// <summary>What views show of it, or null.</summary>
    public virtual object? State => null;

    /// <summary>Called once the device belongs to its node.</summary>
    protected virtual void OnAttached() { }

    /// <summary>Called for each received command; return true to keep it out of the generic value handling.</summary>
    /// <param name="command">The command.</param>
    public virtual bool OnCommandReceived(CommandClass command) => false;

    /// <summary>Called after the interview, while the device is still awake.</summary>
    /// <param name="cancellationToken">Cancels the work.</param>
    public virtual Task OnInterviewCompleteAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Called when the device wakes up.</summary>
    public virtual void OnWakeUp() { }

    /// <summary>How a command class works, when it is not the standard way (see <see cref="DeviceHandler.GetDefinition"/>).</summary>
    /// <param name="cc">The command class.</param>
    public virtual CcDefinition? GetDefinition(CommandClasses cc) => null;

    /// <summary>Reports something: raised as <see cref="ZWaveDriver.DeviceEvent"/>, with <see cref="Id"/> as its source.</summary>
    /// <param name="name">The name of the event.</param>
    /// <param name="data">Its data, or null.</param>
    protected void RaiseEvent(string name, object? data = null) => _device?.Raise(name, data, id);

    internal void Attach(Device device)
    {
        _device = device;
        OnAttached();
    }
}
