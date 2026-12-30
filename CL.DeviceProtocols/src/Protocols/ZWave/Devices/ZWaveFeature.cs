using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Driver;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;

namespace CL.DeviceProtocols.Protocols.ZWave.Devices;

/// <summary>
/// A part of a Z-Wave device with a behaviour of its own, that several devices can have, e.g. slots for tags. A <see cref="ZWavePart"/> adds it in
/// its constructor with <c>AddFeature</c>. One that is an <see cref="IDeviceCapability"/> is one of the capabilities of the device.
/// </summary>
/// <param name="id">Its ID on the device, e.g. "slots".</param>
public abstract class ZWaveFeature(string id)
{
    private ZWavePart? _part;

    /// <summary>Its ID on the device.</summary>
    public string Id => id;

    /// <summary>The device.</summary>
    public Device Device => Part.Device;

    private ZWavePart Part => _part ?? throw new InvalidOperationException($"\"{id}\" does not belong to a node yet.");

    /// <summary>The node.</summary>
    public ZWaveNode Node => Part.Node;

    /// <summary>The driver.</summary>
    protected ZWaveDriver Driver => Part.Driver;

    /// <summary>What it can do; the device offers these as its own.</summary>
    public virtual IReadOnlyList<DeviceFunction> Functions => [];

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

    /// <summary>How a command class works, when it is not the standard way (see <see cref="ZWavePart.GetDefinition"/>).</summary>
    /// <param name="cc">The command class.</param>
    public virtual CcDefinition? GetDefinition(CommandClasses cc) => null;

    /// <summary>Reports something: raised as <see cref="ZWaveDriver.DeviceEvent"/>, with <see cref="Id"/> as its source.</summary>
    /// <param name="name">The name of the event.</param>
    /// <param name="data">Its data, or null.</param>
    protected void RaiseEvent(string name, object? data = null) => _part?.RaiseEvent(name, data, id);

    internal void Attach(ZWavePart part)
    {
        _part = part;
        OnAttached();
    }
}
