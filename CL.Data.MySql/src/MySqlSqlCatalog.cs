using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using CL.Data.Sql;
using CodeLogic.Core.Configuration;

namespace CL.Data.MySql;

/// <summary>Marks a constant SQL format string for startup discovery by <see cref="MySqlSqlCatalog.Scan"/>.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class CompileSQLAttribute : Attribute;

/// <summary>Startup options for the MySQL SQL template catalog.</summary>
[ConfigSection("data.mysql.templates")]
public sealed class MySqlTemplateConfig : ConfigModelBase
{
    /// <summary>Discover marked constants in the entry assembly when CodeLogic initializes the provider.</summary>
    [ConfigField(Label = "Scan on startup")]
    public bool ScanOnStartup { get; set; }
}

/// <summary>Reusable MySQL command templates shared by startup discovery and first-use registration.</summary>
public sealed class MySqlSqlCatalog
{
    /// <summary>The process-wide catalog used by default by <see cref="MySqlSqlExtensions.Compile"/>.</summary>
    public static MySqlSqlCatalog Shared { get; } = new();

    private sealed class Snapshot(FrozenDictionary<string, SqlTextTemplate> frozen)
    {
        public readonly FrozenDictionary<string, SqlTextTemplate> Frozen = frozen;
        public readonly ConcurrentDictionary<string, SqlTextTemplate> Pending = new(StringComparer.Ordinal);

        public bool TryGet(string format, [NotNullWhen(true)] out SqlTextTemplate? plan) =>
            Frozen.TryGetValue(format, out plan) || Pending.TryGetValue(format, out plan);
    }

    // Explicit startup registrations are finite application declarations. Bound additional first-use formats.
    internal const int MaxRuntimeFormats = 1024;
    private int _runtimeFormats;
    private volatile Snapshot _snapshot = new(FrozenDictionary<string, SqlTextTemplate>.Empty);
    private readonly Lock _gate = new();

    /// <summary>Looks up a registered SQL format without adding it to the catalog.</summary>
    public bool TryGet(string format, [NotNullWhen(true)] out SqlTextTemplate? template) =>
        _snapshot.TryGet(format, out template);

    /// <summary>
    /// Compiles marked constant strings in the given application assemblies into one frozen snapshot.
    /// Defaults to the entry assembly. Repeated scans reuse existing plans.
    /// </summary>
    [RequiresUnreferencedCode("Reflection discovery needs the marked fields preserved. Use per-query Compile in trimmed applications.")]
    public void Scan(params ReadOnlySpan<Assembly> assemblies)
    {
        if (assemblies.IsEmpty)
            assemblies = new[] { Assembly.GetEntryAssembly() ?? throw new InvalidOperationException("Specify an application assembly.") };

        var formats = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assembly in assemblies)
        {
            ArgumentNullException.ThrowIfNull(assembly);
            foreach (var type in assembly.GetTypes())
            foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public |
                                                 BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!field.IsDefined(typeof(CompileSQLAttribute), inherit: false)) continue;
                if (!field.IsLiteral || field.FieldType != typeof(string) || field.GetRawConstantValue() is not string format)
                    throw new InvalidOperationException($"[CompileSQL] requires a non-null const string on {type.FullName}.{field.Name}.");
                formats.Add(format);
            }
        }

        lock (_gate)
        {
            var snapshot = _snapshot;
            if (snapshot.Pending.IsEmpty && formats.All(snapshot.Frozen.ContainsKey)) return;
            var all = Collect(snapshot);
            foreach (var format in formats)
                if (!all.ContainsKey(format)) all.Add(format, new SqlTextTemplate(MySqlDataProvider.Instance, format));
            _snapshot = new(all.ToFrozenDictionary(StringComparer.Ordinal));
        }
    }

    internal SqlTextTemplate GetOrCompile(string format)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (_snapshot.TryGet(format, out var plan)) return plan;
        lock (_gate)
        {
            var snapshot = _snapshot;
            if (snapshot.TryGet(format, out plan)) return plan;
            plan = new SqlTextTemplate(MySqlDataProvider.Instance, format);
            if (_runtimeFormats == MaxRuntimeFormats) return plan;
            _runtimeFormats++;
            snapshot.Pending[format] = plan;
            if (snapshot.Pending.Count >= Math.Max(32, snapshot.Frozen.Count))
                _snapshot = new(Collect(snapshot).ToFrozenDictionary(StringComparer.Ordinal));
            return plan;
        }
    }

    private static Dictionary<string, SqlTextTemplate> Collect(Snapshot snapshot)
    {
        var all = new Dictionary<string, SqlTextTemplate>(snapshot.Frozen, StringComparer.Ordinal);
        foreach (var pair in snapshot.Pending) all.Add(pair.Key, pair.Value);
        return all;
    }
}

/// <summary>First-use registration of fixed SQL templates.</summary>
public static class MySqlSqlExtensions
{
    /// <summary>Reuses a registered format or compiles it on demand. A catalog retains up to 1,024 first-use formats. Supply request values through <see cref="SqlTextTemplate.Bind"/>.</summary>
    public static SqlTextTemplate Compile([ConstantExpected] this string format, MySqlSqlCatalog? catalog = null) =>
        (catalog ?? MySqlSqlCatalog.Shared).GetOrCompile(format);
}
