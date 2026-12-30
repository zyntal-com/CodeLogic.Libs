using System.Security.Cryptography;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CL.DeviceProtocols.Protocols.ZWave.Security;
using CL.DeviceProtocols.Protocols.ZWave.Serial.Api.Application;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;

// Ported from zwave-js cc/src/cc/SecurityCC.ts (Security S0, 0x98).

/// <summary>Security CC (S0, 0x98).</summary>
public static class SecurityCc
{
    /// <summary>CommandsSupportedGet.</summary>
    public const byte CommandsSupportedGet = 0x02;
    /// <summary>CommandsSupportedReport.</summary>
    public const byte CommandsSupportedReport = 0x03;
    /// <summary>SchemeGet.</summary>
    public const byte SchemeGet = 0x04;
    /// <summary>SchemeReport.</summary>
    public const byte SchemeReport = 0x05;
    /// <summary>NetworkKeySet.</summary>
    public const byte NetworkKeySet = 0x06;
    /// <summary>NetworkKeyVerify.</summary>
    public const byte NetworkKeyVerify = 0x07;
    /// <summary>SchemeInherit.</summary>
    public const byte SchemeInherit = 0x08;
    /// <summary>NonceGet.</summary>
    public const byte NonceGet = 0x40;
    /// <summary>NonceReport.</summary>
    public const byte NonceReport = 0x80;
    /// <summary>CommandEncapsulation.</summary>
    public const byte CommandEncapsulation = 0x81;
    /// <summary>CommandEncapsulationNonceGet.</summary>
    public const byte CommandEncapsulationNonceGet = 0xC1;

    /// <summary>Half nonce size.</summary>
    public const int HalfNonceSize = 8;

    /// <summary>The definition.</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Security, 1, new Dictionary<byte, CcParser>
    {
        [CommandsSupportedGet] = (_, _) => new SecurityCommandsSupportedGet(),
        [CommandsSupportedReport] = SecurityCommandsSupportedReport.Parse,
        [SchemeGet] = (f, _) => { f.Reader().ReadByte(); return new SecuritySchemeGet(); },
        [SchemeReport] = (f, _) => { f.Reader().ReadByte(); return new SecuritySchemeReport(); },
        [SchemeInherit] = (f, _) => { f.Reader().ReadByte(); return new SecuritySchemeInherit(); },
        [NetworkKeySet] = (f, _) => new SecurityNetworkKeySet(f.Reader().ReadBytes(16).ToArray()),
        [NetworkKeyVerify] = (_, _) => new SecurityNetworkKeyVerify(),
        [NonceGet] = (_, _) => new SecurityNonceGet(),
        [NonceReport] = (f, _) => f.Payload.Length == HalfNonceSize
            ? new SecurityNonceReport(f.Payload.ToArray())
            : throw new ArgumentException("Invalid nonce length."),
        [CommandEncapsulation] = (f, c) => SecurityCommandEncapsulation.Parse(f, c, false),
        [CommandEncapsulationNonceGet] = (f, c) => SecurityCommandEncapsulation.Parse(f, c, true),
    });

    /// <summary>The authenticated data of an encapsulation.</summary>
    internal static byte[] AuthData(ReadOnlySpan<byte> senderNonce, ReadOnlySpan<byte> receiverNonce, byte command, ushort sender, ushort receiver,
        ReadOnlySpan<byte> encrypted) =>
        [.. senderNonce, .. receiverNonce, command, (byte)sender, (byte)receiver, (byte)encrypted.Length, .. encrypted];
}

/// <summary>Asks for a nonce.</summary>
public sealed class SecurityNonceGet : CcGet<SecurityNonceReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security;

    /// <inheritdoc/>
    public override byte Command => SecurityCc.NonceGet;
}

/// <summary>A nonce (8 bytes; the first byte is its ID).</summary>
/// <param name="nonce">The nonce.</param>
public sealed class SecurityNonceReport(byte[] nonce) : CommandClass
{
    /// <summary>The nonce.</summary>
    public byte[] Nonce { get; } = nonce.Length == SecurityCc.HalfNonceSize
        ? nonce
        : throw new ArgumentException($"The nonce must have length {SecurityCc.HalfNonceSize}.", nameof(nonce));

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security;

    /// <inheritdoc/>
    public override byte Command => SecurityCc.NonceReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Bytes(Nonce);
}

/// <summary>An S0 encrypted command.</summary>
public sealed class SecurityCommandEncapsulation : CommandClass, IEncapsulatingCc
{
    /// <summary>Creates an encapsulation to send.</summary>
    /// <param name="encapsulated">The command.</param>
    /// <param name="nonce">The receiver's nonce; taken from the S0 manager when sending if null.</param>
    /// <param name="requestNonce">Use CommandEncapsulationNonceGet (ask for the next nonce in the same frame).</param>
    /// <param name="alternativeNetworkKey">Encrypt with this key instead (the temporary key during inclusion).</param>
    public SecurityCommandEncapsulation(CommandClass encapsulated, byte[]? nonce = null, bool requestNonce = false, byte[]? alternativeNetworkKey = null)
    {
        Encapsulated = encapsulated;
        Nonce = nonce;
        RequestNonce = requestNonce;
        AlternativeNetworkKey = alternativeNetworkKey;
    }

    private SecurityCommandEncapsulation(bool requestNonce, byte[] decrypted, bool sequenced, bool secondFrame, byte sequenceCounter, CommandClass? encapsulated)
    {
        RequestNonce = requestNonce;
        DecryptedCcBytes = decrypted;
        Sequenced = sequenced;
        SecondFrame = secondFrame;
        SequenceCounter = sequenceCounter;
        Encapsulated = encapsulated;
    }

    /// <inheritdoc/>
    public CommandClass? Encapsulated { get; private set; }

    /// <summary>The receiver nonce used to send.</summary>
    public byte[]? Nonce { get; set; }

    /// <summary>Whether the frame also asks for a nonce.</summary>
    public bool RequestNonce { get; }

    /// <summary>Key used instead of the network key.</summary>
    public byte[]? AlternativeNetworkKey { get; }

    /// <summary>Decrypted CC bytes (received).</summary>
    public byte[]? DecryptedCcBytes { get; private set; }

    /// <summary>Part of a two-frame sequence.</summary>
    public bool Sequenced { get; }

    /// <summary>The second frame of a sequence.</summary>
    public bool SecondFrame { get; }

    /// <summary>Sequence counter.</summary>
    public byte SequenceCounter { get; }

    /// <summary>Whether this is the first half of a sequence: the driver keeps it until the second frame arrives.</summary>
    public bool ExpectMoreMessages => Sequenced && !SecondFrame;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security;

    /// <inheritdoc/>
    public override byte Command => RequestNonce ? SecurityCc.CommandEncapsulationNonceGet : SecurityCc.CommandEncapsulation;

    /// <inheritdoc/>
    public override bool ExpectsReport => Encapsulated?.ExpectsReport ?? false;

    /// <inheritdoc/>
    public override bool IsExpectedReport(CommandClass received) =>
        Encapsulated is { } inner && Encapsulations.IsExpectedReport(this, inner, received is SecurityCommandEncapsulation s && s.GetType() == GetType() ? s : received);

    /// <summary>Combines the first frame of a sequence with this (second) frame and parses the command.</summary>
    public void MergePartial(SecurityCommandEncapsulation first, CcContext context)
    {
        // Both halves carry the same sequence counter; halves of different sequences never belong together.
        if (first.SequenceCounter != SequenceCounter) throw new ArgumentException("The two halves belong to different S0 sequences.");
        DecryptedCcBytes = [.. first.DecryptedCcBytes ?? [], .. DecryptedCcBytes ?? []];
        if (DecryptedCcBytes.Length < 2) throw new PayloadTooShortException(2, DecryptedCcBytes.Length);
        Encapsulated = Inner(DecryptedCcBytes, NodeId, EndpointIndex, FrameType, context);
    }

    /// <inheritdoc/>
    public override byte[] Serialize(CcContext context)
    {
        var m = context.SecurityManagerS0;
        var nonce = Nonce ?? m?.TakeFreeNonce(NodeId) ?? throw new InvalidOperationException("Security CC requires a nonce to be sent.");
        if (nonce.Length != SecurityCc.HalfNonceSize) throw new InvalidOperationException("Invalid nonce size.");
        byte[] authKey, encKey;
        if (AlternativeNetworkKey is { } alt)
        {
            authKey = S0Crypto.DeriveAuthKey(alt);
            encKey = S0Crypto.DeriveEncryptionKey(alt);
        }
        else
        {
            if (m is null) throw new InvalidOperationException("The S0 security manager is not set up.");
            authKey = m.AuthKey;
            encKey = m.EncryptionKey;
        }
        Encapsulated!.NodeId = NodeId;
        byte[] plaintext = [0, .. Encapsulated.Serialize(context)];
        var senderNonce = RandomNumberGenerator.GetBytes(SecurityCc.HalfNonceSize);
        var ciphertext = S0Crypto.Ofb(encKey, [.. senderNonce, .. nonce], plaintext);
        var mac = S0Crypto.ComputeMac(SecurityCc.AuthData(senderNonce, nonce, Command, context.OwnNodeId, NodeId, ciphertext), authKey);
        Nonce = nonce;
        return [(byte)CommandClasses.Security, Command, .. senderNonce, .. ciphertext, nonce[0], .. mac];
    }

    internal static SecurityCommandEncapsulation Parse(CcFrame frame, CcContext context, bool requestNonce)
    {
        var m = context.SecurityManagerS0 ?? throw new InvalidOperationException("The S0 security manager is not set up.");
        if (context.OwnNodeId == 0) throw new InvalidOperationException("The controller's node ID is not known.");
        var p = frame.Payload.Span;
        if (p.Length < SecurityCc.HalfNonceSize + 1 + 1 + 1 + 8) throw new PayloadTooShortException(19, p.Length);
        var iv = p[..SecurityCc.HalfNonceSize];
        var encrypted = p[SecurityCc.HalfNonceSize..^9];
        var nonceId = p[^9];
        var authCode = p[^8..];
        var nonce = m.UseOwnNonce(nonceId) ?? throw new InvalidOperationException($"Nonce 0x{nonceId:x2} expired, cannot decode the security encapsulated command.");
        var expected = S0Crypto.ComputeMac(SecurityCc.AuthData(iv, nonce, frame.Command, frame.NodeId, context.OwnNodeId, encrypted), m.AuthKey);
        if (!CryptographicOperations.FixedTimeEquals(expected, authCode))
            throw new InvalidOperationException("Invalid auth code, won't accept the security encapsulated command.");
        var plain = S0Crypto.Ofb(m.EncryptionKey, [.. iv, .. nonce], encrypted);
        var control = plain[0];
        var sequenced = (control & 0x10) != 0;
        var second = (control & 0x20) != 0;
        var bytes = plain[1..];
        CommandClass? inner = null;
        if (!sequenced || second)
        {
            // A second frame is merged by the driver (MergePartial); parse only complete commands here.
            if (!sequenced) inner = Inner(bytes, frame.NodeId, frame.EndpointIndex, frame.FrameType, context);
        }
        return new SecurityCommandEncapsulation(requestNonce, bytes, sequenced, second, (byte)(control & 0x0F), inner);
    }

    private static CommandClass Inner(byte[] bytes, ushort nodeId, byte endpoint, FrameType frameType, CcContext context)
    {
        var cc = CcRegistry.Parse(bytes, nodeId, context, endpoint, frameType);
        cc.Encapsulation |= EncapsulationFlags.Security;
        cc.SecurityClass = global::CL.DeviceProtocols.Protocols.ZWave.Core.SecurityClass.S0Legacy;
        return cc;
    }
}

/// <summary>Asks for the supported scheme (inclusion).</summary>
public sealed class SecuritySchemeGet : CcGet<SecuritySchemeReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security;

    /// <inheritdoc/>
    public override byte Command => SecurityCc.SchemeGet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(0);
}

/// <summary>Supported scheme (always 0).</summary>
public sealed class SecuritySchemeReport : CommandClass
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security;

    /// <inheritdoc/>
    public override byte Command => SecurityCc.SchemeReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(0);
}

/// <summary>Tells an included controller to inherit the scheme.</summary>
public sealed class SecuritySchemeInherit : CcGet<SecuritySchemeReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security;

    /// <inheritdoc/>
    public override byte Command => SecurityCc.SchemeInherit;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(0);
}

/// <summary>Sends the network key (encrypted with the temporary key).</summary>
/// <param name="networkKey">16 bytes.</param>
public sealed class SecurityNetworkKeySet(byte[] networkKey) : CcGet<SecurityNetworkKeyVerify>
{
    /// <summary>The key.</summary>
    public byte[] NetworkKey { get; } = networkKey.Length == 16
        ? networkKey
        : throw new ArgumentException("The network key must have length 16.", nameof(networkKey));

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security;

    /// <inheritdoc/>
    public override byte Command => SecurityCc.NetworkKeySet;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Bytes(NetworkKey);
}

/// <summary>Confirms the network key.</summary>
public sealed class SecurityNetworkKeyVerify : CommandClass
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security;

    /// <inheritdoc/>
    public override byte Command => SecurityCc.NetworkKeyVerify;
}

/// <summary>Asks which CCs are supported securely.</summary>
public sealed class SecurityCommandsSupportedGet : CcGet<SecurityCommandsSupportedReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Security;

    /// <inheritdoc/>
    public override byte Command => SecurityCc.CommandsSupportedGet;
}

/// <summary>CCs supported (and controlled) securely; several reports may follow each other.</summary>
/// <param name="reportsToFollow">Reports still to come.</param>
/// <param name="list">The CCs.</param>
public sealed class SecurityCommandsSupportedReport(byte reportsToFollow, CommandClassList list) : CommandClass, IPartialReport
{
    int IPartialReport.PartialSession => 0;

    CommandClass IPartialReport.Merge(IReadOnlyList<CommandClass> segments)
    {
        var lists = segments.Cast<SecurityCommandsSupportedReport>().Select(s => s.CommandClasses).ToList();
        return AddressedLike(new SecurityCommandsSupportedReport(0,
            new CommandClassList([.. lists.SelectMany(l => l.Supported)], [.. lists.SelectMany(l => l.Controlled)])));
    }

    /// <summary>Reports still to come.</summary>
    public byte ReportsToFollow => reportsToFollow;
    /// <summary>The CCs.</summary>
    public CommandClassList CommandClasses => list;

    /// <inheritdoc/>
    public override global::CL.DeviceProtocols.Protocols.ZWave.Core.CommandClasses Cc => global::CL.DeviceProtocols.Protocols.ZWave.Core.CommandClasses.Security;

    /// <inheritdoc/>
    public override byte Command => SecurityCc.CommandsSupportedReport;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Byte(reportsToFollow).Bytes(list.Encode());

    internal static SecurityCommandsSupportedReport Parse(CcFrame frame, CcContext context)
    {
        var r = frame.Reader();
        var follow = r.ReadByte();
        return new SecurityCommandsSupportedReport(follow, CommandClassList.Parse(r.ReadRest()));
    }
}
