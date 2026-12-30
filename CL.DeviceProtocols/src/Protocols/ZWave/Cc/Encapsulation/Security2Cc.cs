using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;

// Ported from zwave-js cc/src/cc/Security2CC.ts and cc/src/lib/Security2/Extension.ts.

/// <summary>Why an S2 command could not be decoded. The driver answers most of these with a Nonce Report.</summary>
public enum Security2DecodeError
{
    /// <summary>No SPAN with the sender: answer with a Nonce Report (SOS).</summary>
    NoSpan,
    /// <summary>No MPAN for the multicast group: answer the follow-up with a Nonce Report (MOS).</summary>
    NoMpan,
    /// <summary>Decryption failed: resync with a Nonce Report (SOS).</summary>
    CannotDecode,
    /// <summary>Multicast decryption failed.</summary>
    CannotDecodeMulticast,
    /// <summary>The sequence number was seen already: drop silently.</summary>
    Duplicate,
    /// <summary>The sender has no security class.</summary>
    NoSecurityClass,
    /// <summary>A malformed or unknown critical extension.</summary>
    InvalidExtension,
    /// <summary>The security manager or own node ID is missing.</summary>
    NotReady,
}

/// <summary>An S2 frame could not be decoded.</summary>
/// <param name="error">Why.</param>
/// <param name="message">Details.</param>
public sealed class Security2DecodeException(Security2DecodeError error, string message) : InvalidOperationException(message)
{
    /// <summary>Why.</summary>
    public Security2DecodeError Error => error;
}

/// <summary>KEX fail reasons.</summary>
public enum KexFailType : byte
{
    /// <summary>No requested key can be granted (KEX_KEY).</summary>
    NoKeyMatch = 0x01,
    /// <summary>No KEX scheme in common (KEX_SCHEME).</summary>
    NoSupportedScheme = 0x02,
    /// <summary>No ECDH curve in common (KEX_CURVES).</summary>
    NoSupportedCurve = 0x03,
    /// <summary>Decryption failed.</summary>
    Decrypt = 0x05,
    /// <summary>Bootstrapping was cancelled (CANCEL).</summary>
    BootstrappingCanceled = 0x06,
    /// <summary>The echoed KEX frame differs or used the wrong security level (AUTH).</summary>
    WrongSecurityLevel = 0x07,
    /// <summary>A key was requested that was not granted (GET).</summary>
    KeyNotGranted = 0x08,
    /// <summary>A key could not be verified (VERIFY).</summary>
    NoVerify = 0x09,
    /// <summary>The key report differs (REPORT).</summary>
    DifferentKey = 0x0A,
}

/// <summary>S2 extension types.</summary>
public enum Security2ExtensionType : byte
{
    /// <summary>Sender entropy (SPAN).</summary>
    Span = 0x01,
    /// <summary>Multicast PAN (encrypted).</summary>
    Mpan = 0x02,
    /// <summary>Multicast group.</summary>
    Mgrp = 0x03,
    /// <summary>Multicast out of sync.</summary>
    Mos = 0x04,
}

/// <summary>An S2 extension.</summary>
/// <param name="Type">Type (6 bits).</param>
/// <param name="Critical">Must be understood.</param>
/// <param name="Payload">Data.</param>
public record Security2Extension(Security2ExtensionType Type, bool Critical, byte[] Payload)
{
    /// <summary>Whether the extension goes in the encrypted part.</summary>
    public bool IsEncrypted => Type == Security2ExtensionType.Mpan;

    /// <summary>Sender entropy (16 bytes) of a SPAN extension.</summary>
    public static Security2Extension Span(byte[] senderEi) =>
        senderEi.Length == 16 ? new(Security2ExtensionType.Span, true, senderEi) : throw new ArgumentException("The sender's entropy must be 16 bytes.");

    /// <summary>MPAN extension: group and inner state (16 bytes).</summary>
    public static Security2Extension Mpan(byte groupId, byte[] innerState) =>
        innerState.Length == 16 ? new(Security2ExtensionType.Mpan, true, [groupId, .. innerState]) : throw new ArgumentException("The MPAN state must be 16 bytes.");

    /// <summary>MGRP extension: multicast group.</summary>
    public static Security2Extension Mgrp(byte groupId) => new(Security2ExtensionType.Mgrp, true, [groupId]);

    /// <summary>MOS extension.</summary>
    public static Security2Extension Mos() => new(Security2ExtensionType.Mos, false, []);

    /// <summary>The sender EI of a SPAN extension.</summary>
    public byte[]? SenderEi => Type == Security2ExtensionType.Span ? Payload : null;

    /// <summary>The group of an MGRP or MPAN extension.</summary>
    public byte? GroupId => Type is Security2ExtensionType.Mgrp or Security2ExtensionType.Mpan && Payload.Length > 0 ? Payload[0] : null;

    /// <summary>The inner MPAN state.</summary>
    public byte[]? InnerMpanState => Type == Security2ExtensionType.Mpan ? Payload[1..] : null;

    internal static int? ExpectedLength(Security2ExtensionType type) => type switch
    {
        Security2ExtensionType.Span => 18,
        Security2ExtensionType.Mpan => 19,
        Security2ExtensionType.Mgrp => 3,
        Security2ExtensionType.Mos => 2,
        _ => null,
    };

    internal byte[] Serialize(bool moreToFollow) =>
        [(byte)(2 + Payload.Length), (byte)((moreToFollow ? 0x80 : 0) | (Critical ? 0x40 : 0) | ((byte)Type & 0x3F)), .. Payload];

    /// <summary>Parses extensions (zwave-js <c>parseExtensions</c>). Returns the kept ones, whether the command must be dropped, and the bytes read.</summary>
    internal static (List<Security2Extension> Extensions, bool MustDiscard, int BytesRead) ParseAll(ReadOnlySpan<byte> buffer, bool wasEncrypted)
    {
        List<Security2Extension> list = [];
        var mustDiscard = false;
        var offset = 0;
        while (true)
        {
            if (buffer.Length < offset + 2) return (list, true, offset);
            var actual = buffer[offset];
            var rawType = (byte)(buffer[offset + 1] & 0x3F);
            var expected = ExpectedLength((Security2ExtensionType)rawType);
            var length = expected ?? actual;
            if (length < 2 || length > buffer.Length - offset - (wasEncrypted ? 0 : S2Ccm.TagSize)) return (list, true, offset);

            var data = buffer.Slice(offset, length);
            offset += length;
            var moreToFollow = (data[1] & 0x80) != 0;
            var critical = (data[1] & 0x40) != 0;
            var type = (Security2ExtensionType)rawType;
            var payload = data[2..Math.Min(data.Length, Math.Max(2, (int)actual))].ToArray();

            var known = Enum.IsDefined(type);
            var valid = type switch
            {
                Security2ExtensionType.Span => payload.Length == 16,
                Security2ExtensionType.Mpan => payload.Length == 17,
                Security2ExtensionType.Mgrp => payload.Length == 1,
                _ => true,
            };
            // An unknown critical extension discards the command, but the others still count: the group ID of a multicast
            // is needed to advance its MPAN.
            if (!known && critical) mustDiscard = true;
            var keep = known && valid && (type == Security2ExtensionType.Mpan ? wasEncrypted : !wasEncrypted);
            // A length field that differs from the known length means the extension is ignored.
            if (keep && (expected is null || actual == expected)) list.Add(new Security2Extension(type, critical, payload));
            if (!moreToFollow) return (list, mustDiscard, offset);
        }
    }
}

/// <summary>Security 2 CC (0x9F).</summary>
public static class Security2Cc
{
    /// <summary>NonceGet.</summary>
    public const byte NonceGet = 0x01;
    /// <summary>NonceReport.</summary>
    public const byte NonceReport = 0x02;
    /// <summary>MessageEncapsulation.</summary>
    public const byte MessageEncapsulation = 0x03;
    /// <summary>KEXGet.</summary>
    public const byte KexGet = 0x04;
    /// <summary>KEXReport.</summary>
    public const byte KexReport = 0x05;
    /// <summary>KEXSet.</summary>
    public const byte KexSet = 0x06;
    /// <summary>KEXFail.</summary>
    public const byte KexFail = 0x07;
    /// <summary>PublicKeyReport.</summary>
    public const byte PublicKeyReport = 0x08;
    /// <summary>NetworkKeyGet.</summary>
    public const byte NetworkKeyGet = 0x09;
    /// <summary>NetworkKeyReport.</summary>
    public const byte NetworkKeyReport = 0x0A;
    /// <summary>NetworkKeyVerify.</summary>
    public const byte NetworkKeyVerify = 0x0B;
    /// <summary>TransferEnd.</summary>
    public const byte TransferEnd = 0x0C;
    /// <summary>CommandsSupportedGet.</summary>
    public const byte CommandsSupportedGet = 0x0D;
    /// <summary>CommandsSupportedReport.</summary>
    public const byte CommandsSupportedReport = 0x0E;

    /// <summary>Length of the authentication tag.</summary>
    public const int AuthTagLength = 8;

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Security2, 1, new Dictionary<byte, CcParser>
    {
        [NonceGet] = Security2NonceGet.Parse,
        [NonceReport] = Security2NonceReport.Parse,
        [MessageEncapsulation] = Security2MessageEncapsulation.Parse,
        [KexGet] = (_, _) => new Security2KexGet(),
        [KexReport] = Security2KexReport.Parse,
        [KexSet] = Security2KexSet.Parse,
        [KexFail] = (f, _) => new Security2KexFail((KexFailType)f.Reader().ReadByte()),
        [PublicKeyReport] = Security2PublicKeyReport.Parse,
        [NetworkKeyGet] = (f, _) => new Security2NetworkKeyGet(KeyFromBits(f.Reader().ReadByte())),
        [NetworkKeyReport] = Security2NetworkKeyReport.Parse,
        [NetworkKeyVerify] = (_, _) => new Security2NetworkKeyVerify(),
        [TransferEnd] = (f, _) =>
        {
            var b = f.Reader().ReadByte();
            return new Security2TransferEnd((b & 0x02) != 0, (b & 0x01) != 0);
        },
        [CommandsSupportedGet] = (_, _) => new Security2CommandsSupportedGet(),
        [CommandsSupportedReport] = (f, _) => new Security2CommandsSupportedReport(CommandClassList.Parse(f.Payload.Span).Supported),
    });

    internal static SecurityClass KeyFromBits(byte bits)
    {
        var keys = SecurityClasses.FromKeyBits(bits);
        return keys.Count == 1 && System.Numerics.BitOperations.PopCount(bits) == 1 ? keys[0] : throw new ArgumentException("Exactly one key must be set.");
    }

    internal static SecurityManager2 Manager(CcContext context, ushort peer)
    {
        if (context.OwnNodeId == 0) throw new Security2DecodeException(Security2DecodeError.NotReady, "The controller's node ID is not known.");
        var own = NodeIds.IsLongRange(context.OwnNodeId) || NodeIds.IsLongRange(peer);
        return (own ? context.SecurityManagerLongRange : context.SecurityManager2)
            ?? throw new Security2DecodeException(Security2DecodeError.NotReady, "The S2 security manager is not set up.");
    }

    /// <summary>The additional authenticated data (zwave-js <c>getAuthenticationData</c>).</summary>
    internal static byte[] AuthData(ushort sender, ushort destination, uint homeId, int messageLength, ReadOnlySpan<byte> unencrypted)
    {
        var wide = NodeIds.IsLongRange(sender) || NodeIds.IsLongRange(destination);
        var w = new PayloadWriter();
        if (wide) w.UInt16(sender).UInt16(destination);
        else w.Byte((byte)sender).Byte((byte)destination);
        w.UInt32(homeId).UInt16((ushort)messageLength).Bytes(unencrypted);
        return w.ToArray();
    }
}

/// <summary>Asks for a nonce (receiver EI).</summary>
/// <param name="sequenceNumber">Sequence number; assigned when sending if null.</param>
public sealed class Security2NonceGet(byte? sequenceNumber = null) : CcGet<Security2NonceReport>
{
    /// <summary>Sequence number.</summary>
    public byte? SequenceNumber { get; private set; } = sequenceNumber;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security2;

    /// <inheritdoc/>
    public override byte Command => Security2Cc.NonceGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        SequenceNumber ??= Security2Cc.Manager(context, NodeId).NextSequenceNumber(NodeId);
        writer.Byte(SequenceNumber.Value);
    }

    internal static Security2NonceGet Parse(CcFrame frame, CcContext context)
    {
        var m = Security2Cc.Manager(context, frame.NodeId);
        var seq = frame.Reader().ReadByte();
        Security2MessageEncapsulation.ValidateSequenceNumber(m, frame.NodeId, seq);
        return new Security2NonceGet(seq);
    }
}

/// <summary>A nonce: our receiver EI (SOS) and/or a multicast-out-of-sync flag (MOS).</summary>
/// <param name="sos">Singlecast out of sync: carries the receiver EI.</param>
/// <param name="mos">Multicast out of sync.</param>
/// <param name="receiverEi">Receiver EI (16 bytes) with SOS.</param>
/// <param name="sequenceNumber">Sequence number; assigned when sending if null.</param>
public sealed class Security2NonceReport(bool sos, bool mos, byte[]? receiverEi = null, byte? sequenceNumber = null) : CommandClass
{
    /// <summary>Singlecast out of sync.</summary>
    public bool Sos => sos;
    /// <summary>Multicast out of sync.</summary>
    public bool Mos => mos;
    /// <summary>Receiver EI.</summary>
    public byte[]? ReceiverEi => receiverEi;
    /// <summary>Sequence number.</summary>
    public byte? SequenceNumber { get; private set; } = sequenceNumber;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security2;

    /// <inheritdoc/>
    public override byte Command => Security2Cc.NonceReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        SequenceNumber ??= Security2Cc.Manager(context, NodeId).NextSequenceNumber(NodeId);
        writer.Byte(SequenceNumber.Value).Byte((byte)((mos ? 0x02 : 0) | (sos ? 0x01 : 0)));
        if (sos) writer.Bytes(receiverEi ?? throw new InvalidOperationException("SOS needs the receiver EI."));
    }

    internal static Security2NonceReport Parse(CcFrame frame, CcContext context)
    {
        var m = Security2Cc.Manager(context, frame.NodeId);
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        Security2MessageEncapsulation.ValidateSequenceNumber(m, frame.NodeId, p[0]);
        var mos = (p[1] & 0x02) != 0;
        var sos = (p[1] & 0x01) != 0;
        if (sos)
        {
            if (p.Length < 18) throw new PayloadTooShortException(18, p.Length);
            var ei = p[2..18].ToArray();
            m.StoreRemoteEi(frame.NodeId, ei);
            return new Security2NonceReport(true, mos, ei, p[0]);
        }
        if (mos) return new Security2NonceReport(false, true, null, p[0]);
        throw new ArgumentException("Either MOS or SOS must be set.");
    }
}

/// <summary>An S2 encrypted command, with optional extensions.</summary>
public sealed class Security2MessageEncapsulation : CommandClass, IEncapsulatingCc
{
    private readonly List<Security2Extension> _extensions;

    /// <summary>Creates an encapsulation to send.</summary>
    /// <param name="encapsulated">The command (may be null when only extensions are sent).</param>
    /// <param name="securityClass">The class to use; null = the SPAN's class.</param>
    /// <param name="extensions">Extensions.</param>
    /// <param name="verifyDelivery">Whether the driver should verify delivery (Supervision etc.).</param>
    public Security2MessageEncapsulation(CommandClass? encapsulated, SecurityClass? securityClass = null,
        IEnumerable<Security2Extension>? extensions = null, bool verifyDelivery = true)
    {
        _extensions = extensions?.ToList() ?? [];
        if (encapsulated is null && _extensions.Count == 0)
            throw new ArgumentException("S2 encapsulation needs a command and/or extensions.");
        Encapsulated = encapsulated;
        SecurityClass = securityClass;
        VerifyDelivery = verifyDelivery;
    }

    /// <inheritdoc/>
    public CommandClass? Encapsulated { get; }

    /// <summary>Extensions.</summary>
    public IReadOnlyList<Security2Extension> Extensions => _extensions;

    /// <summary>Sequence number; assigned when sending if null.</summary>
    public byte? SequenceNumber { get; set; }

    /// <summary>Whether the driver should verify delivery.</summary>
    public bool VerifyDelivery { get; }

    /// <summary>The multicast group (MGRP extension), if any.</summary>
    public byte? MulticastGroupId => _extensions.FirstOrDefault(e => e.Type == Security2ExtensionType.Mgrp)?.GroupId;

    /// <summary>Whether a MOS extension is present.</summary>
    public bool HasMosExtension => _extensions.Any(e => e.Type == Security2ExtensionType.Mos);

    /// <summary>Whether this is sent to a multicast group (not a singlecast follow-up).</summary>
    public bool IsMulticast => FrameType != FrameType.Singlecast;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security2;

    /// <inheritdoc/>
    public override byte Command => Security2Cc.MessageEncapsulation;

    /// <inheritdoc/>
    public override bool ExpectsReport => Encapsulated?.ExpectsReport ?? false;

    /// <inheritdoc/>
    public override bool IsExpectedReport(CommandClass received) => received switch
    {
        Security2MessageEncapsulation { Encapsulated: { } inner } => Encapsulated?.IsExpectedReport(inner) ?? false,
        Security2NonceReport nr => nr.Sos && nr.ReceiverEi is not null,
        Security2KexFail => Encapsulated is Security2KexSet or Security2KexReport or Security2NetworkKeyGet
            or Security2NetworkKeyReport or Security2NetworkKeyVerify,
        _ => Encapsulated?.IsExpectedReport(received) ?? false,
    };

    /// <summary>Prepares a resend: a new sequence number and SPAN extension.</summary>
    public void PrepareRetransmission()
    {
        SequenceNumber = null;
        _extensions.RemoveAll(e => e.Type == Security2ExtensionType.Span);
    }

    /// <inheritdoc/>
    public override byte[] Serialize(CcContext context)
    {
        var groupId = IsMulticast ? MulticastGroupId ?? throw new InvalidOperationException("Multicast S2 needs the MGRP extension.") : (byte?)null;
        var m = Security2Cc.Manager(context, NodeId);
        SequenceNumber ??= groupId is { } g ? m.NextMulticastSequenceNumber(g) : m.NextSequenceNumber(NodeId);

        if (groupId is null)
        {
            switch (m.GetSpanState(NodeId))
            {
                case SpanState.None or SpanState.LocalEi:
                    throw new InvalidOperationException("Security S2 CC requires the receiver's nonce to be sent.");
                case SpanState.RemoteEi:
                    var senderEi = m.GenerateNonce(null);
                    var receiverEi = m.GetReceiverEi(NodeId)!;
                    var cls = SecurityClass is null && m.TempKeys.ContainsKey(NodeId)
                        ? global::CL.DeviceProtocols.Protocols.ZWave.Core.SecurityClass.Temporary
                        : SecurityClass ?? context.GetHighestSecurityClass(NodeId)
                            ?? throw new InvalidOperationException($"No security class known for node {NodeId}.");
                    m.InitializeSpan(NodeId, cls, senderEi, receiverEi);
                    _extensions.RemoveAll(e => e.Type == Security2ExtensionType.Span);
                    _extensions.Add(Security2Extension.Span(senderEi));
                    break;
            }
        }

        var plainExt = _extensions.Where(e => !e.IsEncrypted).ToList();
        var encExt = _extensions.Where(e => e.IsEncrypted).ToList();
        List<byte> unencrypted = [SequenceNumber.Value, (byte)((encExt.Count > 0 ? 0x02 : 0) | (plainExt.Count > 0 ? 0x01 : 0))];
        for (var i = 0; i < plainExt.Count; i++) unencrypted.AddRange(plainExt[i].Serialize(i < plainExt.Count - 1));

        if (Encapsulated is { } inner) inner.NodeId = NodeId;
        var cc = Encapsulated?.Serialize(context) ?? [];
        List<byte> plaintext = [];
        for (var i = 0; i < encExt.Count; i++) plaintext.AddRange(encExt[i].Serialize(i < encExt.Count - 1));
        plaintext.AddRange(cc);

        var messageLength = 2 + unencrypted.Count + plaintext.Count + Security2Cc.AuthTagLength;
        var aad = Security2Cc.AuthData(context.OwnNodeId, groupId ?? NodeId, context.HomeId, messageLength, unencrypted.ToArray());

        byte[] key, iv;
        if (groupId is { } gid)
        {
            (key, iv) = m.GetMulticastKeyAndIv(gid);
        }
        else
        {
            iv = m.NextNonce(NodeId, store: true);
            if (SecurityClass is { } sc && sc != global::CL.DeviceProtocols.Protocols.ZWave.Core.SecurityClass.Temporary)
                key = (m.GetKeys(sc) ?? throw new InvalidOperationException($"No network key for {sc}.")).KeyCcm;
            else
                key = (m.GetKeysForNode(NodeId) ?? throw new InvalidOperationException($"No keys for node {NodeId}.")).KeyCcm;
        }
        var sealedPayload = S2Ccm.Encrypt(key, iv, plaintext.ToArray(), aad); // ciphertext + tag
        return [(byte)CommandClasses.Security2, Security2Cc.MessageEncapsulation, .. unencrypted, .. sealedPayload];
    }

    internal static byte? ValidateSequenceNumber(SecurityManager2 m, ushort peer, byte sequenceNumber)
    {
        if (m.IsDuplicateSinglecast(peer, sequenceNumber))
            throw new Security2DecodeException(Security2DecodeError.Duplicate, $"Duplicate command (sequence number {sequenceNumber}).");
        return m.StoreSequenceNumber(peer, sequenceNumber);
    }

    internal static Security2MessageEncapsulation Parse(CcFrame frame, CcContext context)
    {
        var source = frame.NodeId;
        var m = Security2Cc.Manager(context, source);
        var p = frame.Payload.Span;
        if (p.Length < 2) throw new PayloadTooShortException(2, p.Length);
        var sequenceNumber = p[0];
        if (context.GetHighestSecurityClass(source) == global::CL.DeviceProtocols.Protocols.ZWave.Core.SecurityClass.None)
            throw new Security2DecodeException(Security2DecodeError.NoSecurityClass, "No security class granted.");

        var hasExtensions = (p[1] & 0x01) != 0;
        var hasEncryptedExtensions = (p[1] & 0x02) != 0;
        var offset = 2;
        List<Security2Extension> extensions = [];
        var mustDiscard = false;
        if (hasExtensions)
        {
            var r = Security2Extension.ParseAll(p[offset..], wasEncrypted: false);
            extensions.AddRange(r.Extensions);
            offset += r.BytesRead;
            mustDiscard = r.MustDiscard;
        }

        var groupId = extensions.FirstOrDefault(e => e.Type == Security2ExtensionType.Mgrp)?.GroupId;
        var isMulticast = frame.FrameType != FrameType.Singlecast;
        if (isMulticast && groupId is null) throw new Security2DecodeException(Security2DecodeError.InvalidExtension, "Multicast frame without MGRP extension.");

        if (mustDiscard)
        {
            if (isMulticast) m.TryIncrementPeerMpan(source, groupId!.Value);
            else if (m.GetSpanState(source) == SpanState.Span) m.NextNonce(source);
            throw new Security2DecodeException(Security2DecodeError.InvalidExtension, "Invalid S2 extension.");
        }
        if (p.Length < offset + Security2Cc.AuthTagLength)
            throw new Security2DecodeException(isMulticast ? Security2DecodeError.CannotDecodeMulticast : Security2DecodeError.CannotDecode, "Frame too short.");

        byte? prevSequenceNumber = null;
        if (!isMulticast)
        {
            prevSequenceNumber = ValidateSequenceNumber(m, source, sequenceNumber);
            if (groupId is null) m.ResetOutOfSyncMpans(source);
        }

        var unencrypted = p[..offset].ToArray();
        var ciphertext = p[offset..^Security2Cc.AuthTagLength].ToArray();
        var tag = p[^Security2Cc.AuthTagLength..].ToArray();
        var destination = isMulticast ? groupId!.Value : context.OwnNodeId;
        var aad = Security2Cc.AuthData(source, destination, context.HomeId, 2 + p.Length, unencrypted);

        byte[]? plaintext = null;
        SecurityClass? securityClass = null;
        if (isMulticast)
        {
            if (m.GetPeerMpanState(source, groupId!.Value) != MpanState.Mpan)
            {
                m.StorePeerMpan(source, groupId.Value, null);
                throw new Security2DecodeException(Security2DecodeError.NoMpan, "No MPAN for the multicast group.");
            }
            for (var i = 0; i < 5 && plaintext is null; i++)
            {
                var iv = m.NextPeerMpan(source, groupId.Value);
                var key = m.GetKeysForNode(source)?.KeyCcm;
                if (key is not null && S2Ccm.TryDecrypt(key, iv, ciphertext, tag, aad, out var pt)) plaintext = pt;
            }
            if (plaintext is null)
            {
                m.StorePeerMpan(source, groupId.Value, null);
                throw new Security2DecodeException(Security2DecodeError.CannotDecodeMulticast, "Cannot decode the multicast command.");
            }
        }
        else
        {
            var state = m.GetSpanState(source);
            if (state is SpanState.None or SpanState.RemoteEi)
                throw new Security2DecodeException(Security2DecodeError.NoSpan, "No SPAN with the sender.");
            var senderEi = extensions.FirstOrDefault(e => e.Type == Security2ExtensionType.Span)?.SenderEi;
            var attempts = groupId is not null ? 1 : 5;
            for (var i = 0; i < attempts && plaintext is null; i++)
            {
                (plaintext, securityClass) = DecryptSinglecast(context, m, source, sequenceNumber, prevSequenceNumber, ciphertext, tag, aad, senderEi);
                if (senderEi is not null) break;
            }
            if (plaintext is null) throw new Security2DecodeException(Security2DecodeError.CannotDecode, "Cannot decode the command.");
            if (groupId is { } follow) m.TryIncrementPeerMpan(source, follow);
        }

        var ccOffset = 0;
        if (hasEncryptedExtensions)
        {
            var r = Security2Extension.ParseAll(plaintext, wasEncrypted: true);
            extensions.AddRange(r.Extensions);
            ccOffset = r.BytesRead;
            if (r.MustDiscard) throw new Security2DecodeException(Security2DecodeError.InvalidExtension, "Invalid encrypted extension.");
        }
        var mpan = extensions.FirstOrDefault(e => e.Type == Security2ExtensionType.Mpan);
        if (groupId is not null && mpan is not null) throw new Security2DecodeException(Security2DecodeError.InvalidExtension, "Invalid combination of extensions.");
        if (!isMulticast && mpan is not null) m.StorePeerMpan(source, mpan.GroupId!.Value, mpan.InnerMpanState);

        CommandClass? encapsulated = null;
        var ccBytes = plaintext.AsMemory(ccOffset);
        if (ccBytes.Length > 0)
        {
            if (ccBytes.Length < 2) throw new PayloadTooShortException(2, ccBytes.Length);
            encapsulated = CcRegistry.Parse(ccBytes, source, context, frame.EndpointIndex, frame.FrameType);
            encapsulated.Encapsulation |= EncapsulationFlags.Security;
            encapsulated.SecurityClass = securityClass;
        }
        return new Security2MessageEncapsulation(encapsulated, securityClass, extensions.Count == 0 && encapsulated is null ? [Security2Extension.Mos()] : extensions)
        {
            SequenceNumber = sequenceNumber,
        };
    }

    private static (byte[]? Plaintext, SecurityClass? Class) DecryptSinglecast(CcContext context, SecurityManager2 m, ushort source,
        byte sequenceNumber, byte? prevSequenceNumber, byte[] ciphertext, byte[] tag, byte[] aad, byte[]? senderEi)
    {
        byte[]? TryWith(byte[] nonce) =>
            m.GetKeysForNode(source) is { } k && S2Ccm.TryDecrypt(k.KeyCcm, nonce, ciphertext, tag, aad, out var pt) ? pt : null;

        if (m.GetSpanState(source) == SpanState.Span)
        {
            var spanClass = m.GetSpanSecurityClass(source);
            // Both sides may have sent at the same time with the same SPAN: accept the previous nonce once.
            var previous = m.TakeCurrentSpanNonce(source);
            if (previous is not null && prevSequenceNumber is { } prev && sequenceNumber == (byte)(prev + 1) && TryWith(previous) is { } quick)
                return (quick, spanClass);
            return (TryWith(m.NextNonce(source)), spanClass);
        }

        // LocalEI: we sent our receiver EI, the sender sends its EI now.
        if (senderEi is null) throw new Security2DecodeException(Security2DecodeError.NoSpan, "No SPAN and no sender EI.");
        var receiverEi = m.GetReceiverEi(source)!;
        var bootstrapping = m.TempKeys.ContainsKey(source);
        if (bootstrapping)
        {
            m.InitializeSpan(source, global::CL.DeviceProtocols.Protocols.ZWave.Core.SecurityClass.Temporary, senderEi, receiverEi);
            if (TryWith(m.NextNonce(source)) is { } temp) return (temp, global::CL.DeviceProtocols.Protocols.ZWave.Core.SecurityClass.Temporary);
            m.RestoreLocalEi(source, receiverEi);
        }

        IEnumerable<SecurityClass> candidates = bootstrapping
            ? context.GetHighestSecurityClass(source) is { } h ? [h] : []
            : SecurityClasses.Order.Where(c => context.HasSecurityClass(source, c) != false);
        foreach (var cls in candidates)
        {
            // While bootstrapping, the node verifies each granted key (S0 included) with S2 under that key.
            if (!(SecurityClasses.IsS2(cls) || (bootstrapping && cls == global::CL.DeviceProtocols.Protocols.ZWave.Core.SecurityClass.S0Legacy)) || !m.HasKeysFor(cls)) continue;
            m.InitializeSpan(source, cls, senderEi, receiverEi);
            if (TryWith(m.NextNonce(source)) is { } pt)
            {
                if (context.HasSecurityClass(source, cls) is null) context.SetSecurityClass(source, cls, true);
                return (pt, cls);
            }
            m.RestoreLocalEi(source, receiverEi);
        }
        return (null, null);
    }
}

/// <summary>Asks for the joining node's KEX capabilities.</summary>
public sealed class Security2KexGet : CcGet<Security2KexReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security2;

    /// <inheritdoc/>
    public override byte Command => Security2Cc.KexGet;
}

/// <summary>KEX capabilities (or the echo of a KEX Set).</summary>
/// <param name="requestCsa">Client-side authentication requested.</param>
/// <param name="echo">Echo of the KEX Set.</param>
/// <param name="supportedKexSchemes">Supported KEX schemes (1 = KEXScheme1).</param>
/// <param name="supportedEcdhProfiles">Supported ECDH profiles (0 = Curve25519).</param>
/// <param name="requestedKeys">Requested keys.</param>
public sealed class Security2KexReport(bool requestCsa, bool echo, IReadOnlyList<byte> supportedKexSchemes, IReadOnlyList<byte> supportedEcdhProfiles,
    IReadOnlyList<SecurityClass> requestedKeys) : CommandClass
{
    /// <summary>CSA requested.</summary>
    public bool RequestCsa => requestCsa;
    /// <summary>Echo.</summary>
    public bool Echo => echo;
    /// <summary>KEX schemes.</summary>
    public IReadOnlyList<byte> SupportedKexSchemes => supportedKexSchemes;
    /// <summary>ECDH profiles.</summary>
    public IReadOnlyList<byte> SupportedEcdhProfiles => supportedEcdhProfiles;
    /// <summary>Requested keys.</summary>
    public IReadOnlyList<SecurityClass> RequestedKeys => requestedKeys;
    /// <summary>Reserved bits of the first byte, kept for echo comparison.</summary>
    public byte Reserved { get; init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security2;

    /// <inheritdoc/>
    public override byte Command => Security2Cc.KexReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)((Reserved & 0xFC) | (requestCsa ? 0x02 : 0) | (echo ? 0x01 : 0)))
            .Byte(Bits(supportedKexSchemes)).Byte(Bits(supportedEcdhProfiles)).Byte(SecurityClasses.ToKeyBits(requestedKeys));

    internal static byte Bits(IEnumerable<byte> values) => (byte)values.Aggregate(0, (a, v) => a | (1 << v));

    internal static List<byte> FromBits(byte bits, bool skipZero) =>
        [.. Enumerable.Range(skipZero ? 1 : 0, skipZero ? 7 : 8).Where(i => (bits & (1 << i)) != 0).Select(i => (byte)i)];

    internal static Security2KexReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 4) throw new PayloadTooShortException(4, p.Length);
        return new Security2KexReport((p[0] & 0x02) != 0, (p[0] & 0x01) != 0, FromBits(p[1], true), FromBits(p[2], false), SecurityClasses.FromKeyBits(p[3]))
        {
            Reserved = (byte)(p[0] & 0xFC),
        };
    }
}

/// <summary>Grants keys and selects the KEX parameters (or echoes them back).</summary>
/// <param name="permitCsa">Client-side authentication permitted.</param>
/// <param name="echo">Echo.</param>
/// <param name="selectedKexScheme">KEX scheme (1).</param>
/// <param name="selectedEcdhProfile">ECDH profile (0).</param>
/// <param name="grantedKeys">Granted keys.</param>
public sealed class Security2KexSet(bool permitCsa, bool echo, byte selectedKexScheme, byte selectedEcdhProfile, IReadOnlyList<SecurityClass> grantedKeys)
    : CommandClass
{
    /// <summary>CSA permitted.</summary>
    public bool PermitCsa => permitCsa;
    /// <summary>Echo.</summary>
    public bool Echo => echo;
    /// <summary>KEX scheme.</summary>
    public byte SelectedKexScheme => selectedKexScheme;
    /// <summary>ECDH profile.</summary>
    public byte SelectedEcdhProfile => selectedEcdhProfile;
    /// <summary>Granted keys.</summary>
    public IReadOnlyList<SecurityClass> GrantedKeys => grantedKeys;
    /// <summary>Reserved bits.</summary>
    public byte Reserved { get; init; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security2;

    /// <inheritdoc/>
    public override byte Command => Security2Cc.KexSet;

    /// <summary>Only the joining node's echo is answered (with the echoed KEX Report, or KEX Fail); the first KEX Set is not.</summary>
    public override bool ExpectsReport => echo;

    /// <inheritdoc/>
    public override bool IsExpectedReport(CommandClass received) => received switch
    {
        Security2KexFail => echo,
        Security2KexReport r => echo && r.Echo,
        _ => false,
    };

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)((Reserved & 0xFC) | (permitCsa ? 0x02 : 0) | (echo ? 0x01 : 0)))
            .Byte((byte)(1 << selectedKexScheme)).Byte((byte)(1 << selectedEcdhProfile)).Byte(SecurityClasses.ToKeyBits(grantedKeys));

    internal static Security2KexSet Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 4) throw new PayloadTooShortException(4, p.Length);
        var schemes = Security2KexReport.FromBits(p[1], true);
        var profiles = Security2KexReport.FromBits(p[2], false);
        if (schemes.Count != 1 || profiles.Count != 1) throw new ArgumentException("Exactly one KEX scheme and ECDH profile must be selected.");
        return new Security2KexSet((p[0] & 0x02) != 0, (p[0] & 0x01) != 0, schemes[0], profiles[0], SecurityClasses.FromKeyBits(p[3]))
        {
            Reserved = (byte)(p[0] & 0xFC),
        };
    }
}

/// <summary>Bootstrapping failed.</summary>
/// <param name="failType">Why.</param>
public sealed class Security2KexFail(KexFailType failType) : CommandClass
{
    /// <summary>Why.</summary>
    public KexFailType FailType => failType;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security2;

    /// <inheritdoc/>
    public override byte Command => Security2Cc.KexFail;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)failType);
}

/// <summary>An ECDH public key.</summary>
/// <param name="includingNode">Sent by the including node.</param>
/// <param name="publicKey">32 bytes (the joining node blanks the first 2 or 4 with authentication).</param>
public sealed class Security2PublicKeyReport(bool includingNode, byte[] publicKey) : CommandClass
{
    /// <summary>Sent by the including node.</summary>
    public bool IncludingNode => includingNode;
    /// <summary>The key.</summary>
    public byte[] PublicKey => publicKey;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security2;

    /// <inheritdoc/>
    public override byte Command => Security2Cc.PublicKeyReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte((byte)(includingNode ? 1 : 0)).Bytes(publicKey);

    internal static Security2PublicKeyReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 33) throw new PayloadTooShortException(33, p.Length);
        return new Security2PublicKeyReport((p[0] & 0x01) != 0, p[1..33].ToArray());
    }
}

/// <summary>The joining node asks for a network key.</summary>
/// <param name="requestedKey">The key.</param>
public sealed class Security2NetworkKeyGet(SecurityClass requestedKey) : CommandClass
{
    /// <summary>The key.</summary>
    public SecurityClass RequestedKey => requestedKey;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security2;

    /// <inheritdoc/>
    public override byte Command => Security2Cc.NetworkKeyGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(SecurityClasses.ToKeyBits([requestedKey]));
}

/// <summary>A network key.</summary>
/// <param name="grantedKey">The class.</param>
/// <param name="networkKey">16 bytes.</param>
public sealed class Security2NetworkKeyReport(SecurityClass grantedKey, byte[] networkKey) : CommandClass
{
    /// <summary>The class.</summary>
    public SecurityClass GrantedKey => grantedKey;
    /// <summary>The key.</summary>
    public byte[] NetworkKey => networkKey;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security2;

    /// <inheritdoc/>
    public override byte Command => Security2Cc.NetworkKeyReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(SecurityClasses.ToKeyBits([grantedKey])).Bytes(networkKey);

    internal static Security2NetworkKeyReport Parse(CcFrame frame, CcContext context)
    {
        var p = frame.Payload.Span;
        if (p.Length < 17) throw new PayloadTooShortException(17, p.Length);
        return new Security2NetworkKeyReport(Security2Cc.KeyFromBits(p[0]), p[1..17].ToArray());
    }
}

/// <summary>Sent encrypted with the new key to prove it works.</summary>
public sealed class Security2NetworkKeyVerify : CommandClass
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security2;

    /// <inheritdoc/>
    public override byte Command => Security2Cc.NetworkKeyVerify;
}

/// <summary>Ends a key transfer (or the whole bootstrapping).</summary>
/// <param name="keyVerified">The key was verified.</param>
/// <param name="keyRequestComplete">No more keys will be requested.</param>
public sealed class Security2TransferEnd(bool keyVerified, bool keyRequestComplete) : CommandClass
{
    /// <summary>Verified.</summary>
    public bool KeyVerified => keyVerified;
    /// <summary>Complete.</summary>
    public bool KeyRequestComplete => keyRequestComplete;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security2;

    /// <inheritdoc/>
    public override byte Command => Security2Cc.TransferEnd;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) =>
        writer.Byte((byte)((keyVerified ? 0x02 : 0) | (keyRequestComplete ? 0x01 : 0)));
}

/// <summary>Asks which CCs are supported with the security class used.</summary>
public sealed class Security2CommandsSupportedGet : CcGet<Security2CommandsSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security2;

    /// <inheritdoc/>
    public override byte Command => Security2Cc.CommandsSupportedGet;
}

/// <summary>CCs supported with the security class used.</summary>
/// <param name="supported">The CCs.</param>
public sealed class Security2CommandsSupportedReport(IReadOnlyList<CommandClasses> supported) : CommandClass
{
    /// <summary>The CCs.</summary>
    public IReadOnlyList<CommandClasses> SupportedCommandClasses => supported;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security2;

    /// <inheritdoc/>
    public override byte Command => Security2Cc.CommandsSupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Bytes(new CommandClassList(supported, []).Encode());
}
