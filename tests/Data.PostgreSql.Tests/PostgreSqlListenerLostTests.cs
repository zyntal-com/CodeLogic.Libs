using System.Collections.Concurrent;
using CL.Data.PostgreSql;
using CL.Data.Sql;
using CodeLogic.Core.Results;

namespace Data.PostgreSql.Tests;

/// <summary>A listener whose connection is lost tells the application, so it can listen again.</summary>
[Collection("postgresql")]
public sealed class PostgreSqlListenerLostTests(PostgreSqlFixture fixture)
{
    private async Task<int> ListenerBackend(string channel)
    {
        for (var i = 0; i < 50; i++)
        {
            var pid = (await fixture.Db.SqlScalarAsync<int?>(
                $"SELECT pid FROM pg_stat_activity WHERE query = {"LISTEN \"" + channel + "\""} AND pid <> pg_backend_pid() LIMIT 1")).ValueOrThrow();
            if (pid is { } found) return found;
            await Task.Delay(100);
        }
        throw new InvalidOperationException("The listener's backend was not found.");
    }

    [SkippableFact]
    public async Task A_terminated_backend_ends_the_listener_and_reports_it()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var db = fixture.Db;
        var channel = "cl_lost_" + Guid.NewGuid().ToString("N")[..8];
        ConcurrentQueue<string> received = new();
        TaskCompletionSource<Exception> lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        IAsyncDisposable? listener = null;
        listener = (await db.Postgres.ListenAsync(channel, n => { received.Enqueue(n.Payload); return ValueTask.CompletedTask; },
            onConnectionLost: async ex =>
            {
                Interlocked.Increment(ref calls);
                await listener!.DisposeAsync();                              // disposing from the callback must not deadlock
                lost.TrySetResult(ex);
            })).ValueOrThrow();

        (await db.Postgres.NotifyAsync(channel, "before")).ThrowIfFailure();
        for (var i = 0; i < 100 && received.IsEmpty; i++) await Task.Delay(50);
        Assert.Equal(["before"], received);

        var backend = await ListenerBackend(channel);
        Assert.True((await db.SqlScalarAsync<bool>(SqlText.Raw($"SELECT pg_terminate_backend({backend})"))).ValueOrThrow());

        var exception = await lost.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.NotNull(exception);
        (await db.Postgres.NotifyAsync(channel, "after")).ThrowIfFailure();
        await Task.Delay(200);
        Assert.Equal(["before"], received);                                  // the listener ended
        Assert.Equal(1, Volatile.Read(ref calls));

        // Listening again works, and the pool is usable.
        await using var again = (await db.Postgres.ListenAsync(channel, n => { received.Enqueue(n.Payload); return ValueTask.CompletedTask; })).ValueOrThrow();
        (await db.Postgres.NotifyAsync(channel, "again")).ThrowIfFailure();
        for (var i = 0; i < 100 && received.Count < 2; i++) await Task.Delay(50);
        Assert.Equal(["before", "again"], received);
    }

    [SkippableFact]
    public async Task Disposing_a_listener_does_not_report_a_lost_connection()
    {
        Skip.If(fixture.SkipReason is not null, fixture.SkipReason);
        var calls = 0;
        var listener = (await fixture.Db.Postgres.ListenAsync("cl_lost_quiet", _ => ValueTask.CompletedTask,
            onConnectionLost: _ => { Interlocked.Increment(ref calls); return ValueTask.CompletedTask; })).ValueOrThrow();
        await listener.DisposeAsync();
        await Task.Delay(200);
        Assert.Equal(0, Volatile.Read(ref calls));
    }
}
