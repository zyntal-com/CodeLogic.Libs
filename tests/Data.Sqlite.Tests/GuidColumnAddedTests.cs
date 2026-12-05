using CL.Data;
using CL.Data.Execution;
using CL.Data.Schema;

namespace Data.Sqlite.Tests;

[Table(Name = "guid_grown")]
public sealed class GuidGrownBefore
{
    [Column(Primary = true)] public long Id { get; set; }
    public string Name { get; set; } = "";
}

[Table(Name = "guid_grown")]
public sealed class GuidGrown
{
    [Column(Primary = true)] public long Id { get; set; }
    public string Name { get; set; } = "";
    public Guid Ref { get; set; }
}

/// <summary>
/// A NOT NULL Guid column added to a table with rows: SQLite stores a Guid as a 16-byte BLOB, so the implicit default has to
/// be one (an empty text cannot be read back as a Guid).
/// </summary>
[Collection("sqlite")]
public sealed class GuidColumnAddedTests(SqliteFixture fixture)
{
    private Database Db => fixture.Db;

    [Fact]
    public async Task Existing_rows_read_the_empty_guid_after_a_guid_column_is_added()
    {
        (await Db.Admin.DropTableAsync("guid_grown")).ThrowIfFailure();
        try
        {
            var force = new SchemaSyncOptions { Level = SchemaSyncLevel.Safe, Force = true };
            (await Db.Schema.SyncAsync<GuidGrownBefore>(force)).ValueOrThrow();
            (await Db.Repository<GuidGrownBefore>().InsertAsync(new GuidGrownBefore { Id = 1, Name = "old" })).ValueOrThrow();

            (await Db.Schema.SyncAsync<GuidGrown>(force)).ValueOrThrow();
            var old = (await Db.Query<GuidGrown>().Where(g => g.Id == 1).FirstOrDefaultAsync()).ValueOrThrow()!;
            Assert.Equal(Guid.Empty, old.Ref);

            var id = Guid.NewGuid();
            (await Db.Repository<GuidGrown>().InsertAsync(new GuidGrown { Id = 2, Name = "new", Ref = id })).ValueOrThrow();
            Assert.Equal(id, (await Db.Query<GuidGrown>().Where(g => g.Ref == id).FirstOrDefaultAsync()).ValueOrThrow()!.Ref);
            Assert.Equal(1L, (await Db.Query<GuidGrown>().Where(g => g.Ref == Guid.Empty).CountAsync()).ValueOrThrow());
            Assert.True((await Db.Schema.PlanAsync<GuidGrown>()).ValueOrThrow().IsEmpty);
        }
        finally
        {
            (await Db.Admin.DropTableAsync("guid_grown")).ThrowIfFailure();
        }
    }
}
