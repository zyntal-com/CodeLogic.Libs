using CL.Data;

namespace Tutorial;

#region status
/// <summary>Where a product is in its life cycle. Stored as its integer value.</summary>
public enum ProductStatus
{
    /// <summary>Not yet for sale.</summary>
    Draft,
    /// <summary>For sale.</summary>
    Active,
    /// <summary>No longer sold.</summary>
    Retired,
}
#endregion

#region category
/// <summary>A product category.</summary>
[Table(Name = "tut_categories")]
public sealed partial class Category
{
    /// <summary>Generated key.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Unique display name.</summary>
    [Column(Size = 50, Unique = true)] public string Name { get; set; } = "";
}
#endregion

#region product
/// <summary>A product with audit columns, a concurrency token and soft delete.</summary>
[Table(Name = "tut_products")]
public sealed partial class Product
{
    /// <summary>Generated key.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Unique stock-keeping unit.</summary>
    [Column(Size = 32, Unique = true)] public string Sku { get; set; } = "";
    /// <summary>Display name.</summary>
    [Column(Size = 100)] public string Name { get; set; } = "";
    /// <summary>Category; a foreign key that schema sync creates.</summary>
    [ForeignKey<Category>(nameof(Category.Id))] public long CategoryId { get; set; }
    /// <summary>Unit price, DECIMAL(10,2).</summary>
    [Column(Precision = 10, Scale = 2)] public decimal Price { get; set; }
    /// <summary>Units on hand.</summary>
    public int Stock { get; set; }
    /// <summary>Life-cycle state, indexed.</summary>
    [Index] public ProductStatus Status { get; set; } = ProductStatus.Active;
    /// <summary>Optional long text; nullable reference types become NULL columns.</summary>
    public string? Description { get; set; }
    /// <summary>Set on insert (UTC).</summary>
    [CreatedAt] public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Set on insert and every update (UTC).</summary>
    [UpdatedAt] public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>Incremented on every update; a stale value fails with data.concurrency.</summary>
    [ConcurrencyToken] public int Version { get; set; }
    /// <summary>Set by DeleteAsync instead of removing the row.</summary>
    [SoftDelete] public DateTimeOffset? DeletedAt { get; set; }
}
#endregion

#region customer
/// <summary>A customer; CreatedBy comes from DatabaseOptions.UserAccessor.</summary>
[Table(Name = "tut_customers")]
public sealed partial class Customer
{
    /// <summary>Generated key.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Full name.</summary>
    [Column(Size = 100)] public string Name { get; set; } = "";
    /// <summary>Unique e-mail address.</summary>
    [Column(Size = 200, Unique = true)] public string Email { get; set; } = "";
    /// <summary>City, when known.</summary>
    [Column(Size = 100)] public string? City { get; set; }
    /// <summary>The user who created the row.</summary>
    [CreatedBy, Column(Size = 50)] public string? CreatedBy { get; set; }
}
#endregion

#region order
/// <summary>An order placed by a customer.</summary>
[Table(Name = "tut_orders")]
public sealed partial class Order
{
    /// <summary>Generated key.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>The customer who placed the order.</summary>
    [ForeignKey<Customer>(nameof(Customer.Id))] public long CustomerId { get; set; }
    /// <summary>When the order was placed.</summary>
    public DateTimeOffset PlacedAt { get; set; }
    /// <summary>Order total.</summary>
    [Column(Precision = 12, Scale = 2)] public decimal Total { get; set; }
}

/// <summary>One product on an order.</summary>
[Table(Name = "tut_order_lines")]
[CompositeIndex("ix_tut_lines_order_product", nameof(OrderId), nameof(ProductId), Unique = true)]
public sealed partial class OrderLine
{
    /// <summary>Generated key.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>The order.</summary>
    [ForeignKey<Order>(nameof(Order.Id))] public long OrderId { get; set; }
    /// <summary>The product.</summary>
    [ForeignKey<Product>(nameof(Product.Id))] public long ProductId { get; set; }
    /// <summary>Units ordered.</summary>
    public int Quantity { get; set; }
    /// <summary>Price per unit when ordered.</summary>
    [Column(Precision = 10, Scale = 2)] public decimal UnitPrice { get; set; }
}
#endregion

#region stats
/// <summary>A counter row per page and day, written with upserts.</summary>
[Table(Name = "tut_page_hits")]
public sealed partial class PageHits
{
    /// <summary>Page path; first part of the composite key.</summary>
    [Column(Primary = true, KeyOrder = 1, Size = 200)] public string Page { get; set; } = "";
    /// <summary>Day (UTC, yyyy-MM-dd); second part of the composite key.</summary>
    [Column(Primary = true, KeyOrder = 2, Size = 10)] public string Day { get; set; } = "";
    /// <summary>Hits counted.</summary>
    public long Hits { get; set; }
}
#endregion

#region note
/// <summary>A per-tenant note: reads are filtered and writes stamped with the current tenant.</summary>
[Table(Name = "tut_notes")]
public sealed partial class Note
{
    /// <summary>Generated key.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Owning tenant.</summary>
    [TenantKey, Column(Size = 40)] public string TenantId { get; set; } = "";
    /// <summary>Note text.</summary>
    [Column(Size = 500)] public string Text { get; set; } = "";
}
#endregion

#region job
/// <summary>States of a queued job.</summary>
public enum JobState
{
    /// <summary>Waiting to run.</summary>
    Pending,
    /// <summary>Claimed by a worker.</summary>
    Running,
    /// <summary>Finished.</summary>
    Done,
}

/// <summary>A queued job that workers claim with a locking set-based update.</summary>
[Table(Name = "tut_jobs")]
public sealed partial class Job
{
    /// <summary>Generated key.</summary>
    [Column(Primary = true, AutoIncrement = true)] public long Id { get; set; }
    /// <summary>Job kind.</summary>
    [Column(Size = 50)] public string Kind { get; set; } = "";
    /// <summary>Current state.</summary>
    public JobState State { get; set; }
}
#endregion
