using System.Collections.Concurrent;
using System.Linq.Expressions;
using CL.Data.Errors;
using CL.Data.Execution;
using CL.Data.Query;
using CL.Data.Sql;
using CL.Data.Translation;
using CodeLogic.Core.Results;

namespace CL.Data.Mapping;

/// <summary>Registers a collection navigation for explicit loading and server-side Any predicates.</summary>
public static class NavigationMapping
{
    /// <summary>Builds a correlated SQL predicate for the registered collection navigation.</summary>
    internal delegate Result<SqlExpr> Exists(Database db, EntityMap parent, LambdaExpression? predicate, ParameterExpression outer);
    internal static readonly ConcurrentDictionary<(Type, string), Exists> Collections = new();

    /// <summary>Visits a principal's registered children when staging a new graph.</summary>
    internal delegate Result Visit(DataUnitOfWork work, object parent);
    internal static readonly ConcurrentDictionary<Type, Visit[]> GraphNavigations = new();

    /// <summary>Binds a tracked entity's lazy navigations to the unit of work that tracks it.</summary>
    internal delegate void Binder(DataUnitOfWork work, object entity);
    internal static readonly ConcurrentDictionary<Type, Binder[]> LazyBinders = new();

    /// <summary>
    /// Declares a lazily loaded collection once during startup. An entity read through a unit of work
    /// (<c>work.Query&lt;T&gt;()</c>) gets the list bound: await <c>LoadAsync()</c> on it, or read it in
    /// <see cref="LazyLoadMode.Blocking"/> mode. Include it to load it up front. Changes to a loaded list are saved like any
    /// tracked collection.
    /// </summary>
    /// <param name="navigation">The <see cref="LazyList{T}"/> property on the principal.</param>
    /// <param name="parentKey">Principal value matched to the child foreign key.</param>
    /// <param name="foreignKey">Mapped child property used for matching and key propagation.</param>
    /// <returns>A reusable descriptor accepted by Include and Relate.</returns>
    public static CollectionRelationship<TParent, TChild, TKey> HasMany<TParent, TChild, TKey>(
        Expression<Func<TParent, LazyList<TChild>>> navigation, Expression<Func<TParent, TKey>> parentKey,
        Expression<Func<TChild, TKey>> foreignKey) where TParent : class where TChild : class where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(navigation);
        var get = navigation.Compile(preferInterpretation: true);
        var relationship = HasMany(Expression.Lambda<Func<TParent, IEnumerable<TChild>>>(navigation.Body, navigation.Parameters),
            parentKey, foreignKey, (parent, children) => List(parent).SetLoaded(children));
        AddBinder<TParent>((work, parent) =>
        {
            if (get(parent) is { } list) work.BindLazy(list, parent, relationship, row => get(row));
        });
        return relationship;

        LazyList<TChild> List(TParent parent) => get(parent) ??
            throw new InvalidOperationException($"{typeof(TParent).Name}.{((MemberExpression)navigation.Body).Member.Name} is null; initialize it with new().");
    }

    /// <summary>
    /// Declares a lazily loaded reference (the row <paramref name="foreignKey"/> points at) once during startup; it loads
    /// like <see cref="HasMany{TParent, TChild, TKey}(Expression{Func{TParent, LazyList{TChild}}}, Expression{Func{TParent, TKey}}, Expression{Func{TChild, TKey}})"/>.
    /// </summary>
    /// <param name="navigation">The <see cref="LazyRef{T}"/> property on the dependent.</param>
    /// <param name="foreignKey">The dependent's foreign key.</param>
    /// <param name="targetKey">The unique key of the related row that the foreign key matches.</param>
    /// <returns>A descriptor accepted by Include.</returns>
    public static ReferenceRelationship<TParent, TRelated, TKey> HasOne<TParent, TRelated, TKey>(
        Expression<Func<TParent, LazyRef<TRelated>>> navigation, Expression<Func<TParent, TKey>> foreignKey,
        Expression<Func<TRelated, TKey>> targetKey) where TParent : class where TRelated : class where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(navigation);
        ArgumentNullException.ThrowIfNull(foreignKey);
        if (navigation.Body is not MemberExpression member || member.Expression != navigation.Parameters[0])
            throw new ArgumentException("Select the reference property.", nameof(navigation));
        var get = navigation.Compile(preferInterpretation: true);
        var relationship = new ReferenceRelationship<TParent, TRelated, TKey>(foreignKey.Compile(preferInterpretation: true), targetKey,
            (parent, related) => (get(parent) ?? throw new InvalidOperationException(
                $"{typeof(TParent).Name}.{member.Member.Name} is null; initialize it with new().")).SetLoaded(related));
        AddBinder<TParent>((work, parent) =>
        {
            if (get(parent) is { } reference) work.BindLazy(reference, parent, relationship, row => get(row));
        });
        return relationship;
    }

    private static void AddBinder<TParent>(Action<DataUnitOfWork, TParent> bind) where TParent : class
    {
        Binder binder = (work, entity) => bind(work, (TParent)entity);
        LazyBinders.AddOrUpdate(typeof(TParent), [binder], (_, prior) => [.. prior, binder]);
    }

    /// <summary>Declares a navigation once during startup. Mark the navigation property with Ignore on attribute-mapped entities.</summary>
    /// <param name="navigation">Collection property on the principal.</param>
    /// <param name="parentKey">Principal value matched to the child foreign key.</param>
    /// <param name="foreignKey">Mapped child property used for matching and key propagation.</param>
    /// <param name="assign">Assigns all matched children to one parent on include.</param>
    /// <returns>A reusable descriptor accepted by Include and Relate.</returns>
    /// <remarks>Register each navigation once at startup.</remarks>
    public static CollectionRelationship<TParent, TChild, TKey> HasMany<TParent, TChild, TKey>(
        Expression<Func<TParent, IEnumerable<TChild>>> navigation, Expression<Func<TParent, TKey>> parentKey,
        Expression<Func<TChild, TKey>> foreignKey, Action<TParent, IReadOnlyList<TChild>> assign) where TParent : class where TChild : class where TKey : notnull
    {
        if (navigation.Body is not MemberExpression member || member.Expression != navigation.Parameters[0])
            throw new ArgumentException("Select the collection property.", nameof(navigation));
        var children = navigation.Compile(preferInterpretation: true);
        var relationship = new CollectionRelationship<TParent, TChild, TKey>(parentKey.Compile(preferInterpretation: true), foreignKey, assign)
        {
            Navigation = children,
            Track = static (work, declared, parent, loaded) => work.TrackCollection(parent, declared, loaded),
        };
        if (!Collections.TryAdd((typeof(TParent), member.Member.Name), BuildExists))
            throw new InvalidOperationException("The navigation already has a mapping.");
        GraphNavigations.AddOrUpdate(typeof(TParent), [VisitChildren], (_, prior) => [.. prior, VisitChildren]);
        return relationship;

        // Stage each child and register the foreign-key dependency on this parent.
        Result VisitChildren(DataUnitOfWork work, object entity)
        {
            var parent = (TParent)entity;
            foreach (var child in children(parent) ?? [])
            {
                if (child is null) return DataErrors.Validation("A mapped navigation contains a null child.");
                var added = work.VisitNewGraph(child);
                if (added.IsFailure) return added;
                var linked = work.Relate(parent, child, relationship);
                if (linked.IsFailure) return linked;
            }
            return Result.Success();
        }

        // Correlate the parent's key with the filtered child query, including the optional Any predicate.
        Result<SqlExpr> BuildExists(Database db, EntityMap parent, LambdaExpression? predicate, ParameterExpression outer)
        {
            var plan = db.Query<TChild>().PlanSelect();
            if (plan.IsFailure) return plan.Error!;
            var (select, accessor, table) = plan.Value;
            var scope = new TranslationScope(db.Provider.Dialect, db.NamingPolicy).Bind(parentKey.Parameters[0], parent, "outer_row")
                .Bind(outer, parent, "outer_row").Bind(foreignKey.Parameters[0], accessor.Map, "child");
            var left = SqlTranslator.TranslateValue(parentKey, scope);
            if (left.IsFailure) return left.Error!;
            var right = SqlTranslator.TranslateValue(foreignKey, scope);
            if (right.IsFailure) return right.Error!;
            SqlExpr? where = new BinaryExpr(SqlBinaryOperator.Equal, left.Value!, right.Value!);
            if (predicate is not null)
            {
                var filter = SqlTranslator.TranslatePredicate(predicate, scope.Bind(predicate.Parameters[0], accessor.Map, "child"));
                if (filter.IsFailure) return filter.Error!;
                where = ReadPlanner.And(where, filter.Value);
            }
            return new ExistsExpr(new SelectStatement(new(table, Alias: "child") { Subquery = select })
                { Projection = [new(new LiteralExpr(1))], Where = where });
        }
    }
}
