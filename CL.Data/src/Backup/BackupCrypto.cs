using System.Buffers.Binary;
using System.Security.Cryptography;

namespace CL.Data.Backup;

/// <summary>Keys for writing and restoring a backup (<c>db.Backup</c>). Without them a backup is plain and unsigned.</summary>
public sealed record BackupOptions
{
    /// <summary>No signing and no encryption.</summary>
    public static BackupOptions None { get; } = new();

    /// <summary>
    /// Signs the manifest (HMAC-SHA256, written to <c>manifest.sig</c>). The manifest holds the SHA-256 of every rows
    /// file, so the signature covers the whole backup. A restore given this key refuses a backup that is unsigned, was
    /// signed with another key, or was changed afterwards. At least 16 bytes.
    /// </summary>
    public byte[]? SigningKey { get; init; }

    /// <summary>
    /// Encrypts the rows files (AES-256-GCM, in chunks). Exactly 32 bytes. The manifest stays readable: it holds the
    /// table definitions, no rows. A restore needs the same key.
    /// </summary>
    public byte[]? EncryptionKey { get; init; }
}

/// <summary>Hashing and encryption of backup files.</summary>
internal static class BackupCrypto
{
    /// <summary>Value of <see cref="BackupManifest.Encryption"/> for encrypted rows files.</summary>
    public const string Algorithm = "aes-256-gcm";

    /// <summary>Name of the signature file in a backup directory.</summary>
    public const string SignatureFile = "manifest.sig";

    public const int ChunkSize = 64 * 1024;
    public const int SaltSize = 16;
    public const int TagSize = 16;
    public static ReadOnlySpan<byte> Magic => "CLDE1"u8;
    private static ReadOnlySpan<byte> KeyInfo => "CL.Data backup rows"u8;

    /// <summary>The problem with <paramref name="options"/>' keys, or null.</summary>
    public static string? Check(BackupOptions options)
    {
        if (options.SigningKey is { Length: < 16 }) return "BackupOptions.SigningKey must be at least 16 bytes.";
        if (options.EncryptionKey is { Length: not 32 }) return "BackupOptions.EncryptionKey must be exactly 32 bytes (AES-256).";
        return null;
    }

    public static AesGcm FileCipher(byte[] key, ReadOnlySpan<byte> salt)
    {
        Span<byte> fileKey = stackalloc byte[32];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, key, fileKey, salt, KeyInfo);
        var cipher = new AesGcm(fileKey, TagSize);
        CryptographicOperations.ZeroMemory(fileKey);
        return cipher;
    }

    public static void Nonce(Span<byte> nonce, ulong counter)
    {
        nonce.Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(nonce, counter);
    }

    /// <summary>SHA-256 of a file, as lower-case hex.</summary>
    public static async ValueTask<string> HashFileAsync(string path, CancellationToken ct)
    {
        var stream = File.OpenRead(path);
        await using var lifetime = stream.ConfigureAwait(false);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
    }

    public static string Sign(byte[] key, ReadOnlySpan<byte> manifest) => Convert.ToHexStringLower(HMACSHA256.HashData(key, manifest));

    public static bool SignatureMatches(byte[] key, ReadOnlySpan<byte> manifest, string signature)
    {
        byte[] given;
        try { given = Convert.FromHexString(signature.Trim()); }
        catch (FormatException) { return false; }
        return CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key, manifest), given);
    }
}

/// <summary>Passes writes through to a file and hashes them on the way (the hash is of the file as stored).</summary>
internal sealed class HashingWriteStream(Stream inner) : Stream
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    /// <summary>SHA-256 of everything written, as lower-case hex. Read once, after the last write.</summary>
    public string Finish() => Convert.ToHexStringLower(_hash.GetHashAndReset());

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        _hash.AppendData(buffer);
        inner.Write(buffer);
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        _hash.AppendData(buffer.Span);
        return inner.WriteAsync(buffer, cancellationToken);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
            _hash.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>Reads a file and hashes it on the way, so the rows a restore inserts are the ones whose hash it compares.</summary>
internal sealed class HashingReadStream(Stream inner) : Stream
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    /// <summary>SHA-256 of everything read, as lower-case hex. Read once, after the end of the file was reached.</summary>
    public string Finish() => Convert.ToHexStringLower(_hash.GetHashAndReset());

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var read = inner.Read(buffer);
        _hash.AppendData(buffer[..read]);
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        _hash.AppendData(buffer.Span[..read]);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
            _hash.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>
/// Encrypts what is written, in chunks: <c>CLDE1</c>, a 16-byte salt (the file's key is derived from it), then chunks of
/// <c>flag (1 = last), length, ciphertext, tag</c>. The chunk number is the nonce and the flag is authenticated, so chunks
/// cannot be reordered, dropped or cut off unnoticed. <see cref="Complete"/> writes the last chunk.
/// </summary>
internal sealed class EncryptingWriteStream : Stream
{
    private readonly Stream _inner;
    private readonly AesGcm _cipher;
    private readonly byte[] _plain = new byte[BackupCrypto.ChunkSize];
    private readonly byte[] _sealed = new byte[5 + BackupCrypto.ChunkSize + BackupCrypto.TagSize];
    private int _filled;
    private ulong _chunk;
    private bool _completed;

    public EncryptingWriteStream(Stream inner, byte[] key)
    {
        _inner = inner;
        Span<byte> salt = stackalloc byte[BackupCrypto.SaltSize];
        RandomNumberGenerator.Fill(salt);
        _cipher = BackupCrypto.FileCipher(key, salt);
        inner.Write(BackupCrypto.Magic);
        inner.Write(salt);
    }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }   // a chunk is written when it is full; the rest with Complete
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        while (buffer.Length > 0)
        {
            if (_filled == _plain.Length) Seal(last: false);
            var take = Math.Min(buffer.Length, _plain.Length - _filled);
            buffer[..take].CopyTo(_plain.AsSpan(_filled));
            _filled += take;
            buffer = buffer[take..];
        }
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        Write(buffer.AsSpan(offset, count));
        return Task.CompletedTask;
    }

    /// <summary>Writes the last chunk. A file without it does not decrypt, so a backup that failed half-way is never taken for a whole one.</summary>
    public void Complete()
    {
        if (_completed) return;
        Seal(last: true);
        _completed = true;
        _inner.Flush();
    }

    private void Seal(bool last)
    {
        Span<byte> nonce = stackalloc byte[12];
        BackupCrypto.Nonce(nonce, _chunk++);
        _sealed[0] = last ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(_sealed.AsSpan(1), _filled);
        _cipher.Encrypt(nonce, _plain.AsSpan(0, _filled), _sealed.AsSpan(5, _filled), _sealed.AsSpan(5 + _filled, BackupCrypto.TagSize), _sealed.AsSpan(0, 1));
        _inner.Write(_sealed, 0, 5 + _filled + BackupCrypto.TagSize);
        _filled = 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
            _cipher.Dispose();
            CryptographicOperations.ZeroMemory(_plain);
        }
        base.Dispose(disposing);
    }
}

/// <summary>Reads a file written by <see cref="EncryptingWriteStream"/>. Throws <see cref="InvalidDataException"/> for a wrong key or a changed file.</summary>
internal sealed class DecryptingReadStream : Stream
{
    private readonly Stream _inner;
    private readonly AesGcm _cipher;
    private readonly byte[] _plain = new byte[BackupCrypto.ChunkSize];
    private readonly byte[] _sealed = new byte[BackupCrypto.ChunkSize + BackupCrypto.TagSize];
    private int _position;
    private int _filled;
    private ulong _chunk;
    private bool _last;

    public DecryptingReadStream(Stream inner, byte[] key)
    {
        _inner = inner;
        Span<byte> header = stackalloc byte[BackupCrypto.Magic.Length + BackupCrypto.SaltSize];
        if (inner.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length || !header[..BackupCrypto.Magic.Length].SequenceEqual(BackupCrypto.Magic))
        {
            inner.Dispose();
            throw new InvalidDataException("The file is not an encrypted rows file.");
        }
        _cipher = BackupCrypto.FileCipher(key, header[BackupCrypto.Magic.Length..]);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        while (_position == _filled)
        {
            if (_last) return 0;
            Open();
        }
        var take = Math.Min(buffer.Length, _filled - _position);
        _plain.AsSpan(_position, take).CopyTo(buffer);
        _position += take;
        return take;
    }

    private void Open()
    {
        Span<byte> head = stackalloc byte[5];
        if (_inner.ReadAtLeast(head, 5, throwOnEndOfStream: false) != 5) throw new InvalidDataException("The encrypted file ends early.");
        var length = BinaryPrimitives.ReadInt32LittleEndian(head[1..]);
        if (head[0] > 1 || length < 0 || length > BackupCrypto.ChunkSize) throw new InvalidDataException("The encrypted file is damaged.");
        var size = length + BackupCrypto.TagSize;
        if (_inner.ReadAtLeast(_sealed.AsSpan(0, size), size, throwOnEndOfStream: false) != size) throw new InvalidDataException("The encrypted file ends early.");
        Span<byte> nonce = stackalloc byte[12];
        BackupCrypto.Nonce(nonce, _chunk++);
        try
        {
            _cipher.Decrypt(nonce, _sealed.AsSpan(0, length), _sealed.AsSpan(length, BackupCrypto.TagSize), _plain.AsSpan(0, length), head[..1]);
        }
        catch (CryptographicException)
        {
            throw new InvalidDataException("The file does not decrypt: the key is wrong or the file was changed.");
        }
        _position = 0;
        _filled = length;
        _last = head[0] == 1;
        if (_last && _inner.ReadByte() >= 0) throw new InvalidDataException("The encrypted file has data after its last chunk.");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
            _cipher.Dispose();
            CryptographicOperations.ZeroMemory(_plain);
        }
        base.Dispose(disposing);
    }
}
