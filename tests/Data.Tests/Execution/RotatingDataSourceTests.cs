using System.Data.Common;
using CL.Data.Execution;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Data.Tests.Execution;

public sealed class RotatingDataSourceTests
{
    /// <summary>A pool that refuses its connections until it is told otherwise, and always once it is disposed.</summary>
    private sealed class Pool(string password, Func<bool> accepts, Task? wait = null) : DbDataSource
    {
        private bool _disposed;
        public string Password => password;
        public override string ConnectionString => "Data Source=:memory:";
        protected override DbConnection CreateDbConnection() => new SqliteConnection(ConnectionString);

        protected override async ValueTask<DbConnection> OpenDbConnectionAsync(CancellationToken cancellationToken = default)
        {
            if (wait is not null) await wait;
            ObjectDisposedException.ThrowIf(_disposed, this);
            return accepts() ? CreateDbConnection() : throw new InvalidOperationException("refused " + password);
        }

        protected override ValueTask DisposeAsyncCore()
        {
            _disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task Every_caller_refused_during_a_rotation_goes_on_with_the_new_password()
    {
        var refused = new TaskCompletionSource();
        var secret = "old";
        await using var source = new RotatingDataSource("Data Source=:memory:",
            password => new Pool(password, () => password == "new", password == "old" ? refused.Task : null),
            _ => ValueTask.FromResult(secret), TimeSpan.FromMinutes(5), TimeProvider.System);

        // All of them are opening with the old password when it stops working.
        var opens = Enumerable.Range(0, 8).Select(_ => source.OpenConnectionAsync().AsTask()).ToArray();
        secret = "new";
        refused.SetResult();
        foreach (var connection in await Task.WhenAll(opens)) await connection.DisposeAsync();
    }

    [Fact]
    public async Task A_refusal_with_an_unchanged_password_is_reported()
    {
        await using var source = new RotatingDataSource("Data Source=:memory:", password => new Pool(password, () => false),
            _ => ValueTask.FromResult("same"), TimeSpan.FromMinutes(5), TimeProvider.System);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(async () => await source.OpenConnectionAsync());
        Assert.Equal("refused same", refused.Message);
    }
}
