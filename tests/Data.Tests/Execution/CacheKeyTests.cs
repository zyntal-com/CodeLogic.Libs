using CL.Data.Caching;

namespace Data.Tests.Execution;

public sealed class CacheKeyTests
{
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
