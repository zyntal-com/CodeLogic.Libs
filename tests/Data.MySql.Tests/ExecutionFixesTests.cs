using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.MySql;
using CodeLogic.Core.Results;
using Data.Conformance;

namespace Data.MySql.Tests;

[Collection("mysql")]
public sealed class MySqlExecutionFixesTests(MySqlFixture f) : ExecutionFixesConformance(f)
{
    /// <summary>
    /// Galera and group-replication multi-primary servers run with <c>auto_increment_increment</c> above 1: a multi-row
    /// INSERT's identities are that far apart, and the entities must get the ids their rows really have.
    /// </summary>
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Insert_many_steps_identities_by_the_sessions_auto_increment_increment(bool prepare)
    {
        RequireProvider();
        var config = new DataConnectionConfig
        {
            Provider = "mysql", ConnectionString = Db.Config.ConnectionString, PrepareStatements = prepare,
            MySql = new MySqlOptions { AllowLoadLocalInfile = true },
        };
        await using var db = Database.Create("increment-" + Guid.NewGuid().ToString("N")[..8], MySqlDataProvider.Instance, config).ValueOrThrow();
        var rows = Enumerable.Range(1, 3).Select(i => new Product { Sku = $"INC-{i}", Name = "n", Price = 1m, Stock = i }).ToList();
        var single = new Product { Sku = "INC-9", Name = "n", Price = 1m, Stock = 9 };

        // The session setting must be in force on the connection the insert uses: a transaction pins one.
        await using (var tx = (await db.BeginTransactionAsync()).ValueOrThrow())
        {
            (await tx.Db.ExecuteSqlAsync($"SET SESSION auto_increment_increment = 3")).ValueOrThrow();
            try
            {
                Assert.Equal(3, (await tx.Repository<Product>().InsertManyAsync(rows)).ValueOrThrow());
                (await tx.Repository<Product>().InsertAsync(single)).ValueOrThrow();
            }
            finally
            {
                (await tx.Db.ExecuteSqlAsync($"SET SESSION auto_increment_increment = 1")).ValueOrThrow();
            }
            (await tx.CommitAsync()).ThrowIfFailure();
        }

        var stored = (await db.Query<Product>().OrderBy(p => p.Sku).ToListAsync()).ValueOrThrow();
        Assert.Equal(stored.Select(p => (p.Sku, p.Id)), rows.Append(single).Select(p => (p.Sku, p.Id)));
        Assert.Equal(3, rows[1].Id - rows[0].Id);
        Assert.Equal(3, rows[2].Id - rows[1].Id);
    }
}
