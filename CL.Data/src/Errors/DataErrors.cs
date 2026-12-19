using CodeLogic.Core.Results;

namespace CL.Data.Errors;

/// <summary>
/// Creates CL.Data errors with stable, provider-neutral <c>data.*</c> codes. Every code is always
/// paired with the same <see cref="Error"/> kind, so callers can match on either the kind
/// (<c>ConflictError</c>, <c>TimeoutError</c>, ...) or the code.
/// </summary>
/// <remarks>
/// Messages are safe to show to callers: they never contain parameter values or connection
/// secrets. Provider diagnostics (server error numbers, SQLSTATE) go into <see cref="Error.Details"/>.
/// </remarks>
public static class DataErrors
{
    // ── NotFound ────────────────────────────────────────────────────────────

    /// <summary>A row looked up by key does not exist. Kind: NotFound.</summary>
    public const string NotFoundCode = "data.not_found";
    /// <summary>No connection with the requested name is configured. Kind: NotFound.</summary>
    public const string ConnectionUnknownCode = "data.connection_unknown";

    // ── Conflict ────────────────────────────────────────────────────────────

    /// <summary>The selected cache digest is unavailable on this platform.</summary>
    public const string CacheHashUnsupportedCode = "data.cache_hash_unsupported";
    internal static Error CacheHashUnsupported(CL.Data.Caching.CacheHashAlgorithm algorithm) =>
        Error.Validation(CacheHashUnsupportedCode, $"Cache hash algorithm {algorithm} is unavailable on this platform.");

    /// <summary>A unique or primary key constraint rejected the write. Kind: Conflict.</summary>
    public const string DuplicateKeyCode = "data.duplicate_key";
    /// <summary>A foreign key constraint rejected the write. Kind: Conflict.</summary>
    public const string ForeignKeyViolationCode = "data.foreign_key_violation";
    /// <summary>Another constraint (check, not-null) rejected the write. Kind: Conflict.</summary>
    public const string ConstraintViolationCode = "data.constraint_violation";
    /// <summary>A generic write conflict. Kind: Conflict.</summary>
    public const string ConflictCode = "data.conflict";
    /// <summary>
    /// Commit acknowledgement was lost or synchronous replication was not confirmed. The write may or
    /// may not survive a failover. Reconcile it, for example with an application operation id, before retrying; never
    /// retry it blindly. Kind: Conflict.
    /// </summary>
    public const string CommitUnconfirmedCode = "data.commit_unconfirmed";
    /// <summary>Recovery failed. Discard the scope and roll back the entire transaction.</summary>
    public const string RollbackFailedCode = "data.rollback_failed";

    internal static Error RollbackFailed(Error original, Error rollback)
    {
        static Error Append(Error error, Error cause) =>
            error with { InnerError = error.InnerError is null ? cause : Append(error.InnerError, cause) };

        return Error.Internal(RollbackFailedCode, "Rollback failed. Discard the scope and roll back the entire transaction.",
            $"Original failure {original.Code}, rollback failure {rollback.Code}.", Append(original, rollback));
    }

    /// <summary>
    /// An earlier statement failed and the database no longer accepts work in the transaction: roll it back, or roll back to
    /// a savepoint where the database keeps the transaction open. The failed statement's error is the inner error. Kind: Conflict.
    /// </summary>
    public const string TransactionAbortedCode = "data.transaction_aborted";

    internal static Error TransactionAborted(Error cause) =>
        Error.Conflict(TransactionAbortedCode, "An earlier statement failed and the database ended the transaction. Roll it back.",
            $"Failed statement: {cause.Code}.") with { InnerError = cause };

    /// <summary>An optimistic-concurrency check failed (the row changed or was deleted). Kind: Conflict.</summary>
    public const string ConcurrencyCode = "data.concurrency";
    /// <summary>The server chose this transaction as a deadlock victim. Kind: Conflict.</summary>
    public const string DeadlockCode = "data.deadlock";

    // ── Timeout ─────────────────────────────────────────────────────────────

    /// <summary>The command or connection timed out. Kind: Timeout.</summary>
    public const string TimeoutCode = "data.timeout";
    /// <summary>Waiting for a row or table lock timed out. Kind: Timeout.</summary>
    public const string LockTimeoutCode = "data.lock_timeout";

    // ── Unavailable ─────────────────────────────────────────────────────────

    /// <summary>The database could not be reached. Kind: Unavailable.</summary>
    public const string UnavailableCode = "data.unavailable";
    /// <summary>The operation was cancelled by the caller. Kind: Unavailable.</summary>
    public const string CancelledCode = "data.cancelled";
    /// <summary>A lock requested with NoWait or an advisory lock could not be acquired. Kind: Unavailable.</summary>
    public const string LockNotAcquiredCode = "data.lock_not_acquired";
    /// <summary>The circuit breaker for the node is open. Kind: Unavailable.</summary>
    public const string CircuitOpenCode = "data.circuit_open";
    /// <summary>No healthy node can serve the request (all replicas and the primary are down or lagging). Kind: Unavailable.</summary>
    public const string NoHealthyNodeCode = "data.no_healthy_node";

    // ── Unauthorized ────────────────────────────────────────────────────────

    /// <summary>The server rejected the credentials or the user lacks permission. Kind: Unauthorized.</summary>
    public const string AccessDeniedCode = "data.access_denied";

    // ── Validation ──────────────────────────────────────────────────────────

    /// <summary>Invalid input or configuration. Kind: Validation.</summary>
    public const string ValidationCode = "data.validation";
    /// <summary>A value does not fit its column: text or binary data longer than the column, or a number or date outside its range. Kind: Validation.</summary>
    public const string ValueOutOfRangeCode = "data.value_out_of_range";
    /// <summary>A LINQ expression cannot be translated to SQL. Kind: Validation.</summary>
    public const string TranslationFailedCode = "data.translation_failed";
    /// <summary>The provider does not support the requested feature. Kind: Validation.</summary>
    public const string UnsupportedCode = "data.unsupported";
    /// <summary>The operation needs a primary key and the entity has none. Kind: Validation.</summary>
    public const string NoPrimaryKeyCode = "data.no_primary_key";
    /// <summary>A single statement would exceed the provider's parameter limit. Kind: Validation.</summary>
    public const string ParameterLimitCode = "data.parameter_limit";
    /// <summary>The database schema differs from the entity model and the sync mode does not allow fixing it. Kind: Validation.</summary>
    public const string SchemaDriftCode = "data.schema_drift";
    /// <summary>A paging cursor is malformed or belongs to a different query. Kind: Validation.</summary>
    public const string InvalidCursorCode = "data.invalid_cursor";
    /// <summary>A connection names a provider that is not registered (its package or library is not loaded). Kind: Validation.</summary>
    public const string ProviderMissingCode = "data.provider_missing";
    /// <summary>A provider was built for a different CL.Data provider contract version. Kind: Validation.</summary>
    public const string ProviderIncompatibleCode = "data.provider_incompatible";
    /// <summary>A type is used as an entity but has no mapping (no generated accessor, and reflection mapping is off). Kind: Validation.</summary>
    public const string EntityNotMappedCode = "data.entity_not_mapped";
    /// <summary>A tenant-scoped entity was used without a current tenant. Kind: Validation.</summary>
    public const string TenantMissingCode = "data.tenant_missing";

    // ── Internal ────────────────────────────────────────────────────────────

    /// <summary>A database or driver failure with no narrower mapping. Kind: Internal.</summary>
    public const string ProviderErrorCode = "data.provider_error";
    /// <summary>Schema synchronization failed. Kind: Internal.</summary>
    public const string SchemaSyncFailedCode = "data.schema_sync_failed";
    /// <summary>A migration failed. Kind: Internal.</summary>
    public const string MigrationFailedCode = "data.migration_failed";
    /// <summary>A bulk copy failed. Kind: Internal.</summary>
    public const string BulkFailedCode = "data.bulk_failed";

    // ── Factories ───────────────────────────────────────────────────────────

    /// <summary>
    /// The server does not return columns from a write to this table (SQL Server: OUTPUT on a table with triggers). Entity
    /// writes handle it themselves; raw SQL sees it.
    /// </summary>
    public const string ReturningRefusedCode = "data.returning_refused";

    /// <summary>Creates a <see cref="ReturningRefusedCode"/> error.</summary>
    public static Error ReturningRefused(string message, string? details = null) => Error.Validation(ReturningRefusedCode, message, details);

    /// <summary>Creates a <see cref="CommitUnconfirmedCode"/> error.</summary>
    public static Error CommitUnconfirmed(string? details = null) =>
        Error.Conflict(CommitUnconfirmedCode, "The commit outcome or synchronous replication could not be confirmed. Reconcile before retrying.", details);

    /// <summary>Creates a <see cref="NotFoundCode"/> error.</summary>
    public static Error NotFound(string message, string? details = null) => Error.NotFound(NotFoundCode, message, details);
    /// <summary>Creates a <see cref="ConnectionUnknownCode"/> error for <paramref name="connectionId"/>.</summary>
    public static Error ConnectionUnknown(string connectionId) =>
        Error.NotFound(ConnectionUnknownCode, $"No database connection named '{connectionId}' is configured.");

    /// <summary>Creates a <see cref="DuplicateKeyCode"/> error.</summary>
    /// <param name="message">Safe caller-facing explanation.</param>
    /// <param name="details">Constraint or index name and provider diagnostics, when known.</param>
    public static Error DuplicateKey(string message, string? details = null) => Error.Conflict(DuplicateKeyCode, message, details);
    /// <summary>Creates a <see cref="ForeignKeyViolationCode"/> error.</summary>
    public static Error ForeignKeyViolation(string message, string? details = null) => Error.Conflict(ForeignKeyViolationCode, message, details);
    /// <summary>Creates a <see cref="ConstraintViolationCode"/> error.</summary>
    public static Error ConstraintViolation(string message, string? details = null) => Error.Conflict(ConstraintViolationCode, message, details);
    /// <summary>Creates a <see cref="ConflictCode"/> error.</summary>
    public static Error Conflict(string message, string? details = null) => Error.Conflict(ConflictCode, message, details);
    /// <summary>Creates a <see cref="ConcurrencyCode"/> error for a row of <paramref name="table"/>.</summary>
    public static Error Concurrency(string table, string? details = null) =>
        Error.Conflict(ConcurrencyCode, $"The row in '{table}' was changed or deleted by someone else.", details);
    /// <summary>Creates a <see cref="DeadlockCode"/> error.</summary>
    public static Error Deadlock(string? details = null) =>
        Error.Conflict(DeadlockCode, "The transaction was chosen as a deadlock victim; retry it.", details);

    /// <summary>Creates a <see cref="TimeoutCode"/> error.</summary>
    public static Error Timeout(string message, string? details = null) => Error.Timeout(TimeoutCode, message, details);
    /// <summary>Creates a <see cref="LockTimeoutCode"/> error.</summary>
    public static Error LockTimeout(string? details = null) =>
        Error.Timeout(LockTimeoutCode, "Timed out waiting for a lock.", details);

    /// <summary>
    /// Every connection of the pool was in use and none came free within the connect timeout. The database itself may
    /// be fine: raise <c>MaxPoolSize</c>, or look for work that holds connections (long transactions, streams left open).
    /// </summary>
    public const string PoolExhaustedCode = "data.pool_exhausted";

    /// <summary>Creates a <see cref="PoolExhaustedCode"/> error.</summary>
    public static Error PoolExhausted(string? details = null) => Error.Unavailable(PoolExhaustedCode,
        "No connection came free in the pool within the connect timeout. Raise MaxPoolSize or release connections sooner (long transactions, open streams).", details);

    /// <summary>True when <paramref name="exception"/> is a driver's "the pool has no free connection" failure.</summary>
    internal static bool IsPoolExhausted(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
            if (e.Message is { } message &&
                (message.Contains("obtaining a connection from the pool", StringComparison.OrdinalIgnoreCase) ||   // SqlClient
                 message.Contains("connection pool has been exhausted", StringComparison.OrdinalIgnoreCase) ||    // Npgsql
                 message.Contains("All pooled connections are in use", StringComparison.OrdinalIgnoreCase)))      // MySqlConnector
                return true;
        return false;
    }

    /// <summary>Creates an <see cref="UnavailableCode"/> error.</summary>
    public static Error Unavailable(string message, string? details = null) => Error.Unavailable(UnavailableCode, message, details);
    /// <summary>Creates a <see cref="CancelledCode"/> error.</summary>
    public static Error Cancelled(string? details = null) =>
        Error.Unavailable(CancelledCode, "The database operation was cancelled.", details);
    /// <summary>Creates a <see cref="LockNotAcquiredCode"/> error.</summary>
    public static Error LockNotAcquired(string message, string? details = null) => Error.Unavailable(LockNotAcquiredCode, message, details);
    /// <summary>Creates a <see cref="CircuitOpenCode"/> error for <paramref name="node"/>.</summary>
    public static Error CircuitOpen(string node, string? details = null) =>
        Error.Unavailable(CircuitOpenCode, $"Database node '{node}' is temporarily disabled after repeated failures.", details);
    /// <summary>Creates a <see cref="NoHealthyNodeCode"/> error for <paramref name="connectionId"/>.</summary>
    public static Error NoHealthyNode(string connectionId, string? details = null) =>
        Error.Unavailable(NoHealthyNodeCode, $"No healthy database node is available for connection '{connectionId}'.", details);

    /// <summary>Creates an <see cref="AccessDeniedCode"/> error.</summary>
    public static Error AccessDenied(string message, string? details = null) => Error.Unauthorized(AccessDeniedCode, message, details);

    /// <summary>Creates a <see cref="ValidationCode"/> error.</summary>
    public static Error Validation(string message, string? details = null) => Error.Validation(ValidationCode, message, details);
    /// <summary>The database refused a value that does not fit its column.</summary>
    public static Error ValueOutOfRange(string? details = null) =>
        Error.Validation(ValueOutOfRangeCode, "A value does not fit its column (too long, or outside the column's range).", details);

    /// <summary>Creates a <see cref="TranslationFailedCode"/> error.</summary>
    /// <param name="message">What could not be translated, e.g. the method name.</param>
    /// <param name="details">The expression text, when helpful.</param>
    public static Error TranslationFailed(string message, string? details = null) => Error.Validation(TranslationFailedCode, message, details);
    /// <summary>Creates an <see cref="UnsupportedCode"/> error.</summary>
    public static Error Unsupported(string message, string? details = null) => Error.Validation(UnsupportedCode, message, details);
    /// <summary>Creates a <see cref="NoPrimaryKeyCode"/> error for <paramref name="entity"/>.</summary>
    public static Error NoPrimaryKey(string entity) =>
        Error.Validation(NoPrimaryKeyCode, $"Entity '{entity}' has no primary key, which this operation needs.");
    /// <summary>Creates a <see cref="ParameterLimitCode"/> error.</summary>
    public static Error ParameterLimit(int parameters, int limit) =>
        Error.Validation(ParameterLimitCode, $"The statement needs {parameters} parameters; the provider allows {limit}.");
    /// <summary>Creates a <see cref="SchemaDriftCode"/> error.</summary>
    public static Error SchemaDrift(string table, string? details = null) =>
        Error.Validation(SchemaDriftCode, $"Table '{table}' differs from its entity model and the sync mode does not allow the change.", details);
    /// <summary>Creates an <see cref="InvalidCursorCode"/> error.</summary>
    public static Error InvalidCursor(string message) => Error.Validation(InvalidCursorCode, message);
    /// <summary>Creates a <see cref="ProviderMissingCode"/> error for <paramref name="provider"/>.</summary>
    public static Error ProviderMissing(string provider) =>
        Error.Validation(ProviderMissingCode,
            $"No database provider named '{provider}' is registered. Install and load its package (for example CodeLogic.Data.MySql).");
    /// <summary>Creates a <see cref="ProviderIncompatibleCode"/> error.</summary>
    public static Error ProviderIncompatible(string provider, int providerVersion, int expectedVersion) =>
        Error.Validation(ProviderIncompatibleCode,
            $"Provider '{provider}' implements contract version {providerVersion}; this CL.Data needs {expectedVersion}. Update the provider package.");
    /// <summary>Creates an <see cref="EntityNotMappedCode"/> error for <paramref name="entity"/>.</summary>
    public static Error EntityNotMapped(string entity) =>
        Error.Validation(EntityNotMappedCode,
            $"Type '{entity}' has no generated mapping. Mark it partial with [Table] or [DataRow], or allow reflection mapping.");
    /// <summary>Creates a <see cref="TenantMissingCode"/> error for <paramref name="entity"/>.</summary>
    public static Error TenantMissing(string entity) =>
        Error.Validation(TenantMissingCode, $"Entity '{entity}' is tenant-scoped but no tenant is set.");

    /// <summary>Creates a <see cref="ProviderErrorCode"/> error.</summary>
    public static Error ProviderError(string message, string? details = null) => Error.Internal(ProviderErrorCode, message, details);
    /// <summary>Creates a <see cref="SchemaSyncFailedCode"/> error.</summary>
    public static Error SchemaSyncFailed(string table, string? details = null, Error? inner = null) =>
        Error.Internal(SchemaSyncFailedCode, $"Schema synchronization failed for '{table}'.", details, inner);
    /// <summary>Creates a <see cref="MigrationFailedCode"/> error.</summary>
    public static Error MigrationFailed(string migration, string? details = null, Error? inner = null) =>
        Error.Internal(MigrationFailedCode, $"Migration '{migration}' failed.", details, inner);
    /// <summary>Creates a <see cref="BulkFailedCode"/> error.</summary>
    public static Error BulkFailed(string table, string? details = null, Error? inner = null) =>
        Error.Internal(BulkFailedCode, $"Bulk copy into '{table}' failed.", details, inner);

    /// <summary>Structured diagnostic context without returning the exception's free-form message.</summary>
    public static string DriverExceptionContext(Exception exception)
    {
        List<string> types = [];
        for (Exception? current = exception; current is not null; current = current.InnerException)
            types.Add(current.GetType().Name);
        return string.Join(" -> ", types);
    }

    // ── Constraint details ──────────────────────────────────────────────────

    private const string ConstraintOpen = " [constraint: ";

    /// <summary>
    /// Appends what the database said about the violated constraint to <paramref name="details"/>, in the form
    /// <see cref="ConstraintOf"/> reads back. Names of schema objects only: never row values.
    /// </summary>
    /// <param name="details">The error details so far.</param>
    /// <param name="constraint">The constraint or index name.</param>
    /// <param name="table">The table.</param>
    /// <param name="columns">The columns, when the database names them.</param>
    public static string WithConstraint(string details, string? constraint, string? table = null, IEnumerable<string>? columns = null)
    {
        static string Clean(string? value) => value is null ? "" : value.Replace(';', '_').Replace(']', '_').Replace(',', '_').Trim();
        var list = string.Join(",", (columns ?? []).Select(Clean).Where(c => c.Length > 0));
        if (string.IsNullOrWhiteSpace(constraint) && string.IsNullOrWhiteSpace(table) && list.Length == 0) return details;
        return $"{details}{ConstraintOpen}{Clean(constraint)}; table: {Clean(table)}; columns: {list}]";
    }

    /// <summary>
    /// The constraint a <c>data.duplicate_key</c>, <c>data.foreign_key_violation</c> or <c>data.constraint_violation</c>
    /// error (or one nested in <paramref name="error"/>) is about, as far as the database named it; null otherwise. Use it
    /// to turn a duplicate into "this e-mail is taken" without parsing driver messages. What is known differs: PostgreSQL
    /// gives constraint, table and sometimes column; MySQL and SQL Server the constraint or index name (and the column of a
    /// NOT NULL violation); SQLite the columns of a unique or NOT NULL violation and the name of a CHECK, but nothing for
    /// a foreign key.
    /// </summary>
    public static ConstraintInfo? ConstraintOf(Error? error)
    {
        for (var current = error; current is not null; current = current.InnerError)
        {
            if (current.Details is not { } details) continue;
            var start = details.LastIndexOf(ConstraintOpen, StringComparison.Ordinal);
            if (start < 0) continue;
            var end = details.IndexOf(']', start);
            if (end < 0) continue;
            var parts = details[(start + ConstraintOpen.Length)..end].Split(';');
            if (parts.Length != 3) continue;
            static string? Value(string part, string label) =>
                part.Trim() is var p && p.StartsWith(label, StringComparison.Ordinal) && p[label.Length..].Trim() is { Length: > 0 } v ? v : null;
            var name = parts[0].Trim() is { Length: > 0 } n ? n : null;
            var columns = Value(parts[2], "columns:")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
            return new ConstraintInfo(name, Value(parts[1], "table:"), columns);
        }
        return null;
    }

    /// <summary>Attaches raw driver text only when the connection explicitly opts into sensitive diagnostics.</summary>
    public static Error WithDriverDetails(Error error, Exception exception, bool includeSensitiveDetails)
    {
        if (!includeSensitiveDetails) return error;
        List<string> messages = [];
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (!messages.Contains(current.Message, StringComparer.Ordinal)) messages.Add(current.Message);
        var raw = string.Join(" | ", messages);
        return error with { Details = string.IsNullOrEmpty(error.Details) ? raw : error.Details + " Driver message: " + raw };
    }

    /// <summary>Classifies an unrecognized driver exception without exposing its free-form text.</summary>
    public static Error FromDriverException(Exception exception) => exception switch
    {
        OperationCanceledException => Cancelled(),
        TimeoutException => Timeout("The database operation timed out.", DriverExceptionContext(exception)),
        OverflowException => ValueOutOfRange(DriverExceptionContext(exception)),
        _ => ProviderError("The database operation failed.", DriverExceptionContext(exception)),
    };

    /// <summary>Explains connection-string parsing failures, naming only driver-recognized options rather than their values.</summary>
    public static Error InvalidConnectionString(string provider, string? connectionString, Exception exception,
        Func<System.Data.Common.DbConnectionStringBuilder> createBuilder, bool includeSensitiveDetails)
    {
        var explanation = "Check the syntax, supported option names and option value types.";
        try
        {
            var generic = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connectionString ?? "" };
            var builder = createBuilder();
            foreach (string key in generic.Keys)
            {
                if (!builder.ContainsKey(key))
                {
                    explanation = "The connection string contains an unsupported option name. Check the provider's connection-string options.";
                    break;
                }
                try { builder[key] = generic[key]; }
                catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or InvalidCastException)
                {
                    explanation = $"The value for the recognized connection-string option '{key}' is invalid; check its expected type or range.";
                    break;
                }
            }
        }
        catch (ArgumentException) { explanation = "The connection string has invalid key/value syntax or quoting."; }
        var error = Validation($"The {provider} connection string is not valid.", explanation);
        return WithDriverDetails(error, exception, includeSensitiveDetails);
    }

    /// <summary>
    /// Maps an exception that no provider classifier recognised: cancellation becomes
    /// <see cref="CancelledCode"/>, a <see cref="TimeoutException"/> becomes <see cref="TimeoutCode"/>,
    /// anything else <see cref="ProviderErrorCode"/>. The exception message goes into the details,
    /// never the message.
    /// </summary>
    public static Error FromException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            OperationCanceledException => Cancelled(),
            TimeoutException => Timeout("The database operation timed out.", exception.Message),
            _ => ProviderError("The database operation failed.", $"{exception.GetType().Name}: {exception.Message}"),
        };
    }
}

/// <summary>What the database named about a violated constraint (see <see cref="DataErrors.ConstraintOf"/>).</summary>
/// <param name="Name">The constraint or index name; null when the database did not name one.</param>
/// <param name="Table">The table; null when unknown.</param>
/// <param name="Columns">The columns; empty when unknown.</param>
public sealed record ConstraintInfo(string? Name, string? Table, IReadOnlyList<string> Columns);
