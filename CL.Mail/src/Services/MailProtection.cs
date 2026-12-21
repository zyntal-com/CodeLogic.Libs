using System.Security.Cryptography.X509Certificates;
using MimeKit;
using MimeKit.Cryptography;
using Org.BouncyCastle.Bcpg.OpenPgp;

namespace CL.Mail.Services;

/// <summary>
/// Signs and/or encrypts the content of an outgoing message (set <c>MailMessage.Protection</c>). Headers, including the
/// subject, stay readable. Use <see cref="SmimeProtection"/> or <see cref="PgpProtection"/>.
/// </summary>
public abstract class MailProtection
{
    private protected MailProtection() { }

    internal abstract MimeEntity Apply(MimeEntity body);
}

/// <summary>S/MIME with X.509 certificates. Signing happens before encrypting.</summary>
public sealed class SmimeProtection : MailProtection
{
    /// <summary>
    /// Certificate with an exportable RSA private key that signs the message, or <c>null</c> not to sign. Load it with
    /// <c>X509KeyStorageFlags.Exportable</c>.
    /// </summary>
    public X509Certificate2? SigningCertificate { get; init; }

    /// <summary>
    /// Certificates to encrypt for; empty not to encrypt. Include the sender's own to be able to read the sent copy.
    /// </summary>
    public IReadOnlyList<X509Certificate2> RecipientCertificates { get; init; } = [];

    internal override MimeEntity Apply(MimeEntity body)
    {
        if (SigningCertificate is null && RecipientCertificates.Count == 0)
            throw new InvalidOperationException("SmimeProtection needs a signing or a recipient certificate");

        using var context = new TemporarySecureMimeContext();
        if (SigningCertificate is not null)
            body = MultipartSigned.Create(context, new CmsSigner(SigningCertificate) { DigestAlgorithm = DigestAlgorithm.Sha256 }, body);
        if (RecipientCertificates.Count > 0)
        {
            var recipients = new CmsRecipientCollection();
            foreach (var certificate in RecipientCertificates)
                recipients.Add(new CmsRecipient(certificate) { EncryptionAlgorithms = [EncryptionAlgorithm.Aes256, EncryptionAlgorithm.Aes128] });
            body = ApplicationPkcs7Mime.Encrypt(context, recipients, body);
        }
        return body;
    }
}

/// <summary>PGP/MIME with ASCII-armored keys held in memory. Signing happens before encrypting.</summary>
public sealed class PgpProtection : MailProtection
{
    /// <summary>ASCII-armored secret key that signs the message, or <c>null</c> not to sign.</summary>
    public string? SigningKey { get; init; }

    /// <summary>Passphrase of <see cref="SigningKey"/>.</summary>
    public string SigningKeyPassword { get; init; } = "";

    /// <summary>ASCII-armored public keys to encrypt for; empty not to encrypt.</summary>
    public IReadOnlyList<string> RecipientKeys { get; init; } = [];

    internal override MimeEntity Apply(MimeEntity body)
    {
        if (SigningKey is null && RecipientKeys.Count == 0)
            throw new InvalidOperationException("PgpProtection needs a signing key or a recipient key");

        using var context = new MemoryPgpContext();
        if (SigningKey is not null)
        {
            context.AddSecretKey(SigningKey, SigningKeyPassword);
            body = MultipartSigned.Create(context, context.SigningKey(), DigestAlgorithm.Sha256, body);
        }
        if (RecipientKeys.Count > 0)
        {
            var keys = RecipientKeys.Select(MemoryPgpContext.EncryptionKey).ToList();
            body = MultipartEncrypted.Encrypt(context, EncryptionAlgorithm.Aes256, keys, body);
        }
        return body;
    }
}

/// <summary>An OpenPGP context whose key rings live only in memory: nothing is written to disk.</summary>
internal sealed class MemoryPgpContext : OpenPgpContext
{
    private readonly List<PgpPublicKeyRing> _public = [];
    private readonly List<(PgpSecretKeyRing Ring, string Password)> _secret = [];

    /// <summary>Reads an armored (or binary) key block; <paramref name="read"/> must consume it before returning.</summary>
    private static T Read<T>(string armored, Func<Stream, T> read)
    {
        using var bytes = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(armored));
        using var decoded = PgpUtilities.GetDecoderStream(bytes);
        return read(decoded);
    }

    public void AddPublicKey(string armored)
    {
        var bundle = Read(armored, stream => new PgpPublicKeyRingBundle(stream));
        _public.AddRange(bundle.GetKeyRings());
    }

    public void AddSecretKey(string armored, string password)
    {
        var bundle = Read(armored, stream => new PgpSecretKeyRingBundle(stream));
        foreach (var ring in bundle.GetKeyRings()) _secret.Add((ring, password));
        if (_secret.Count == 0) throw new InvalidOperationException("The PGP secret key block holds no key");
    }

    private const int SignFlag = 0x02;
    private const int EncryptFlags = 0x04 | 0x08;

    /// <summary>The usage a key's own signatures declare, or 0 when they declare none.</summary>
    private static int Usage(PgpPublicKey key, long masterKeyId)
    {
        var flags = 0;
        foreach (PgpSignature signature in key.GetSignatures())
            if (signature.KeyId == masterKeyId && signature.GetHashedSubPackets() is { } packets)
                flags |= packets.GetKeyFlags();
        return flags;
    }

    private static bool Usable(PgpPublicKey key) => !key.HasRevocation()
        && (key.GetValidSeconds() == 0 || key.CreationTime.AddSeconds(key.GetValidSeconds()) > DateTime.UtcNow);

    // A key that declares the usage beats one that declares nothing; a subkey beats the primary key.
    private static int Rank(int usage, int wanted, bool isMaster) => ((usage & wanted) != 0 ? 0 : 2) + (isMaster ? 1 : 0);

    public PgpSecretKey SigningKey() =>
        _secret.SelectMany(entry => entry.Ring.GetSecretKeys()
                .Select(key => (Key: key, Usage: Usage(key.PublicKey, entry.Ring.GetPublicKey().KeyId))))
            .Where(c => c.Key.IsSigningKey && !c.Key.IsPrivateKeyEmpty && Usable(c.Key.PublicKey) && (c.Usage == 0 || (c.Usage & SignFlag) != 0))
            .OrderBy(c => Rank(c.Usage, SignFlag, c.Key.IsMasterKey))
            .Select(c => c.Key)
            .FirstOrDefault()
        ?? throw new InvalidOperationException("The PGP secret key cannot sign, is expired or is revoked");

    public static PgpPublicKey EncryptionKey(string armored)
    {
        return Read(armored, stream => new PgpPublicKeyRingBundle(stream)).GetKeyRings()
                .SelectMany(ring => ring.GetPublicKeys().Select(key => (Key: key, Usage: Usage(key, ring.GetPublicKey().KeyId))))
                .Where(c => c.Key.IsEncryptionKey && Usable(c.Key) && (c.Usage == 0 || (c.Usage & EncryptFlags) != 0))
                .OrderBy(c => Rank(c.Usage, EncryptFlags, c.Key.IsMasterKey))
                .Select(c => c.Key)
                .FirstOrDefault()
            ?? throw new InvalidOperationException("A PGP public key cannot encrypt, is expired or is revoked");
    }

    protected override string GetPasswordForKey(PgpSecretKey key) =>
        _secret.First(entry => entry.Ring.GetSecretKey(key.KeyId) is not null).Password;

    protected override PgpPublicKeyRing? GetPublicKeyRing(long keyId, CancellationToken cancellationToken) =>
        _public.FirstOrDefault(ring => ring.GetPublicKey(keyId) is not null);

    protected override Task<PgpPublicKeyRing?> GetPublicKeyRingAsync(long keyId, CancellationToken cancellationToken) =>
        Task.FromResult(GetPublicKeyRing(keyId, cancellationToken));

    protected override PgpSecretKey GetSecretKey(long keyId, CancellationToken cancellationToken) =>
        _secret.Select(entry => entry.Ring.GetSecretKey(keyId)).FirstOrDefault(key => key is not null)
        // Thrown, not null: MimeKit then goes on to the next recipient of the message.
        ?? throw new PrivateKeyNotFoundException(keyId, "No secret key for this recipient");

    public override IList<PgpPublicKey> GetPublicKeys(IEnumerable<MailboxAddress> mailboxes, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Recipient keys are passed explicitly");

    public override PgpSecretKey GetSigningKey(MailboxAddress mailbox, CancellationToken cancellationToken = default) => SigningKey();

    public override void Import(PgpPublicKeyRing keyring, CancellationToken cancellationToken = default) => _public.Add(keyring);

    public override void Import(PgpPublicKeyRingBundle bundle, CancellationToken cancellationToken = default) =>
        _public.AddRange(bundle.GetKeyRings());

    public override void Import(PgpSecretKeyRing keyring, CancellationToken cancellationToken = default) => _secret.Add((keyring, ""));

    public override void Import(PgpSecretKeyRingBundle bundle, CancellationToken cancellationToken = default)
    {
        foreach (var ring in bundle.GetKeyRings()) _secret.Add((ring, ""));
    }

    public override bool CanSign(MailboxAddress signer, CancellationToken cancellationToken = default) => _secret.Count > 0;

    public override bool CanEncrypt(MailboxAddress mailbox, CancellationToken cancellationToken = default) => false;

    public override MimePart Export(IEnumerable<MailboxAddress> mailboxes, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public override Task<MimePart> ExportAsync(IEnumerable<MailboxAddress> mailboxes, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public override void Export(IEnumerable<MailboxAddress> mailboxes, Stream stream, bool armor, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public override Task ExportAsync(IEnumerable<MailboxAddress> mailboxes, Stream stream, bool armor, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
