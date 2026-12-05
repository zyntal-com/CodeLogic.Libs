using System.Linq.Expressions;
using CL.Data.Execution;
using CodeLogic.Core.Results;

namespace CL.Data.Query;

/// <summary>Loads a many-to-many collection through a mapped link entity using batched reads on both legs.</summary>
/// <param name="parentKey">Key on the source entity.</param>
/// <param name="linkParent">Mapped link column referencing the source entity.</param>
/// <param name="linkTarget">Key on the link entity referencing the related row.</param>
/// <param name="targetKey">Unique mapped key on the related entity.</param>
/// <param name="assign">Assigns the resolved related rows to each parent.</param>
public sealed class ManyToManyRelationship<TParent, TLink, TRelated, TParentKey, TRelatedKey>(
    Func<TParent, TParentKey> parentKey, Expression<Func<TLink, TParentKey>> linkParent,
    Func<TLink, TRelatedKey> linkTarget, Expression<Func<TRelated, TRelatedKey>> targetKey,
    Action<TParent, IReadOnlyList<TRelated>> assign) : EntityRelationship<TParent, TRelated>
    where TParent : class where TLink : class where TRelated : class where TParentKey : notnull where TRelatedKey : notnull
{
    /// <inheritdoc />
    internal override async ValueTask<Result<List<TRelated>>> LoadAsync(Database db, List<TParent> parents, GraphIdentityMap identities, CancellationToken ct)
    {
        var links = new Dictionary<TParent, IReadOnlyList<TLink>>(ReferenceEqualityComparer.Instance);
        var from = new CollectionRelationship<TParent, TLink, TParentKey>(parentKey, linkParent, (p, items) => links[p] = items);
        var loaded = await from.LoadAsync(db, parents, identities, ct).ConfigureAwait(false);
        if (loaded.IsFailure) return loaded.Error!;
        var targets = new Dictionary<TLink, TRelated?>(ReferenceEqualityComparer.Instance);
        var to = new ReferenceRelationship<TLink, TRelated, TRelatedKey>(linkTarget, targetKey, (link, row) => targets[link] = row);
        var related = await to.LoadAsync(db, loaded.Value!, identities, ct).ConfigureAwait(false);
        if (related.IsFailure) return related.Error!;
        foreach (var parent in parents) assign(parent, links[parent].Select(link => targets[link]).OfType<TRelated>().ToArray());
        return related;
    }
}
