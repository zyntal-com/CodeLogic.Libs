using CL.Data.MySql;

namespace Data.MySql.Tests;

/// <summary>The session classifier sees what MySQL and MariaDB run inside comments.</summary>
public sealed class MySqlCommentLexingTests
{
    [Theory]
    [InlineData("SELECT 1 /*M! , GET_LOCK('x',0) */")]                   // MariaDB-only executable comment
    [InlineData("SELECT 1 /*M!100100 , GET_LOCK('x',0) */")]
    [InlineData("SELECT 1 /*! , GET_LOCK('x',0) */")]
    [InlineData("SELECT 1 /*!50700 , GET_LOCK('x',0) */")]
    [InlineData("SELECT 1 /* /* */ , GET_LOCK('x',0)")]
    [InlineData("SELECT 1 /* a /* b */ c */")]                           // an inner comment start: not trusted
    public void May_change_the_session(string sql) => Assert.True(MySqlDataProvider.Instance.MayChangeSession(sql));

    [Theory]
    [InlineData("SELECT 1 /* GET_LOCK('x',0) */")]
    [InlineData("SELECT 1 /* M! */")]
    [InlineData("/* tag */ SELECT 1 # GET_LOCK('x',0)")]
    public void Neutral(string sql) => Assert.False(MySqlDataProvider.Instance.MayChangeSession(sql));
}
