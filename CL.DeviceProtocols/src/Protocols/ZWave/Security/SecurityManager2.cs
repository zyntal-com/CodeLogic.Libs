using System.Security.Cryptography;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace CL.DeviceProtocols.Protocols.ZWave.Security;

/// <summary>State of the singlecast nonce (SPAN) with one peer.</summary>
public enum SpanState : byte
{
    /// <summary>Nothing known.</summary>
    None,
    /// <summary>We know the peer's receiver entropy input but have not sent ours.</summary>
    RemoteEi,
    /// <summary>We sent our receiver entropy input and wait for the peer's sender EI.</summary>
    LocalEi,
    /// <summary>A SPAN is established.</summary>
    Span,
}

/// <summary>State of a peer's multicast nonce (MPAN).</summary>
public enum MpanState : byte
{
    /// <summary>None.</summary>
    None,
    /// <summary>Out of sync; the peer needs to resend it.</summary>
    OutOfSync,
    /// <summary>Known.</summary>
    Mpan,
}

/// <summary>
/// Security S2 state of one controller: network keys per class, singlecast and multicast nonces, sequence numbers.
/// One instance serves classic nodes, a second one Long Range nodes.
/// </summary>
/// <remarks>Ported from zwave-js core/src/security/Manager2.ts.</remarks>
public sealed class SecurityManager2
{
    /// <summary>A SPAN nonce we sent stays acceptable for this long after the next one is generated.</summary>
    public static readonly TimeSpan SinglecastNonceExpiry = TimeSpan.FromMilliseconds(500);

    private const int SinglecastMaxSequenceNumbers = 1;

    private readonly Lock _gate = new();
    private readonly TimeProvider _time;
    private readonly CtrDrbg _rng;
    private readonly Dictionary<ushort, SpanEntry> _span = [];
    private readonly Dictionary<ushort, byte> _ownSequence = [];
    private readonly Dictionary<ushort, List<byte>> _peerSequence = [];
    private readonly Dictionary<byte, byte[]> _mpanStates = [];
    private readonly Dictionary<ushort, Dictionary<byte, (MpanState State, byte[]? Mpan)>> _peerMpans = [];
    private readonly Dictionary<SecurityClass, S2NetworkKeys> _keys = [];
    private readonly Dictionary<byte, MulticastGroup> _groups = [];
    private readonly Dictionary<string, byte> _groupLookup = [];
    private byte _lastGroupId;

    private sealed class SpanEntry
    {
        public required SpanState State { get; init; }
        public byte[]? ReceiverEi { get; init; }
        public SecurityClass SecurityClass { get; init; }
        public CtrDrbg? Rng { get; init; }
        public byte[]? CurrentNonce { get; set; }
        public long CurrentNonceExpires { get; set; }
    }

    /// <summary>A multicast group.</summary>
    /// <param name="NodeIds">Members.</param>
    /// <param name="SecurityClass">The class used.</param>
    /// <param name="SequenceNumber">Last sequence number.</param>
    public sealed record MulticastGroup(IReadOnlyList<ushort> NodeIds, SecurityClass SecurityClass, byte SequenceNumber);

    /// <summary>Creates a manager with a freshly seeded random generator.</summary>
    public SecurityManager2(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _rng = new CtrDrbg(RandomNumberGenerator.GetBytes(32));
    }

    /// <summary>Temporary keys per peer during bootstrapping.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<ushort, S2TempKeys> TempKeys { get; } = new();

    /// <summary>Sets the network key of a class.</summary>
    public void SetKey(SecurityClass securityClass, ReadOnlySpan<byte> key)
    {
        if (key.Length != 16) throw new ArgumentException("The network key must consist of 16 bytes.", nameof(key));
        if (securityClass <= SecurityClass.None) throw new ArgumentOutOfRangeException(nameof(securityClass));
        lock (_gate) _keys[securityClass] = S2Kdf.DeriveNetworkKeys(key);
    }

    /// <summary>Whether a key for the class is set.</summary>
    public bool HasKeysFor(SecurityClass securityClass)
    {
        lock (_gate) return _keys.ContainsKey(securityClass);
    }

    /// <summary>The derived keys of a class, or null.</summary>
    public S2NetworkKeys? GetKeys(SecurityClass securityClass)
    {
        lock (_gate) return _keys.GetValueOrDefault(securityClass);
    }

    /// <summary>The CCM key and personalization for traffic with a peer (temporary key during bootstrapping).</summary>
    public (byte[] KeyCcm, byte[] Personalization)? GetKeysForNode(ushort peer)
    {
        lock (_gate)
        {
            if (!_span.TryGetValue(peer, out var e) || e.State != SpanState.Span) return null;
            if (e.SecurityClass == SecurityClass.Temporary)
                return TempKeys.TryGetValue(peer, out var t) ? (t.KeyCcm, t.PersonalizationString) : null;
            return _keys.TryGetValue(e.SecurityClass, out var k) ? (k.KeyCcm, k.PersonalizationString) : null;
        }
    }

    /// <summary>The SPAN state with a peer.</summary>
    public SpanState GetSpanState(ushort peer)
    {
        lock (_gate) return _span.TryGetValue(peer, out var e) ? e.State : SpanState.None;
    }

    /// <summary>The security class of an established SPAN, or null.</summary>
    public SecurityClass? GetSpanSecurityClass(ushort peer)
    {
        lock (_gate) return _span.TryGetValue(peer, out var e) && e.State == SpanState.Span ? e.SecurityClass : null;
    }

    /// <summary>The receiver EI stored for a peer (RemoteEI or LocalEI state).</summary>
    public byte[]? GetReceiverEi(ushort peer)
    {
        lock (_gate) return _span.TryGetValue(peer, out var e) && e.State is SpanState.RemoteEi or SpanState.LocalEi ? e.ReceiverEi : null;
    }

    /// <summary>The SPAN nonce we generated last, while it has not expired.</summary>
    public byte[]? GetCurrentSpanNonce(ushort peer)
    {
        lock (_gate)
        {
            if (!_span.TryGetValue(peer, out var e) || e.CurrentNonce is null) return null;
            return e.CurrentNonceExpires > _time.GetTimestamp() ? e.CurrentNonce : null;
        }
    }

    /// <summary>
    /// Returns and forgets the SPAN nonce we generated last (still within its grace period). Used when the peer
    /// encrypted with the previous SPAN at the same time as we did (zwave-js <c>currentSPAN</c>).
    /// </summary>
    public byte[]? TakeCurrentSpanNonce(ushort peer)
    {
        lock (_gate)
        {
            if (!_span.TryGetValue(peer, out var e) || e.CurrentNonce is null) return null;
            var nonce = e.CurrentNonceExpires > _time.GetTimestamp() ? e.CurrentNonce : null;
            e.CurrentNonce = null;
            return nonce;
        }
    }

    /// <summary>Restores the LocalEI state (we sent our receiver EI) after a failed decryption attempt.</summary>
    public void RestoreLocalEi(ushort peer, byte[] receiverEi)
    {
        lock (_gate) _span[peer] = new SpanEntry { State = SpanState.LocalEi, ReceiverEi = receiverEi };
    }

    /// <summary>Whether the SPAN with the peer uses this class.</summary>
    public bool HasUsedSecurityClass(ushort peer, SecurityClass securityClass) => GetSpanSecurityClass(peer) == securityClass;

    /// <summary>Generates a receiver entropy input (for a Nonce Report) and remembers it for <paramref name="receiver"/>.</summary>
    public byte[] GenerateNonce(ushort? receiver)
    {
        lock (_gate)
        {
            var ei = _rng.Generate(16);
            if (receiver is { } r) _span[r] = new SpanEntry { State = SpanState.LocalEi, ReceiverEi = ei };
            return ei;
        }
    }

    /// <summary>Forgets the SPAN and sequence numbers of a peer.</summary>
    public void DeleteNonce(ushort peer)
    {
        lock (_gate)
        {
            _span.Remove(peer);
            _peerSequence.Remove(peer);
        }
    }

    /// <summary>Sets the SPAN state to None.</summary>
    public void ClearSpan(ushort peer)
    {
        lock (_gate) _span.Remove(peer);
    }

    /// <summary>Forgets the SPAN with a peer if it is established under this class.</summary>
    public void ClearSpan(ushort peer, SecurityClass securityClass)
    {
        lock (_gate)
        {
            if (_span.TryGetValue(peer, out var e) && e.State == SpanState.Span && e.SecurityClass == securityClass) _span.Remove(peer);
        }
    }

    /// <summary>Stores the peer's receiver EI from its Nonce Report.</summary>
    public void StoreRemoteEi(ushort peer, byte[] remoteEi)
    {
        if (remoteEi.Length != 16) throw new ArgumentException("The entropy input must consist of 16 bytes.", nameof(remoteEi));
        lock (_gate) _span[peer] = new SpanEntry { State = SpanState.RemoteEi, ReceiverEi = remoteEi };
    }

    /// <summary>Establishes a SPAN from both entropy inputs.</summary>
    public void InitializeSpan(ushort peer, SecurityClass securityClass, ReadOnlySpan<byte> senderEi, ReadOnlySpan<byte> receiverEi)
    {
        if (senderEi.Length != 16 || receiverEi.Length != 16) throw new ArgumentException("The entropy input must consist of 16 bytes.");
        byte[] personalization;
        lock (_gate)
        {
            if (securityClass == SecurityClass.Temporary)
            {
                personalization = TempKeys.TryGetValue(peer, out var t)
                    ? t.PersonalizationString
                    : throw new InvalidOperationException($"No temporary key for node {peer}.");
            }
            else
            {
                personalization = _keys.TryGetValue(securityClass, out var k)
                    ? k.PersonalizationString
                    : throw new InvalidOperationException($"No network key for {securityClass}.");
            }
            var mei = S2Kdf.DeriveMei(S2Kdf.ComputeNoncePrk(senderEi, receiverEi));
            _span[peer] = new SpanEntry { State = SpanState.Span, SecurityClass = securityClass, Rng = new CtrDrbg(mei, personalization) };
        }
    }

    /// <summary>The next SPAN nonce (13 bytes). With <paramref name="store"/> it stays acceptable for a short grace period.</summary>
    public byte[] NextNonce(ushort peer, bool store = false)
    {
        lock (_gate)
        {
            if (!_span.TryGetValue(peer, out var e) || e.State != SpanState.Span || e.Rng is null)
                throw new InvalidOperationException($"The singlecast PAN has not been initialized for node {peer}.");
            var nonce = e.Rng.Generate(16)[..13];
            e.CurrentNonce = store ? nonce : null;
            e.CurrentNonceExpires = store ? _time.GetTimestamp() + (long)(SinglecastNonceExpiry.TotalSeconds * _time.TimestampFrequency) : 0;
            return nonce;
        }
    }

    /// <summary>Whether the sequence number was seen from the peer already.</summary>
    public bool IsDuplicateSinglecast(ushort peer, byte sequenceNumber)
    {
        lock (_gate) return _peerSequence.TryGetValue(peer, out var l) && l.Contains(sequenceNumber);
    }

    /// <summary>The peer's last sequence number + 1, or null.</summary>
    public byte? GetNextPeerSequenceNumber(ushort peer)
    {
        lock (_gate) return _peerSequence.TryGetValue(peer, out var l) && l.Count > 0 ? (byte)(l[^1] + 1) : null;
    }

    /// <summary>Remembers a peer's sequence number; returns the previous one.</summary>
    public byte? StoreSequenceNumber(ushort peer, byte sequenceNumber)
    {
        lock (_gate)
        {
            if (!_peerSequence.TryGetValue(peer, out var l))
            {
                _peerSequence[peer] = [sequenceNumber];
                return null;
            }
            byte? prev = l.Count > 0 ? l[^1] : null;
            l.Add(sequenceNumber);
            if (l.Count > SinglecastMaxSequenceNumbers) l.RemoveAt(0);
            return prev;
        }
    }

    /// <summary>Our next sequence number toward a peer (random start).</summary>
    public byte NextSequenceNumber(ushort peer)
    {
        lock (_gate)
        {
            var seq = _ownSequence.TryGetValue(peer, out var s) ? (byte)(s + 1) : RandomNumberGenerator.GetBytes(1)[0];
            _ownSequence[peer] = seq;
            return seq;
        }
    }

    // ── Multicast ───────────────────────────────────────────────────────────

    /// <summary>Creates (or finds) a multicast group for these nodes and class; returns its ID.</summary>
    public byte CreateMulticastGroup(IReadOnlyList<ushort> nodeIds, SecurityClass securityClass)
    {
        var hash = $"{(int)securityClass}:{string.Join(",", nodeIds.Order())}";
        lock (_gate)
        {
            if (_groupLookup.TryGetValue(hash, out var existing)) return existing;
            _lastGroupId = (byte)(_lastGroupId % 255 + 1);
            var id = _lastGroupId;
            if (_groups.Remove(id, out var old))
                _groupLookup.Remove($"{(int)old.SecurityClass}:{string.Join(",", old.NodeIds.Order())}");
            _groups[id] = new MulticastGroup([.. nodeIds], securityClass, RandomNumberGenerator.GetBytes(1)[0]);
            _groupLookup[hash] = id;
            _mpanStates.Remove(id);
            return id;
        }
    }

    /// <summary>A multicast group.</summary>
    public MulticastGroup? GetMulticastGroup(byte groupId)
    {
        lock (_gate) return _groups.GetValueOrDefault(groupId);
    }

    /// <summary>The next sequence number of a group.</summary>
    public byte NextMulticastSequenceNumber(byte groupId)
    {
        lock (_gate)
        {
            var g = _groups.TryGetValue(groupId, out var x) ? x : throw new InvalidOperationException($"Multicast group {groupId} does not exist.");
            var seq = (byte)(g.SequenceNumber + 1);
            _groups[groupId] = g with { SequenceNumber = seq };
            return seq;
        }
    }

    /// <summary>The inner MPAN state of a group (16 bytes), created on first use.</summary>
    public byte[]? GetInnerMpanState(byte groupId)
    {
        lock (_gate) return _mpanStates.GetValueOrDefault(groupId);
    }

    /// <summary>CCM key and nonce for the next multicast frame of a group; advances the MPAN.</summary>
    public (byte[] Key, byte[] Iv) GetMulticastKeyAndIv(byte groupId)
    {
        lock (_gate)
        {
            var g = _groups.TryGetValue(groupId, out var x) ? x : throw new InvalidOperationException($"Multicast group {groupId} does not exist.");
            var keys = _keys.TryGetValue(g.SecurityClass, out var k) ? k : throw new InvalidOperationException($"No network key for {g.SecurityClass}.");
            if (!_mpanStates.TryGetValue(groupId, out var state)) _mpanStates[groupId] = state = _rng.Generate(16);
            var block = new byte[16];
            AesBlock.Encrypt(keys.KeyMpan, state, block);
            AesBlock.Increment(state);
            return (keys.KeyCcm, block[..13]);
        }
    }

    /// <summary>Advances a group's MPAN if it exists.</summary>
    public void TryIncrementMpan(byte groupId)
    {
        lock (_gate)
            if (_mpanStates.TryGetValue(groupId, out var s)) AesBlock.Increment(s);
    }

    /// <summary>The state of a peer's MPAN for a group.</summary>
    public MpanState GetPeerMpanState(ushort peer, byte groupId)
    {
        lock (_gate) return _peerMpans.TryGetValue(peer, out var d) && d.TryGetValue(groupId, out var e) ? e.State : MpanState.None;
    }

    /// <summary>The next nonce of a peer's MPAN; advances it.</summary>
    public byte[] NextPeerMpan(ushort peer, byte groupId)
    {
        lock (_gate)
        {
            if (!_peerMpans.TryGetValue(peer, out var d) || !d.TryGetValue(groupId, out var e) || e.State != MpanState.Mpan)
                throw new InvalidOperationException($"No peer multicast PAN for node {peer}, group {groupId}.");
            var cls = _span.TryGetValue(peer, out var sp) && sp.State == SpanState.Span ? sp.SecurityClass : SecurityClass.None;
            var keys = _keys.TryGetValue(cls, out var k) ? k : throw new InvalidOperationException($"No network keys for the security class of node {peer}.");
            var block = new byte[16];
            AesBlock.Encrypt(keys.KeyMpan, e.Mpan!, block);
            AesBlock.Increment(e.Mpan);
            return block[..13];
        }
    }

    /// <summary>Advances a peer's MPAN if known.</summary>
    public void TryIncrementPeerMpan(ushort peer, byte groupId)
    {
        lock (_gate)
            if (_peerMpans.TryGetValue(peer, out var d) && d.TryGetValue(groupId, out var e) && e.State == MpanState.Mpan) AesBlock.Increment(e.Mpan);
    }

    /// <summary>Stores a peer's MPAN (or marks it out of sync with null).</summary>
    public void StorePeerMpan(ushort peer, byte groupId, byte[]? mpan)
    {
        lock (_gate)
        {
            if (!_peerMpans.TryGetValue(peer, out var d)) _peerMpans[peer] = d = [];
            d[groupId] = mpan is null ? (MpanState.OutOfSync, null) : (MpanState.Mpan, mpan.ToArray());
        }
    }

    /// <summary>Removes the out-of-sync MPAN entries of a peer.</summary>
    public void ResetOutOfSyncMpans(ushort peer)
    {
        lock (_gate)
        {
            if (!_peerMpans.TryGetValue(peer, out var d)) return;
            foreach (var g in d.Where(kv => kv.Value.State == MpanState.OutOfSync).Select(kv => kv.Key).ToList()) d.Remove(g);
        }
    }
}
