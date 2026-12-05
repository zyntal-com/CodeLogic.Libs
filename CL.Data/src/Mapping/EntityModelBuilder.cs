using System.Data.Common;
using System.Linq.Expressions;
using CL.Data.Errors;
using CL.Data.Mapping.Conversion;
using CodeLogic.Core.Results;

namespace CL.Data.Mapping;

/// <summary>Defines an explicit type mapping at startup. Nested property paths can occupy separate columns.</summary>
/// <param name="table">Physical table name and schema settings.</param>
/// <param name="create">Factory for an empty instance used when the map has no discriminator.</param>
public sealed class EntityModelBuilder<T>(TableAttribute table, Func<T> create) where T : class
{
    private readonly List<IProperty> _properties = [];
    private Func<DbDataReader, int, ColumnMap, T>? _createFromDiscriminator;
    private string? _discriminator;

    /// <summary>Chooses a concrete entity factory from a mapped discriminator column when materializing this table.</summary>
    /// <param name="property">Mapped property whose column selects the concrete type.</param>
    /// <param name="factory">Creates the subtype for a stored discriminator value.</param>
    /// <returns>This builder for further configuration.</returns>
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
    /// <param name="path">Direct or nested property expression to map.</param>
    /// <param name="set">Assignment used for materialization and generated values; reconstruct immutable owners here.</param>
    /// <param name="column">Column name and storage settings. Nested paths require an explicit column name.</param>
    /// <param name="nullable">Whether a reference-typed value may be stored as SQL NULL.</param>
    /// <param name="roles">Additional column roles such as keys, auditing or concurrency.</param>
    /// <returns>This builder for further configuration.</returns>
    public EntityModelBuilder<T> Property<TValue>(Expression<Func<T, TValue>> path, Action<T, TValue> set,
        ColumnAttribute column, bool nullable = false, params Attribute[] roles) =>
        BindProperty(path, set, column, null, nullable, roles);

    /// <summary>Maps a property through an explicitly constructed typed converter, including with Native AOT.</summary>
    /// <param name="path">Direct or nested property expression to map.</param>
    /// <param name="set">Assignment used for materialization and generated values; reconstruct immutable owners here.</param>
    /// <param name="column">Column name and storage settings. Nested paths require an explicit column name.</param>
    /// <param name="converter">Converts the bound value to its stored representation and back.</param>
    /// <param name="nullable">Whether a reference-typed value may be stored as SQL NULL.</param>
    /// <param name="roles">Additional column roles such as keys, auditing or concurrency.</param>
    /// <returns>This builder for further configuration.</returns>
    public EntityModelBuilder<T> Property<TValue, TStore>(Expression<Func<T, TValue>> path, Action<T, TValue> set,
        ColumnAttribute column, ValueConverter<TValue, TStore> converter, bool nullable = false, params Attribute[] roles) =>
        BindProperty(path, set, column, converter ?? throw new ArgumentNullException(nameof(converter)), nullable, roles);

    /// <summary>Binds a property path to its stored column, typed setter and optional converter.</summary>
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

    /// <summary>Provides per-column operations used by the fluent accessor and change tracker.</summary>
    private interface IProperty
    {
        /// <summary>Mapping and conversion metadata for the bound property path.</summary>
        ColumnMap Column { get; }
        /// <summary>Reads the model value from its containing entity.</summary>
        object? Get(T row);
        /// <summary>Assigns a converted value through the configured setter.</summary>
        void Set<TValue>(T row, TValue value);
        /// <summary>Reads a driver column and assigns the converted model value.</summary>
        void Read(T row, DbDataReader reader, int ordinal);
        /// <summary>Passes the current model value and column metadata to the write pipeline.</summary>
        void Write(T row, IColumnValueWriter writer);
    }

    /// <summary>Keeps the typed getter and setter for a single explicitly mapped property path.</summary>
    private sealed class PropertyBinding<TValue>(ColumnMap map, Func<T, TValue> get, Action<T, TValue> set) : IProperty
    {
        /// <inheritdoc />
        public ColumnMap Column => map;
        /// <inheritdoc />
        public object? Get(T row) => get(row);
        /// <inheritdoc />
        public void Set<TInput>(T row, TInput value) => set(row, GeneratedMapping.Convert<TInput, TValue>(value, map));
        /// <inheritdoc />
        public void Read(T row, DbDataReader reader, int ordinal) => set(row, GeneratedMapping.Read<TValue>(reader, ordinal, map));
        /// <inheritdoc />
        public void Write(T row, IColumnValueWriter writer) => writer.Write(map, get(row));
    }

    /// <summary>Materializes and snapshots an explicitly mapped entity using its registered bindings.</summary>
    private sealed class Accessor(EntityMap map, Func<T> factory, IProperty[] properties, ColumnMap? discriminator,
        Func<DbDataReader, int, ColumnMap, T>? selectType) : IEntityAccessor<T>
    {
        /// <inheritdoc />
        public EntityMap Map => map;
        /// <inheritdoc />
        public T Materialize(DbDataReader reader, ReadOnlySpan<int> ordinals)
        {
            var row = discriminator is null ? factory() : ordinals[discriminator.Ordinal] >= 0
                ? selectType!(reader, ordinals[discriminator.Ordinal], discriminator) : throw new InvalidOperationException("The query omitted the discriminator.");
            for (var i = 0; i < properties.Length; i++)
                if (ordinals[i] >= 0) properties[i].Read(row, reader, ordinals[i]);
            return row;
        }
        /// <inheritdoc />
        public object? GetValue(T row, int column) => properties[column].Get(row);
        /// <inheritdoc />
        public void SetValue<TValue>(T row, int column, TValue value) => properties[column].Set(row, value);
        /// <inheritdoc />
        public void WriteColumn(T row, int column, IColumnValueWriter writer) => properties[column].Write(row, writer);
        /// <inheritdoc />
        public EntityKey GetKey(T row) => EntityKey.Of(map.Key.Columns.Select(c => properties[c.Ordinal].Get(row)).ToArray().AsSpan());
        /// <inheritdoc />
        public EntitySnapshot<T> Snapshot(T row) => new SnapshotValues(properties, row);
    }

    /// <summary>Stores original column values for later comparison through the configured converters.</summary>
    private sealed class SnapshotValues(IProperty[] properties, T row) : EntitySnapshot<T>
    {
        private readonly object?[] _values = properties.Select(p => Capture(p, row)).ToArray();
        /// <inheritdoc />
        public override bool IsChanged(T entity, int column) =>
            !GeneratedMapping.SameStore(_values[column], Capture(properties[column], entity));
        /// <summary>Captures an independent comparison value in the column's storage representation.</summary>
        private static object? Capture(IProperty property, T entity)
        {
            var value = property.Get(entity);
            return property.Column.Converter is null ? GeneratedMapping.Copy(value) : GeneratedMapping.Store(value, property.Column);
        }
    }
}
