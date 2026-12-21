using System.Collections.Immutable;
using CL.Data.Generator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Data.Generator.Tests;

/// <summary>Members and attributes an entity inherits are generated the way reflection mapping reads them.</summary>
public sealed class InheritedMemberTests
{
    private static readonly ImmutableArray<MetadataReference> References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(p) is "mscorlib.dll" or "netstandard.dll")
            .Select(p => MetadataReference.CreateFromFile(p)),
        MetadataReference.CreateFromFile(typeof(CL.Data.TableAttribute).Assembly.Location),
    ];

    private static Dictionary<string, string> Generate(string source)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create("Gen", [CSharpSyntaxTree.ParseText(source, parse)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new DataGenerator().AsSourceGenerator()], parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        return driver.GetRunResult().GeneratedTrees.ToDictionary(t => Path.GetFileName(t.FilePath), t => t.ToString());
    }

    private const string Model = """
        using System;
        using CL.Data;
        namespace Shop;

        [CompositeIndex("ix_base", nameof(TenantId), nameof(Code))]
        [SqliteTable(Strict = true)]
        public abstract class EntityBase
        {
            [Column(Primary = true)] public virtual long Id { get; init; }
            public int TenantId { get; init; }
            [Column(Size = 40)] [Index(Name = "ix_code")] public virtual string Code { get; set; } = "";
            [Ignore] public virtual string? Scratch { get; set; }
        }

        public abstract class Middle : EntityBase
        {
            [Index(Name = "ix_code_middle")] public override string Code { get; set; } = "";
        }

        [Table]
        [CompositeIndex("ix_own", nameof(Name))]
        public sealed class User : Middle
        {
            public override long Id { get; init; }
            [Column(Size = 80)] public override string Code { get; set; } = "";
            public override string? Scratch { get; set; }
            public string Name { get; init; } = "";
        }

        public abstract class Keyed<TKey> { [Column(Primary = true)] public TKey Id { get; init; } = default!; }
        [Table] public sealed class KeyedUser : Keyed<long> { public string Name { get; set; } = ""; }
        [Table] public sealed class KeyedSettable : KeyedSet<long> { public string Name { get; set; } = ""; }
        public abstract class KeyedSet<TKey> { [Column(Primary = true)] public TKey Id { get; set; } = default!; }
        """;

    [Fact]
    public void Inherited_init_only_setters_are_called_on_the_declaring_type()
    {
        var user = Generate(Model)["Shop_User_DataAccessor.g.cs"];
        Assert.Contains("Name = \"set_TenantId\")]\n    private static extern void Set_TenantId(global::Shop.EntityBase entity, int value);", user);
        // Overridden in the entity: the setter is the entity's own.
        Assert.Contains("private static extern void Set_Id(global::Shop.User entity, long value);", user);
        Assert.Contains("private static extern void Set_Name(global::Shop.User entity, string value);", user);
    }

    [Fact]
    public void Class_attributes_of_base_classes_are_inherited_like_reflection_does()
    {
        var user = Generate(Model)["Shop_User_DataAccessor.g.cs"];
        var own = user.IndexOf("new global::CL.Data.CompositeIndexAttribute(\"ix_own\"", StringComparison.Ordinal);
        var inherited = user.IndexOf("new global::CL.Data.CompositeIndexAttribute(\"ix_base\", new string[] { \"TenantId\", \"Code\" })", StringComparison.Ordinal);
        Assert.True(own >= 0 && inherited > own, "own attributes first, then the base class's");
        Assert.DoesNotContain("SqliteTableAttribute", user);                 // [AttributeUsage(Inherited = false)]
    }

    [Fact]
    public void Attributes_of_overridden_properties_are_inherited_like_reflection_does()
    {
        var user = Generate(Model)["Shop_User_DataAccessor.g.cs"];
        Assert.Contains("Column(\"Id\", typeof(long), false, new global::System.Attribute[] { new global::CL.Data.ColumnAttribute() { Primary = true } }", user);
        // [Column] allows one use: the most derived wins. [Index] allows several: every level's is kept, most derived first.
        Assert.Contains("Column(\"Code\", typeof(string), false, new global::System.Attribute[] { new global::CL.Data.ColumnAttribute() { Size = (int)(80) }, " +
            "new global::CL.Data.IndexAttribute() { Name = \"ix_code_middle\" }, new global::CL.Data.IndexAttribute() { Name = \"ix_code\" } }", user);
        Assert.DoesNotContain("Scratch", user);                              // [Ignore] on the base property
    }

    [Fact]
    public void Lazy_navigations_are_never_columns()
    {
        var generated = Generate("""
            using CL.Data;
            using CL.Data.Query;
            namespace Shop;

            [Table] public sealed class Order
            {
                [Column(Primary = true)] public long Id { get; set; }
                public LazyList<Line> Lines { get; set; } = new();
            }
            [Table] public sealed class Line
            {
                [Column(Primary = true)] public long Id { get; set; }
                public long OrderId { get; set; }
                public LazyRef<Order> Order { get; } = new();
            }
            """);
        Assert.DoesNotContain("Lines", generated["Shop_Order_DataAccessor.g.cs"]);
        Assert.DoesNotContain("\"Order\"", generated["Shop_Line_DataAccessor.g.cs"]);
        Assert.Contains("\"OrderId\"", generated["Shop_Line_DataAccessor.g.cs"]);
    }

    [Fact]
    public void An_init_only_setter_in_a_generic_base_type_falls_back_to_reflection()
    {
        var generated = Generate(Model);
        Assert.DoesNotContain("Shop_KeyedUser_DataAccessor.g.cs", generated.Keys);
        Assert.Contains("Shop_KeyedSettable_DataAccessor.g.cs", generated.Keys);   // an ordinary setter needs no accessor

        var shape = Shape("KeyedUser");
        Assert.Equal("init-only property 'Id' is declared in the generic type 'Keyed'", shape.Fallback);
    }

    private static EntityShape Shape(string type)
    {
        var compilation = CSharpCompilation.Create("Gen", [CSharpSyntaxTree.ParseText(Model, new CSharpParseOptions(LanguageVersion.Latest))], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        return EntityShape.Analyze(compilation.GetTypeByMetadataName("Shop." + type)!);
    }
}
