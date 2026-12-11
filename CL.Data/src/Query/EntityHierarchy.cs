using System.Linq.Expressions;
using CL.Data.Errors;
using CL.Data.Execution;
using CodeLogic.Core.Results;

namespace CL.Data.Query;

/// <summary>Explicit base-type reads over concrete tables or joined base/detail tables. Each concrete mapping
/// runs through the normal filtered query pipeline. Use a transaction view for a consistent multi-query read.</summary>
public sealed class EntityHierarchy<TBase> where TBase : class
{
    private readonly Dictionary<Type, Func<Database, List<TBase>, CancellationToken, ValueTask<Result>>> _readers = [];

    /// <summary>Selects insert, update or delete for a concrete mapped type.</summary>
    private enum Operation { Insert, Update, Delete }
    /// <summary>Persists a base-typed instance using the writer registered for its runtime type.</summary>
    private delegate ValueTask<Result<TBase>> Write(Database db, TBase entity, Operation operation, CancellationToken ct);
    private readonly Dictionary<Type, Write> _writers = [];

    /// <summary>Reads a concrete entity directly from its mapped table.</summary>
    public EntityHierarchy<TBase> Concrete<TDerived>() where TDerived : TBase
    {
        _readers.Add(typeof(TDerived), async (db, rows, ct) =>
        {
            var result = await db.Query<TDerived>().ToListAsync(ct).ConfigureAwait(false);
            if (result.IsFailure) return result.Error!;
            foreach (var row in result.Value!) rows.Add(row);
            return Result.Success();
        });
        _writers.Add(typeof(TDerived), async (db, row, op, ct) =>
        {
            var result = await Persist(db, (TDerived)row, op, ct).ConfigureAwait(false);
            if (result.IsFailure) return result.Error!;
            return (TBase)result.Value!;
        });
        return this;
    }

    /// <summary>Materializes a concrete type from a join on its base and detail keys.</summary>
    public EntityHierarchy<TBase> Joined<TParentRow, TDetailRow, TKey, TDerived>(Expression<Func<TParentRow, TKey>> parentKey,
        Expression<Func<TDetailRow, TKey>> detailKey, Expression<Func<TParentRow, TDetailRow, TDerived>> project) where TDerived : TBase
    {
        ArgumentNullException.ThrowIfNull(project);
        _readers.Add(typeof(TDerived), async (db, rows, ct) =>
        {
            var result = await db.Query<TParentRow>().Join(parentKey, detailKey).Select(project).ToListAsync(ct).ConfigureAwait(false);
            if (result.IsFailure) return result.Error!;
            foreach (var row in result.Value!) rows.Add(row);
            return Result.Success();
        });
        return this;
    }

    /// <summary>Registers a writable joined mapping. Supply detached base and detail row copies,
    /// including concurrency tokens. The projection returns the saved keys and database-generated values.</summary>
    public EntityHierarchy<TBase> Joined<TParentRow, TDetailRow, TKey, TDerived>(Expression<Func<TParentRow, TKey>> parentKey,
        Expression<Func<TDetailRow, TKey>> detailKey, Expression<Func<TParentRow, TDetailRow, TDerived>> project,
        Func<TDerived, TParentRow> parentRow, Func<TDerived, TDetailRow> detailRow, Action<TDetailRow, TKey> setDetailKey)
        where TDerived : TBase
    {
        ArgumentNullException.ThrowIfNull(parentRow);
        ArgumentNullException.ThrowIfNull(detailRow);
        ArgumentNullException.ThrowIfNull(setDetailKey);
        Joined(parentKey, detailKey, project);
        var key = parentKey.Compile(preferInterpretation: true);
        var materialize = project.Compile(preferInterpretation: true);
        _writers.Add(typeof(TDerived), (db, entity, op, ct) =>
            InWriteScopeAsync(db, async (target, token) =>
            {
                var parent = parentRow((TDerived)entity);
                var detail = detailRow((TDerived)entity);
                if (op == Operation.Delete)
                {
                    setDetailKey(detail, key(parent));
                    var deleted = await Persist(target, detail, op, token).ConfigureAwait(false);
                    if (deleted.IsFailure) return deleted.Error!;
                }
                var saved = await Persist(target, parent, op, token).ConfigureAwait(false);
                if (saved.IsFailure) return saved.Error!;
                if (op == Operation.Delete) return entity;
                setDetailKey(detail, key(saved.Value!));
                var child = await Persist(target, detail, op, token).ConfigureAwait(false);
                if (child.IsFailure) return child.Error!;
                return (TBase)materialize(saved.Value!, child.Value!);
            }, ct));
        return this;
    }

    private static async ValueTask<Result<TBase>> InWriteScopeAsync(Database db,
        Func<Database, CancellationToken, ValueTask<Result<TBase>>> work, CancellationToken ct)
    {
        if (db.Transaction is not { } tx)
            return await db.InTransactionAsync((owned, token) => work(owned.Db, token), ct: ct).ConfigureAwait(false);

        var name = "cl_" + Guid.NewGuid().ToString("N")[..29];
        var saved = await tx.SavepointAsync(name, ct).ConfigureAwait(false);
        if (saved.IsFailure) return saved.Error!;
        var complete = false;
        try
        {
            var result = await work(db, ct).ConfigureAwait(false);
            if (result.IsFailure) return result;
            var released = await tx.ReleaseSavepointAsync(name, ct).ConfigureAwait(false);
            complete = released.IsSuccess;
            return complete ? result : released.Error!;
        }
        finally
        {
            if (!complete)
            {
                var rolledBack = await tx.RollbackToSavepointAsync(name, CancellationToken.None).ConfigureAwait(false);
                if (rolledBack.IsSuccess) await tx.ReleaseSavepointAsync(name, CancellationToken.None).ConfigureAwait(false);
                else await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Inserts the concrete mapped type, returning its saved representation.</summary>
    public ValueTask<Result<TBase>> InsertAsync(Database db, TBase row, CancellationToken ct = default) =>
        WriteAsync(db, row, Operation.Insert, ct);

    /// <summary>Updates the concrete mapped type.</summary>
    public ValueTask<Result<TBase>> UpdateAsync(Database db, TBase row, CancellationToken ct = default) =>
        WriteAsync(db, row, Operation.Update, ct);

    /// <summary>Deletes the concrete mapped type using its mapped soft-delete and concurrency settings.</summary>
    public ValueTask<Result<TBase>> DeleteAsync(Database db, TBase row, CancellationToken ct = default) =>
        WriteAsync(db, row, Operation.Delete, ct);

    /// <summary>Dispatches a write by concrete CLR type and reports a missing writable mapping.</summary>
    private ValueTask<Result<TBase>> WriteAsync(Database db, TBase row, Operation op, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        return _writers.TryGetValue(row.GetType(), out var write) ? write(db, row, op, ct)
            : ValueTask.FromResult<Result<TBase>>(DataErrors.Validation($"No writable mapping for '{row.GetType().Name}'."));
    }

    /// <summary>Executes the requested repository operation and reports a missing row during deletion.</summary>
    private static async ValueTask<Result<T>> Persist<T>(Database db, T row, Operation op, CancellationToken ct)
    {
        var repo = db.Repository<T>();
        if (op == Operation.Insert) return await repo.InsertAsync(row, ct).ConfigureAwait(false);
        if (op == Operation.Update) return await repo.UpdateAsync(row, ct).ConfigureAwait(false);
        var removed = await repo.DeleteAsync(row, ct).ConfigureAwait(false);
        if (removed.IsFailure) return removed.Error!;
        if (!removed.Value) return DataErrors.NotFound($"The mapped {typeof(T).Name} row was missing during delete.");
        return row;
    }

    /// <summary>Reads the declared concrete types into a single base-type list in mapping order.</summary>
    public async ValueTask<Result<List<TBase>>> ToListAsync(Database db, CancellationToken ct = default)
    {
        if (_readers.Count == 0) return DataErrors.Validation("A hierarchy requires at least one concrete mapping.");
        var rows = new List<TBase>();
        foreach (var read in _readers.Values)
        {
            var result = await read(db, rows, ct).ConfigureAwait(false);
            if (result.IsFailure) return result.Error!;
        }
        return rows;
    }
}
