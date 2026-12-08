using System.Reflection;
using System.Reflection.Emit;
using CL.Data.MySql;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.MySql.Tests;

public sealed class MySqlSqlCatalogTests
{
    [CompileSQL] private const string Marked = "SELECT {1}, {0}, {1}, '{{braces}}'";
    private const string Unmarked = "SELECT 'unmarked'";

    [Fact]
    public void Scan_and_compile_share_templates_and_bind_each_call_independently()
    {
        var catalog = new MySqlSqlCatalog();
        catalog.Scan(typeof(MySqlSqlCatalogTests).Assembly);
        Assert.True(catalog.TryGet(Marked, out var discovered));
        Assert.False(catalog.TryGet(Unmarked, out _));
        Assert.Same(discovered, Marked.Compile(catalog));
        var dialect = MySqlDataProvider.Instance.Dialect;
        var first = discovered.Bind(7, "a'b");
        var second = discovered.Bind(null, "second");
        Assert.Equal("SELECT @p1, @p0, @p1, '{braces}'", first.Render(dialect));
        Assert.Same(first.Render(dialect), second.Render(dialect));
        Assert.Equal(7, first.Parameters[0].BoxedValue);
        Assert.Null(second.Parameters[0].BoxedValue);
        Assert.Equal("a'b", first.Parameters[1].BoxedValue);
        second.AppendLiteral(", ");
        second.AppendFormatted(42);
        Assert.Equal("SELECT @p4, @p3, @p4, '{braces}', @p5", second.Render(dialect, 3));
        Assert.Equal(2, first.Parameters.Count);
        Assert.Throws<ArgumentException>(() => discovered.Bind(7));
        Assert.Throws<ArgumentException>(() => discovered.Bind(7, new SqlIdentifier("name")));
        Assert.Equal("SELECT '{}'", "SELECT '{{}}'".Compile(catalog).Bind().Render(dialect));
    }

    [Fact]
    public void Concurrent_growth_and_scanning_preserve_handles()
    {
        var catalog = new MySqlSqlCatalog();
        var keys = Enumerable.Range(0, 130).Select(i => $"SELECT {{0}} + {i}").ToArray();
        var handles = new SqlTextTemplate[keys.Length * 4];
        Parallel.For(0, handles.Length, i =>
        {
            if (i % 90 == 0) catalog.Scan(typeof(MySqlSqlCatalogTests).Assembly);
            handles[i] = catalog.GetOrCompile(keys[i % keys.Length]);
        });
        for (int i = 0; i < handles.Length; i++)
        {
            Assert.True(catalog.TryGet(keys[i % keys.Length], out var plan));
            Assert.Same(handles[i], plan);
        }
    }

    [Fact]
    public void Runtime_registration_is_bounded_and_scanned_declarations_still_register()
    {
        var catalog = new MySqlSqlCatalog();
        Parallel.For(0, MySqlSqlCatalog.MaxRuntimeFormats * 2, i => catalog.GetOrCompile($"SELECT {i}"));
        Assert.Equal(MySqlSqlCatalog.MaxRuntimeFormats, Enumerable.Range(0, MySqlSqlCatalog.MaxRuntimeFormats * 2)
            .Count(i => catalog.TryGet($"SELECT {i}", out _)));
        Assert.Equal("SELECT @p0", "SELECT {0}".Compile(catalog).Bind(42).Render(MySqlDataProvider.Instance.Dialect));
        catalog.Scan(typeof(MySqlSqlCatalogTests).Assembly);
        Assert.True(catalog.TryGet(Marked, out _));
    }

    [Fact]
    public void Failed_scan_does_not_publish_partial_results()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new("BrokenQueries"), AssemblyBuilderAccess.Run);
        var type = assembly.DefineDynamicModule("app").DefineType("Queries");
        foreach (var (name, value) in new[] { ("Good", Unmarked), ("Broken", "SELECT {") })
        {
            var field = type.DefineField(name, typeof(string), FieldAttributes.Static | FieldAttributes.Literal);
            field.SetConstant(value);
            field.SetCustomAttribute(new CustomAttributeBuilder(typeof(CompileSQLAttribute).GetConstructor(Type.EmptyTypes)!, []));
        }
        type.CreateType();
        var catalog = new MySqlSqlCatalog();
        var original = Marked.Compile(catalog);
        Assert.Throws<FormatException>(() => catalog.Scan(assembly));
        Assert.False(catalog.TryGet(Unmarked, out _));
        Assert.Same(original, Marked.Compile(catalog));
    }
}

[Collection("mysql")]
public sealed class MySqlSqlTemplateExecutionTests(MySqlFixture fixture)
{
    [SkippableFact]
    public async Task Reused_template_reads_fresh_values_and_runs_through_transaction_pipeline()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        var plan = "SELECT {0}".Compile();
        Assert.Equal("a'b", (await db.SqlScalarAsync<string>(plan.Bind("a'b"))).ValueOrThrow());
        Assert.Equal("second", (await db.SqlScalarAsync<string>(plan.Bind("second"))).ValueOrThrow());
        var batch = db.Batch();
        var left = batch.Sql<int>(plan.Bind(11));
        var right = batch.Sql<int>(plan.Bind(22));
        (await batch.ExecuteAsync()).ThrowIfFailure();
        Assert.Equal(11, Assert.Single(left.Value));
        Assert.Equal(22, Assert.Single(right.Value));
        await using var tx = (await db.BeginTransactionAsync()).ValueOrThrow();
        var write = "INSERT INTO conf_tags (ProductId, Tag, Weight) VALUES ({0}, {1}, {2})".Compile();
        var read = "SELECT Weight FROM conf_tags WHERE ProductId={0} AND Tag={1}".Compile();
        var tag = Guid.NewGuid().ToString("N");
        Assert.Equal(1, (await tx.Db.ExecuteSqlAsync(write.Bind(92L, tag, 17))).ValueOrThrow());
        Assert.Equal(17, (await tx.Db.SqlScalarAsync<int>(read.Bind(92L, tag))).ValueOrThrow());
        (await tx.RollbackAsync()).ThrowIfFailure();
        Assert.Empty((await db.SqlQueryAsync<int>(read.Bind(92L, tag))).ValueOrThrow());
    }
}
