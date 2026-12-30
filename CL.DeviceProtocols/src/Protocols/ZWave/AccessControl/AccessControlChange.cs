using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Nodes;

namespace CL.DeviceProtocols.Protocols.ZWave.AccessControl;

/// <summary>
/// A user or credential changed, or learning a credential went on: through <see cref="AccessControlApi"/> or at the device
/// itself. A closed hierarchy: a switch over it must handle every case.
/// </summary>
/// <remarks>User ID 0, credential type None and slot 0 of a deletion mean "all of them".</remarks>
public closed record AccessControlChange
{
    /// <summary>A user was added.</summary>
    /// <param name="User">The user.</param>
    public sealed record UserAdded(UserData User) : AccessControlChange;

    /// <summary>A user was changed.</summary>
    /// <param name="User">The user as it is now.</param>
    public sealed record UserModified(UserData User) : AccessControlChange;

    /// <summary>A user was deleted, together with its credentials.</summary>
    /// <param name="UserId">The user ID (0: all users).</param>
    public sealed record UserDeleted(int UserId) : AccessControlChange;

    /// <summary>A credential was added.</summary>
    /// <param name="Credential">The credential.</param>
    public sealed record CredentialAdded(CredentialData Credential) : AccessControlChange;

    /// <summary>A credential was changed, or given to another user (then without its data).</summary>
    /// <param name="Credential">The credential as it is now.</param>
    public sealed record CredentialModified(CredentialData Credential) : AccessControlChange;

    /// <summary>A credential was deleted.</summary>
    /// <param name="UserId">The user it belonged to (0: every user).</param>
    /// <param name="Type">The credential type (None: every type).</param>
    /// <param name="Slot">The slot (0: every slot).</param>
    public sealed record CredentialDeleted(int UserId, UserCredentialType Type, int Slot) : AccessControlChange;

    /// <summary>Learning a credential goes on, e.g. one of several fingerprint scans is done.</summary>
    /// <param name="UserId">The user.</param>
    /// <param name="Type">The credential type.</param>
    /// <param name="Slot">The slot.</param>
    /// <param name="StepsRemaining">Steps left. Some devices say 0 although they still learn.</param>
    /// <param name="Status">What the device said.</param>
    public sealed record CredentialLearnProgress(int UserId, UserCredentialType Type, int Slot, int StepsRemaining, UserCredentialLearnStatus Status)
        : AccessControlChange;

    /// <summary>Learning a credential ended.</summary>
    /// <param name="UserId">The user.</param>
    /// <param name="Type">The credential type.</param>
    /// <param name="Slot">The slot.</param>
    /// <param name="Status">What the device said.</param>
    /// <param name="Success">Whether the credential was stored.</param>
    public sealed record CredentialLearnCompleted(int UserId, UserCredentialType Type, int Slot, UserCredentialLearnStatus Status, bool Success)
        : AccessControlChange;
}

/// <summary>A user or credential of a node changed.</summary>
/// <param name="Node">The node.</param>
/// <param name="Endpoint">The endpoint.</param>
/// <param name="Change">What changed.</param>
public sealed record AccessControlEventArgs(ZWaveNode Node, byte Endpoint, AccessControlChange Change);
