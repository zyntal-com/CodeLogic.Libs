using System.Numerics;
using CL.Data;
using CL.Data.Errors;
using CL.Data.Schema;
using CL.Data.Sql;
using CodeLogic.Core.Results;
using Xunit;

namespace Data.Conformance;

/// <summary>What the types CL.Data stores in a form of its own can do besides being stored (see <see cref="StoredTypesConformance"/>), and keys next to numbers.</summary>
public abstract class CSharpTypesConformance(ProviderFixture fixture) : ConformanceSuite(fixture)
{
    private async Task CreateAsync<T>()
    {
        RequireProvider();
        (await Db.Admin.DropTableAsync<T>()).ThrowIfFailure();
        (await Db.Schema.SyncAsync<T>()).ValueOrThrow();
    }

    [SkippableFact]
    public async Task A_key_next_to_a_float_updates_and_deletes_its_own_row()
    {
        await CreateAsync<KeyAndFloat>();
        var rows = Db.Repository<KeyAndFloat>();
        const int neighbour = 16_777_216, id = 16_777_217;   // the same number as a float
        (await rows.InsertManyAsync([new() { Id = neighbour, Value = 1 }, new() { Id = id, Value = 2 }])).ValueOrThrow();

        (await rows.UpdateAsync(new KeyAndFloat { Id = id, Value = 99 })).ValueOrThrow();
        Assert.Equal([(neighbour, 1f), (id, 99f)], (await Db.Query<KeyAndFloat>().OrderBy(r => r.Id).ToListAsync()).ValueOrThrow().Select(r => (r.Id, r.Value)));

        var work = Db.CreateUnitOfWork();
        var tracked = (await work.Query<KeyAndFloat>().ToListAsync()).ValueOrThrow();
        tracked.Single(r => r.Id == id).Value = 100;
        Assert.Equal(1, (await work.SaveChangesAsync()).ValueOrThrow());
        Assert.Equal(1f, (await rows.GetByIdAsync(neighbour)).ValueOrThrow()!.Value);

        Assert.True((await rows.DeleteAsync(new KeyAndFloat { Id = id })).ValueOrThrow());
        Assert.Equal(neighbour, Assert.Single((await rows.GetAllAsync()).ValueOrThrow()).Id);
    }

    [SkippableFact]
    public async Task A_long_key_next_to_a_double_keeps_every_digit()
    {
        await CreateAsync<KeyAndDouble>();
        const long neighbour = 9_007_199_254_740_992, id = neighbour + 1;
        (await Db.Repository<KeyAndDouble>().InsertManyAsync([new() { Id = neighbour, Value = 1 }, new() { Id = id, Value = 2 }])).ValueOrThrow();
        (await Db.Repository<KeyAndDouble>().UpdateAsync(new KeyAndDouble { Id = id, Value = 3 })).ValueOrThrow();
        Assert.Equal([1d, 3d], (await Db.Query<KeyAndDouble>().OrderBy(r => r.Id).ToListAsync()).ValueOrThrow().Select(r => r.Value));
    }

    [SkippableFact]
    public async Task Wide_numbers_and_versions_sort_and_compare_like_in_CSharp()
    {
        await CreateAsync<WideRow>();
        BigInteger[] numbers = [BigInteger.Pow(10, 40), -1, 0, 255, 256, -BigInteger.Pow(10, 40), 65536, -256, -255, long.MaxValue];
        Version[] versions = [new(1, 10), new(1, 9), new(1, 2), new(1, 2, 0), new(2, 0), new(10, 0), new(0, 1), new(1, 2, 3), new(1, 2, 3, 4), new(3, 0)];
        var rows = numbers.Select((n, i) => new WideRow { Id = i + 1, Big = n, Wide = i % 2 == 0 ? (Int128)i << 90 : -((Int128)i << 90), Version = versions[i], Small = i }).ToArray();
        (await Db.Repository<WideRow>().InsertManyAsync(rows)).ValueOrThrow();

        Assert.Equal(numbers.Order(), (await Db.Query<WideRow>().OrderBy(r => r.Big).Select(r => r.Big).ToListAsync()).ValueOrThrow());
        Assert.Equal(rows.Select(r => r.Wide).Order(), (await Db.Query<WideRow>().OrderBy(r => r.Wide).Select(r => r.Wide).ToListAsync()).ValueOrThrow());
        Assert.Equal(versions.Order(), (await Db.Query<WideRow>().OrderBy(r => r.Version).Select(r => r.Version).ToListAsync()).ValueOrThrow());

        BigInteger limit = 255;
        Assert.Equal(numbers.Count(n => n > limit), (await Db.Query<WideRow>().Where(r => r.Big > limit).CountAsync()).ValueOrThrow());
        Assert.Equal(numbers.Count(n => n >= 256L), (await Db.Query<WideRow>().Where(r => r.Big >= 256L).CountAsync()).ValueOrThrow());   // compared with a long
        Assert.Equal(1, (await Db.Query<WideRow>().Where(r => r.Big == 0).CountAsync()).ValueOrThrow());
        Assert.Equal(rows.Count(r => r.Wide < 0), (await Db.Query<WideRow>().Where(r => r.Wide < 0).CountAsync()).ValueOrThrow());
        var newest = new Version(1, 9);
        Assert.Equal(versions.Count(v => v > newest), (await Db.Query<WideRow>().Where(r => r.Version > newest).CountAsync()).ValueOrThrow());

        // Keyset paging over a stored form.
        var page = (await Db.Query<WideRow>().OrderBy(r => r.Big).ToCursorPageAsync(4)).ValueOrThrow();
        var next = (await Db.Query<WideRow>().OrderBy(r => r.Big).ToCursorPageAsync(4, page.NextCursor)).ValueOrThrow();
        Assert.Equal(numbers.Order().Take(8), page.Items.Concat(next.Items).Select(r => r.Big));
    }

    [SkippableFact]
    public async Task Calculating_with_a_stored_form_is_refused()
    {
        await CreateAsync<WideRow>();
        Assert.Equal(DataErrors.TranslationFailedCode, (await Db.Query<WideRow>().SumAsync(r => r.Wide)).Error!.Code);
        Assert.Equal(DataErrors.TranslationFailedCode, (await Db.Query<WideRow>().Where(r => r.Big + 1 > 5).ToListAsync()).Error!.Code);
        Assert.Equal(DataErrors.TranslationFailedCode, (await Db.Query<WideRow>().Where(r => r.Big > r.Small).ToListAsync()).Error!.Code);
        Assert.Equal(DataErrors.TranslationFailedCode, (await Db.Query<WideRow>().GroupBy(r => r.Small).Select(g => new { g.Key, Total = g.Sum(r => r.Wide) }).ToListAsync()).Error!.Code);
    }

    [SkippableFact]
    public async Task A_stored_form_can_be_a_key_and_changes_are_tracked()
    {
        await CreateAsync<UriKeyRow>();
        var rows = Db.Repository<UriKeyRow>();
        (await rows.InsertAsync(new UriKeyRow { Address = new Uri("https://a.example/1"), Tags = ["x"] })).ValueOrThrow();
        (await rows.UpsertAsync(new UriKeyRow { Address = new Uri("https://a.example/1"), Tags = ["x", "y"] })).ValueOrThrow();

        var work = Db.CreateUnitOfWork();
        var row = (await work.Query<UriKeyRow>().FirstOrDefaultAsync()).ValueOrThrow()!;
        Assert.False(work.HasChanges);
        row.Tags.Add("z");                                                       // changed in place
        Assert.Equal(1, (await work.SaveChangesAsync()).ValueOrThrow());
        Assert.Equal(["x", "y", "z"], (await rows.GetByIdAsync(new Uri("https://a.example/1"))).ValueOrThrow()!.Tags);
    }

    [SkippableFact]
    public async Task Existing_rows_can_be_read_after_a_required_column_is_added()
    {
        await CreateAsync<GrowsBefore>();
        (await Db.Repository<GrowsBefore>().InsertAsync(new GrowsBefore { Id = 1 })).ValueOrThrow();
        (await Db.Schema.SyncAsync<GrowsAfter>(new SchemaSyncOptions { Force = true })).ValueOrThrow();

        var row = (await Db.Query<GrowsAfter>().FirstOrDefaultAsync(r => r.Wide == 0 && r.Big == 0)).ValueOrThrow()!;
        Assert.Equal(1, row.Id);
        Assert.Empty(row.Numbers);
        Assert.Empty(row.Counts);
        Assert.Equal((new Version(0, 0), TimeZoneInfo.Utc, 0), (row.Version, row.Zone, row.Bytes.Length));
        Assert.Equal((System.Net.IPAddress.Any, (Half)0, ""), (row.Host, row.Ratio, row.Link.OriginalString));
    }

    [SkippableFact]
    public async Task Raw_sql_takes_and_returns_the_stored_forms()
    {
        await CreateAsync<WideRow>();
        (await Db.Repository<WideRow>().InsertAsync(new WideRow { Id = 1, Big = 5, Wide = Int128.MinValue, Version = new(1, 2) })).ValueOrThrow();
        Assert.Equal(Int128.MinValue, (await Db.SqlScalarAsync<Int128>($"SELECT {Sql.Identifier("Wide")} FROM lock_wide WHERE {Sql.Identifier("Wide")} = {Int128.MinValue}")).ValueOrThrow());
        Assert.Equal(new Version(1, 2), (await Db.SqlScalarAsync<Version>($"SELECT {Sql.Identifier("Version")} FROM lock_wide WHERE {Sql.Identifier("Version")} = {new Version(1, 2)}")).ValueOrThrow());
        Assert.Equal((BigInteger)5, (await Db.SqlScalarAsync<BigInteger>($"SELECT {Sql.Identifier("Big")} FROM lock_wide")).ValueOrThrow());
        Assert.Equal(Int128.MinValue, (await Db.Query<WideRow>().MinAsync(r => r.Wide)).ValueOrThrow());
    }
}

[Table(Name = "lock_key_float")]
public partial class KeyAndFloat
{
    [Column(Primary = true)] public int Id { get; set; }
    public float Value { get; set; }
}

[Table(Name = "lock_key_double")]
public partial class KeyAndDouble
{
    [Column(Primary = true)] public long Id { get; set; }
    public double Value { get; set; }
}

[Table(Name = "lock_wide")]
public partial class WideRow
{
    [Column(Primary = true)] public int Id { get; set; }
    public BigInteger Big { get; set; }
    public Int128 Wide { get; set; }
    public Version Version { get; set; } = new(0, 0);
    public int Small { get; set; }
}

[Table(Name = "lock_uri_key")]
public partial class UriKeyRow
{
    [Column(Primary = true, Size = 200)] public Uri Address { get; set; } = null!;
    public List<string> Tags { get; set; } = [];
}

[Table(Name = "lock_grows")]
public partial class GrowsBefore
{
    [Column(Primary = true)] public int Id { get; set; }
}

[Table(Name = "lock_grows")]
public partial class GrowsAfter
{
    [Column(Primary = true)] public int Id { get; set; }
    public Int128 Wide { get; set; }
    public BigInteger Big { get; set; }
    public Half Ratio { get; set; }
    public Version Version { get; set; } = new(0, 0);
    public Uri Link { get; set; } = null!;
    public System.Net.IPAddress Host { get; set; } = null!;
    public TimeZoneInfo Zone { get; set; } = null!;
    public List<int> Numbers { get; set; } = [];
    public Dictionary<string, int> Counts { get; set; } = [];
    public ReadOnlyMemory<byte> Bytes { get; set; }
}
