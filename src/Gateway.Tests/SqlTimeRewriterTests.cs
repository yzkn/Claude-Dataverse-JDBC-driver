using Gateway.Dataverse;
using Xunit;

namespace Gateway.Tests;

/// <summary>現在時刻の関数の UTC 版への置き換え（GETDATE が PC の現地時刻を返す件）。</summary>
public class SqlTimeRewriterTests
{
    [Theory]
    [InlineData("SELECT GETDATE()", "SELECT GETUTCDATE()")]
    [InlineData("select getdate() as now", "select GETUTCDATE() as now")]
    [InlineData("SELECT SYSDATETIME()", "SELECT SYSUTCDATETIME()")]
    [InlineData("SELECT CURRENT_TIMESTAMP", "SELECT GETUTCDATE()")]
    [InlineData("SELECT GETDATE ( )", "SELECT GETUTCDATE ( )")]
    [InlineData(
        "SELECT name FROM account WHERE createdon > DATEADD(day, -1, GETDATE())",
        "SELECT name FROM account WHERE createdon > DATEADD(day, -1, GETUTCDATE())")]
    [InlineData(
        "UPDATE poc_gadget SET poc_checked = GETDATE() WHERE poc_name = 'x'",
        "UPDATE poc_gadget SET poc_checked = GETUTCDATE() WHERE poc_name = 'x'")]
    public void Replaces_local_now_functions(string input, string expected)
        => Assert.Equal(expected, SqlTimeRewriter.ToUtc(input));

    [Theory]
    [InlineData("SELECT GETUTCDATE()")]
    [InlineData("SELECT SYSUTCDATETIME(), SYSDATETIMEOFFSET()")]
    [InlineData("SELECT 'GETDATE()' AS s")] // 文字列の中は変えない
    [InlineData("SELECT 1 -- GETDATE()\n")] // コメントの中は変えない
    [InlineData("SELECT 1 /* CURRENT_TIMESTAMP */")]
    [InlineData("SELECT [getdate] FROM t")] // 括弧で囲んだ識別子（列名）は変えない
    [InlineData("SELECT getdate FROM t")] // 関数呼び出しでない識別子は変えない
    [InlineData("SELECT name FROM account")]
    [InlineData("")]
    public void Leaves_other_text_unchanged(string input)
        => Assert.Equal(input, SqlTimeRewriter.ToUtc(input));

    [Fact]
    public void Keeps_hint_comments_and_formatting()
    {
        const string sql = "/* dv:batch=100 */\r\nINSERT INTO poc_gadget (poc_name, poc_at)\r\n  VALUES ('a', GETDATE())";
        Assert.Equal(sql.Replace("GETDATE", "GETUTCDATE"), SqlTimeRewriter.ToUtc(sql));
    }
}
