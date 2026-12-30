namespace CL.DeviceProtocols;

/// <summary>A stick that can be recognised by its USB IDs, before anything is sent to it.</summary>
/// <param name="VendorId">USB vendor ID.</param>
/// <param name="ProductId">USB product ID.</param>
/// <param name="Name">Its name for people.</param>
/// <param name="Protocols">What it speaks (<see cref="ProtocolNames"/>).</param>
public sealed record StickEntry(ushort VendorId, ushort ProductId, string Name, params IReadOnlyList<string> Protocols)
{
    /// <summary>
    /// Words that must be in what the device says about itself. Many sticks have the same USB chip and the same IDs; without the words
    /// it could be anything with that chip.
    /// </summary>
    public IReadOnlyList<string> Words { get; init; } = [];

    /// <summary>Whether a port has this stick.</summary>
    public bool Matches(SerialPortInfo port)
    {
        ArgumentNullException.ThrowIfNull(port);
        return port.VendorId == VendorId && port.ProductId == ProductId
            && Words.All(w => $"{port.Manufacturer} {port.Product} {Path.GetFileName(port.Port)}".Contains(w, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>A port that no network uses, and the stick in it when it is a known one.</summary>
/// <param name="Port">The port.</param>
/// <param name="Stick">The stick, or null.</param>
public sealed record FreePort(SerialPortInfo Port, StickEntry? Stick)
{
    /// <summary>"Z-Wave stick on COM3", or "COM5 (CP2102N USB to UART Bridge Controller)".</summary>
    public override string ToString() => Stick is null ? Port.ToString() : $"{Stick.Name} on {Port.Device}";
}

/// <summary>What a controller tells about itself. Reading it changes nothing.</summary>
/// <param name="Protocol">What it speaks, one of <see cref="ProtocolNames"/>.</param>
/// <param name="Name">What it is, e.g. "Aeotec ZW090, Z-Stick Gen5 USB Controller".</param>
public sealed record FoundController(string Protocol, string Name)
{
    /// <summary>The product in the catalogue, or null.</summary>
    public DeviceEntry? Product { get; init; }

    /// <summary>More about it, each a line for people: firmware, region, chip.</summary>
    public IReadOnlyList<string> Facts { get; init; } = [];

    /// <summary>How many devices are in its network already.</summary>
    public int Devices { get; init; }

    /// <summary>The name of the network whose data is here from an earlier time, or null.</summary>
    public string? KnownAs { get; init; }

    /// <summary>What the protocol needs to go on; only its own code looks at it.</summary>
    public object? Details { get; init; }
}

/// <summary>A network that is about to be added: the protocol asks what only it needs (<see cref="IProtocol.PrepareAsync"/>).</summary>
/// <param name="Config">Its settings, with name and connection.</param>
/// <param name="Found">The controller.</param>
/// <param name="Folder">Its folder; it may not exist yet.</param>
public sealed record NewNetwork(NetworkConfig Config, FoundController Found, string Folder)
{
    /// <summary>What to do right after it was connected, e.g. to set the region of a new stick. Null for nothing.</summary>
    public Func<Network, CancellationToken, Task<CodeLogic.Core.Results.Result>>? Started { get; set; }
}
