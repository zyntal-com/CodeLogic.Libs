using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Routing;
using CL.Data.Sqlite;

namespace Data.Tests.Execution;

public sealed class CommandExecutorTests
{
    private static readonly CommandExecutor Executor = new(SqliteDataProvider.Instance, 30);

    [Fact]
    public void Unconfirmed_commit_has_its_own_code_and_is_never_transient()
    {
        var exception = new DataNode.UnconfirmedCommitException();

        var error = Executor.Map(exception, CancellationToken.None);

        // Not data.unavailable: a caller retrying "server down, nothing ran" would apply the write twice.
        Assert.Equal(DataErrors.CommitUnconfirmedCode, error.Code);
        Assert.IsType<CodeLogic.Core.Results.ConflictError>(error);
        Assert.False(Executor.IsTransient(exception));
        Assert.False(CommandExecutor.IsStatementError(error));   // the session is reset, not reused as-is
    }

    [Fact]
    public void Unverified_writer_reports_the_driver_error_when_no_candidate_connected()
    {
        var expected = Executor.Map(new TimeoutException("connect timed out"), CancellationToken.None).Code;

        var error = Executor.Map(new UnverifiedWriterException([new TimeoutException("a"), new TimeoutException("b")]), CancellationToken.None);

        Assert.Equal(expected, error.Code);   // the real cause, not a generic "no writer authority"
    }

    [Fact]
    public void Unverified_writer_lists_each_candidate_when_one_was_rejected()
    {
        var error = Executor.Map(new UnverifiedWriterException([new UnverifiedWriterException(), new TimeoutException("b")]), CancellationToken.None);

        Assert.Equal(DataErrors.UnavailableCode, error.Code);
        Assert.Contains("candidate 1: not a synchronous writer", error.Details);
        Assert.Contains("candidate 2: ", error.Details);
    }
}
