using System.Text;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Gateway.Dataverse;

/// <summary>
/// 現在時刻の関数を UTC 版に置き換える。
/// Sql4Cds の <c>GETDATE()</c>・<c>SYSDATETIME()</c>・<c>CURRENT_TIMESTAMP</c> はゲートウェイの PC の現地時刻を返すが、
/// Dataverse の日時の列は UTC で読み書きし、ゲートウェイは日時を UTC（<c>timestamp[us, tz=UTC]</c>）として返す。
/// そのままだと、現在時刻が PC のオフセットの分だけずれた瞬間になり、<c>WHERE createdon &gt; DATEADD(day, -1, GETDATE())</c>
/// のような絞り込みもずれる。トークン単位で置き換えるので、文字列やコメントの中は変えない。
/// </summary>
public static class SqlTimeRewriter
{
    private static readonly Dictionary<string, string> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GETDATE"] = "GETUTCDATE",
        ["SYSDATETIME"] = "SYSUTCDATETIME",
    };

    public static string ToUtc(string sql)
    {
        if (string.IsNullOrEmpty(sql)) return sql;
        // 速い経路: 対象の名前を含まなければ解析しない
        if (sql.IndexOf("GETDATE", StringComparison.OrdinalIgnoreCase) < 0
            && sql.IndexOf("SYSDATETIME", StringComparison.OrdinalIgnoreCase) < 0
            && sql.IndexOf("CURRENT_TIMESTAMP", StringComparison.OrdinalIgnoreCase) < 0)
            return sql;

        IList<TSqlParserToken> tokens;
        try
        {
            using var reader = new StringReader(sql);
            tokens = new TSql160Parser(initialQuotedIdentifiers: true).GetTokenStream(reader, out var errors);
            if (errors.Count > 0) return sql; // 字句にできないものは、そのまま Sql4Cds に任せる
        }
        catch (Exception)
        {
            return sql;
        }

        var sb = new StringBuilder(sql.Length + 16);
        var changed = false;
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.TokenType == TSqlTokenType.EndOfFile) break;

            if (t.TokenType == TSqlTokenType.Identifier
                && Functions.TryGetValue(t.Text, out var utcName)
                && NextSignificantIs(tokens, i, TSqlTokenType.LeftParenthesis)
                && !PreviousSignificantIs(tokens, i, TSqlTokenType.Dot))
            {
                sb.Append(utcName);
                changed = true;
                continue;
            }
            if (t.TokenType == TSqlTokenType.CurrentTimestamp)
            {
                sb.Append("GETUTCDATE()");
                changed = true;
                continue;
            }
            sb.Append(t.Text);
        }
        return changed ? sb.ToString() : sql;
    }

    private static bool NextSignificantIs(IList<TSqlParserToken> tokens, int i, TSqlTokenType type)
    {
        for (var j = i + 1; j < tokens.Count; j++)
        {
            if (IsTrivia(tokens[j].TokenType)) continue;
            return tokens[j].TokenType == type;
        }
        return false;
    }

    private static bool PreviousSignificantIs(IList<TSqlParserToken> tokens, int i, TSqlTokenType type)
    {
        for (var j = i - 1; j >= 0; j--)
        {
            if (IsTrivia(tokens[j].TokenType)) continue;
            return tokens[j].TokenType == type;
        }
        return false;
    }

    private static bool IsTrivia(TSqlTokenType t)
        => t is TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment;
}
