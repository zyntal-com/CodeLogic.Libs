using CL.Data.Sql;

namespace Data.Tests.Sql;

/// <summary>
/// Block comments are lexed the way the server does it: MariaDB runs <c>/*M! ... */</c>, PostgreSQL nests comments. Where
/// servers disagree the statement is unknown, never neutral.
/// </summary>
public sealed class SqlCommentLexingTests
{
    private static SessionSqlRules Rules(SqlLexicon lexicon) =>
        new(["SELECT"], ["GET_LOCK", "pg_advisory_lock"], lexicon: lexicon);

    public static TheoryData<string> Lexicons => new() { "Standard", "MySql", "PostgreSql" };

    private static SqlLexicon Lexicon(string name) => name switch
    {
        "MySql" => SqlLexicon.MySql,
        "PostgreSql" => SqlLexicon.PostgreSql,
        _ => SqlLexicon.Standard,
    };

    [Theory]
    [InlineData("SELECT 1 /*M! , GET_LOCK('x',0) */")]
    [InlineData("SELECT 1 /*M!100100 , GET_LOCK('x',0) */")]
    [InlineData("SELECT 1 /*m! , 2 */")]
    [InlineData("SELECT 1 /*! , GET_LOCK('x',0) */")]
    [InlineData("SELECT 1 /*!50700 , 2 */")]
    public void Executable_comments_may_change_the_session(string sql)
    {
        Assert.True(Rules(SqlLexicon.MySql).MayChangeSession(sql));
        Assert.True(Rules(SqlLexicon.Standard).MayChangeSession(sql));
        Assert.True(Rules(SqlLexicon.PostgreSql).MayChangeSession(sql));
    }

    [Theory]
    [InlineData("SELECT 1 /* M! not at the start */")]
    [InlineData("SELECT 1 /*M */")]
    [InlineData("SELECT 1 /*M*/")]
    [InlineData("SELECT 1 /**/")]
    [InlineData("SELECT 1 /* ! */")]
    public void Ordinary_comments_stay_neutral(string sql)
    {
        Assert.False(Rules(SqlLexicon.MySql).MayChangeSession(sql));
        Assert.False(Rules(SqlLexicon.Standard).MayChangeSession(sql));
        Assert.False(Rules(SqlLexicon.PostgreSql).MayChangeSession(sql));
    }

    [Theory]
    // PostgreSQL: the comment ends at the second */, so the lock call is code and the trailing -- comment hides the quote.
    [InlineData("SELECT 1 /* /* */ ' */ , pg_advisory_lock(1) --'")]
    [InlineData("SELECT 1 /* a /* b */ c */ , pg_advisory_lock(1)")]
    [InlineData("SELECT 1 /* /* /* */ */ */ , pg_advisory_lock(1)")]
    [InlineData("SELECT 1 /* a /*/ b */ */ , pg_advisory_lock(1)")]       // "/*/" opens an inner comment
    [InlineData("SELECT 1 /* /* */")]                                      // the outer comment is not closed
    public void Postgresql_nests_block_comments(string sql) => Assert.True(Rules(SqlLexicon.PostgreSql).MayChangeSession(sql));

    [Theory]
    [InlineData("SELECT 1 /* /* */ */")]
    [InlineData("SELECT 1 /* a /* b /* c */ d */ e */ + 2")]
    [InlineData("SELECT 1 /* pg_advisory_lock(1) /* inner */ pg_advisory_lock(2) */")]
    [InlineData("SELECT /* a /*/ b */ c */ 1")]
    public void Postgresql_nested_comments_hide_their_whole_content(string sql) =>
        Assert.False(Rules(SqlLexicon.PostgreSql).MayChangeSession(sql));

    /// <summary>SQL Server nests, SQLite and MySQL do not: with an inner <c>/*</c> the end of the comment is not known.</summary>
    [Theory]
    [InlineData("SELECT 1 /* /* */ ' */ , GET_LOCK('x',0) --'")]
    [InlineData("SELECT 1 /* /* */ */")]
    [InlineData("SELECT 1 /* a /* b */")]
    [InlineData("SELECT 1 /* a /*/")]
    public void An_inner_comment_start_is_unknown_where_comments_do_not_nest(string sql)
    {
        Assert.True(Rules(SqlLexicon.MySql).MayChangeSession(sql));
        Assert.True(Rules(SqlLexicon.Standard).MayChangeSession(sql));
        Assert.False(SqlClassifier.IsPlainRead(sql, SqlLexicon.Standard));
        Assert.False(SqlClassifier.IsPlainRead(sql, SqlLexicon.MySql));
    }

    [Theory]
    [MemberData(nameof(Lexicons))]
    public void Plain_comments_are_skipped_on_every_dialect(string lexicon)
    {
        var rules = Rules(Lexicon(lexicon));
        Assert.False(rules.MayChangeSession("/* tag */ SELECT /* one */ 1 /* GET_LOCK('x',0) */"));
        Assert.False(rules.MayChangeSession("SELECT 1 /* a * b / c */"));
        Assert.False(rules.MayChangeSession("SELECT 1 /*/ slash first */"));
        Assert.True(rules.MayChangeSession("SELECT 1 /* unterminated"));
        Assert.True(rules.MayChangeSession("SELECT 1 /*/"));
        Assert.True(SqlClassifier.IsPlainRead("SELECT 1 /* a comment */", Lexicon(lexicon)));
    }

    [Fact]
    public void A_nested_comment_does_not_hide_a_write_from_the_read_classifier()
    {
        const string sql = "SELECT 1 /* /* */ ' */ ; DELETE FROM t --'";
        Assert.False(SqlClassifier.IsPlainRead(sql, SqlLexicon.PostgreSql));
        Assert.False(SqlClassifier.IsPlainRead(sql, SqlLexicon.Standard));
        Assert.True(SqlClassifier.IsPlainRead("SELECT 1 /* /* */ */", SqlLexicon.PostgreSql));
    }
}
