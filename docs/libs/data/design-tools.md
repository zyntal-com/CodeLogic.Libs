# Scaffold a database and generate a migration

There are two starting points. **Database first** reads a live catalog and writes C# entities. **Model first** compares two model snapshots and writes a migration for review. Both use the selected CL.Data provider's column types and schema rules. The provider argument is one of `mysql`, `postgresql`, `sqlserver` or `sqlite`.

## Install the SDK tool

Use a .NET 11 SDK and a published tool version matching the application's CL.Data packages. For a repository with a local tool manifest, install once and commit the manifest so other contributors can run `dotnet tool restore`. For a new manifest use `dotnet new tool-manifest` first.

```sh
dotnet tool install CodeLogic.Data.Tools --local --version <published-version>
dotnet cl-data --help
```

The launcher restores its version-matched `CodeLogic.Data.Design` package using the configured NuGet sources. Ordinary applications using the runtime providers can omit both design packages.

## Start with an existing catalog

Set an environment variable to a connection string with catalog read access. Pass its **name** to the tool. For example, with `CL_DATA_PG_CS` set in the shell:

```sh
dotnet cl-data scaffold postgresql CL_DATA_PG_CS public Catalog.cs
```

For quoted column names that differ only by case, scaffolding sets `TableAttribute.CaseSensitiveColumnNames` and preserves the exact spelling of the column, key and index references.

Use a schema name such as `public` or `dbo`, or `-` for the provider default. The command produces one file with partial classes and explicit column metadata. The scaffold preserves catalog names through mapping attributes, including when a name needs escaping or a suffix in C#. Inspect the key order, nullability, native types, indexes and reference actions, then compile the output in the application. Put handwritten behavior in separate partial declarations. To regenerate deliberately, pass `--force`; otherwise an existing file is protected.

For an unsupported native type the command names the column it cannot represent. Decide how the application should convert that type before adding a manual mapping. A generated foreign-key attribute describes a schema constraint. Configure navigation loading with a relationship descriptor.

## Capture a baseline before changing the model

Build the assembly containing the entities. Pass its actual path; the examples below assume the assembly is in the current directory and contains `Shop.Order` and `Shop.OrderLine`.

```sh
dotnet cl-data migrations baseline sqlite Shop.Models.dll snapshots/orders-v1.json Shop.Order Shop.OrderLine
```

This captures the provider-specific model offline. A baseline of an existing deployment should describe the model already applied there. A snapshot of the current application alone cannot establish that the database matches it. Verify drift with the existing schema tools before adopting a baseline.

For a new database where the first migration should create everything, start with an empty JSON snapshot for that provider:

```json
{ "Provider": "sqlite", "Tables": [] }
```

## Generate, review and apply a change

For example, add a nullable `Reference` property to `Order`, rebuild `Shop.Models.dll`, then compare it against the earlier baseline. Use the same entity selection on every invocation.

```sh
dotnet cl-data migrations script sqlite Shop.Models.dll snapshots/orders-v1.json Shop.Order Shop.OrderLine
dotnet cl-data migrations add sqlite Shop.Models.dll snapshots/orders-v1.json 1.1.0/001 Migrations/OrderReference Shop.Order Shop.OrderLine
```

`script` prints SQL. `add` creates a new directory containing a migration class, `review.sql` and `snapshot.json`. If the model matches the baseline, there is nothing to generate. The version/order pair places the migration in the existing runner's ordering. Compile the generated class and register it with the application's runner.

```csharp
using CL.Data.Migrations;
using CodeLogic.Core.Results;

var runner = new MigrationRunner(db, [new Migration_1_1_0_1()]);
var pending = (await runner.PendingAsync()).ValueOrThrow();
var applied = await runner.MigrateAsync();
if (applied.IsFailure) Console.Error.WriteLine(applied.Error!.Code);
```

The generated migration checks the target provider. Review narrowing conversions and drops before application. Table renames, ambiguous simultaneous column additions/removals, and transformations requiring live catalog information need an explicit migration. A removed or renamed table, or a change to a key, identity, default, comment or collation, makes `script` and `add` fail with `data.unsupported`. `baseline` refuses to overwrite an existing snapshot file. For a known column rename, specify `PreviousName`. Supply a handwritten rollback or data backfill where the change requires one. Keep the generated successor snapshot as the next baseline after accepting the migration.

## Match a custom runtime model

The default path discovers concrete table entities and uses default naming and schema options. Supply an `IDataDesignModel` when startup registers fluent maps or overrides those options. Give the factory a public parameterless constructor. Share registration and configuration with the application so offline SQL uses the same table and column names.

```csharp
public sealed class OrdersDesignModel : IDataDesignModel
{
    public Result<DataModelSnapshot> Capture(DataProvider provider)
    {
        var config = new DataConnectionConfig { Provider = provider.Name };
        return DataModelSnapshot.Capture(provider, config, [
            EntityAccessorRegistry.Get<Order>().ValueOrThrow().Map,
            EntityAccessorRegistry.Get<OrderLine>().ValueOrThrow().Map
        ]);
    }
}
```

Use the factory type's full name in place of entity names, for example `--model Shop.OrdersDesignModel` on baseline, script and add. The factory uses the types in `CL.Data.Schema`, `CL.Data.Mapping`, `CL.Data.Providers`, `CL.Data.Configuration` and `CodeLogic.Core.Results`.

For deployment history, migration locking, backup and live sync options, see [schema and migrations](schema-migrations.md).

## API reference

[DataModelSnapshot](xref:CL.Data.Schema.DataModelSnapshot) | [IDataDesignModel](xref:CL.Data.Schema.IDataDesignModel) | [DataDesignCommand](xref:CL.Data.Design.DataDesignCommand)
