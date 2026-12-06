using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using CL.Data.Errors;
using CL.Data.Mapping;
using CL.Data.Mapping.Conversion;
using CL.Data.Sql;
using CL.Data.Translation;
using CodeLogic.Core.Results;

namespace CL.Data.Query;

/// <summary>
/// A translated projection: the SQL columns to select and how to build a <typeparamref name="TResult"/> from a row.
/// Supports a scalar (<c>x =&gt; x.Name</c>), a constructor (<c>x =&gt; new { x.Id, Total = x.Price * x.Stock }</c>, records)
/// and a member initializer (<c>x =&gt; new Dto { Id = x.Id }</c>). Rows are built with the constructor and property
/// setters named in the expression, so no extra reflection metadata is needed (Native AOT safe).
/// </summary>
internal sealed class ProjectionPlan<TResult>
{
    private enum Shape { Scalar, Construct }

    private readonly Shape _shape;
    private readonly ConstructorInfo? _ctor;
    private readonly int _ctorArgs;
    private readonly MemberInfo[] _members;
    private readonly Type[] _types;
    private readonly ValueConverter?[] _converters;
    private readonly Func<DbDataReader, TResult>? _compiled;

    private ProjectionPlan(Shape shape, IReadOnlyList<ProjectionItem> columns, ConstructorInfo? ctor, int ctorArgs, MemberInfo[] members,
        Type[] types, ValueConverter?[] converters)
    {
        _shape = shape;
        Columns = columns;
        _ctor = ctor;
        _ctorArgs = ctorArgs;
        _members = members;
        _types = types;
        _converters = converters;
        _compiled = ProjectionMaterializers.For<TResult>(shape == Shape.Scalar, ctor, ctorArgs, members, types, converters);
    }

    /// <summary>Projected columns, aliased <c>c0</c>, <c>c1</c>, ...</summary>
    public IReadOnlyList<ProjectionItem> Columns { get; }

    /// <summary>Translates <paramref name="selector"/> with <paramref name="scope"/>.</summary>
    public static Result<ProjectionPlan<TResult>> Create(LambdaExpression selector, TranslationScope scope)
    {
        var body = selector.Body;
        List<Expression> parts = [];
        List<MemberInfo> members = [];
        ConstructorInfo? ctor = null;
        var ctorArgs = 0;
        Shape shape;

        switch (body)
        {
            case NewExpression @new when @new.Constructor is not null:
                shape = Shape.Construct;
                ctor = @new.Constructor;
                parts.AddRange(@new.Arguments);
                ctorArgs = @new.Arguments.Count;
                break;
            case MemberInitExpression init when init.NewExpression.Constructor is not null:
                shape = Shape.Construct;
                ctor = init.NewExpression.Constructor;
                parts.AddRange(init.NewExpression.Arguments);
                ctorArgs = init.NewExpression.Arguments.Count;
                foreach (var binding in init.Bindings)
                {
                    if (binding is not MemberAssignment assignment)
                        return DataErrors.TranslationFailed($"Projection binding '{binding.Member.Name}' must be a simple assignment.");
                    parts.Add(assignment.Expression);
                    members.Add(assignment.Member);
                }
                break;
            case NewExpression or MemberInitExpression:
                return DataErrors.TranslationFailed("A projection must call a constructor.");
            default:
                shape = Shape.Scalar;
                parts.Add(body);
                break;
        }

        List<ProjectionItem> columns = [];
        var types = new Type[parts.Count];
        var converters = new ValueConverter?[parts.Count];
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if (part is NewExpression or MemberInitExpression)
                return DataErrors.TranslationFailed("Nested objects in a projection are not supported; project flat values.", part.ToString());
            var translated = SqlTranslator.TranslateValue(part, scope);
            if (translated.IsFailure) return translated.Error!;
            columns.Add(new ProjectionItem(translated.Value!, "c" + i));
            types[i] = part.Type;
            converters[i] = SourceColumn(part, scope)?.Converter;
        }

        return new ProjectionPlan<TResult>(shape, columns, ctor, ctorArgs, members.ToArray(), types, converters);
    }

    /// <summary>Builds the result for the current row (columns in projection order).</summary>
    public TResult Materialize(DbDataReader reader)
    {
        if (_compiled is { } compiled) return compiled(reader);
        if (_shape == Shape.Scalar) return (TResult)Read(reader, 0)!;

        var args = new object?[_ctorArgs];
        for (var i = 0; i < _ctorArgs; i++) args[i] = Read(reader, i);
        var result = _ctor!.Invoke(args);
        for (var m = 0; m < _members.Length; m++)
        {
            var value = Read(reader, _ctorArgs + m);
            switch (_members[m])
            {
                case PropertyInfo property: property.SetValue(result, value); break;
                case FieldInfo field: field.SetValue(result, value); break;
            }
        }
        return (TResult)result;
    }

    private object? Read(DbDataReader reader, int ordinal)
    {
        var type = _types[ordinal];
        if (reader.IsDBNull(ordinal))
        {
            return type.IsValueType && Nullable.GetUnderlyingType(type) is null
                ? throw new InvalidCastException($"Projected value {ordinal} is NULL but {type.Name} is not nullable.")
                : null;
        }

        var raw = reader.GetValue(ordinal);
        var converter = _converters[ordinal] ?? (ValueConverters.TryGet(type, out var registered) ? registered : null);
        return converter is not null
            ? converter.FromStoreObject(ValueConversion.FromDb(raw, converter.StoreType)!)
            : ValueConversion.FromDb(raw, Nullable.GetUnderlyingType(type) ?? type);
    }

    private static ColumnMap? SourceColumn(Expression part, TranslationScope scope)
    {
        while (part is UnaryExpression { NodeType: ExpressionType.Convert } convert) part = convert.Operand;
        return part is MemberExpression { Expression: ParameterExpression parameter } member
            ? scope.TableOf(parameter)?.Map.FindProperty(member.Member.Name)
            : null;
    }
}

/// <summary>
/// Compiled row builders for projections, kept per result shape (constructor, members, value types, column converters): a
/// projection's lambda is a new expression tree on every call, but what it constructs is the same. A compiled builder
/// reads each value with its own type, calls the constructor and sets the members directly: no boxing, no argument array
/// and no reflection per row. Where code cannot be generated at run time (Native AOT) there is none and
/// <see cref="ProjectionPlan{TResult}"/> builds rows by reflection, as before.
/// </summary>
internal static class ProjectionMaterializers
{
    private const int Capacity = 256;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Key, Delegate?> Compiled = new();

    private static readonly MethodInfo ReadMethod =
        typeof(ProjectionMaterializers).GetMethod(nameof(Read), BindingFlags.Static | BindingFlags.NonPublic)!;

    public static Func<DbDataReader, TResult>? For<TResult>(bool scalar, ConstructorInfo? ctor, int ctorArgs, MemberInfo[] members, Type[] types,
        ValueConverter?[] converters)
    {
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported || !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled)
            return null;
        var key = new Key(typeof(TResult), ctor, members, types, converters);
        if (Compiled.TryGetValue(key, out var known)) return (Func<DbDataReader, TResult>?)known;
        if (Compiled.Count >= Capacity) return null;

        Func<DbDataReader, TResult>? built;
        try
        {
            built = Build<TResult>(scalar, ctor, ctorArgs, members, types, converters);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or MemberAccessException)
        {
            built = null;   // a shape the expression compiler refuses: rows are built by reflection
        }
        Compiled.TryAdd(key, built);
        return built;
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050",
        Justification = "Only reached when RuntimeFeature.IsDynamicCodeSupported; otherwise rows are built by reflection.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2060",
        Justification = "Read<T> has no annotated type parameters and is referenced directly.")]
    private static Func<DbDataReader, TResult> Build<TResult>(bool scalar, ConstructorInfo? ctor, int ctorArgs, MemberInfo[] members, Type[] types,
        ValueConverter?[] converters)
    {
        var reader = Expression.Parameter(typeof(DbDataReader), "reader");
        Expression Value(int ordinal) => Expression.Call(ReadMethod.MakeGenericMethod(types[ordinal]), reader, Expression.Constant(ordinal),
            Expression.Constant(converters[ordinal], typeof(ValueConverter)));

        Expression body;
        if (scalar)
        {
            body = Value(0);
        }
        else
        {
            var args = new Expression[ctorArgs];
            for (var i = 0; i < ctorArgs; i++) args[i] = Value(i);
            var created = Expression.New(ctor!, args);
            if (members.Length == 0)
            {
                body = created;
            }
            else
            {
                var bindings = new MemberBinding[members.Length];
                for (var m = 0; m < members.Length; m++) bindings[m] = Expression.Bind(members[m], Value(ctorArgs + m));
                body = Expression.MemberInit(created, bindings);
            }
        }
        if (body.Type != typeof(TResult)) body = Expression.Convert(body, typeof(TResult));
        return Expression.Lambda<Func<DbDataReader, TResult>>(body, reader).Compile();
    }

    /// <summary>One projected value, exactly as <see cref="ProjectionPlan{TResult}"/> reads it by reflection.</summary>
    private static T Read<T>(DbDataReader reader, int ordinal, ValueConverter? columnConverter)
    {
        // A column's own converter, and dates (which the boxed path normalizes to UTC), are read the general way.
        if (columnConverter is null && typeof(T) != typeof(DateTime) && typeof(T) != typeof(DateTime?))
        {
            if (ValueReader<T>.TryRead(reader, ordinal, out var value)) return value;
            return default(T) is null ? default! : throw NullValue(ordinal, typeof(T));
        }

        if (reader.IsDBNull(ordinal)) return default(T) is null ? default! : throw NullValue(ordinal, typeof(T));
        var raw = reader.GetValue(ordinal);
        var converter = columnConverter ?? (ValueConverters.TryGet(typeof(T), out var registered) ? registered : null);
        return (T)(converter is not null
            ? converter.FromStoreObject(ValueConversion.FromDb(raw, converter.StoreType)!)
            : ValueConversion.FromDb(raw, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T)))!;
    }

    private static InvalidCastException NullValue(int ordinal, Type type) =>
        new($"Projected value {ordinal} is NULL but {type.Name} is not nullable.");

    private sealed class Key(Type result, ConstructorInfo? ctor, MemberInfo[] members, Type[] types, ValueConverter?[] converters) : IEquatable<Key>
    {
        private readonly int _hash = Hash(result, ctor, members, types);

        public bool Equals(Key? other)
        {
            if (other is null || _hash != other._hash || result != other.Result || !Equals(ctor, other.Ctor)) return false;
            if (members.Length != other.Members.Length || types.Length != other.Types.Length) return false;
            for (var i = 0; i < members.Length; i++) if (!members[i].Equals(other.Members[i])) return false;
            for (var i = 0; i < types.Length; i++)
                if (types[i] != other.Types[i] || !ReferenceEquals(converters[i], other.Converters[i])) return false;
            return true;
        }

        private Type Result => result;
        private ConstructorInfo? Ctor => ctor;
        private MemberInfo[] Members => members;
        private Type[] Types => types;
        private ValueConverter?[] Converters => converters;

        public override bool Equals(object? obj) => Equals(obj as Key);

        public override int GetHashCode() => _hash;

        private static int Hash(Type result, ConstructorInfo? ctor, MemberInfo[] members, Type[] types)
        {
            var hash = new HashCode();
            hash.Add(result);
            hash.Add(ctor);
            foreach (var member in members) hash.Add(member);
            foreach (var type in types) hash.Add(type);
            return hash.ToHashCode();
        }
    }
}
