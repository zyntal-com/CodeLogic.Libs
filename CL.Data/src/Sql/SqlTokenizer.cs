namespace CL.Data.Sql;

/// <summary>Kind of a <see cref="SqlTokenizer"/> token.</summary>
internal enum SqlTokenKind
{
    /// <summary>A bare word: a letter or underscore, then letters, digits, <c>_</c> or <c>$</c>.</summary>
    Word,

    /// <summary>A string literal, quoted identifier (<c>"</c>, <c>`</c>, <c>[</c>) or PostgreSQL dollar-quoted string.</summary>
    Quoted,

    /// <summary>Any other single character (operators, parentheses, digits, <c>@</c>, ...).</summary>
    Symbol,

    /// <summary>A statement-ending <c>;</c>.</summary>
    Semicolon,

    /// <summary>A MySQL or MariaDB executable comment (<c>/*! ... */</c>, <c>/*M! ... */</c>), whose content the server runs.</summary>
    ExecutableComment,

    /// <summary>
    /// An unterminated literal, quoted identifier or comment, or a block comment whose end depends on the server (an inner
    /// <c>/*</c> where the lexicon does not say comments nest); nothing follows.
    /// </summary>
    Invalid,
}

/// <summary>
/// Splits SQL text into words, literals and symbols, skipping whitespace and comments the way <paramref name="lexicon"/>'s
/// dialect does. Used by the conservative raw-SQL classifiers; it allocates nothing. A <c>'...'</c> or <c>"..."</c> literal
/// containing a backslash is <see cref="SqlTokenKind.Invalid"/>: whether the backslash escapes depends on server settings.
/// </summary>
internal ref struct SqlTokenizer(ReadOnlySpan<char> sql, SqlLexicon lexicon)
{
    private readonly ReadOnlySpan<char> _sql = sql;
    private readonly SqlLexicon _lexicon = lexicon;
    private int _pos;

    /// <summary>Kind of the current token.</summary>
    public SqlTokenKind Kind { get; private set; }

    /// <summary>Text of the current token.</summary>
    public ReadOnlySpan<char> Text { get; private set; }

    /// <summary>Index of the current token in the text.</summary>
    public int Start { get; private set; }

    /// <summary>The whole text being tokenized.</summary>
    public readonly ReadOnlySpan<char> Source => _sql;

    /// <summary>Moves past the next <paramref name="count"/> characters (they were looked at through <see cref="Source"/>).</summary>
    public void Skip(int count) => _pos = Math.Min(_sql.Length, _pos + count);

    /// <summary>True when the current word directly follows a <c>.</c> (a qualified name such as <c>t.update</c>).</summary>
    public bool AfterDot { get; private set; }

    /// <summary>Moves to the next token; false at the end of the text (and after an <see cref="SqlTokenKind.Invalid"/> token).</summary>
    public bool Next()
    {
        var span = _sql;
        var i = _pos;
        while (i < span.Length)
        {
            var c = span[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if ((c == '-' && i + 1 < span.Length && span[i + 1] == '-'
                    && (!_lexicon.DashCommentNeedsSpace || i + 2 >= span.Length || char.IsWhiteSpace(span[i + 2]) || char.IsControl(span[i + 2])))
                || (c == '#' && _lexicon.HashComments))
            {
                // Line comment. A carriage return on its own ends it on SQL Server and PostgreSQL but not on MySQL and SQLite,
                // so what follows may be code the server runs: not trusted.
                while (i < span.Length && span[i] != '\n')
                {
                    if (span[i] == '\r' && i + 1 < span.Length && span[i + 1] != '\n') return Emit(SqlTokenKind.Invalid, i, span.Length);
                    i++;
                }
                continue;
            }
            if (c == '/' && i + 1 < span.Length && span[i + 1] == '*')
            {
                var end = CommentEnd(span, i);
                if (end < 0) return Emit(SqlTokenKind.Invalid, i, span.Length);
                // /*! ... */ (MySQL, MariaDB) and /*M! ... */ (MariaDB) are run by the server.
                var body = span[(i + 2)..];
                if (body[0] == '!' || (body[0] is 'M' or 'm' && body[1] == '!')) return Emit(SqlTokenKind.ExecutableComment, i, end);
                i = end;
                continue;
            }
            if (c == ';') return Emit(SqlTokenKind.Semicolon, i, i + 1);
            if (c is '\'' or '"' or '`' || (c == '[' && _lexicon.BracketIdentifiers))
            {
                var closing = c == '[' ? ']' : c;
                var start = i++;
                while (true)
                {
                    if (i >= span.Length) return Emit(SqlTokenKind.Invalid, start, span.Length);
                    if (span[i] == '\\' && c is '\'' or '"') return Emit(SqlTokenKind.Invalid, start, span.Length);
                    if (span[i] == closing)
                    {
                        if (i + 1 < span.Length && span[i + 1] == closing) { i += 2; continue; }   // doubled quote
                        i++;
                        break;
                    }
                    i++;
                }
                return Emit(SqlTokenKind.Quoted, start, i);
            }
            if (_lexicon.DollarQuotes && c == '$' && i + 1 < span.Length && (span[i + 1] is '$' or '_' || char.IsLetter(span[i + 1])))
            {
                // PostgreSQL dollar quoting ($$...$$ or $tag$...$tag$); $1 placeholders fall through to a symbol.
                var tagEnd = span[(i + 1)..].IndexOf('$');
                if (tagEnd >= 0)
                {
                    var tag = span.Slice(i, tagEnd + 2);
                    var tagIsWord = true;
                    foreach (var t in tag[1..^1]) tagIsWord &= char.IsLetterOrDigit(t) || t == '_';
                    if (tagIsWord)
                    {
                        var body = span[(i + tag.Length)..].IndexOf(tag);
                        if (body < 0) return Emit(SqlTokenKind.Invalid, i, span.Length);
                        return Emit(SqlTokenKind.Quoted, i, i + tag.Length * 2 + body);
                    }
                }
            }
            if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < span.Length && (char.IsLetterOrDigit(span[i]) || span[i] is '_' or '$')) i++;
                return Emit(SqlTokenKind.Word, start, i);
            }
            return Emit(SqlTokenKind.Symbol, i, i + 1);
        }
        _pos = i;
        return false;
    }

    // The index after the block comment that opens at start, or -1 when the comment is not closed or its end depends on the
    // server. PostgreSQL nests block comments (the first */ after an inner /* closes only the inner one). Where the lexicon
    // does not nest, a comment with an inner /* is not trusted either: SQL Server nests and SQLite does not, and they share
    // a lexicon.
    private readonly int CommentEnd(ReadOnlySpan<char> span, int start)
    {
        if (!_lexicon.NestedComments)
        {
            var close = span[(start + 2)..].IndexOf("*/");
            if (close < 0) return -1;
            // The '*' of the closing */ can also end an inner /* (as in "/* a /*/"): look one character further.
            return span.Slice(start + 2, close + 1).Contains("/*", StringComparison.Ordinal) ? -1 : start + close + 4;
        }
        var depth = 1;
        var i = start + 2;
        while (i + 1 < span.Length)
        {
            if (span[i] == '/' && span[i + 1] == '*') { depth++; i += 2; }
            else if (span[i] == '*' && span[i + 1] == '/')
            {
                i += 2;
                if (--depth == 0) return i;
            }
            else i++;
        }
        return -1;
    }

    private bool Emit(SqlTokenKind kind, int start, int end)
    {
        Kind = kind;
        Start = start;
        Text = _sql[start..end];
        AfterDot = start > 0 && _sql[start - 1] == '.' && QualifierEndsAt(start - 1);
        _pos = kind == SqlTokenKind.Invalid ? _sql.Length : end;
        return true;
    }

    // True when the dot at <paramref name="dot"/> follows a name (t.col, [t].col, "t".col): the word after it is then a
    // member, not a keyword. A dot that ends a number (SELECT 1.INTO x) or follows nothing qualifies nothing.
    private bool QualifierEndsAt(int dot)
    {
        if (dot == 0) return false;
        var c = _sql[dot - 1];
        if (c is ']' or '"' or '`') return true;
        var i = dot - 1;
        var digitsOnly = true;
        while (i >= 0 && (char.IsLetterOrDigit(_sql[i]) || _sql[i] is '_' or '$' or '@' or '#'))
        {
            if (!char.IsAsciiDigit(_sql[i])) digitsOnly = false;
            i--;
        }
        return i < dot - 1 && !digitsOnly;
    }
}
