using System.Data.Common;
using System.Linq.Expressions;
using CL.Data.Errors;
using CL.Data.Mapping.Conversion;
using CodeLogic.Core.Results;

namespace CL.Data.Mapping;

/// <summary>Defines an explicit type mapping at startup. Nested property paths can occupy separate columns.</summary>
public sealed class EntityModelBuilder<T>(TableAttribute table, Func<T> create) where T : class
{
    private readonly List<IProperty> _properties = [];
    private Func<DbDataReader, int, ColumnMap, T>? _createFromDiscriminator;
    private string? _discriminator;

    /// <summary>Chooses a concrete entity factory from a mapped discriminator column when materializing this table.</summary>
    public EntityModelBuilder<T> Discriminate<TValue>(Expression<Func<T, TValue>> property, Func<TValue, T> factory)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(factory);
        if (property.Body is not MemberExpression member || member.Expression != property.Parameters[0])
            throw new ArgumentException("Select the discriminator property.", nameof(property));
        _discriminator = member.Member.Name;
        _createFromDiscriminator = (reader, ordinal, map) => factory(GeneratedMapping.Read<TValue>(reader, ordinal, map));
        return this;
    }

    /// <summary>Maps a property path. The setter also supplies construction of nested or immutable value objects.</summary>
    public EntityModelBuilder<T> Property<TValue>(Expression<Func<T, TValue>> path, Action<T, TValue> set,
        ColumnAttribute column, bool nullable = false, params Attribute[] roles) =>
        BindProperty(path, set, column, null, nullable, roles);

    /// <summary>Maps a property through an explicitly constructed typed converter, including with Native AOT.</summary>
    public EntityModelBuilder<T> Property<TValue, TStore>(Expression<Func<T, TValue>> path, Action<T, TValue> set,
        ColumnAttribute column, ValueConverter<TValue, TStore> converter, bool nullable = false, params Attribute[] roles) =>
        BindProperty(path, set, column, converter ?? throw new ArgumentNullException(nameof(converter)), nullable, roles);

    private EntityModelBuilder<T> BindProperty<TValue>(Expression<Func<T, TValue>> path, Action<T, TValue> set,
        ColumnAttribute column, ValueConverter? converter, bool nullable, Attribute[] roles)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(column);
        var names = new Stack<string>();
        Expression? owner = path.Body;
        while (owner is MemberExpression member)
        {
            names.Push(member.Member.Name);
            owner = member.Expression;
        }
        if (owner != path.Parameters[0] || names.Count == 0) throw new ArgumentException("Select a property path.", nameof(path));
        if (names.Count > 1 && string.IsNullOrEmpty(column.Name)) throw new ArgumentException("Nested properties need an explicit column name.", nameof(column));
        if (column.Converter is not null && column.Converter != converter?.GetType()) throw new ArgumentException("Register a typed value converter for fluent properties.", nameof(column));
        var map = GeneratedMapping.Column(string.Join(".", names), typeof(TValue),
            nullable || Nullable.GetUnderlyingType(typeof(TValue)) is not null, [column, .. roles], converter);
        _properties.Add(new PropertyBinding<TValue>(map, path.Compile(preferInterpretation: true), set));
        return this;
    }

    /// <summary>Validates and registers the model before first use of this entity type.</summary>
    public Result<EntityMap> Register()
    {
        if (EntityAccessorRegistry.FindMap(typeof(T)) is not null)
            return DataErrors.Validation($"The mapping for '{typeof(T).Name}' has already been resolved.");
        try
        {
            var bindings = _properties.ToArray();
            var map = GeneratedMapping.Entity(typeof(T), [table], bindings.Select(p => p.Column));
            var discriminator = _discriminator is null ? null : map.FindProperty(_discriminator);
            if (_discriminator is not null && discriminator is null)
                return DataErrors.Validation("The discriminator must be mapped as a column.");
            EntityAccessorRegistry.RegisterExplicit(new Accessor(map, create, bindings, discriminator, _createFromDiscriminator));
            return map;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return DataErrors.Validation($"Invalid mapping for '{typeof(T).Name}'.", ex.Message);
        }
    }

    private interface IProperty
    {
        ColumnMap Column { get; }
        object? Get(T row);
        void Set<TValue>(T row, TValue value);
        void Read(T row, DbDataReader reader, int ordinal);
        void Write(T row, IColumnValueWriter writer);
    }

    private sealed class PropertyBinding<TValue>(ColumnMap map, Func<T, TValue> get, Action<T, TValue> set) : IProperty
    {
        public ColumnMap Column => map;
        public object? Get(T row) => get(row);
        public void Set<TInput>(T row, TInput value) => set(row, GeneratedMapping.Convert<TInput, TValue>(value, map));
        public void Read(T row, DbDataReader reader, int ordinal) => set(row, GeneratedMapping.Read<TValue>(reader, ordinal, map));
        public void Write(T row, IColumnValueWriter writer) => writer.Write(map, get(row));
    }

    private sealed class Accessor(EntityMap map, Func<T> factory, IProperty[] properties, ColumnMap? discriminator,
        Func<DbDataReader, int, ColumnMap, T>? selectType) : IEntityAccessor<T>
    {
        public EntityMap Map => map;
        public T Materialize(DbDataReader reader, ReadOnlySpan<int> ordinals)
        {
            var row = discriminator is null ? factory() : ordinals[discriminator.Ordinal] >= 0
                ? selectType!(reader, ordinals[discriminator.Ordinal], discriminator) : throw new InvalidOperationException("The query omitted the discriminator.");
            for (var i = 0; i < properties.Length; i++)
                if (ordinals[i] >= 0) properties[i].Read(row, reader, ordinals[i]);
            return row;
        }
        public object? GetValue(T row, int column) => properties[column].Get(row);
        public void SetValue<TValue>(T row, int column, TValue value) => properties[column].Set(row, value);
        public void WriteColumn(T row, int column, IColumnValueWriter writer) => properties[column].Write(row, writer);
        public EntityKey GetKey(T row) => EntityKey.Of(map.Key.Columns.Select(c => properties[c.Ordinal].Get(row)).ToArray().AsSpan());
        public EntitySnapshot<T> Snapshot(T row) => new SnapshotValues(properties, row);
    }

    private sealed class SnapshotValues(IProperty[] properties, T row) : EntitySnapshot<T>
    {
        private readonly object?[] _values = properties.Select(p => Capture(p, row)).ToArray();
        public override bool IsChanged(T entity, int column) =>
            !GeneratedMapping.SameStore(_values[column], Capture(properties[column], entity));
        private static object? Capture(IProperty property, T entity)
        {
            var value = property.Get(entity);
            return property.Column.Converter is null ? GeneratedMapping.Copy(value) : GeneratedMapping.Store(value, property.Column);
        }
    }
}
