namespace CL.Data;

/// <summary>Marks provider-specific SQL-only query functions that must never be evaluated on the client.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class SqlQueryMarkerAttribute : Attribute;
