using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Text;
using CL.Data.Mapping.Conversion;
using CL.Data.Providers;

namespace CL.Data.Sql;

/// <summary>A value bound as a command parameter, kept typed so value types are not boxed.</summary>
public abstract class SqlParameterValue
{
    /// <summary>The value as an object (diagnostics, cache keys).</summary>
    public abstract object? BoxedValue { get; }

    /// <summary>The column the value is written to or compared with; null when it belongs to none.</summary>
    public virtual CL.Data.Mapping.ColumnMap? Column => null;

    /// <summary>Creates the driver parameter through the provider's type mapper.</summary>
    public abstract DbParameter Create(ITypeMapper types, string name);

    /// <summary>The value as the driver stores it (<see cref="DBNull.Value"/> for NULL), without creating a parameter where the provider can.</summary>
    internal virtual object StoreValue(ITypeMapper types) => Create(types, "p").Value ?? DBNull.Value;

    /// <summary>Writes the value into a result-cache key (typed values without boxing).</summary>
    internal virtual void WriteKey(ref CL.Data.Caching.CacheKeyWriter writer) => writer.WriteObject(BoxedValue, 0);

    /// <summary>A typed parameter value.</summary>
    public static SqlParameterValue Of<T>(T value) => new Typed<T>(value);

    /// <summary>
    /// A typed value written to <paramref name="column"/>. The column's converter produces the stored form;
    /// without one the value stays typed (no boxing) and the provider sees the column when creating the parameter.
    /// </summary>
    public static SqlParameterValue For<T>(T value, CL.Data.Mapping.ColumnMap column)
    {
        if (value is null) return new Boxed(null, column);
        if (column.Converter is { } converter && converter.ModelType.IsInstanceOfType(value))
            return new Boxed(converter.ToStoreObject(value), column);
        if (value is Enum) return ForColumn(value, column);
        return new TypedColumn<T>(value, column);
    }

    private sealed class TypedColumn<T>(T value, CL.Data.Mapping.ColumnMap column) : SqlParameterValue
    {
        public override object? BoxedValue => value;
        public override CL.Data.Mapping.ColumnMap? Column => column;
        public override DbParameter Create(ITypeMapper types, string name) => types.CreateParameter(name, value, column);
        internal override object StoreValue(ITypeMapper types) => types.GetStoreValue(value, column);
        internal override void WriteKey(ref CL.Data.Caching.CacheKeyWriter writer) => writer.WriteValue(value);
    }

    /// <summary>
    /// A value compared with or assigned to <paramref name="column"/>: the column's converter (or one registered
    /// for the value's type) produces the stored form, and enums without a converter are bound as numbers.
    /// </summary>
    public static SqlParameterValue ForColumn(object? value, CL.Data.Mapping.ColumnMap? column)
    {
        if (value is null) return new Boxed(null, column);
        // C# compiles enum comparisons as integer comparisons; give the column its enum value back.
        if (column is not null && column.ValueType.IsEnum && value.GetType() != column.ValueType && value is IConvertible)
            value = Enum.ToObject(column.ValueType, value);
        var converter = column?.Converter;
        if (converter is BuiltInConverter builtIn) value = builtIn.Coerce(value);
        if (converter is null || !converter.ModelType.IsInstanceOfType(value))
            if (!ValueConverters.TryGet(value.GetType(), out converter)) converter = BuiltInConverters.Raw(value.GetType());
        if (converter is not null) return new Boxed(converter.ToStoreObject(value), column);
        if (value is Enum e)
            return new Boxed(Convert.ChangeType(e, Enum.GetUnderlyingType(e.GetType()), System.Globalization.CultureInfo.InvariantCulture), column);
        return new Boxed(value, column);
    }

    private sealed class Boxed(object? value, CL.Data.Mapping.ColumnMap? column) : SqlParameterValue
    {
        public override object? BoxedValue => value;
        public override CL.Data.Mapping.ColumnMap? Column => column;
        public override DbParameter Create(ITypeMapper types, string name) => types.CreateParameter(name, value, column);
        internal override object StoreValue(ITypeMapper types) => types.GetStoreValue(value, column);
    }

    private sealed class Typed<T>(T value) : SqlParameterValue
    {
        public override object? BoxedValue => value;
        public override DbParameter Create(ITypeMapper types, string name)
        {
            if (value is null) return types.CreateParameter(name, value, null);
            if (ValueConverters.TryGet(typeof(T) == typeof(object) ? value.GetType() : typeof(T), out var converter)) return types.CreateParameter(name, converter.ToStoreObject(value), null);
            if (BuiltInConverters.Raw(value.GetType()) is { } builtIn) return types.CreateParameter(name, builtIn.ToStoreObject(value), null);
            // An enum without a converter is stored as its number, and not every driver accepts the enum itself.
            return value is Enum ? ForColumn(value, null).Create(types, name) : types.CreateParameter(name, value, null);
        }
        internal override void WriteKey(ref CL.Data.Caching.CacheKeyWriter writer) => writer.WriteValue(value);
    }
}

/// <summary>An identifier to splice into raw SQL, quoted by the dialect: <c>{Sql.Identifier(table)}</c>.</summary>
/// <param name="Name">The identifier.</param>
public readonly record struct SqlIdentifier(string Name)
{
    /// <summary>The schema of a table name (<see cref="Sql.Table"/>); null for a plain identifier.</summary>
    public string? Schema { get; init; }
}

/// <summary>Helpers for raw SQL.</summary>
public static class Sql
{
    /// <summary>An identifier quoted by the dialect when spliced into an interpolated SQL string.</summary>
    public static SqlIdentifier Identifier(string name) => new(name);

    /// <summary>
    /// A table name quoted by the dialect and qualified with <paramref name="schema"/> when one is given:
    /// <c>{Sql.Table("orders", "sales")}</c> becomes <c>"sales"."orders"</c>.
    /// </summary>
    public static SqlIdentifier Table(string name, string? schema) => new(name) { Schema = schema };

    /// <summary>
    /// A parenthesized list with one parameter per value, for <c>IN</c>:
    /// <c>$"SELECT * FROM users WHERE id IN {Sql.In(ids)}"</c> becomes <c>id IN (@p0, @p1, @p2)</c>. An empty list
    /// becomes <c>(NULL)</c>, so <c>IN</c> matches no row. <c>NOT IN</c> an empty list matches no row either (comparing
    /// with NULL is unknown in SQL): leave the predicate out when the list is empty. The statement's parameter limit
    /// still applies.
    /// </summary>
    public static SqlList In<T>(IEnumerable<T> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        List<SqlParameterValue> parameters = [];
        foreach (var value in values) parameters.Add(SqlParameterValue.Of(value));
        return new SqlList(parameters);
    }
}

/// <summary>A list of values for <c>IN</c> (see <see cref="Sql.In"/>).</summary>
public sealed class SqlList
{
    internal SqlList(List<SqlParameterValue> values) => Values = values;

    internal List<SqlParameterValue> Values { get; }
}

/// <summary>
/// Raw SQL with its parameters. Build it from an interpolated string: every hole becomes a bound parameter,
/// except <see cref="SqlIdentifier"/> holes, which become quoted identifiers, <see cref="SqlList"/> holes
/// (<see cref="Sql.In"/>), which become one parameter per value, and <see cref="SqlText"/> holes, whose text is spliced
/// in with its own parameters. Values are never spliced into the SQL text.
/// </summary>
/// <example><c>db.SqlQueryAsync&lt;User&gt;($"SELECT * FROM users WHERE email = {email}")</c></example>
[InterpolatedStringHandler]
public struct SqlText
{
    private List<Segment>? _segments;
    private List<SqlParameterValue>? _parameters;
    private readonly Func<SqlDialect, int, string>? _renderPrefix;

    // A provider can bind a reusable SQL template and still use the ordinary raw-SQL and batch pipelines.
    internal SqlText(Func<SqlDialect, int, string> renderPrefix, List<SqlParameterValue>? parameters)
    {
        _renderPrefix = renderPrefix;
        _parameters = parameters;
    }

    /// <summary>Creates the handler (called by the compiler).</summary>
    public SqlText(int literalLength, int formattedCount)
    {
        _segments = new List<Segment>(formattedCount * 2 + 1);
        _parameters = formattedCount == 0 ? null : new List<SqlParameterValue>(formattedCount);
    }

    /// <summary>Raw SQL with no parameters.</summary>
    public static SqlText Raw(string sql)
    {
        var text = new SqlText(sql.Length, 0);
        text.AppendLiteral(sql);
        return text;
    }

    /// <summary>Appends literal SQL (called by the compiler).</summary>
    public void AppendLiteral(string value) => (_segments ??= []).Add(new Segment(value, -1, null));

    /// <summary>Appends a value as a parameter (called by the compiler).</summary>
    public void AppendFormatted<T>(T value)
    {
        if (value is SqlIdentifier identifier)
        {
            (_segments ??= []).Add(new Segment(null, -1, identifier.Name, identifier.Schema));
            return;
        }
        if (value is SqlList list)
        {
            _segments ??= [];
            if (list.Values.Count == 0)
            {
                _segments.Add(new Segment(null, -1, null, EmptyList: true));
                return;
            }
            _parameters ??= [];
            _segments.Add(new Segment("(", -1, null));
            for (var i = 0; i < list.Values.Count; i++)
            {
                if (i > 0) _segments.Add(new Segment(", ", -1, null));
                _parameters.Add(list.Values[i]);
                _segments.Add(new Segment(null, _parameters.Count - 1, null));
            }
            _segments.Add(new Segment(")", -1, null));
            return;
        }
        if (value is SqlText nested)
        {
            // A fragment built elsewhere: its text is spliced in and its values stay parameters, renumbered after ours.
            if (nested._renderPrefix is not null) throw new NotSupportedException("A provider SQL template cannot be nested in another statement.");
            var offset = _parameters?.Count ?? 0;
            if (nested._parameters is { Count: > 0 }) (_parameters ??= []).AddRange(nested._parameters);
            foreach (var segment in nested._segments ?? [])
                (_segments ??= []).Add(segment.Parameter >= 0 ? segment with { Parameter = segment.Parameter + offset } : segment);
            return;
        }
        (_parameters ??= []).Add(SqlParameterValue.Of(value));
        (_segments ??= []).Add(new Segment(null, _parameters.Count - 1, null));
    }

    /// <summary>Parameters in order.</summary>
    public readonly IReadOnlyList<SqlParameterValue> Parameters => _parameters ?? [];

    /// <summary>Renders the SQL text for <paramref name="dialect"/>, with placeholders <c>@p0</c>, <c>@p1</c>, ...</summary>
    public readonly string Render(SqlDialect dialect) => Render(dialect, 0);

    /// <summary>Renders the SQL text with placeholders numbered from <paramref name="parameterOffset"/> (batches).</summary>
    public readonly string Render(SqlDialect dialect, int parameterOffset)
    {
        var prefix = _renderPrefix?.Invoke(dialect, parameterOffset);
        if (_segments is null) return prefix ?? "";
        if (prefix is null && _segments.Count == 1 && _segments[0].Literal is { } only) return only;
        var sb = new StringBuilder();
        sb.Append(prefix);
        foreach (var segment in _segments)
        {
            if (segment.Literal is not null) sb.Append(segment.Literal);
            else if (segment.EmptyList) sb.Append(dialect.EmptyListSql);
            else if (segment.Identifier is not null)
                sb.Append(segment.Schema is null ? dialect.QuoteIdentifier(segment.Identifier) : dialect.QuoteTable(segment.Identifier, segment.Schema));
            else sb.Append(dialect.ParameterName(parameterOffset + segment.Parameter));
        }
        return sb.ToString();
    }

    private readonly record struct Segment(string? Literal, int Parameter, string? Identifier, string? Schema = null, bool EmptyList = false);
}
