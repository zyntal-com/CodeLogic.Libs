using CL.Data.Caching;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Sqlite;
using CL.Data.Writes;
using CodeLogic.Core.Results;
using Tutorial;

// The CL.Data learning path (docs/libs/data/learn-*.md) includes its code from this project by region.
// CI runs it against SQLite: every lesson checks its own results, so the documented code keeps working.
var file = Path.Combine(Path.GetTempPath(), $"cl-tutorial-{Guid.NewGuid():N}.db");
try
{
    #region open
    var options = new DatabaseOptions
    {
        UserAccessor = new FixedUser("alice"),          // fills [CreatedBy] / [UpdatedBy]
        Cache = new DataCache(),                        // enables WithCache(...) on queries
    };
    await using var db = Database.Create("shop", SqliteDataProvider.Instance,
        new DataConnectionConfig { Provider = "sqlite", Database = file, Pooling = false }, options).ValueOrThrow();
    #endregion

    await EntitiesLesson.RunAsync(db);
    await Seed.RunAsync(db);
    await QueriesLesson.RunAsync(db);
    await WritesLesson.RunAsync(db);
    await TransactionsLesson.RunAsync(db);
    await JoinsLesson.RunAsync(db);
    await PagingLesson.RunAsync(db);
    await BehaviourLesson.RunAsync(db);
    await RawSqlLesson.RunAsync(db);
    Console.WriteLine("All lessons passed.");
}
finally { File.Delete(file); }

#region user
/// <summary>Reports a fixed user name for the audit columns (a web app would read the signed-in user).</summary>
sealed class FixedUser(string name) : IDataUserAccessor
{
    public string? CurrentUser => name;
}
#endregion

namespace Tutorial
{
    /// <summary>Fails the run when a lesson's result differs from what the docs say.</summary>
    static class Check
    {
        public static void That(bool condition, string what)
        {
            if (!condition) throw new InvalidOperationException($"Tutorial check failed: {what}");
        }
    }
}
