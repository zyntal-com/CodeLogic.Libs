using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Controller;

/// <summary>How the controller joins another network (see <see cref="Driver.ZWaveDriver.BeginJoiningNetworkAsync(JoinNetworkOptions, CancellationToken)"/>).</summary>
/// <remarks>Ported from zwave-js <c>JoinNetworkOptions</c> and <c>JoinNetworkUserCallbacks</c>.</remarks>
public sealed record JoinNetworkOptions
{
    /// <summary>The security classes to ask for; all of them by default. The including controller decides which it grants.</summary>
    public IReadOnlyList<SecurityClass> RequestedClasses { get; init; } = SecurityClasses.Order;

    /// <summary>
    /// Shows the DSK of this controller. The user enters its first five digits (the PIN) at the including controller.
    /// Called only when S2 Authenticated or S2 Access Control was granted.
    /// </summary>
    public Action<string>? ShowDsk { get; init; }

    /// <summary>The DSK is no longer needed: it was verified, or the key exchange failed.</summary>
    public Action? HideDsk { get; init; }
}

/// <summary>How joining another network ended.</summary>
/// <param name="Joined">Whether the controller is part of another network now. All else is only meaningful then.</param>
/// <param name="NodeId">The node ID of the controller in that network.</param>
/// <param name="HomeId">The home ID of that network; 0 when it could not be read.</param>
/// <param name="GrantedClasses">The security classes the controller got keys for, highest first; empty without security.</param>
/// <param name="Failure">Why the key exchange failed. Null when it succeeded and when the other controller did not start one.</param>
public sealed record JoinNetworkResult(bool Joined, ushort NodeId, uint HomeId, IReadOnlyList<SecurityClass> GrantedClasses, SecurityBootstrapFailure? Failure);
