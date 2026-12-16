using CL.Data.Schema;
using CL.Data.Sql;

namespace CL.Data.Sqlite;

// Native definitions are captured exclusively from SQLite's live catalog. They deliberately are not part of
// the portable schema/backup model: strings from imported manifests must never become executable DDL.
internal sealed record SqliteNativeSchema(
    string TableName,
    IReadOnlyDictionary<string, string> Generated,
    IReadOnlyList<string> ColumnOrder,
    IReadOnlyDictionary<string, string[]> ColumnClauses,
    IReadOnlyList<string> TableConstraints,
    IReadOnlyDictionary<string, string> Indexes,
    IReadOnlyList<string> Triggers,
    bool VirtualTable) : ProviderSchemaMetadata
{
    public static SqliteNativeSchema? For(TableSchema table) => table.NativeMetadata is SqliteNativeSchema native &&
        string.Equals(native.TableName, table.Name, StringComparison.OrdinalIgnoreCase) ? native : null;

    public override string ToString() => "SQLite native catalog metadata";

    public static SqliteNativeSchema Read(string tableName, string sql, IReadOnlySet<string> generated, IReadOnlyDictionary<string, string> indexes, IReadOnlyList<string> triggers)
    {
        Dictionary<string, string> generatedDefinitions = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string[]> checks = new(StringComparer.OrdinalIgnoreCase);
        List<string> tableChecks = [];
        List<string> columnOrder = [];
        var tokens = Tokens(sql);
        var virtualTable = tokens.Count > 1 && tokens[1].Is("VIRTUAL");
        if (!virtualTable)
        {
            foreach (var part in TableParts(sql, tokens))
            {
                var definition = Tokens(part);
                if (definition.Count == 0) continue;
                var offset = definition[0].Is("CONSTRAINT") ? 2 : 0;
                if (offset < definition.Count && (definition[offset].Is("CHECK") ||
                    definition[offset].Is("UNIQUE") && definition.Skip(offset + 1).Any(t => generated.Contains(t.Identifier))))
                {
                    tableChecks.Add(part);
                    continue;
                }
                if (definition[0].Is("CONSTRAINT") || definition[0].Is("PRIMARY") || definition[0].Is("UNIQUE") || definition[0].Is("FOREIGN")) continue;
                var name = definition[0].Unquoted;
                columnOrder.Add(name);
                if (generated.Contains(name))
                {
                    generatedDefinitions.Add(name, part);
                    continue;
                }
                var columnChecks = ExtractClauses(part, definition);
                if (columnChecks.Length > 0) checks.Add(name, columnChecks);
            }
            if (generatedDefinitions.Count != generated.Count)
                throw new SqlRenderException("The SQLite catalog's generated column definitions could not be preserved.");
        }
        return new(tableName, generatedDefinitions, columnOrder, checks, tableChecks, indexes, triggers, virtualTable);
    }

    /// <summary>The metadata after a column was renamed that nothing <see cref="Mentions"/>: its own collation goes with it.</summary>
    public SqliteNativeSchema Rename(string from, string to)
    {
        string Name(string name) => name.Equals(from, StringComparison.OrdinalIgnoreCase) ? to : name;
        return this with
        {
            ColumnOrder = ColumnOrder.Select(Name).ToArray(),
            ColumnClauses = ColumnClauses.ToDictionary(c => Name(c.Key), c => c.Value, StringComparer.OrdinalIgnoreCase),
        };
    }

    // COLLATE belongs to its column alone and names no other one: it can be dropped or renamed with it.
    private static bool IsCollation(string clause) => clause.StartsWith("COLLATE", StringComparison.OrdinalIgnoreCase);

    public bool Mentions(string column) => Generated.ContainsKey(column) ||
        (ColumnClauses.TryGetValue(column, out var own) && !own.All(IsCollation)) ||
        Generated.Values.Concat(ColumnClauses.Values.SelectMany(c => c).Where(c => !IsCollation(c))).Concat(TableConstraints).Concat(Indexes.Values).Concat(Triggers)
            .Any(sql => Tokens(sql).Any(t => t.Identifier.Equals(column, StringComparison.OrdinalIgnoreCase)));

    private static string[] ExtractClauses(string source, IReadOnlyList<Token> tokens)
    {
        List<string> checks = [];
        var depth = 0;
        for (var i = 1; i < tokens.Count; i++)
        {
            if (depth == 0 && tokens[i].Is("COLLATE") && i + 1 < tokens.Count)
            {
                checks.Add(source[tokens[i].Start..tokens[i + 1].End]);
                i++;
                continue;
            }
            if (depth == 0 && tokens[i].Is("CHECK") && i + 1 < tokens.Count && tokens[i + 1].Is("("))
            {
                var start = i >= 2 && tokens[i - 2].Is("CONSTRAINT") ? i - 2 : i;
                var end = i + 2;
                var nested = 1;
                for (; end < tokens.Count; end++)
                {
                    if (tokens[end].Is("(")) nested++;
                    else if (tokens[end].Is(")") && --nested == 0) break;
                }
                if (end == tokens.Count) throw new SqlRenderException("The SQLite catalog contains an incomplete CHECK constraint.");
                checks.Add(source[tokens[start].Start..tokens[end].End]);
                i = end;
                continue;
            }
            if (tokens[i].Is("(")) depth++;
            else if (tokens[i].Is(")")) depth--;
        }
        return checks.ToArray();
    }

    private static IEnumerable<string> TableParts(string source, IReadOnlyList<Token> tokens)
    {
        int depth = 0, start = 0;
        foreach (var token in tokens)
        {
            if (token.Is("("))
            {
                if (depth++ == 0) start = token.End;
            }
            else if (token.Is(")"))
            {
                if (--depth == 0)
                {
                    yield return source[start..token.Start].Trim();
                    yield break;
                }
            }
            else if (depth == 1 && token.Is(","))
            {
                yield return source[start..token.Start].Trim();
                start = token.End;
            }
        }
        throw new SqlRenderException("The SQLite catalog table definition could not be read safely for rebuild.");
    }

    // pragma_foreign_key_list assigns ids in reverse declaration order, including inline REFERENCES.
    public static string?[] ForeignKeyNames(string sql)
    {
        List<string?> names = [];
        foreach (var part in TableParts(sql, Tokens(sql)))
        {
            var tokens = Tokens(part);
            var depth = 0;
            for (var i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Is("(")) depth++;
                else if (tokens[i].Is(")")) depth--;
                else if (depth == 0 && tokens[i].Is("REFERENCES"))
                {
                    var name = i >= 2 && tokens[i - 2].Is("CONSTRAINT") ? tokens[i - 1].Unquoted
                        : tokens.Count > 2 && tokens[0].Is("CONSTRAINT") && tokens[2].Is("FOREIGN") ? tokens[1].Unquoted : null;
                    names.Add(name);
                }
            }
        }
        names.Reverse();
        return names.ToArray();
    }

    private readonly record struct Token(string Text, int Start, int End, bool Quoted)
    {
        public bool Is(string value) => !Quoted && Text.Equals(value, StringComparison.OrdinalIgnoreCase);
        public string Identifier => Quoted && Text[0] == '\'' ? "" : Unquoted;
        public string Unquoted => !Quoted ? Text :
            Text[1..^1].Replace(new string(Text[0], 2), Text[0].ToString(), StringComparison.Ordinal);
    }

    // SQLite uses doubled quote characters, bracket identifiers and SQL comments; a backslash is literal.
    private static List<Token> Tokens(string sql)
    {
        List<Token> result = [];
        for (var i = 0; i < sql.Length;)
        {
            var start = i;
            var c = sql[i++];
            if (char.IsWhiteSpace(c)) continue;
            if (c == '-' && i < sql.Length && sql[i] == '-')
            {
                while (i < sql.Length && sql[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i < sql.Length && sql[i] == '*')
            {
                var end = sql.IndexOf("*/", i + 1, StringComparison.Ordinal);
                if (end < 0) throw new SqlRenderException("The SQLite catalog contains an incomplete SQL comment.");
                i = end + 2;
                continue;
            }
            var quoted = c is '"' or '\'' or '`' or '[';
            if (quoted)
            {
                var closing = c == '[' ? ']' : c;
                while (true)
                {
                    if (i >= sql.Length) throw new SqlRenderException("The SQLite catalog contains an incomplete quoted token.");
                    if (sql[i++] != closing) continue;
                    if (c != '[' && i < sql.Length && sql[i] == closing) { i++; continue; }
                    break;
                }
            }
            else if (char.IsLetterOrDigit(c) || c is '_' or '$')
            {
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '$')) i++;
            }
            result.Add(new(sql[start..i], start, i, quoted));
        }
        return result;
    }
}
