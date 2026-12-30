using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Serial.Host;

/// <summary>A parsed Serial API message (response, callback or unsolicited request).</summary>
public interface ISerialApiMessage
{
    /// <summary>The raw frame it was parsed from.</summary>
    SerialMessage Raw { get; }
}

/// <summary>A response or callback that reports success or failure of the command.</summary>
/// <remarks>Ported from zwave-js <c>SuccessIndicator</c>.</remarks>
public interface ISuccessIndicator
{
    /// <summary>Whether the command succeeded.</summary>
    bool IsOk { get; }
}

/// <summary>A callback that may be followed by more callbacks for the same command.</summary>
/// <remarks>Ported from zwave-js <c>MultiStageCallback</c>.</remarks>
public interface IMultiStageCallback
{
    /// <summary>Whether this is the last callback.</summary>
    bool IsFinal { get; }
}

/// <summary>A message the host could not give a typed form; carries just the frame.</summary>
/// <param name="Raw">The frame.</param>
public sealed record RawSerialApiMessage(SerialMessage Raw) : ISerialApiMessage;

/// <summary>What the host knows about the controller, used to encode and parse frames. Updated during start-up.</summary>
public sealed class SerialApiContext
{
    /// <summary>Width of node IDs in frames. Switches to <see cref="Core.NodeIdType.Long"/> after <c>SetNodeIdType</c>.</summary>
    public NodeIdType NodeIdType { get; set; } = NodeIdType.Short;

    /// <summary>The controller's SDK version, once known.</summary>
    public Version? SdkVersion { get; set; }

    /// <summary>Home ID, once known.</summary>
    public uint HomeId { get; set; }

    /// <summary>The controller's own node ID, once known.</summary>
    public ushort OwnNodeId { get; set; }

    /// <summary>Function IDs the controller supports (from <c>GetSerialApiCapabilities</c>); null until known.</summary>
    public IReadOnlySet<FunctionType>? SupportedFunctions { get; set; }

    /// <summary>Whether the controller supports a function. True while the capabilities are unknown.</summary>
    public bool Supports(FunctionType function) => SupportedFunctions?.Contains(function) ?? true;

    /// <summary>Whether the SDK is at least <paramref name="version"/>. False while unknown.</summary>
    public bool SdkAtLeast(Version version) => SdkVersion is not null && SdkVersion >= version;
}

/// <summary>How a command ended once the controller answered.</summary>
public enum SerialCommandStatus
{
    /// <summary>Every expected answer arrived and reported success.</summary>
    Ok,
    /// <summary>The response reported a failure (see <see cref="ISuccessIndicator"/>).</summary>
    ResponseNok,
    /// <summary>The callback reported a failure; for SendData this means the node did not ACK.</summary>
    CallbackNok,
}

/// <summary>The answer to a command: what arrived and whether it reported success.</summary>
/// <param name="Status">How it ended.</param>
/// <param name="Response">The parsed response, when the command expects one.</param>
/// <param name="Callback">The parsed final callback, when the command expects one.</param>
public sealed record SerialCommandResult(SerialCommandStatus Status, ISerialApiMessage? Response, ISerialApiMessage? Callback)
{
    /// <summary>True when <see cref="Status"/> is <see cref="SerialCommandStatus.Ok"/>.</summary>
    public bool IsOk => Status == SerialCommandStatus.Ok;

    /// <summary>The last message that arrived: the callback if there is one, else the response.</summary>
    public ISerialApiMessage? Final => Callback ?? Response;
}
