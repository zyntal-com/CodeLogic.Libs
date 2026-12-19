using CL.Data.Caching;

namespace Data.Tests.Execution;

public sealed class CacheKeyTests
{
    // Produced by the upstream C header with input bytes 0,1,... modulo 256.
    [Theory]
    [InlineData(0, "75a7b5550383265e657ca02a5859c045")]
    [InlineData(1, "26f503b96fcf93372372af649bda8a65")]
    [InlineData(15, "843b204e926c521bb32fe5e221ade261")]
    [InlineData(16, "b694d10e9d4a1f457e2f558a645ada98")]
    [InlineData(17, "c581d1919b3732ce7bf762074f5c72c9")]
    [InlineData(31, "7c6c6c5365cf276cfcf72e2f029ab469")]
    [InlineData(32, "b472f3a480026bcb38d7ecb8082ef05f")]
    [InlineData(33, "ee68370457f5feb797a422d5ea7b9458")]
    [InlineData(255, "1aed57183659fb4dcfb013d86b28f8ca")]
    [InlineData(256, "c8d5a459085ba8b7d3604660411fe318")]
    [InlineData(257, "4cfd80c22d5615010189c2e3a24d5fdd")]
    [InlineData(4096, "e37997f60c197718c2492b2e62283cbc")]
    public void Meow_matches_reference_on_unaligned_input(int length, string digest)
    {
        if (!MeowHash.IsSupported) return;
        byte[] source = new byte[length + 1];
        for (int i = 0; i < length; i++) source[i + 1] = (byte)i;
        Assert.Equal(digest, MeowHash.Hash(source.AsSpan(1)).ToString("x32"));
    }

    [Fact]
    public void Fast_digests_are_seeded_per_process_and_sha256_is_the_plain_digest()
    {
        // The public (unseeded) vectors of the fast hashes: a key must not be predictable from outside the process.
        var xx128 = ResultCacheKey.Create(CacheHashAlgorithm.XxHash128, []);
        var xx64 = ResultCacheKey.Create(CacheHashAlgorithm.XxHash3_64, []);
        Assert.NotEqual("99aa06d3014798d86001c324468d497f", xx128.Digest.ToString("x32"));
        Assert.NotEqual("2d06800538d394c2", xx64.Digest.ToString("x16"));
        Assert.Equal(xx128, ResultCacheKey.Create(CacheHashAlgorithm.XxHash128, []));   // stable inside the process
        Assert.Equal(xx64, ResultCacheKey.Create(CacheHashAlgorithm.XxHash3_64, []));
        var sha = ResultCacheKey.Create(CacheHashAlgorithm.Sha256, []);
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", $"{sha.Digest:x32}{sha.Upper:x32}");
    }

    [Fact]
    public void Colliding_short_digests_have_independent_entries()
    {
        var a = new ResultCacheKey(7, Algorithm: CacheHashAlgorithm.XxHash3_64, Verification: new byte[] { 1 });
        var b = a with { Verification = new byte[] { 2 } };
        var entries = new Dictionary<ResultCacheKey, int> { [a] = 1, [b] = 2 };
        Assert.Equal(1, entries[a with { Verification = new byte[] { 1 } }]);
        Assert.Equal(2, entries[b]);
    }

    private static UInt128 Key(object? value) => CacheKeyWriter.Of(value);

    [Fact]
    public void Array_parameters_are_keyed_by_their_elements()
    {
        Assert.NotEqual(Key(new[] { 1, 2 }), Key(new[] { 1, 3 }));
        Assert.Equal(Key(new[] { 1, 2 }), Key(new[] { 1, 2 }));
        Assert.NotEqual(Key(new[] { "a", "b" }), Key(new[] { "a,b" }));
        Assert.NotEqual(Key(new List<long> { 5 }), Key(new List<long> { 6 }));
        Assert.NotEqual(Key(new int?[] { null }), Key(new int?[] { 0 }));
    }

    [Fact]
    public void Scalars_keep_distinct_keys()
    {
        Assert.NotEqual(Key("1"), Key(1));
        Assert.NotEqual(Key(1), Key(1L));
        Assert.NotEqual(Key(null), Key(""));
        Assert.NotEqual(Key(new byte[] { 1 }), Key(new byte[] { 2 }));
        Assert.NotEqual(Key(1.0m), Key(1.00m));
        Assert.NotEqual(Key(1.0), Key(1.0f));
        Assert.NotEqual(Key((short)1), Key((byte)1));
        Assert.NotEqual(Key(0.0), Key(-0.0));
        Assert.NotEqual(Key(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)), Key(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local)));
        Assert.NotEqual(Key(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero)), Key(new DateTimeOffset(2026, 1, 1, 13, 0, 0, TimeSpan.FromHours(1))));
        Assert.NotEqual(Key(DayOfWeek.Monday), Key(1));
        Assert.NotEqual(Key(DayOfWeek.Monday), Key(DayOfWeek.Tuesday));
        Assert.NotEqual(Key(Guid.Empty), Key(new Guid(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)));
        Assert.NotEqual(Key(new string('x', 400)), Key(new string('x', 401)));   // longer than the stack buffer
        Assert.Equal(Key(new string('x', 400)), Key(new string('x', 400)));
        Assert.Equal(Key(DBNull.Value), Key(null));
    }

    [Fact]
    public void Typed_and_boxed_values_write_the_same_key()
    {
        static UInt128 Typed<T>(T value)
        {
            var writer = new CacheKeyWriter(stackalloc byte[64]);
            writer.WriteValue(value);
            var key = writer.Hash();
            writer.Dispose();
            return key;
        }

        Assert.Equal(Key(5), Typed(5));
        Assert.Equal(Key(5L), Typed(5L));
        Assert.Equal(Key((short)5), Typed((short)5));
        Assert.Equal(Key((byte)5), Typed((byte)5));
        Assert.Equal(Key(true), Typed(true));
        Assert.Equal(Key(1.5m), Typed(1.5m));
        Assert.Equal(Key(1.5), Typed(1.5));
        Assert.Equal(Key("text"), Typed("text"));
        Assert.Equal(Key(Guid.Empty), Typed(Guid.Empty));
        Assert.Equal(Key(new DateTime(2026, 5, 1)), Typed(new DateTime(2026, 5, 1)));
        Assert.Equal(Key(5), Typed<int?>(5));
        Assert.Equal(Key(null), Typed<int?>(null));
        Assert.Equal(Key(5), Typed<object>(5));
        Assert.Equal(Key(DayOfWeek.Monday), Typed(DayOfWeek.Monday));
    }

    [Fact]
    public void Policies_are_part_of_the_key_and_their_tag_order_is_not()
    {
        static UInt128 Policy(CachePolicy policy)
        {
            var writer = new CacheKeyWriter(stackalloc byte[64]);
            writer.WritePolicy(policy);
            var key = writer.Hash();
            writer.Dispose();
            return key;
        }

        var plain = Policy(CachePolicy.Default);
        Assert.Equal(plain, Policy(new CachePolicy { IdleRefreshes = 9 }));   // only matters with a refresh
        var minute = CachePolicy.For(TimeSpan.FromMinutes(1));
        CachePolicy[] different =
        [
            minute,
            CachePolicy.For(TimeSpan.FromMinutes(2)),
            minute with { Sliding = true },
            minute with { InvalidateOnWrite = false },
            minute with { Refresh = TimeSpan.FromSeconds(30) },
            minute with { Refresh = TimeSpan.FromSeconds(30), IdleRefreshes = 5 },
            minute with { Tags = ["a"] },
            minute with { Tags = ["a", "b"] },
            minute with { Tags = ["ab"] },
            new CachePolicy { Refresh = TimeSpan.FromMinutes(1) },
        ];
        var keys = different.Select(Policy).Append(plain).ToArray();
        Assert.Equal(keys.Length, keys.Distinct().Count());
        Assert.Equal(Policy(minute with { Tags = ["a", "b"] }), Policy(minute with { Tags = ["b", "a"] }));
    }
}
