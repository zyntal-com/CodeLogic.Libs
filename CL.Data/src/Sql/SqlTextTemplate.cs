using System.Text;
using CL.Data.Providers;

namespace CL.Data.Sql;

/// <summary>A parameterized SQL template. It contains command text and parameter positions, and can be shared across threads.</summary>
public sealed class SqlTextTemplate
{
    private readonly CompositeFormat _format;
    private readonly SqlDialect _dialect;
    private readonly string _sql;
    private readonly Func<SqlDialect, int, string> _render;

    /// <summary>Parses a constant composite SQL format and renders its numbered parameter placeholders once.</summary>
    public SqlTextTemplate(DataProvider provider, string format)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _dialect = provider.Dialect;
        _format = CompositeFormat.Parse(format);
        if (_format.MinimumArgumentCount > provider.Capabilities.ParameterLimit)
            throw new FormatException("SQL template exceeds the provider's parameter limit.");
        _sql = RenderFormat(_dialect, 0);
        _render = Render;
    }

    /// <summary>Creates a command for the ordinary CL.Data raw-SQL APIs. Each numbered hole binds a scalar value.</summary>
    public SqlText Bind(params ReadOnlySpan<object?> values)
    {
        if (values.Length != _format.MinimumArgumentCount)
            throw new ArgumentException($"Expected {_format.MinimumArgumentCount} SQL arguments, received {values.Length}.", nameof(values));
        if (values.IsEmpty) return new SqlText(_render, null);
        var parameters = new List<SqlParameterValue>(values.Length);
        foreach (var value in values)
        {
            if (value is SqlIdentifier)
                throw new ArgumentException("SQL templates accept scalar values. Declare identifiers in the template.", nameof(values));
            parameters.Add(SqlParameterValue.ForColumn(value, null));
        }
        return new SqlText(_render, parameters);
    }

    private string Render(SqlDialect dialect, int offset) =>
        offset == 0 && ReferenceEquals(dialect, _dialect) ? _sql : RenderFormat(dialect, offset);

    private string RenderFormat(SqlDialect dialect, int offset)
    {
        var names = new object?[_format.MinimumArgumentCount];
        for (int i = 0; i < names.Length; i++) names[i] = dialect.ParameterName(offset + i);
        return string.Format(null, _format, names);
    }
}
