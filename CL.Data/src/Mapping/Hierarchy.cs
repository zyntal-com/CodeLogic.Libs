using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Reflection;
using CL.Data.Errors;
using CodeLogic.Core.Results;

namespace CL.Data.Mapping;

/// <summary>
/// A table-per-hierarchy mapping (<see cref="DiscriminatorAttribute"/>): the concrete types listed on the base class, each
/// mapped on its own (generated or reflection accessor) and combined per requested type into one accessor whose map has
/// the columns of every type it can return.
/// </summary>
internal sealed class Hierarchy
{
    private static readonly ConcurrentDictionary<Type, Type?> RootOf = new();
    private static readonly ConcurrentDictionary<Type, Result<Hierarchy>> ByRoot = new();
    private readonly ConcurrentDictionary<Type, Result<HierarchyView>> _views = new();

    private Hierarchy(Type root, string property, HierarchyMember[] members)
    {
        Root = root;
        Property = property;
        Members = members;
    }

    /// <summary>The base class that carries the attributes.</summary>
    public Type Root { get; }

    /// <summary>The discriminator property.</summary>
    public string Property { get; }

    /// <summary>The concrete types, in attribute order.</summary>
    public HierarchyMember[] Members { get; }

    /// <summary>The hierarchy <paramref name="type"/> belongs to: it or a base class has <see cref="DiscriminatorAttribute"/>.</summary>
    public static bool TryFind(Type type, out Result<Hierarchy> hierarchy)
    {
        var root = RootOf.GetOrAdd(type, static t =>
        {
            for (var current = t; current is not null && current != typeof(object); current = current.BaseType)
                if (current.GetCustomAttribute<DiscriminatorAttribute>(inherit: false) is not null) return current;
            return null;
        });
        hierarchy = root is null ? default : ByRoot.GetOrAdd(root, Build);
        return root is not null;
    }

    private static Result<Hierarchy> Build(Type root)
    {
        var discriminator = root.GetCustomAttribute<DiscriminatorAttribute>(inherit: false)!;
        var members = root.GetCustomAttributes<DerivedTypeAttribute>(inherit: false).Select(a => a.CreateMember()).ToArray();
        if (members.Length == 0)
            return DataErrors.Validation($"'{root.Name}' has [Discriminator] but lists no [DerivedType<T>].");
        foreach (var member in members)
        {
            if (!root.IsAssignableFrom(member.Type))
                return DataErrors.Validation($"[DerivedType<{member.Type.Name}>] on '{root.Name}': the type does not derive from it.");
            if (member.Type.IsAbstract) return DataErrors.Validation($"[DerivedType<{member.Type.Name}>]: an abstract type has no rows.");
            var resolved = member.Initialize(discriminator.Property);
            if (resolved.IsFailure) return resolved.Error!;
        }
        foreach (var group in members.GroupBy(m => m.Type).Where(g => g.Count() > 1))
            return DataErrors.Validation($"'{group.Key.Name}' is listed twice on '{root.Name}'.");
        foreach (var group in members.GroupBy(m => m.Value).Where(g => g.Count() > 1))
            return DataErrors.Validation($"Discriminator value '{group.Key}' is used by more than one type of '{root.Name}'.");
        return new Hierarchy(root, discriminator.Property, members);
    }

    /// <summary>The combined mapping of <paramref name="type"/>: every listed type that is (or derives from) it.</summary>
    public Result<HierarchyView> ViewOf(Type type) => _views.GetOrAdd(type, CreateView);

    private Result<HierarchyView> CreateView(Type type)
    {
        var members = Members.Where(m => type.IsAssignableFrom(m.Type)).ToArray();
        if (members.Length == 0)
            return DataErrors.Validation($"'{type.Name}' is not listed with [DerivedType<T>] on '{Root.Name}', and no listed type derives from it.");

        // The union of the columns, in the order they are first met; a column only some types have allows NULL.
        List<(ColumnMap Column, int Count)> union = [];
        var at = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var member in members)
            foreach (var column in member.InnerMap.Columns)
            {
                if (at.TryGetValue(column.PropertyName, out var index))
                {
                    if (union[index].Column.ClrType != column.ClrType)
                        return DataErrors.Validation($"Property '{column.PropertyName}' has different types in the hierarchy of '{Root.Name}'.");
                    union[index] = (union[index].Column, union[index].Count + 1);
                }
                else
                {
                    at.Add(column.PropertyName, union.Count);
                    union.Add((column, 1));
                }
            }

        var isRoot = type == Root;
        var attributes = Root.GetCustomAttributes(inherit: false).OfType<Attribute>()
            .Where(a => a is TableAttribute or MySqlTableAttribute or PostgresTableAttribute or SqlServerTableAttribute or SqliteTableAttribute ||
                isRoot && a is CompositeIndexAttribute or TableForeignKeyAttribute)
            .ToArray();
        if (!attributes.OfType<TableAttribute>().Any())
            return DataErrors.Validation($"'{Root.Name}' has [Discriminator] but no [Table].");
        EntityMap map;
        try
        {
            map = GeneratedMapping.Entity(type, attributes, union.Select(u => u.Column.Copy(nullable: u.Count < members.Length)));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return DataErrors.Validation($"Invalid hierarchy mapping for '{type.Name}'.", ex.Message);
        }
        var discriminator = map.FindProperty(Property)!;
        map.TableNameType = Root;
        map.TypeFilter = (discriminator, members.Select(m => m.Value).ToArray());
        if (!isRoot)
        {
            var root = ViewOf(Root);
            if (root.IsFailure) return root.Error!;
            map.HierarchyRoot = root.Value!.Map;
        }
        return new HierarchyView(map, members, discriminator);
    }

    /// <summary>A discriminator value in the property's type (the attribute may hold an int for an enum, or another width).</summary>
    internal static object Normalize(object value, Type type)
    {
        if (type.IsInstanceOfType(value)) return value;
        if (type.IsEnum) return value is string text ? Enum.Parse(type, text) : Enum.ToObject(type, value);
        return Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
    }
}

/// <summary>The combined mapping of one type of a hierarchy: its map and, per listed type, how its columns line up.</summary>
internal sealed class HierarchyView
{
    private readonly Dictionary<object, int> _byValue = [];
    private readonly Dictionary<Type, int> _byType = [];

    public HierarchyView(EntityMap map, HierarchyMember[] members, ColumnMap discriminator)
    {
        Map = map;
        Members = members;
        Discriminator = discriminator;
        ToMember = new int[members.Length][];
        FromMember = new int[members.Length][];
        for (var m = 0; m < members.Length; m++)
        {
            var inner = members[m].InnerMap;
            ToMember[m] = map.Columns.Select(c => inner.FindProperty(c.PropertyName)?.Ordinal ?? -1).ToArray();
            FromMember[m] = inner.Columns.Select(c => map.FindProperty(c.PropertyName)!.Ordinal).ToArray();
            _byValue.Add(members[m].Value, m);
            _byType.Add(members[m].Type, m);
        }
    }

    public EntityMap Map { get; }
    public HierarchyMember[] Members { get; }
    public ColumnMap Discriminator { get; }

    /// <summary>Per member: the member's ordinal of each combined column (-1 when the member has no such property).</summary>
    public int[][] ToMember { get; }

    /// <summary>Per member: the combined ordinal of each of the member's columns.</summary>
    public int[][] FromMember { get; }

    /// <summary>The member that stores rows of the instance's runtime type.</summary>
    public int MemberOf(object row) => _byType.TryGetValue(row.GetType(), out var m) ? m
        : throw new InvalidOperationException($"'{row.GetType().Name}' is not listed with [DerivedType<T>] in the hierarchy of '{Map.ClrType.Name}'.");

    /// <summary>The member whose discriminator value was read.</summary>
    public int MemberFor(object? value) => value is not null && _byValue.TryGetValue(value, out var m) ? m
        : throw new InvalidOperationException($"No type of '{Map.ClrType.Name}' has the discriminator value '{value}'.");
}

/// <summary>One concrete type of a hierarchy, mapped on its own; the operations take and return objects.</summary>
internal abstract class HierarchyMember
{
    /// <summary>The discriminator value as the attribute gave it; normalized to the property type by <see cref="Initialize"/>.</summary>
    public object Value { get; protected set; } = null!;

    public abstract Type Type { get; }
    public abstract EntityMap InnerMap { get; }
    public int DiscriminatorOrdinal { get; protected set; }

    /// <summary>Resolves the type's own accessor and checks that it maps <paramref name="property"/>.</summary>
    public abstract Result Initialize(string property);
    public abstract object Materialize(DbDataReader reader, ReadOnlySpan<int> ordinals);
    public abstract object? GetValue(object row, int column);
    public abstract void SetValue<TValue>(object row, int column, TValue value);
    public abstract void WriteColumn(object row, int column, IColumnValueWriter writer);
    public abstract EntityKey GetKey(object row);
    public abstract object Snapshot(object row);
    public abstract bool IsChanged(object snapshot, object row, int column);
}

internal sealed class HierarchyMember<T>(object value) : HierarchyMember where T : class
{
    private IEntityAccessor<T> _inner = null!;

    public override Type Type => typeof(T);
    public override EntityMap InnerMap => _inner.Map;

    public override Result Initialize(string property)
    {
        var inner = EntityAccessorRegistry.Plain<T>();
        if (inner.IsFailure) return inner.Error!;
        _inner = inner.Value!;
        if (_inner.Map.FindProperty(property) is not { } column)
            return DataErrors.Validation($"Discriminator property '{property}' is not mapped on '{typeof(T).Name}'.");
        DiscriminatorOrdinal = column.Ordinal;
        try
        {
            Value = Hierarchy.Normalize(value, column.ValueType);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or ArgumentException)
        {
            return DataErrors.Validation($"Discriminator value '{value}' of '{typeof(T).Name}' is not a {column.ValueType.Name}.");
        }
        return Result.Success();
    }

    public override object Materialize(DbDataReader reader, ReadOnlySpan<int> ordinals) => _inner.Materialize(reader, ordinals)!;
    public override object? GetValue(object row, int column) => _inner.GetValue((T)row, column);
    public override void SetValue<TValue>(object row, int column, TValue value) => _inner.SetValue((T)row, column, value);

    public override void WriteColumn(object row, int column, IColumnValueWriter writer)
    {
        // The stored discriminator is always the type's own: a new row gets it without setting the property.
        if (column == DiscriminatorOrdinal && !Equals(_inner.GetValue((T)row, column), Value)) _inner.SetValue((T)row, column, Value);
        _inner.WriteColumn((T)row, column, writer);
    }

    public override EntityKey GetKey(object row) => _inner.GetKey((T)row);
    public override object Snapshot(object row) => _inner.Snapshot((T)row);
    public override bool IsChanged(object snapshot, object row, int column) => ((EntitySnapshot<T>)snapshot).IsChanged((T)row, column);
}

/// <summary>The accessor of a type in a hierarchy: dispatches every operation to the member of the row's type.</summary>
internal sealed class HierarchyAccessor<T>(HierarchyView view) : IEntityAccessor<T>
{
    public EntityMap Map => view.Map;

    public T Materialize(DbDataReader reader, ReadOnlySpan<int> ordinals)
    {
        var at = ordinals[view.Discriminator.Ordinal];
        if (at < 0) throw new InvalidOperationException($"The query omitted the discriminator of '{Map.ClrType.Name}'.");
        var column = view.Discriminator;
        object? value = reader.IsDBNull(at) ? null : column.Converter is { } converter
            ? converter.FromStoreObject(ValueConversion.FromDb(reader.GetValue(at), converter.StoreType)!)
            : ValueConversion.FromDb(reader.GetValue(at), column.ValueType);
        var m = view.MemberFor(value);
        var map = view.FromMember[m];
        Span<int> own = map.Length <= 128 ? stackalloc int[map.Length] : new int[map.Length];
        for (var i = 0; i < map.Length; i++) own[i] = ordinals[map[i]];
        return (T)view.Members[m].Materialize(reader, own);
    }

    public object? GetValue(T entity, int column)
    {
        var m = view.MemberOf(entity!);
        var own = view.ToMember[m][column];
        return own < 0 ? null : view.Members[m].GetValue(entity!, own);
    }

    public void SetValue<TValue>(T entity, int column, TValue value)
    {
        var m = view.MemberOf(entity!);
        var own = view.ToMember[m][column];
        if (own >= 0) view.Members[m].SetValue(entity!, own, value);
    }

    public void WriteColumn(T entity, int column, IColumnValueWriter writer)
    {
        var m = view.MemberOf(entity!);
        var own = view.ToMember[m][column];
        if (own >= 0) view.Members[m].WriteColumn(entity!, own, writer);
        else writer.Write<object?>(Map.Columns[column], null);   // another type's column
    }

    public EntityKey GetKey(T entity) => view.Members[view.MemberOf(entity!)].GetKey(entity!);

    public EntitySnapshot<T> Snapshot(T entity)
    {
        var m = view.MemberOf(entity!);
        return new HierarchySnapshot(view, m, view.Members[m].Snapshot(entity!));
    }

    private sealed class HierarchySnapshot(HierarchyView view, int member, object inner) : EntitySnapshot<T>
    {
        public override bool IsChanged(T entity, int column)
        {
            if (view.MemberOf(entity!) != member) return true;
            var own = view.ToMember[member][column];
            return own >= 0 && view.Members[member].IsChanged(inner, entity!, own);
        }
    }
}
