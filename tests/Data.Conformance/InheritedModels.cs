using CL.Data;

namespace Data.Conformance;

/// <summary>A base class that carries mapping: an init-only key part, a class-level index and attributes on virtual properties.</summary>
[CompositeIndex("ix_conf_inherited_tenant_code", nameof(TenantId), nameof(Code), Unique = true)]
public abstract class InheritedEntityBase
{
    /// <summary>Key; the entity overrides it without repeating the attribute.</summary>
    [Column(Primary = true)] public virtual long Id { get; init; }
    /// <summary>Init-only and not overridden: its setter exists on this class only.</summary>
    public int TenantId { get; init; }
    /// <summary>Sized on the base property.</summary>
    [Column(Size = 40)] public virtual string Code { get; set; } = "";
    /// <summary>Ignored on the base property.</summary>
    [Ignore] public virtual string? Scratch { get; set; }
}

/// <summary>An entity whose key, index and column settings come from <see cref="InheritedEntityBase"/>.</summary>
[Table(Name = "conf_inherited")]
[CompositeIndex("ix_conf_inherited_name", nameof(Name))]
public sealed class InheritedUser : InheritedEntityBase
{
    /// <inheritdoc />
    public override long Id { get; init; }
    /// <inheritdoc />
    public override string Code { get; set; } = "";
    /// <inheritdoc />
    public override string? Scratch { get; set; }
    /// <summary>Declared here.</summary>
    public string Name { get; init; } = "";
}

/// <summary>A generic base class with an init-only key.</summary>
/// <typeparam name="TKey">Key type.</typeparam>
public abstract class KeyedEntityBase<TKey>
{
    /// <summary>Key.</summary>
    [Column(Primary = true)] public TKey Id { get; init; } = default!;
}

// Generated code cannot call an init-only setter declared in a generic base type: the type is mapped by reflection (CLD001).
#pragma warning disable CLD001
/// <summary>An entity with an init-only key from a generic base class.</summary>
[Table(Name = "conf_inherited_keyed")]
public sealed class KeyedUser : KeyedEntityBase<long>
{
    /// <summary>Name.</summary>
    public string Name { get; set; } = "";
}
#pragma warning restore CLD001
