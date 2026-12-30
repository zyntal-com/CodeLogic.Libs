using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;

namespace CL.DeviceProtocols.Protocols.ZWave.Controller;

/// <summary>How a new node is secured.</summary>
/// <remarks>Ported from zwave-js <c>InclusionStrategy</c>.</remarks>
public enum InclusionStrategy
{
    /// <summary>S2 when the node supports it; S0 only when the device class requires security (or <see cref="InclusionOptions.ForceSecurity"/>).</summary>
    Default,
    /// <summary>No security.</summary>
    Insecure,
    /// <summary>S0 only (legacy devices).</summary>
    SecurityS0,
    /// <summary>S2 only.</summary>
    SecurityS2,
}

/// <summary>Why secure bootstrapping failed.</summary>
/// <remarks>Ported from zwave-js <c>SecurityBootstrapFailure</c>.</remarks>
public enum SecurityBootstrapFailure
{
    /// <summary>The application cancelled (no classes granted, no PIN).</summary>
    UserCanceled,
    /// <summary>No network keys are configured for the needed classes.</summary>
    NoKeysConfigured,
    /// <summary>S2 needs <see cref="InclusionUserCallbacks"/> and none were given.</summary>
    S2NoUserCallbacks,
    /// <summary>A step timed out.</summary>
    Timeout,
    /// <summary>The node asked for parameters we do not support (scheme, curve, CSA, keys).</summary>
    ParameterMismatch,
    /// <summary>The node cancelled the key exchange.</summary>
    NodeCanceled,
    /// <summary>The PIN was wrong (the node's echo could not be decrypted).</summary>
    S2IncorrectPin,
    /// <summary>The node used the wrong key or asked for a key it was not granted.</summary>
    S2WrongSecurityLevel,
    /// <summary>The node supports S2 but was included with S0 only.</summary>
    S0Downgrade,
    /// <summary>Other failure.</summary>
    Unknown,
}

/// <summary>The classes the node asks for (S2 KEX Report) and whether it wants client-side authentication.</summary>
public sealed record InclusionGrant(IReadOnlyList<SecurityClass> SecurityClasses, bool ClientSideAuth);

/// <summary>
/// Callbacks the application answers during S2 inclusion: which classes to grant, and the PIN (first five digits of
/// the DSK printed on the device) for S2 Authenticated and Access Control.
/// </summary>
/// <remarks>Ported from zwave-js <c>InclusionUserCallbacks</c>.</remarks>
public sealed class InclusionUserCallbacks
{
    /// <summary>Returns the classes to grant (a subset of the requested ones), or null to cancel.</summary>
    public required Func<InclusionGrant, CancellationToken, Task<InclusionGrant?>> GrantSecurityClassesAsync { get; init; }

    /// <summary>
    /// Shows the DSK without its first five digits (e.g. "-12345-…") and returns the five-digit PIN, or null to cancel.
    /// </summary>
    public required Func<string, CancellationToken, Task<string?>> ValidateDskAndEnterPinAsync { get; init; }

    /// <summary>Called when bootstrapping was aborted, so the application can close its dialogs.</summary>
    public Action? Abort { get; init; }
}

/// <summary>Options for <see cref="Driver.ZWaveDriver.IncludeNodeAsync"/>.</summary>
public sealed record InclusionOptions
{
    /// <summary>How to secure the node.</summary>
    public InclusionStrategy Strategy { get; init; } = InclusionStrategy.Default;

    /// <summary>Use S0 with <see cref="InclusionStrategy.Default"/> even when the device class does not require security.</summary>
    public bool ForceSecurity { get; init; }

    /// <summary>Callbacks for S2 (grant classes, enter PIN). Required for S2.</summary>
    public InclusionUserCallbacks? UserCallbacks { get; init; }

    /// <summary>The full DSK when known in advance (SmartStart or a scanned code): skips the PIN prompt.</summary>
    public string? Dsk { get; init; }

    /// <summary>How long to wait for a node to start the inclusion.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Interview the node after inclusion.</summary>
    public bool Interview { get; init; } = true;
}

/// <summary>A node added to the network.</summary>
/// <param name="Node">The node.</param>
/// <param name="LowSecurity">True when the node should have been secured but bootstrapping failed.</param>
/// <param name="Failure">Why bootstrapping failed, when it did.</param>
public sealed record InclusionResult(ZWaveNode Node, bool LowSecurity, SecurityBootstrapFailure? Failure);

/// <summary>A SmartStart provisioning entry: the node is included automatically when it announces itself.</summary>
/// <remarks>Ported from zwave-js <c>SmartStartProvisioningEntry</c>.</remarks>
public sealed record ProvisioningEntry
{
    /// <summary>The device's DSK ("12345-12345-…").</summary>
    public required string Dsk { get; init; }

    /// <summary>The classes to grant.</summary>
    public required IReadOnlyList<SecurityClass> SecurityClasses { get; init; }

    /// <summary>Whether the node may be included (inactive entries are kept but ignored).</summary>
    public bool Active { get; init; } = true;

    /// <summary>Include over Z-Wave Long Range.</summary>
    public bool LongRange { get; init; }

    /// <summary>The node ID once included.</summary>
    public ushort? NodeId { get; set; }
}
