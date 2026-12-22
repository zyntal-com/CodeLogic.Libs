using CL.Data;
using CL.Data.Configuration;
using CL.Data.Mapping;
using CL.Data.Mapping.Conversion;
using Xunit;

namespace Data.Tests.Mapping;

/// <summary>
/// The part of the locked type contract (docs/libs/data/stored-types.md) that needs no database. Never change an expected
/// value here: a failure means stored data or compiled applications would get another meaning.
/// </summary>
public sealed class StoredTypeContractTests
{
    [Fact]
    public void DataType_numbers_never_change()
    {
        string[] locked =
        [
            "Unspecified", "Boolean", "TinyInt", "SmallInt", "Int", "BigInt", "Decimal", "Real", "Double", "String", "FixedString", "Text",
            "Binary", "FixedBinary", "Blob", "Guid", "Date", "Time", "DateTime", "DateTimeOffset", "Interval", "Json", "Xml", "RowVersion",
            "Geometry", "Geography",
        ];
        for (var i = 0; i < locked.Length; i++) Assert.Equal(locked[i], ((DataType)i).ToString());   // new members go after the last one
    }

    [Theory]
    [InlineData(typeof(bool), DataType.Boolean)]
    [InlineData(typeof(byte), DataType.TinyInt)]
    [InlineData(typeof(sbyte), DataType.TinyInt)]
    [InlineData(typeof(short), DataType.SmallInt)]
    [InlineData(typeof(ushort), DataType.SmallInt)]
    [InlineData(typeof(int), DataType.Int)]
    [InlineData(typeof(uint), DataType.Int)]
    [InlineData(typeof(long), DataType.BigInt)]
    [InlineData(typeof(ulong), DataType.BigInt)]
    [InlineData(typeof(decimal), DataType.Decimal)]
    [InlineData(typeof(float), DataType.Real)]
    [InlineData(typeof(double), DataType.Double)]
    [InlineData(typeof(string), DataType.String)]
    [InlineData(typeof(char), DataType.FixedString)]
    [InlineData(typeof(byte[]), DataType.Blob)]
    [InlineData(typeof(Guid), DataType.Guid)]
    [InlineData(typeof(DateOnly), DataType.Date)]
    [InlineData(typeof(TimeOnly), DataType.Time)]
    [InlineData(typeof(TimeSpan), DataType.Interval)]
    [InlineData(typeof(DateTime), DataType.DateTime)]
    [InlineData(typeof(DateTimeOffset), DataType.DateTimeOffset)]
    [InlineData(typeof(DayOfWeek), DataType.Int)]
    [InlineData(typeof(int?), DataType.Int)]
    [InlineData(typeof(Uri), DataType.Unspecified)]
    public void Inferred_types_never_change(Type type, DataType expected) => Assert.Equal(expected, DataTypeInference.Infer(type));

    [Fact]
    public void Defaults_that_shape_columns_never_change()
    {
        Assert.Equal(255, new DataConnectionConfig().DefaultStringSize);
        Assert.Equal(NamingPolicy.AsIs, new DataConnectionConfig().NamingPolicy);
        Assert.Equal(("utf8mb4", "utf8mb4_unicode_ci", "InnoDB"), (new MySqlOptions().CharacterSet, new MySqlOptions().Collation, new MySqlOptions().DefaultEngine));
    }

    public static TheoryData<object, object> Readable => new()
    {
        { 1L, true }, { 0, false }, { "1", true }, { "true", true },
        { new Guid("00112233-4455-6677-8899-aabbccddeeff").ToByteArray(), new Guid("00112233-4455-6677-8899-aabbccddeeff") },
        { "00112233-4455-6677-8899-aabbccddeeff", new Guid("00112233-4455-6677-8899-aabbccddeeff") },
        { new DateTime(2026, 3, 4, 5, 6, 7), new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero) },
        { "2026-03-04 05:06:07.1234567+00:00", new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero).AddTicks(1234567) },
        { "2026-03-04 05:06:07", new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc) },
        { "2026-03-04", new DateOnly(2026, 3, 4) }, { new DateTime(2026, 3, 4), new DateOnly(2026, 3, 4) },
        { "01:02:03", new TimeOnly(1, 2, 3) }, { new TimeSpan(1, 2, 3), new TimeOnly(1, 2, 3) },
        { "1.01:00:00", TimeSpan.FromHours(25) }, { 900000000000L, TimeSpan.FromHours(25) },
        { 1, DayOfWeek.Monday }, { "monday", DayOfWeek.Monday },
        { 0.1d, 0.1m }, { 0.1f, 0.1m }, { "A", 'A' }, { "", ' ' },
        { "text"u8.ToArray(), "text" }, { "text", "text"u8.ToArray() },
    };

    [Theory]
    [MemberData(nameof(Readable))]
    public void Every_stored_form_stays_readable(object stored, object expected)
    {
        var read = ValueConversion.FromDb(stored, expected.GetType());
        Assert.Equal(expected, read);
        if (expected is DateTime) Assert.Equal(DateTimeKind.Utc, ((DateTime)read!).Kind);
    }

    [Fact]
    public void Converters_store_the_same_value_for_ever()
    {
        Assert.Equal("Monday", new EnumToStringConverter<DayOfWeek>().ToStore(DayOfWeek.Monday));
        Assert.Equal(DayOfWeek.Monday, new EnumToStringConverter<DayOfWeek>().FromStore("monday"));
        Assert.Equal(900000000000L, new TimeSpanTicksConverter().ToStore(TimeSpan.FromHours(25)));
        Assert.Equal("00112233-4455-6677-8899-aabbccddeeff", new GuidToStringConverter().ToStore(new Guid("00112233-4455-6677-8899-AABBCCDDEEFF")));
        Assert.Equal((DataType.String, DataType.BigInt, DataType.String),
            (new EnumToStringConverter<DayOfWeek>().StoreDataType, new TimeSpanTicksConverter().StoreDataType, new GuidToStringConverter().StoreDataType));
    }

    [Fact]
    public void A_Guid_with_a_text_data_type_is_refused()
    {
        var column = GeneratedMapping.Column("Value", typeof(Guid), false, [new ColumnAttribute { DataType = DataType.FixedString, Size = 36 }]);
        var error = Assert.Throws<InvalidOperationException>(() => EntityMap.Create(typeof(object), new TableAttribute(), [column]));   // data.validation to the caller
        Assert.Contains(nameof(GuidToStringConverter), error.Message);
    }

    public static TheoryData<Type> Unsupported => [typeof(object), typeof(Type), typeof(Action), typeof(Stream), typeof(List<Stream>), typeof(int[,]), typeof(StoredTypeContractTests)];

    [Theory]
    [MemberData(nameof(Unsupported))]
    public void A_type_that_cannot_be_stored_is_refused(Type type)
    {
        var error = Assert.Throws<InvalidOperationException>(() => EntityMap.Create(typeof(object), new TableAttribute(), [GeneratedMapping.Column("Value", type, true, [])]));
        Assert.Contains("cannot store", error.Message);

        // Not a table: a row that is only read may have such a property. A native type leaves it to the driver.
        EntityMap.Create(typeof(object), null, [GeneratedMapping.Column("Value", type, true, [])]);
        EntityMap.Create(typeof(object), new TableAttribute(), [GeneratedMapping.Column("Value", type, true, [new PostgresColumnAttribute { Type = "hstore" }])]);
    }

    [Fact]
    public void A_data_type_that_does_not_fit_the_stored_form_is_refused()
    {
        ColumnMap Column(Type type, DataType dataType) => GeneratedMapping.Column("Value", type, true, [new ColumnAttribute { DataType = dataType }]);
        Assert.Throws<InvalidOperationException>(() => EntityMap.Create(typeof(object), new TableAttribute(), [Column(typeof(Int128), DataType.String)]));
        Assert.Throws<InvalidOperationException>(() => EntityMap.Create(typeof(object), new TableAttribute(), [Column(typeof(Uri), DataType.Blob)]));
        EntityMap.Create(typeof(object), new TableAttribute(), [Column(typeof(Uri), DataType.Text)]);
        EntityMap.Create(typeof(object), new TableAttribute(), [Column(typeof(List<int>), DataType.Text)]);
    }

    [Fact]
    public void A_registered_converter_wins_over_the_built_in_form()
    {
        ValueConverters.Register(new HostConverter());
        try
        {
            Assert.IsType<HostConverter>(GeneratedMapping.Column("Value", typeof(System.Net.Mail.MailAddress), true, []).Converter);
        }
        finally
        {
            ValueConverters.Unregister(typeof(System.Net.Mail.MailAddress));
        }
    }

    private sealed class HostConverter : ValueConverter<System.Net.Mail.MailAddress, string>
    {
        public override string ToStore(System.Net.Mail.MailAddress value) => value.Address;
        public override System.Net.Mail.MailAddress FromStore(string value) => new(value);
    }
}
