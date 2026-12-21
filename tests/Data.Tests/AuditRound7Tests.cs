using CL.Data;
using CL.Data.Errors;
using CL.Data.Mapping;
using CL.Data.Query;
using Xunit;

namespace Data.Tests;

/// <summary>Unit tests for the seventh audit.</summary>
public sealed class AuditRound7Tests
{
    [Table(Name = "r7_collide")]
    private sealed class Collide
    {
        [Column(Primary = true)] public int Id { get; set; }
        public string? UserId { get; set; }
        [Column(Name = "UserId")] public string? Legacy { get; set; }
    }

    [Fact]
    public void A_named_column_that_meets_a_property_name_is_a_mapping_error()
    {
        var mapped = EntityAccessorRegistry.Get<Collide>();
        Assert.Equal(DataErrors.ValidationCode, mapped.Error?.Code);
        Assert.Contains("'UserId' is used by", mapped.Error!.Details);
    }

    [Theory]
    [InlineData(typeof(int), "text")]        // text where a number sorts
    [InlineData(typeof(Guid), 5)]
    [InlineData(typeof(string), true)]
    public void A_cursor_carrying_another_type_is_invalid(Type column, object forged)
    {
        var token = CursorToken.Encode("f", [forged]);
        Assert.Equal(DataErrors.InvalidCursorCode, CursorToken.Decode(token, "f", [column]).Error?.Code);
    }

    [Fact]
    public void A_cursor_of_the_right_types_still_decodes()
    {
        object?[] values = [5, "a", Guid.Empty, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), null, 2.5m];
        Type[] types = [typeof(int), typeof(string), typeof(Guid), typeof(DateTime), typeof(int?), typeof(decimal)];
        Assert.Equal(values, CursorToken.Decode(CursorToken.Encode("f", values), "f", types).ValueOrThrow());
    }
}
