using System.Text.Json;
using CL.ZWave.Cc;
using CL.ZWave.Cc.Application;
using CL.ZWave.Cc.Specialized;
using CL.ZWave.Devices.Files;
using CodeLogic.Core.Results;

namespace CL.ZWave.Devices.Features;

/// <summary>One credential slot.</summary>
/// <param name="Slot">Slot number.</param>
/// <param name="Credential">The stored bytes, or null when the slot is empty or not read yet.</param>
/// <param name="Text">The credential as text (raw slots: hex; text slots: the code), or null.</param>
public sealed record CredentialSlot(int Slot, byte[]? Credential, string? Text)
{
    /// <summary>Whether something is stored.</summary>
    public bool IsOccupied => Credential is not null;
}

/// <summary>
/// Generic <c>credentialSlots</c> feature: a fixed set of User Code slots that hold tags or codes, optionally learned
/// from what the device reads. Serves keypads and locks that use User Code CC their own way, e.g. a keypad that
/// reports a swiped RFID tag as user ID 0 and accepts the same raw bytes back into a slot.
/// </summary>
/// <remarks>
/// Settings (all but <c>slots</c> optional):
/// <list type="bullet">
/// <item><c>slots</c>: <c>{ "from": 1, "to": 10 }</c>, the user IDs used as slots.</item>
/// <item><c>learnFrom</c>: <c>{ "userId": 0 }</c>, the user ID the device reports a read tag or code with; without it
/// there is no <c>learn</c> action.</item>
/// <item><c>codeLength</c>: bytes per credential; shorter values are padded with zeros (raw) or kept (text).</item>
/// <item><c>raw</c>: true when the credential is bytes (shown as hex), false for ASCII codes (default).</item>
/// <item><c>clear</c>: <c>"zeros"</c> writes <c>codeLength</c> zero bytes with status Available; <c>"status"</c>
/// (default) only sets status Available.</item>
/// <item><c>unique</c>: refuse a credential that is already in another slot (default true).</item>
/// <item><c>learnTimeoutSeconds</c>: how long <c>learn</c> waits for a tag or code (default 120).</item>
/// </list>
/// Actions: <c>learn {slot}</c>, <c>store {slot, code}</c> (hex for raw, text otherwise), <c>clear {slot}</c>,
/// <c>refresh</c>. A sleeping device gets writes and reads at its next wake-up.
/// </remarks>
public sealed class CredentialSlotsFeature : DeviceFeature
{
    /// <summary>The name used in device files.</summary>
    public const string TypeName = "credentialSlots";

    private readonly Lock _lock = new();
    private TaskCompletionSource<byte[]>? _pendingRead;

    /// <summary>Creates the feature from its entry.</summary>
    public CredentialSlotsFeature(DeviceFeatureConfig config) : base(config)
    {
        var s = config.Settings;
        var slots = FeatureJson.Object(s, "slots");
        From = (int)FeatureJson.Long(slots, "from", 1);
        To = (int)FeatureJson.Long(slots, "to", From);
        var learn = FeatureJson.Object(s, "learnFrom");
        LearnUserId = learn.ValueKind == JsonValueKind.Object ? (int)FeatureJson.Long(learn, "userId", 0) : null;
        CodeLength = (int)FeatureJson.Long(s, "codeLength", 10);
        Raw = FeatureJson.Bool(s, "raw", false);
        ClearWithZeros = FeatureJson.String(s, "clear") == "zeros";
        Unique = FeatureJson.Bool(s, "unique", true);
        LearnTimeout = TimeSpan.FromSeconds(FeatureJson.Long(s, "learnTimeoutSeconds", 120));
    }

    /// <summary>First slot.</summary>
    public int From { get; }

    /// <summary>Last slot.</summary>
    public int To { get; }

    /// <summary>The user ID read credentials are reported with, or null (no learning).</summary>
    public int? LearnUserId { get; }

    /// <summary>Bytes per credential.</summary>
    public int CodeLength { get; }

    /// <summary>Whether credentials are raw bytes.</summary>
    public bool Raw { get; }

    /// <summary>Whether clearing writes zero bytes.</summary>
    public bool ClearWithZeros { get; }

    /// <summary>Whether a credential may be in one slot only.</summary>
    public bool Unique { get; }

    /// <summary>How long <see cref="LearnAsync"/> waits by default.</summary>
    public TimeSpan LearnTimeout { get; }

    /// <summary>The last credential the device read, or null.</summary>
    public byte[]? LastCredential { get; private set; }

    /// <summary>
    /// Raised with the bytes when the device reads a tag or code; also reported as the feature event
    /// <c>credentialRead</c> (data: <c>credential</c> as text, <c>learning</c>, and <c>slot</c>: the slot that holds it, or null).
    /// A credential the device already knows is not read out: the device reports an Access Control event with the
    /// user ID instead, reported as <c>credentialUsed</c> (data: <c>slot</c>, <c>event</c>, <c>credential</c> if
    /// the slot has been read). Writes and reads of slots report
    /// <c>slotsChanged</c>.
    /// </summary>
    public event Action<byte[]>? CredentialRead;

    /// <summary>The slots as last known.</summary>
    public IReadOnlyList<CredentialSlot> Slots =>
        [.. Enumerable.Range(From, To - From + 1).Select(slot => StoredCredential(slot) is { } c ? new CredentialSlot(slot, c, Format(c)) : new CredentialSlot(slot, null, null))];

    /// <inheritdoc/>
    public override IReadOnlyList<string> Actions => LearnUserId is null ? ["store", "clear", "read", "refresh"] : ["learn", "store", "clear", "read", "refresh"];

    /// <inheritdoc/>
    public override object? State => new { slots = Slots.Select(s => new { slot = s.Slot, occupied = s.IsOccupied, text = s.Text }), lastCredential = LastCredential is { } c ? Format(c) : null, raw = Raw, codeLength = CodeLength };

    private const byte AccessControl = 6;

    // The user ID in Access Control event parameters: one byte, or an embedded User Code Report (0x63 0x03 id ...).
    private static int? UserIdOf(byte[]? p) => p switch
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
            RaiseEvent("credentialUsed", new { slot = user, @event = (int?)n.NotificationEvent, credential = held is null ? null : Format(held) });
            return false; // the generic notification handling still runs
        }
        if (LearnUserId is not { } learnId || command is not UserCodeReport report || report.UserId != learnId) return false;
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
        var known = Slots.FirstOrDefault(s => s.Credential is { } c && c.AsSpan().SequenceEqual(credential));
        RaiseEvent("credentialRead", new { credential = Format(credential), learning = pending is not null, slot = known?.Slot });
        return true; // the learn slot is not a user; keep it out of the value store
    }

    /// <inheritdoc/>
    public override async Task<Result<FeatureActionResult>> InvokeAsync(string action, JsonElement? arguments, CancellationToken cancellationToken = default)
    {
        var args = arguments ?? default;
        var slot = (int)FeatureJson.Long(args, "slot", -1);
        switch (action)
        {
            case "learn":
                var learned = await LearnAsync(slot, null, cancellationToken).ConfigureAwait(false);
                return learned.IsFailure ? learned.Error! : new FeatureActionResult($"Stored in slot {slot}.", Format(learned.Value!));
            case "store":
                if (FeatureJson.String(args, "code") is not { Length: > 0 } text)
                    return Error.Validation(ZWaveErrors.PayloadInvalid, "store needs a code.");
                byte[] bytes;
                try
                {
                    bytes = Raw ? Convert.FromHexString(text.Replace(" ", "", StringComparison.Ordinal)) : UserCodes.ToBytes(text);
                }
                catch (FormatException)
                {
                    return Error.Validation(ZWaveErrors.PayloadInvalid, "The code must be hex digits.");
                }
                var stored = await StoreAsync(slot, bytes, cancellationToken).ConfigureAwait(false);
                if (stored.IsFailure) return stored.Error!;
                if (!FeatureJson.Bool(args, "verify", false)) return new FeatureActionResult($"Stored in slot {slot}.");
                // Read it back in the same wake-up: the device stays awake while commands are queued.
                var check = await ReadSlotAsync(slot, cancellationToken).ConfigureAwait(false);
                if (check.IsFailure) return check.Error!;
                return check.Value!.Credential is { } held && held.AsSpan().SequenceEqual(Normalize(bytes))
                    ? new FeatureActionResult($"Stored in slot {slot} and read back.", new { slot, verified = true, text = check.Value.Text })
                    : Error.Conflict(ZWaveErrors.PayloadInvalid, $"Slot {slot} was written, but the device reports {(check.Value.Text ?? "it empty")}.");
            case "clear":
                var cleared = await ClearAsync(slot, cancellationToken).ConfigureAwait(false);
                return cleared.IsFailure ? cleared.Error! : new FeatureActionResult($"Slot {slot} cleared.");
            case "read":
                var one = await ReadSlotAsync(slot, cancellationToken).ConfigureAwait(false);
                return one.IsFailure ? one.Error! : new FeatureActionResult(
                    one.Value!.IsOccupied ? $"Slot {slot} holds {one.Value.Text}." : $"Slot {slot} is empty.",
                    new { slot, occupied = one.Value.IsOccupied, text = one.Value.Text });
            case "refresh":
                var read = await RefreshAsync(cancellationToken).ConfigureAwait(false);
                return read.IsFailure ? read.Error! : new FeatureActionResult("Slots read.", State);
            default:
                return await base.InvokeAsync(action, arguments, cancellationToken).ConfigureAwait(false);
        }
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
        if (LearnUserId is null) return Error.Validation(ZWaveErrors.PayloadInvalid, $"Feature '{Id}' cannot learn (no learnFrom).");
        if (CheckSlot(slot) is { } bad) return bad;
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock) _pendingRead = tcs;
        byte[] credential;
        try
        {
            credential = await tcs.Task.WaitAsync(timeout ?? LearnTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return Error.Timeout(ZWaveErrors.NodeTimeout, $"Node {Node.Id}: no tag or code was read in time.");
        }
        catch (OperationCanceledException)
        {
            return Error.Unavailable(ZWaveErrors.Cancelled, "Learning was cancelled.");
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

    /// <summary>Stores known credential bytes in a slot (e.g. tags exported from another system).</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="credential">1 to <see cref="CodeLength"/> bytes.</param>
    /// <param name="cancellationToken">Cancels waiting for a sleeping device.</param>
    public async Task<Result> StoreAsync(int slot, byte[] credential, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credential);
        if (CheckSlot(slot) is { } bad) return bad;
        if (credential.Length is 0 || credential.Length > CodeLength || IsEmpty(credential))
            return Error.Validation(ZWaveErrors.PayloadInvalid, $"A credential must be 1 to {CodeLength} bytes and not all zero.");
        var value = Normalize(credential);
        if (Unique && Slots.FirstOrDefault(s => s.Slot != slot && s.Credential is { } c && c.AsSpan().SequenceEqual(value)) is { } other)
            return Error.Conflict(ZWaveErrors.PayloadInvalid, $"This tag or code is already stored in slot {other.Slot}.");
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
    public async Task<Result<CredentialSlot>> ReadSlotAsync(int slot, CancellationToken cancellationToken = default)
    {
        if (CheckSlot(slot) is { } bad) return bad;
        var r = await Driver.GetAsync(new UserCodeGet((byte)slot) { NodeId = Node.Id }, null, cancellationToken).ConfigureAwait(false);
        if (r.IsFailure) return r.Error!;
        Remember(slot, r.Value!.UserIdStatus, r.Value.RawCode ?? UserCodes.ToBytes(r.Value.UserCode));
        RaiseEvent("slotsChanged", new { slot });
        return Slots.First(s => s.Slot == slot);
    }

    /// <summary>Reads all slots (at the next wake-up of a sleeping device).</summary>
    /// <param name="cancellationToken">Cancels waiting.</param>
    public async Task<Result<IReadOnlyList<CredentialSlot>>> RefreshAsync(CancellationToken cancellationToken = default)
    {
        for (var slot = From; slot <= To; slot++)
        {
            var r = await Driver.GetAsync(new UserCodeGet((byte)slot) { NodeId = Node.Id }, null, cancellationToken).ConfigureAwait(false);
            if (r.IsFailure) return r.Error!;
            Remember(slot, r.Value!.UserIdStatus, r.Value.RawCode ?? UserCodes.ToBytes(r.Value.UserCode));
        }
        RaiseEvent("slotsChanged");
        return Result<IReadOnlyList<CredentialSlot>>.Success(Slots);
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
        slot < From || slot > To ? Error.Validation(ZWaveErrors.PayloadInvalid, $"Slots are {From} to {To}.") : null;

    /// <summary>The feature type.</summary>
    public sealed class Type : IDeviceFeatureType
    {
        /// <inheritdoc/>
        public string Name => TypeName;

        /// <inheritdoc/>
        public IEnumerable<FeatureMessage> Validate(JsonElement settings)
        {
            foreach (var m in FeatureJson.Unknown(settings, null, "type", "id", "commandClass", "slots", "learnFrom", "codeLength", "raw", "clear", "unique", "learnTimeoutSeconds"))
                yield return m;
            if (FeatureJson.String(settings, "commandClass") is { } cc && cc != "UserCode")
                yield return new FeatureMessage("commandClass", "Only \"UserCode\" is supported.");
            var slots = FeatureJson.Object(settings, "slots");
            if (slots.ValueKind != JsonValueKind.Object)
            {
                yield return new FeatureMessage("slots", "Required: { \"from\": 1, \"to\": 10 }.");
            }
            else
            {
                foreach (var m in FeatureJson.Unknown(slots, "slots", "from", "to")) yield return m;
                var from = FeatureJson.Long(slots, "from", -1);
                var to = FeatureJson.Long(slots, "to", -1);
                if (from is < 1 or > 255 || to is < 1 or > 255 || to < from)
                    yield return new FeatureMessage("slots", "from and to must be user IDs 1 to 255, from <= to.");
            }
            var learn = FeatureJson.Object(settings, "learnFrom");
            if (learn.ValueKind == JsonValueKind.Object)
            {
                foreach (var m in FeatureJson.Unknown(learn, "learnFrom", "userId")) yield return m;
                if (FeatureJson.Long(learn, "userId", -1) is < 0 or > 255)
                    yield return new FeatureMessage("learnFrom.userId", "Expected a user ID 0 to 255.");
            }
            if (FeatureJson.Long(settings, "codeLength", 10) is < 1 or > 32)
                yield return new FeatureMessage("codeLength", "Expected 1 to 32.");
            if (FeatureJson.String(settings, "clear") is { } clear && clear is not ("zeros" or "status"))
                yield return new FeatureMessage("clear", "Use \"zeros\" or \"status\".");
            if (FeatureJson.Long(settings, "learnTimeoutSeconds", 120) is < 1 or > 3600)
                yield return new FeatureMessage("learnTimeoutSeconds", "Expected 1 to 3600.");
        }

        /// <inheritdoc/>
        public DeviceFeature Create(DeviceFeatureConfig config) => new CredentialSlotsFeature(config);
    }
}
