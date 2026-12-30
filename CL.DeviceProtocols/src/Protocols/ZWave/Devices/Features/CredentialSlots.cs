using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Application;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Devices;

/// <summary>
/// A fixed set of User Code slots that hold tags or codes, optionally learned from what the device reads. For keypads and
/// locks that use User Code CC their own way, e.g. a keypad that reports a swiped RFID tag as user ID 0 and accepts the same
/// raw bytes back into a slot. A sleeping device gets writes and reads at its next wake-up.
/// </summary>
/// <param name="id">Its ID on the device, e.g. "slots".</param>
/// <param name="from">The first user ID used as a slot.</param>
/// <param name="to">The last one.</param>
public sealed class CredentialSlots(string id, int from, int to) : ZWaveFeature(id), ICodeSlots
{
    private readonly Lock _lock = new();
    private TaskCompletionSource<byte[]>? _pendingRead;
    private IReadOnlyList<DeviceFunction>? _functions;

    /// <summary>First slot.</summary>
    public int From => from;

    /// <summary>Last slot.</summary>
    public int To => to;

    /// <summary>The user ID the device reports a tag or code with that it read, or null when it cannot learn.</summary>
    public int? LearnUserId { get; init; }

    /// <summary>Bytes per credential. Shorter raw ones are filled up with zeros.</summary>
    public int CodeLength { get; init; } = 10;

    /// <summary>Whether credentials are bytes, shown as hex, instead of ASCII codes.</summary>
    public bool Raw { get; init; }

    /// <summary>Whether a slot is cleared by writing zeros, not only by its status.</summary>
    public bool ClearWithZeros { get; init; }

    /// <summary>
    /// A code that people only type to wake the device, e.g. "1", or null. It is neither learned nor told, or a guide that asks to wake the device would store it.
    /// </summary>
    public string? WakeUpCode { get; init; }

    /// <summary>Whether a credential may be in one slot only.</summary>
    public bool Unique { get; init; } = true;

    /// <summary>How long learning waits by default.</summary>
    public TimeSpan LearnTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>The last credential the device read, or null.</summary>
    public byte[]? LastCredential { get; private set; }

    /// <summary>
    /// Raised with the bytes when the device reads a tag or code; also reported as the device event
    /// <c>credentialRead</c> (data: <c>credential</c> as text, <c>learning</c>, and <c>slot</c>: the slot that holds it, or null).
    /// A credential the device already knows is not read out: the device reports an Access Control event with the
    /// user ID instead, reported as <c>credentialUsed</c> (data: <c>slot</c>, <c>event</c>, <c>credential</c> if
    /// the slot has been read). Writes and reads of slots report
    /// <c>slotsChanged</c>.
    /// </summary>
    public event Action<byte[]>? CredentialRead;

    /// <summary>The slots as last known.</summary>
    public IReadOnlyList<CodeSlot> Slots =>
        [.. Enumerable.Range(From, To - From + 1).Select(slot => StoredCredential(slot) is { } c ? new CodeSlot(slot, true, Format(c)) : new CodeSlot(slot, IsRead(slot) ? false : null, null))];

    /// <inheritdoc/>
    public override IReadOnlyList<DeviceFunction> Functions => _functions ??= CreateFunctions();

    /// <inheritdoc/>
    public byte Endpoint => 0;

    /// <inheritdoc/>
    public bool CanLearn => LearnUserId is not null;

    /// <inheritdoc/>
    public string? LearnHint { get; init; }

    private CodeUse? _lastUse;

    /// <inheritdoc/>
    public CodeUse? LastUse
    {
        get
        {
            var last = Volatile.Read(ref _lastUse);
            // It may have been stored since, or its slot read.
            if (last is { Slot: null, Text: { } text }) return Slots.FirstOrDefault(s => s.IsUsed == true && s.Text == text) is { } holds ? last with { Slot = holds.Number } : last;
            return last is { Text: null, Slot: { } slot } && StoredCredential(slot) is { } held ? last with { Text = Format(held), Typed = TypedOf(held) } : last;
        }
    }

    // Keys that were typed arrive as their characters; the number of a tag is any bytes.
    private static string? TypedOf(byte[] code) => code.AsSpan().TrimEnd((byte)0) is { Length: > 0 } digits && !digits.ContainsAnyExceptInRange((byte)'0', (byte)'9') ? System.Text.Encoding.ASCII.GetString(digits) : null;

    private const byte AccessControl = ZWaveCapabilities.AccessControl;

    // The user ID in Access Control event parameters: one byte, or an embedded User Code Report (0x63 0x03 id ...).
    internal static int? UserIdOf(byte[]? p) => p switch
    {
        [var id] => id,
        [0x63, 0x03, var id, ..] => id,
        _ => null,
    };

    /// <summary>Reads the slots while the device is still awake from its interview.</summary>
    public override async Task OnInterviewCompleteAsync(CancellationToken cancellationToken) =>
        await RefreshAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc/>
    public override bool OnCommandReceived(CommandClass command)
    {
        // A stored credential was used: the device names the user (= slot) in an Access Control event, e.g.
        // "Keypad unlock operation, user 1". It does not send the raw bytes for credentials it knows.
        if (command is NotificationReport { NotificationType: AccessControl } n && UserIdOf(n.RawEventParameters) is { } user && user >= From && user <= To)
        {
            var held = StoredCredential(user);
            var key = n.NotificationEvent switch { ZWaveCapabilities.KeypadLock => ZWaveCapabilities.AwayKey, ZWaveCapabilities.KeypadUnlock => ZWaveCapabilities.HomeKey, _ => 0 };
            Volatile.Write(ref _lastUse, new CodeUse(DateTimeOffset.UtcNow, user, held is null ? null : Format(held))
            {
                Typed = held is null ? null : TypedOf(held), Button = Device.All<IButtons>().Where(b => b.NeedsCode).SelectMany(b => b.Buttons).FirstOrDefault(b => b.Number == key)?.Label,
            });
            RaiseEvent("credentialUsed", new { slot = user, @event = (int?)n.NotificationEvent, credential = held is null ? null : Format(held) });
            return false; // the generic notification handling still runs
        }
        if (LearnUserId is not { } learnId || command is not UserCodeReport report || report.UserId != learnId) return false;
        var credential = Normalize(report.RawCode ?? UserCodes.ToBytes(report.UserCode));
        if (IsEmpty(credential) || (WakeUpCode is { } wake && credential.AsSpan().SequenceEqual(Normalize(UserCodes.ToBytes(wake))))) return true;
        TaskCompletionSource<byte[]>? pending;
        lock (_lock)
        {
            LastCredential = credential;
            pending = _pendingRead;
            _pendingRead = null;
        }
        Volatile.Write(ref _lastUse, new CodeUse(DateTimeOffset.UtcNow, null, Format(credential)) { Typed = TypedOf(credential) });
        pending?.TrySetResult(credential);
        CredentialRead?.Invoke(credential);
        var known = Slots.FirstOrDefault(s => StoredCredential(s.Number) is { } c && c.AsSpan().SequenceEqual(credential));
        RaiseEvent("credentialRead", new { credential = Format(credential), learning = pending is not null, slot = known?.Number });
        return true; // the learn slot is not a user; keep it out of the value store
    }

    private IReadOnlyList<DeviceFunction> CreateFunctions()
    {
        var slot = new FunctionArgument("slot", ArgumentKind.Number, "Slot") { Min = from, Max = to };
        List<DeviceFunction> all =
        [
            new("store", "Store a tag or code", StoreAsync, slot, new("code", ArgumentKind.Text, Raw ? "Code (hex digits)" : "Code"),
                new("verify", ArgumentKind.Flag, "Read it back") { IsOptional = true }),
            new("clear", "Clear a slot", ClearAsync, slot),
            new("read", "Read a slot", ReadAsync, slot),
            new("refresh", "Read all slots", async (_, ct) =>
            {
                var read = await RefreshAsync(ct).ConfigureAwait(false);
                return read.IsFailure ? read.Error! : new DeviceFunctionResult("Slots read.", Slots);
            }),
        ];
        if (LearnUserId is not null) all.Insert(0, new("learn", "Learn a tag or code", LearnAsync, slot));
        return all;
    }

    private async Task<Result<DeviceFunctionResult>> LearnAsync(DeviceArguments args, CancellationToken ct)
    {
        var slot = args.Whole("slot") ?? -1;
        var learned = await LearnAsync(slot, null, ct).ConfigureAwait(false);
        return learned.IsFailure ? learned.Error! : new DeviceFunctionResult($"Stored in slot {slot}.", Format(learned.Value!));
    }

    private async Task<Result<DeviceFunctionResult>> StoreAsync(DeviceArguments args, CancellationToken ct)
    {
        var slot = args.Whole("slot") ?? -1;
        var text = args.Text("code") ?? "";
        if (ToBytes(text) is not { } bytes) return Error.Validation(DeviceProtocolsErrors.Invalid, "The code must be hex digits.");
        var stored = await StoreAsync(slot, bytes, ct).ConfigureAwait(false);
        if (stored.IsFailure) return stored.Error!;
        if (!args.Flag("verify")) return new DeviceFunctionResult($"Stored in slot {slot}.");
        // Read it back in the same wake-up: the device stays awake while commands are queued.
        var check = await ReadSlotAsync(slot, ct).ConfigureAwait(false);
        if (check.IsFailure) return check.Error!;
        return StoredCredential(slot) is { } held && held.AsSpan().SequenceEqual(Normalize(bytes))
            ? new DeviceFunctionResult($"Stored in slot {slot} and read back.", new { slot, verified = true, text = check.Value!.Text })
            : Error.Conflict(DeviceProtocolsErrors.Invalid, $"Slot {slot} was written, but the device reports {(check.Value!.Text ?? "it empty")}.");
    }

    private async Task<Result<DeviceFunctionResult>> ClearAsync(DeviceArguments args, CancellationToken ct)
    {
        var slot = args.Whole("slot") ?? -1;
        var cleared = await ClearAsync(slot, ct).ConfigureAwait(false);
        return cleared.IsFailure ? cleared.Error! : new DeviceFunctionResult($"Slot {slot} cleared.");
    }

    private async Task<Result<DeviceFunctionResult>> ReadAsync(DeviceArguments args, CancellationToken ct)
    {
        var slot = args.Whole("slot") ?? -1;
        var one = await ReadSlotAsync(slot, ct).ConfigureAwait(false);
        return one.IsFailure ? one.Error! : new DeviceFunctionResult(
            one.Value!.IsUsed == true ? $"Slot {slot} holds {one.Value.Text}." : $"Slot {slot} is empty.",
            new { slot, occupied = one.Value.IsUsed, text = one.Value.Text });
    }

    /// <summary>
    /// Waits for the next tag or code the device reads, then stores it in <paramref name="slot"/>.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="timeout">How long to wait for the tag or code (default <see cref="LearnTimeout"/>). Storing then
    /// waits for a sleeping device to wake up, unless <paramref name="cancellationToken"/> ends it.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    /// <returns>The stored credential bytes.</returns>
    public async Task<Result<byte[]>> LearnAsync(int slot, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (CheckSlot(slot) is { } bad) return bad;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout ?? LearnTimeout);
        var read = await NextAsync(limit.Token).ConfigureAwait(false);
        if (read.IsFailure) return read.Error!.Code == DeviceProtocolsErrors.Cancelled && !cancellationToken.IsCancellationRequested ? Error.Timeout(DeviceProtocolsErrors.Timeout, "No tag or code was read in time.") : read.Error;
        var credential = read.Value!;
        var stored = await StoreAsync(slot, credential, cancellationToken).ConfigureAwait(false);
        return stored.IsFailure ? stored.Error! : credential;
    }

    /// <inheritdoc/>
    public async Task<Result<string>> ReadNextAsync(CancellationToken cancellationToken = default)
    {
        var read = await NextAsync(cancellationToken).ConfigureAwait(false);
        return read.IsFailure ? read.Error! : Format(read.Value!);
    }

    private async Task<Result<byte[]>> NextAsync(CancellationToken cancellationToken)
    {
        if (LearnUserId is null) return Error.Validation(DeviceProtocolsErrors.NotSupported, "This device cannot learn.");
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock) _pendingRead = tcs;
        try
        {
            return await tcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Error.Unavailable(DeviceProtocolsErrors.Cancelled, "Learning was cancelled.");
        }
        finally
        {
            lock (_lock)
            {
                if (_pendingRead == tcs) _pendingRead = null;
            }
        }
    }

    /// <inheritdoc/>
    public Task<Result> StoreAsync(int slot, string code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        return ToBytes(code) is { } bytes ? StoreAsync(slot, bytes, cancellationToken) : Task.FromResult<Result>(Error.Validation(DeviceProtocolsErrors.Invalid, "The code must be hex digits."));
    }

    private byte[]? ToBytes(string text)
    {
        try { return Raw ? Convert.FromHexString(text.Replace(" ", "", StringComparison.Ordinal)) : UserCodes.ToBytes(text); }
        catch (FormatException) { return null; }
    }

    // Whether the device told about the slot, also when it is empty.
    private bool IsRead(int slot) => Node.GetValue(UserCodeCc.UserIdStatusValue(slot)) is int;

    /// <summary>Stores known credential bytes in a slot (e.g. tags exported from another system).</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="credential">1 to <see cref="CodeLength"/> bytes.</param>
    /// <param name="cancellationToken">Cancels waiting for a sleeping device.</param>
    public async Task<Result> StoreAsync(int slot, byte[] credential, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credential);
        if (CheckSlot(slot) is { } bad) return bad;
        if (credential.Length is 0 || credential.Length > CodeLength || IsEmpty(credential))
            return Error.Validation(DeviceProtocolsErrors.Invalid, $"A credential must be 1 to {CodeLength} bytes and not all zero.");
        var value = Normalize(credential);
        if (Unique && Slots.FirstOrDefault(s => s.Number != slot && StoredCredential(s.Number) is { } c && c.AsSpan().SequenceEqual(value)) is { } other)
            return Error.Conflict(DeviceProtocolsErrors.Invalid, $"This tag or code is already stored in slot {other.Number}.");
        return await WriteAsync(slot, UserIdStatus.Enabled, value, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Empties a slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="cancellationToken">Cancels waiting for a sleeping device.</param>
    public async Task<Result> ClearAsync(int slot, CancellationToken cancellationToken = default)
    {
        if (CheckSlot(slot) is { } bad) return bad;
        return await WriteAsync(slot, UserIdStatus.Available, ClearWithZeros ? new byte[CodeLength] : [], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads one slot from the device (at the next wake-up of a sleeping device), e.g. to check a write.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public async Task<Result<CodeSlot>> ReadSlotAsync(int slot, CancellationToken cancellationToken = default)
    {
        if (CheckSlot(slot) is { } bad) return bad;
        var r = await Driver.GetAsync(new UserCodeGet((byte)slot) { NodeId = Node.Id }, null, cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        Remember(slot, r.Value!.UserIdStatus, r.Value.RawCode ?? UserCodes.ToBytes(r.Value.UserCode));
        RaiseEvent("slotsChanged", new { slot });
        return Slots.First(s => s.Number == slot);
    }

    /// <summary>Reads all slots (at the next wake-up of a sleeping device).</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public async Task<Result<IReadOnlyList<CodeSlot>>> RefreshAsync(CancellationToken cancellationToken = default)
    {
        for (var slot = From; slot <= To; slot++)
        {
            var r = await Driver.GetAsync(new UserCodeGet((byte)slot) { NodeId = Node.Id }, null, cancellationToken).ConfigureAwait(false);
            if (r.IsFailure) return r.Error!;
            Remember(slot, r.Value!.UserIdStatus, r.Value.RawCode ?? UserCodes.ToBytes(r.Value.UserCode));
        }
        RaiseEvent("slotsChanged");
        return Result<IReadOnlyList<CodeSlot>>.Success(Slots);
    }

    private async Task<Result> WriteAsync(int slot, UserIdStatus status, byte[] code, CancellationToken ct)
    {
        var set = Raw || code.Length == 0 || ClearWithZeros && status == UserIdStatus.Available
            ? UserCodeSet.Raw(slot, status, code)
            : new UserCodeSet(slot, status, System.Text.Encoding.ASCII.GetString(code));
        set.NodeId = Node.Id;
        var sent = await Driver.SendCommandAsync(set, null, ct).ConfigureAwait(false);
        if (sent.IsFailure) return sent.Error!;
        Remember(slot, status, code);
        RaiseEvent("slotsChanged", new { slot });
        return Result.Success();
    }

    private void Remember(int slot, UserIdStatus status, byte[] code)
    {
        var empty = status == UserIdStatus.Available || IsEmpty(code);
        Driver.StoreValue(Node, new ValueUpdate(UserCodeCc.UserIdStatusValue(slot), (int)(empty ? UserIdStatus.Available : status)));
        Driver.StoreValue(Node, new ValueUpdate(UserCodeCc.UserCode(slot), empty ? "" : Raw ? Normalize(code) : System.Text.Encoding.ASCII.GetString(code)));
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

    private string Format(byte[] code) => Raw ? Convert.ToHexString(code) : System.Text.Encoding.ASCII.GetString(code).TrimEnd('\0');

    private byte[] Normalize(byte[] code)
    {
        if (!Raw) return code.AsSpan(0, Math.Min(code.Length, CodeLength)).ToArray();
        var padded = new byte[CodeLength];
        code.AsSpan(0, Math.Min(code.Length, CodeLength)).CopyTo(padded);
        return padded;
    }

    private static bool IsEmpty(byte[] code) => !code.AsSpan().ContainsAnyExcept((byte)0);

    private Error? CheckSlot(int slot) =>
        slot < From || slot > To ? Error.Validation(DeviceProtocolsErrors.Invalid, $"Slots are {From} to {To}.") : null;
}
