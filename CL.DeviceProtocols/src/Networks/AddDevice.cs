using CL.DeviceProtocols.Home;

namespace CL.DeviceProtocols;

/// <summary>How well what is said to a device is protected.</summary>
public enum DeviceSecurity
{
    /// <summary>Not at all.</summary>
    None,
    /// <summary>With an old or weak method.</summary>
    Basic,
    /// <summary>Encrypted, and the device was not checked by its PIN or code.</summary>
    Encrypted,
    /// <summary>Encrypted, and the device was checked.</summary>
    Authenticated,
}

/// <summary>How far adding a device is.</summary>
public enum AddDeviceStage
{
    /// <summary>The network waits for a device: do what its manual says, e.g. press its button.</summary>
    Waiting,
    /// <summary>A device was found, and is connected securely.</summary>
    Joining,
    /// <summary>It joined, and is asked what it is and can do.</summary>
    Reading,
}

/// <summary>What adding a device needs to know.</summary>
public sealed record AddDeviceRequest
{
    /// <summary>What to call it, or null.</summary>
    public string? Name { get; init; }

    /// <summary>The object of the home to put it in, or null.</summary>
    public HomeObject? Object { get; init; }

    /// <summary>How long to wait for a device.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How long to wait until it was read.</summary>
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Asks a person for the code on the device or its box, when it wants one: it gets a hint about which code, and returns it, or null to
    /// go on without. When this is null, the device is added without that check, if it can be.
    /// </summary>
    public Func<string, CancellationToken, Task<string?>>? AskCodeAsync { get; init; }

    /// <summary>Is told how far it is.</summary>
    public Action<AddDeviceStage>? Progress { get; init; }
}

/// <summary>A device that was added.</summary>
/// <param name="Device">The device, read and ready to use, unless <paramref name="IsReady"/> is false.</param>
/// <param name="Security">How it is protected.</param>
/// <param name="SecurityFailed">True when it should have been protected better, but that failed: remove it and try again.</param>
/// <param name="IsReady">False when it was not read completely yet, e.g. because it went to sleep. It goes on by itself.</param>
public sealed record AddedDevice(Device Device, DeviceSecurity Security, bool SecurityFailed, bool IsReady);

/// <summary>A device that was named in advance and joins by itself.</summary>
/// <param name="Id">What the list knows it by: for Z-Wave its DSK.</param>
/// <param name="Address">Its address once it joined, else null.</param>
public sealed record ExpectedDevice(string Id, string? Address);

/// <summary>What <see cref="Network.RunForAllAsync"/> did with one device.</summary>
/// <param name="Device">The device.</param>
/// <param name="Result">The result.</param>
public sealed record DeviceRunResult(Device Device, CodeLogic.Core.Results.Result<DeviceFunctionResult> Result);
