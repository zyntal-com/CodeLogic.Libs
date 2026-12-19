using System.Security.Cryptography.X509Certificates;
using CL.Mail.Models;
using CodeLogic.Core.Results;
using MimeKit;
using MimeKit.Cryptography;

namespace CL.Mail.Services;

/// <summary>Keys and limits for <see cref="SecureMailReader.OpenAsync"/>.</summary>
public sealed class MailOpenOptions
{
    /// <summary>S/MIME certificates with private keys that can decrypt.</summary>
    public IReadOnlyList<X509Certificate2> DecryptionCertificates { get; init; } = [];

    /// <summary>Root or signer certificates an S/MIME signature must chain to for <see cref="OpenedMail.SignerTrusted"/>.</summary>
    public IReadOnlyList<X509Certificate2> TrustedCertificates { get; init; } = [];

    /// <summary>ASCII-armored PGP secret keys with their passphrases, for decrypting.</summary>
    public IReadOnlyList<(string Key, string Password)> PgpSecretKeys { get; init; } = [];

    /// <summary>ASCII-armored PGP public keys of senders you know. A PGP signature can only be checked with one of these.</summary>
    public IReadOnlyList<string> PgpPublicKeys { get; init; } = [];

    /// <summary>Size limits for the returned message.</summary>
    public MailReadLimits Limits { get; init; } = new();
}

/// <summary>An opened S/MIME or PGP message.</summary>
/// <param name="Message">The message with the decrypted, verified content.</param>
/// <param name="WasEncrypted">The content was encrypted.</param>
/// <param name="WasSigned">The content carried a signature.</param>
/// <param name="SignatureValid">Every signature matches the content. False when unsigned or when a signer key is unknown.</param>
/// <param name="SignerTrusted">
/// The signature is valid and its signer is one you trust: an S/MIME chain to a trusted certificate, or a listed PGP key.
/// Trust says who signed, not that the signer is the sender: compare <see cref="SignerAddresses"/> with the From address.
/// </param>
/// <param name="SignerAddresses">E-mail addresses named by the signer certificates or keys.</param>
public sealed record OpenedMail(ReceivedMessage Message, bool WasEncrypted, bool WasSigned, bool SignatureValid,
    bool SignerTrusted, IReadOnlyList<string> SignerAddresses);

/// <summary>Decrypts and verifies S/MIME and PGP/MIME messages from their raw bytes.</summary>
public static class SecureMailReader
{
    /// <summary>
    /// Opens a raw message. A message that is neither signed nor encrypted is returned as is. Content that cannot be
    /// decrypted fails with <see cref="MailErrorCodes.ProtectionFailed"/>.
    /// </summary>
    /// <param name="eml">The raw message, as <c>ImapService.DownloadMessageAsync</c> writes it.</param>
    /// <param name="options">Keys, trust and limits.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<Result<OpenedMail>> OpenAsync(Stream eml, MailOpenOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eml);
        ArgumentNullException.ThrowIfNull(options);
        try
        {
            var loaded = await MailParser.LoadAsync(eml, options.Limits, cancellationToken).ConfigureAwait(false);
            if (loaded.IsFailure) return loaded.Error!;
            using var mime = loaded.Value!;

            using var smime = new TemporarySecureMimeContext { CheckCertificateRevocation = false };
            foreach (var certificate in options.TrustedCertificates)
                smime.Import(new Org.BouncyCastle.X509.X509CertificateParser().ReadCertificate(certificate.RawData), trusted: true, cancellationToken);
            foreach (var certificate in options.DecryptionCertificates)
                smime.Import(certificate, cancellationToken);

            using var pgp = new MemoryPgpContext();
            foreach (var key in options.PgpPublicKeys) pgp.AddPublicKey(key);
            foreach (var (key, password) in options.PgpSecretKeys) pgp.AddSecretKey(key, password);

            bool encrypted = false, signed = false, valid = true, trusted = true;
            var signers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var entity = mime.Body;

            // Sign-then-encrypt nests two layers; a few more are tolerated, never an endless chain.
            for (var depth = 0; depth < 4; depth++)
            {
                if (entity is MultipartEncrypted pgpEncrypted)
                {
                    var (content, signatures, tooLarge) = await DecryptPgpAsync(pgpEncrypted, pgp, options.Limits, cancellationToken).ConfigureAwait(false);
                    if (tooLarge)
                        return MailErrors.Validation(MailErrorCodes.MessageTooLarge, "The decrypted content is larger than the limit allows");
                    entity = content;
                    encrypted = true;
                    if (signatures is { Count: > 0 }) Check(signatures, isPgp: true);
                }
                else if (entity is MultipartSigned multipart)
                {
                    var protocol = multipart.ContentType.Parameters["protocol"] ?? "";
                    var isPgp = protocol.Contains("pgp", StringComparison.OrdinalIgnoreCase);
                    CryptographyContext context = isPgp ? pgp : smime;
                    var content = multipart[0];
                    DigitalSignatureCollection? signatures = null;
                    if (isPgp && IsCompressed(multipart[1]))
                        return MailErrors.Validation(MailErrorCodes.ProtectionFailed, "The signature is compressed, which a signature never needs to be");
                    try { signatures = multipart.Verify(context, cancellationToken); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { signed = true; valid = false; }
                    if (signatures is not null) Check(signatures, isPgp);
                    entity = content;
                }
                else if (entity is ApplicationPkcs7Mime { SecureMimeType: SecureMimeType.EnvelopedData or SecureMimeType.AuthEnvelopedData } envelope)
                {
                    entity = envelope.Decrypt(smime, cancellationToken);
                    encrypted = true;
                }
                else if (entity is ApplicationPkcs7Mime { SecureMimeType: SecureMimeType.SignedData } opaque)
                {
                    var signatures = opaque.Verify(smime, out var content, cancellationToken);
                    Check(signatures, isPgp: false);
                    entity = content;
                }
                else break;
            }

            mime.Body = entity;
            var message = await MailParser.ConvertAsync(mime, options.Limits, cancellationToken).ConfigureAwait(false);
            return new OpenedMail(message, encrypted, signed, signed && valid, signed && valid && trusted, [.. signers]);

            void Check(DigitalSignatureCollection signatures, bool isPgp)
            {
                signed = true;
                if (signatures.Count == 0) valid = false;
                foreach (var signature in signatures)
                {
                    bool matches;
                    try { matches = signature.Verify(verifySignatureOnly: true); }
                    catch (DigitalSignatureVerifyException) { matches = false; }
                    valid &= matches;

                    if (isPgp)
                        trusted &= matches;   // only listed keys can verify at all
                    else
                    {
                        try { trusted &= signature.Verify(verifySignatureOnly: false); }
                        catch (DigitalSignatureVerifyException) { trusted = false; }
                    }

                    if (signature.SignerCertificate?.Email is { Length: > 0 } email) signers.Add(email);
                }
            }
        }
        catch (OperationCanceledException) { return MailErrors.Cancelled(); }
        catch (Exception ex)
        {
            return MailErrors.Validation(MailErrorCodes.ProtectionFailed, "The message could not be decrypted or verified", ex.GetType().Name);
        }
    }

    /// <summary>
    /// Decrypts a PGP/MIME body into at most as many bytes as a raw message may have: compressed content can otherwise
    /// expand thousands of times.
    /// </summary>
    private static async Task<(MimeEntity? Content, DigitalSignatureCollection? Signatures, bool TooLarge)> DecryptPgpAsync(
        MultipartEncrypted encrypted, OpenPgpContext pgp, MailReadLimits limits, CancellationToken cancellationToken)
    {
        if (encrypted.Count < 2 || encrypted[1] is not MimePart { Content: { } data })
            throw new FormatException("The encrypted message has no encrypted part");

        using var cipher = new MemoryStream();
        data.DecodeTo(cipher, cancellationToken);
        cipher.Position = 0;
        using var plain = new BoundedWriteStream(Math.Clamp(limits.MaxMessageBytes, 1, 134_217_728) * 2 + 65_536);
        DigitalSignatureCollection? signatures;
        try { signatures = pgp.DecryptTo(cipher, plain, cancellationToken); }
        catch (Exception) when (plain.Exceeded) { return (null, null, true); }

        plain.Position = 0;
        return (await MimeEntity.LoadAsync(plain, cancellationToken).ConfigureAwait(false), signatures, false);
    }

    private static bool IsCompressed(MimeEntity signaturePart)
    {
        if (signaturePart is not MimePart { Content: { } data }) return false;
        using var bytes = new MemoryStream();
        data.DecodeTo(bytes);
        bytes.Position = 0;
        using var decoded = Org.BouncyCastle.Bcpg.OpenPgp.PgpUtilities.GetDecoderStream(bytes);
        return new Org.BouncyCastle.Bcpg.OpenPgp.PgpObjectFactory(decoded).NextPgpObject() is Org.BouncyCastle.Bcpg.OpenPgp.PgpCompressedData;
    }

    private sealed class BoundedWriteStream(long most) : MemoryStream
    {
        public bool Exceeded { get; private set; }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Ensure(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Ensure(buffer.Length);
            base.Write(buffer);
        }

        public override void WriteByte(byte value)
        {
            Ensure(1);
            base.WriteByte(value);
        }

        private void Ensure(int count)
        {
            if (Position + count <= most) return;
            Exceeded = true;
            throw new IOException("The content is larger than the limit allows");
        }
    }
}
