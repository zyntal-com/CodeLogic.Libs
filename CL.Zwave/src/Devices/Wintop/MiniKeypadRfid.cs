using CL.Zwave.Cc;
using CL.Zwave.Cc.Specialized;
using CodeLogic.Core.Results;

namespace CL.Zwave.Devices.Wintop;

/// <summary>One memory slot of the keypad.</summary>
/// <param name="Slot">Slot number (1–10).</param>
/// <param name="Credential">The stored tag or code bytes, or null when the slot is empty or not read yet.</param>
public sealed record KeypadSlot(int Slot, byte[]? Credential)
{
    /// <summary>Whether a tag or code is stored.</summary>
    public bool IsOccupied => Credential is not null;
}

/// <summary>
/// Wintop / Zipato / Vision "Mini Keypad RFID" (also sold under the Schlage name): a battery keypad with an RFID reader
/// and ten memory slots, each holding a tag or a code.
/// </summary>
/// <remarks>
/// <para>
/// The keypad does not take ASCII user codes the way the User Code CC specification describes. When someone presses
/// Home and then swipes a tag (or types a code and presses Enter), it sends a User Code Report for user ID 0 with the
/// raw bytes it read. To accept that tag or code, those exact bytes are written back with User Code Set into slot 1–10
/// (the Jeedom / OpenZWave flow). A slot is cleared by writing ten zero bytes. The same tag or code cannot be in two
/// slots.
/// </para>
/// <para>
/// The keypad sleeps, so a Set is sent the next time it wakes up: press Home, 1, Enter on the keypad. The methods
/// here return once the keypad has received the command.
/// </para>
/// </remarks>
public sealed class MiniKeypadRfid : DeviceHandler
{
    /// <summary>Number of memory slots.</summary>
    public const int SlotCount = 10;

    /// <summary>Length of a stored credential in bytes.</summary>
    public const int CredentialLength = 10;

    /// <summary>The definition: Wintop (0x0097), product type 0x6131, products 0x4101, 0x4501 and 0x5501.</summary>
    public static DeviceDefinition Device { get; } = new("Wintop Mini Keypad RFID",
        [new(0x0097, 0x6131, 0x4101), new(0x0097, 0x6131, 0x4501), new(0x0097, 0x6131, 0x5501)],
        () => new MiniKeypadRfid());

    private readonly Lock _lock = new();
    private TaskCompletionSource<byte[]>? _pendingRead;

    /// <summary>The last tag or code the keypad read (user ID 0), or null.</summary>
    public byte[]? LastCredential { get; private set; }

    /// <summary>Raised with the raw bytes when the keypad reads a tag or code (after Home, or after Away).</summary>
    public event Action<byte[]>? CredentialRead;

    /// <summary>The slots as last known (from interview, reports and the writes done here).</summary>
    public IReadOnlyList<KeypadSlot> Slots =>
        [.. Enumerable.Range(1, SlotCount).Select(slot => new KeypadSlot(slot, StoredCredential(slot)))];

    /// <summary>Reads the ten slots while the keypad is still awake from its interview.</summary>
    public override async Task OnInterviewCompleteAsync(CancellationToken cancellationToken) =>
        await RefreshAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc/>
    public override bool OnCommandReceived(CommandClass command)
    {
        if (command is not UserCodeReport { UserId: 0 } report) return false;
        var credential = Normalize(report.RawCode ?? UserCodes.ToBytes(report.UserCode));
        if (IsEmpty(credential)) return true;
        TaskCompletionSource<byte[]>? pending;
        lock (_lock)
        {
            LastCredential = credential;
            pending = _pendingRead;
            _pendingRead = null;
        }
        pending?.TrySetResult(credential);
        CredentialRead?.Invoke(credential);
        return true; // slot 0 is not a user; keep it out of the value store
    }

    /// <summary>
    /// Waits for the next tag or code the keypad reads (the user presses Home and swipes a tag, or types a code and
    /// presses Enter), then stores it in <paramref name="slot"/>.
    /// </summary>
    /// <param name="slot">Slot 1–10.</param>
    /// <param name="timeout">How long to wait for the tag or code (default 2 minutes). Storing then waits for the
    /// keypad to wake up (Home, 1, Enter) without a limit, unless <paramref name="cancellationToken"/> ends it.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    /// <returns>The stored credential bytes.</returns>
    public async Task<Result<byte[]>> LearnAsync(int slot, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (CheckSlot(slot) is { } bad) return bad;
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock) _pendingRead = tcs;
        byte[] credential;
        try
        {
            credential = await tcs.Task.WaitAsync(timeout ?? TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return Error.Timeout(ZwaveErrors.NodeTimeout, $"Node {Node.Id}: no tag or code was read in time (press Home, then swipe the tag).");
        }
        catch (OperationCanceledException)
        {
            return Error.Unavailable(ZwaveErrors.Cancelled, "Learning was cancelled.");
        }
        finally
        {
            lock (_lock)
            {
                if (_pendingRead == tcs) _pendingRead = null;
            }
        }
        var stored = await StoreAsync(slot, credential, cancellationToken).ConfigureAwait(false);
        return stored.IsFailure ? stored.Error! : credential;
    }

    /// <summary>
    /// Stores known credential bytes in a slot, e.g. tags exported from another system (Jeedom / OpenZWave show them as
    /// 20 hex digits: use <see cref="Convert.FromHexString(string)"/>).
    /// </summary>
    /// <param name="slot">Slot 1–10.</param>
    /// <param name="credential">1–10 bytes; shorter values are padded with zeros.</param>
    /// <param name="cancellationToken">Cancels waiting for the keypad to wake up.</param>
    public async Task<Result> StoreAsync(int slot, byte[] credential, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credential);
        if (CheckSlot(slot) is { } bad) return bad;
        if (credential.Length is 0 or > CredentialLength || IsEmpty(credential))
            return Error.Validation(ZwaveErrors.PayloadInvalid, $"A credential must be 1 to {CredentialLength} bytes and not all zero.");
        var padded = Normalize(credential);
        var other = Slots.FirstOrDefault(s => s.Slot != slot && s.Credential is { } c && c.AsSpan().SequenceEqual(padded));
        if (other is not null)
            return Error.Conflict(ZwaveErrors.PayloadInvalid, $"This tag or code is already stored in slot {other.Slot}; the keypad allows it only once.");
        return await WriteAsync(slot, UserIdStatus.Enabled, padded, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Empties a slot.</summary>
    /// <param name="slot">Slot 1–10.</param>
    /// <param name="cancellationToken">Cancels waiting for the keypad to wake up.</param>
    public async Task<Result> ClearAsync(int slot, CancellationToken cancellationToken = default)
    {
        if (CheckSlot(slot) is { } bad) return bad;
        return await WriteAsync(slot, UserIdStatus.Available, new byte[CredentialLength], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads all slots from the keypad (at its next wake-up).</summary>
    /// <param name="cancellationToken">Cancels waiting for the keypad to wake up.</param>
    public async Task<Result<IReadOnlyList<KeypadSlot>>> RefreshAsync(CancellationToken cancellationToken = default)
    {
        for (var slot = 1; slot <= SlotCount; slot++)
        {
            var r = await Driver.GetAsync(new UserCodeGet((byte)slot) { NodeId = Node.Id }, null, cancellationToken).ConfigureAwait(false);
            if (r.IsFailure) return r.Error!;
            Remember(slot, r.Value!.UserIdStatus, r.Value.RawCode ?? UserCodes.ToBytes(r.Value.UserCode));
        }
        return Result<IReadOnlyList<KeypadSlot>>.Success(Slots);
    }

    private async Task<Result> WriteAsync(int slot, UserIdStatus status, byte[] code, CancellationToken ct)
    {
        var set = UserCodeSet.Raw(slot, status, code);
        set.NodeId = Node.Id;
        var sent = await Driver.SendCommandAsync(set, null, ct).ConfigureAwait(false);
        if (sent.IsFailure) return sent.Error!;
        Remember(slot, status, code);
        return Result.Success();
    }

    private void Remember(int slot, UserIdStatus status, byte[] code)
    {
        var empty = status == UserIdStatus.Available || IsEmpty(code);
        Driver.StoreValue(Node, new ValueUpdate(UserCodeCc.UserIdStatusValue(slot), (int)(empty ? UserIdStatus.Available : status)));
        Driver.StoreValue(Node, new ValueUpdate(UserCodeCc.UserCode(slot), empty ? "" : Normalize(code)));
    }

    private byte[]? StoredCredential(int slot)
    {
        if (Node.GetValue(UserCodeCc.UserIdStatusValue(slot)) is not int status || status == (int)UserIdStatus.Available) return null;
        var code = Node.GetValue(UserCodeCc.UserCode(slot)) switch
        {
            byte[] b => b,
            string s when s.Length > 0 => UserCodes.ToBytes(s),
            _ => null,
        };
        return code is null || IsEmpty(code) ? null : Normalize(code);
    }

    private static byte[] Normalize(byte[] code)
    {
        var padded = new byte[CredentialLength];
        code.AsSpan(0, Math.Min(code.Length, CredentialLength)).CopyTo(padded);
        return padded;
    }

    private static bool IsEmpty(byte[] code) => !code.AsSpan().ContainsAnyExcept((byte)0);

    private static Error? CheckSlot(int slot) =>
        slot is < 1 or > SlotCount ? Error.Validation(ZwaveErrors.PayloadInvalid, $"The keypad has slots 1 to {SlotCount}.") : null;
}
