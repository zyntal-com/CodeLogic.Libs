using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using CL.Data;
using CL.Data.Configuration;
using CL.Data.Execution;
using CL.Data.Mapping;
using CL.Data.Migrations;
using CL.Data.MySql;
using CL.Data.PostgreSql;
using CL.Data.Providers;
using CL.Data.Schema;
using CL.Data.Sqlite;
using CL.Data.SqlServer;
using CodeLogic.Core.Results;

namespace CL.Data.Design;

/// <summary>Design-time command entry point used by the version-matched SDK tool.</summary>
public static class DataDesignCommand
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private const string Usage = """
        dotnet cl-data scaffold PROVIDER CONNECTION_ENV SCHEMA|- OUTPUT.cs [--force]
        dotnet cl-data migrations baseline PROVIDER MODEL.dll SNAPSHOT.json [ENTITY_FULL_NAME ...]
        dotnet cl-data migrations script PROVIDER MODEL.dll PREVIOUS.json [ENTITY_FULL_NAME ...]
        dotnet cl-data migrations add PROVIDER MODEL.dll PREVIOUS.json VERSION/ORDER OUTPUT_DIRECTORY [ENTITY_FULL_NAME ...]
        Providers: mysql, postgresql, sqlserver, sqlite. Use --model FACTORY_FULL_NAME instead of entity names for an IDataDesignModel.
        """;

    /// <summary>Runs a command and returns its process exit code.</summary>
    /// <param name="args">Command followed by its provider, paths and operation-specific arguments.</param>
    /// <returns>Zero for success or help, one for an invalid command or a failed operation.</returns>
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is [] or ["--help"]) { Console.WriteLine(Usage); return 0; }
            if (args is ["scaffold", var driver, var variable, var schema, var path, .. var flags] &&
                (flags.Length == 0 || flags is ["--force"]))
            {
                var provider = Provider(driver);
                var connection = Environment.GetEnvironmentVariable(variable) ?? throw new ArgumentException($"Missing environment variable {variable}.");
                await using var db = Database.Create("scaffold", provider, new DataConnectionConfig
                    { Provider = driver, ConnectionString = connection }).ValueOrThrow();
                var source = await Scaffolder.GenerateAsync(db, schema == "-" ? null : schema);
                WriteFile(path, source, flags.Length != 0);
                return 0;
            }
            if (args is not ["migrations", var operation, var name, var modelPath, var snapshotPath, .. var tail])
                throw new ArgumentException(Usage);
            var dialect = Provider(name);
            MigrationVersion? version = null;
            string? directory = null;
            if (operation == "add")
            {
                if (tail.Length < 2) throw new ArgumentException(Usage);
                version = MigrationVersion.Parse(tail[0]);
                if (!Version.TryParse(version.Value.AppVersion, out var parsed) || parsed.ToString() != version.Value.AppVersion || version.Value.Order < 0)
                    throw new ArgumentException("Expected numeric version/order, for example 1.0.0/001.");
                directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(tail[1]));   // its parent is taken later
                tail = tail[2..];
            }
            var snapshot = Capture(dialect, modelPath, tail);
            var json = JsonSerializer.Serialize(snapshot, Json) + Environment.NewLine;
            if (operation == "baseline") { WriteFile(snapshotPath, json); return 0; }
            var previous = JsonSerializer.Deserialize<DataModelSnapshot>(File.ReadAllText(snapshotPath))
                ?? throw new InvalidDataException("Empty model snapshot.");
            var script = snapshot.ScriptFrom(previous, dialect).ValueOrThrow();
            if (operation == "script") { Console.Write(script.ToSql()); return 0; }
            if (operation != "add") throw new ArgumentException(Usage);
            if (script.IsEmpty) { Console.WriteLine("Model matches snapshot."); return 0; }
            WriteMigration(directory!, version!.Value, script, json);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException().Message); return 1; }
    }

    /// <summary>Selects the built-in provider for the CLI's provider name.</summary>
    private static DataProvider Provider(string name) => name switch
    {
        "mysql" => MySqlDataProvider.Instance, "postgresql" => PostgreSqlDataProvider.Instance,
        "sqlserver" => SqlServerDataProvider.Instance, "sqlite" => SqliteDataProvider.Instance,
        _ => throw new ArgumentException("Unknown database provider: " + name)
    };

    /// <summary>Loads the model assembly and captures its selected entities or calls its design-time factory.</summary>
    private static DataModelSnapshot Capture(DataProvider provider, string modelPath, string[] entities)
    {
        var path = Path.GetFullPath(modelPath);
        var resolver = new AssemblyDependencyResolver(path);
        // Resolve model dependencies alongside the user's assembly while building its snapshot.
        Assembly? Resolve(AssemblyLoadContext context, AssemblyName name)
        {
            var dependency = resolver.ResolveAssemblyToPath(name);
            if (dependency is null && name.Name is { } simple && Path.GetFileName(simple) == simple)
            {
                var sibling = Path.Combine(Path.GetDirectoryName(path)!, simple + ".dll");
                if (File.Exists(sibling)) dependency = sibling;
            }
            return dependency is null ? null : context.LoadFromAssemblyPath(dependency);
        }
        AssemblyLoadContext.Default.Resolving += Resolve;
        try
        {
            var model = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            if (entities is ["--model", var factoryName])
            {
                var factoryType = model.GetType(factoryName, throwOnError: true)!;
                if (!typeof(IDataDesignModel).IsAssignableFrom(factoryType))
                    throw new ArgumentException($"{factoryName} must implement IDataDesignModel.");
                var factory = (IDataDesignModel)Activator.CreateInstance(factoryType)!;
                var snapshot = factory.Capture(provider).ValueOrThrow();
                if (snapshot.Provider != provider.Name)
                    throw new ArgumentException("Design-time model returned a snapshot for a different provider.");
                return snapshot;
            }
            var types = entities.Length == 0 ? model.GetTypes().Where(t => !t.IsAbstract && !t.ContainsGenericParameters &&
                t.IsDefined(typeof(TableAttribute), false)).ToArray() : entities.Select(name => model.GetType(name, true)!).ToArray();
            if (types.Length == 0) throw new ArgumentException("No table entities found in the selected assembly.");
            var get = typeof(DataDesignCommand).GetMethod(nameof(Map), BindingFlags.Static | BindingFlags.NonPublic)!;
            var maps = types.Select(t => (EntityMap)get.MakeGenericMethod(t).Invoke(null, null)!).ToArray();
            return DataModelSnapshot.Capture(provider, new() { Provider = provider.Name }, maps).ValueOrThrow();
        }
        finally { AssemblyLoadContext.Default.Resolving -= Resolve; }
    }

    /// <summary>Obtains the same entity map used by runtime queries for this CLR type.</summary>
    private static EntityMap Map<T>() => EntityAccessorRegistry.Get<T>().ValueOrThrow().Map;

    /// <summary>Stages the migration class, review script and successor snapshot together before publishing their directory.</summary>
    private static void WriteMigration(string directory, MigrationVersion version, SchemaScript script, string snapshot)
    {
        var parent = Path.GetDirectoryName(directory) ?? throw new ArgumentException("Choose a migration directory.");
        Directory.CreateDirectory(parent);
        // Stage alongside the target so publishing the three related files is one directory rename.
        var stage = Path.Combine(parent, ".cl-data-migration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var statements = script.Tables.SelectMany(t => t.Statements);
            var className = "Migration_" + version.AppVersion.Replace('.', '_') + "_" + version.Order;
            var quoted = statements.Select(s => "            " + JsonSerializer.Serialize(s) + ",");
            var source = $$"""
                using CL.Data.Migrations;
                using CL.Data.Sql;
                using CodeLogic.Core.Results;

                /// <summary>Applies the reviewed {{script.Provider}} model changes for migration {{version}}.</summary>
                public sealed class {{className}}() : Migration("{{version.AppVersion}}", {{version.Order}}, "{{className}}")
                {
                    /// <inheritdoc />
                    public override async System.Threading.Tasks.ValueTask<Result> UpAsync(IMigrationContext context, System.Threading.CancellationToken ct)
                    {
                        if (context.Provider.Name != "{{script.Provider}}")
                            return CL.Data.Errors.DataErrors.Unsupported("Migration targets {{script.Provider}}.");
                        string[] statements = [
                {{string.Join(Environment.NewLine, quoted)}}
                        ];
                        foreach (var statement in statements)
                        {
                            var result = await context.ExecuteAsync(SqlText.Raw(statement), ct);
                            if (result.IsFailure) return result.Error!;
                        }
                        return Result.Success();
                    }
                }
                """;
            WriteFile(Path.Combine(stage, className + ".cs"), source);
            WriteFile(Path.Combine(stage, "snapshot.json"), snapshot);
            WriteFile(Path.Combine(stage, "review.sql"), script.ToSql());
            Directory.Move(stage, directory);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    /// <summary>Writes UTF-8 through a sibling temporary file and applies the requested overwrite policy.</summary>
    private static void WriteFile(string path, string content, bool overwrite = false)
    {
        var target = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temporary, content, new UTF8Encoding(false));
            File.Move(temporary, target, overwrite);
        }
        finally { File.Delete(temporary); }
    }
}
