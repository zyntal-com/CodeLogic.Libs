namespace CL.DeviceProtocols;

/// <summary>
/// What only one protocol needs to know about a product, e.g. what it does differently from the specification. It is left out for
/// devices that need nothing.
/// </summary>
public abstract class ProtocolPart : DeviceSection
{
    /// <summary>The protocol, one of <see cref="ProtocolNames"/>.</summary>
    public abstract string Protocol { get; }
}
