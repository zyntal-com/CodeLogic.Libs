using CL.Data.Mapping;

namespace CL.Data;

/// <summary>
/// Maps a class hierarchy to one table (table per hierarchy). Put it, with <c>[Table]</c>, on the base class, and list
/// every concrete type with <see cref="DerivedTypeAttribute{T}"/>. The base class's own rows need it listed too.
/// <c>Query&lt;Base&gt;()</c> returns each row as the type its discriminator names; <c>Query&lt;Derived&gt;()</c> reads
/// the rows of that type and of the listed types derived from it; an insert writes the discriminator. The table has the
/// columns of every type; a column that not every type has allows NULL. Sync or migrate the base type.
/// </summary>
/// <example>
/// <code>
/// [Table, Discriminator(nameof(Kind)), DerivedType&lt;Dog&gt;("dog"), DerivedType&lt;Cat&gt;("cat")]
/// public abstract class Pet { [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; } public string Kind { get; set; } = ""; }
/// public sealed class Dog : Pet { public bool Barks { get; set; } }
/// public sealed class Cat : Pet { public int Lives { get; set; } }
/// </code>
/// </example>
/// <param name="property">The mapped property that holds the discriminator (a string, a whole number or an enum).</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class DiscriminatorAttribute(string property) : Attribute
{
    /// <summary>The mapped property that holds the discriminator.</summary>
    public string Property { get; } = property;
}

/// <summary>A concrete type of a <see cref="DiscriminatorAttribute"/> hierarchy and its discriminator value; see
/// <see cref="DerivedTypeAttribute{T}"/>.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public abstract class DerivedTypeAttribute : Attribute
{
    private protected DerivedTypeAttribute(object value) => Value = value ?? throw new ArgumentNullException(nameof(value));

    /// <summary>The discriminator value stored for rows of <see cref="Type"/>.</summary>
    public object Value { get; }

    /// <summary>The concrete type.</summary>
    public abstract Type Type { get; }

    /// <summary>Creates the typed member (no reflection: the type is a generic argument).</summary>
    internal abstract HierarchyMember CreateMember();
}

/// <summary>
/// Lists <typeparamref name="T"/> as a concrete type of the hierarchy on whose base class it is put, stored with the
/// discriminator <paramref name="value"/>. A generic attribute, so the mapping needs no reflection over types.
/// </summary>
/// <typeparam name="T">The concrete type (the base class itself when its own rows exist).</typeparam>
/// <param name="value">The discriminator value (a constant of the discriminator property's type, or its enum member).</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class DerivedTypeAttribute<T>(object value) : DerivedTypeAttribute(value) where T : class
{
    /// <inheritdoc />
    public override Type Type => typeof(T);

    /// <inheritdoc />
    internal override HierarchyMember CreateMember() => new HierarchyMember<T>(Value);
}
