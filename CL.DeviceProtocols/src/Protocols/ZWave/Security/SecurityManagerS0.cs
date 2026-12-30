using System.Security.Cryptography;

namespace CL.DeviceProtocols.Protocols.ZWave.Security;

/// <summary>
/// S0 nonce bookkeeping: nonces we handed out (expire after the nonce timeout, used once) and nonces other nodes
/// handed to us ("free" nonces, used for our next encapsulated message to them).
/// </summary>
/// <remarks>Ported from zwave-js core/src/security/Manager.ts.</remarks>
public sealed class SecurityManagerS0
{
    /// <summary>Most outstanding nonces of our own.</summary>
    public const int MaxOwnNonces = 128;

    private readonly Lock _gate = new();
    private readonly Dictionary<(ushort Issuer, byte Id), Entry> _nonces = [];
    private readonly TimeProvider _time;
    private byte[] _networkKey = new byte[16];

    private sealed record Entry(byte[] Nonce, ushort Receiver, long Expires, bool Free);

    /// <summary>Creates the manager.</summary>
    /// <param name="networkKey">The S0 network key.</param>
    /// <param name="ownNodeId">Our node ID.</param>
    /// <param name="nonceTimeout">How long a nonce is valid.</param>
    /// <param name="time">Clock.</param>
    public SecurityManagerS0(ReadOnlySpan<byte> networkKey, ushort ownNodeId, TimeSpan nonceTimeout, TimeProvider? time = null)
    {
        OwnNodeId = ownNodeId;
        NonceTimeout = nonceTimeout;
        _time = time ?? TimeProvider.System;
        NetworkKey = networkKey.ToArray();
    }

    /// <summary>Our node ID.</summary>
    public ushort OwnNodeId { get; set; }

    /// <summary>How long a nonce stays valid.</summary>
    public TimeSpan NonceTimeout { get; }

    /// <summary>The network key; setting it derives the auth and encryption keys.</summary>
    public byte[] NetworkKey
    {
        get => _networkKey;
        set
        {
            if (value.Length != 16) throw new ArgumentException("The network key must be 16 bytes long.", nameof(value));
            _networkKey = value;
            AuthKey = S0Crypto.DeriveAuthKey(value);
            EncryptionKey = S0Crypto.DeriveEncryptionKey(value);
        }
    }

    /// <summary>Derived authentication key.</summary>
    public byte[] AuthKey { get; private set; } = [];

    /// <summary>Derived encryption key.</summary>
    public byte[] EncryptionKey { get; private set; } = [];

    /// <summary>Creates a nonce for <paramref name="receiver"/> (its ID, the first byte, is unique among ours).</summary>
    public byte[]? GenerateNonce(ushort receiver, int length = 8)
    {
        lock (_gate)
        {
            Expire();
            if (_nonces.Keys.Count(k => k.Issuer == OwnNodeId) >= MaxOwnNonces) return null;
            byte[] nonce;
            do nonce = RandomNumberGenerator.GetBytes(length);
            while (_nonces.ContainsKey((OwnNodeId, nonce[0])));
            _nonces[(OwnNodeId, nonce[0])] = new Entry(nonce, receiver, Deadline(), Free: false);
            return nonce;
        }
    }

    /// <summary>Stores a nonce a node sent us, for our next message to it.</summary>
    public void StoreNonceFrom(ushort issuer, byte[] nonce)
    {
        lock (_gate) _nonces[(issuer, nonce[0])] = new Entry(nonce, OwnNodeId, Deadline(), Free: true);
    }

    /// <summary>Takes (and removes from the free set) a nonce received from <paramref name="nodeId"/>.</summary>
    public byte[]? TakeFreeNonce(ushort nodeId)
    {
        lock (_gate)
        {
            Expire();
            foreach (var (key, entry) in _nonces)
            {
                if (key.Issuer != nodeId || !entry.Free) continue;
                _nonces.Remove(key);
                return entry.Nonce;
            }
            return null;
        }
    }

    /// <summary>Whether we have a free nonce from <paramref name="nodeId"/>.</summary>
    public bool HasFreeNonce(ushort nodeId)
    {
        lock (_gate)
        {
            Expire();
            return _nonces.Any(kv => kv.Key.Issuer == nodeId && kv.Value.Free);
        }
    }

    /// <summary>Looks up one of our nonces by ID and removes it (and all others for the same receiver): each is used once.</summary>
    public byte[]? UseOwnNonce(byte nonceId)
    {
        lock (_gate)
        {
            Expire();
            if (!_nonces.Remove((OwnNodeId, nonceId), out var entry)) return null;
            foreach (var key in _nonces.Where(kv => kv.Key.Issuer == OwnNodeId && kv.Value.Receiver == entry.Receiver).Select(kv => kv.Key).ToList())
                _nonces.Remove(key);
            return entry.Nonce;
        }
    }

    /// <summary>Forgets every nonce exchanged with <paramref name="nodeId"/>.</summary>
    public void DeleteAllNoncesFor(ushort nodeId)
    {
        lock (_gate)
        {
            foreach (var key in _nonces.Where(kv => kv.Value.Receiver == nodeId || kv.Key.Issuer == nodeId).Select(kv => kv.Key).ToList())
                _nonces.Remove(key);
        }
    }

    private long Deadline() => _time.GetTimestamp() + (long)(NonceTimeout.TotalSeconds * _time.TimestampFrequency);

    private void Expire()
    {
        var now = _time.GetTimestamp();
        foreach (var key in _nonces.Where(kv => kv.Value.Expires <= now).Select(kv => kv.Key).ToList()) _nonces.Remove(key);
    }
}
