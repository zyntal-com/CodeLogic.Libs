using CL.Data.Execution;
using CL.Data.Sqlite;
using CodeLogic.Core.Results;

namespace Data.Tests.Execution;

public sealed class ExplainCaptureTests
{
    [Fact]
    public async Task Each_node_has_one_reusable_capture_slot()
    {
        await using var db = Database.Create("capture", SqliteDataProvider.Instance, new() { Provider = "sqlite", Database = ":memory:" }).ValueOrThrow();
        Assert.True(db.Primary.TryStartExplain());
        Assert.False(db.Primary.TryStartExplain());
        db.Primary.EndExplain();
        Assert.True(db.Primary.TryStartExplain());
        db.Primary.EndExplain();
    }
}
