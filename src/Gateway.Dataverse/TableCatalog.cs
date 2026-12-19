using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;

namespace Gateway.Dataverse;

/// <summary>
/// ナビゲーター(GetTables)に見せるテーブルの一覧。Dataverse の全テーブルの論理名を列挙し、
/// 設定 <c>Gateway:TableFilter</c> で絞り込み、<c>Gateway:TableListCacheSeconds</c> の間キャッシュする。
/// DDL でテーブルを作ったあとは <see cref="Invalidate"/> で消す。
/// </summary>
public sealed class TableCatalog
{
    private readonly Func<IReadOnlyList<string>> _load;
    private readonly IReadOnlyList<FilterRule> _filter;
    private readonly TimeSpan _ttl;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private IReadOnlyList<string>? _cached;
    private DateTime _loadedAt;

    /// <summary>絞り込みの 1 項目。LIKE のパターン(<c>%</c>・<c>_</c>)と、除外(先頭が <c>!</c>)か。</summary>
    public sealed record FilterRule(string Pattern, bool Exclude);

    public TableCatalog(DataverseConnection connection, IConfiguration config, ILogger<TableCatalog> log)
        : this(() => LoadFromDataverse(connection),
               config["Gateway:TableFilter"],
               TimeSpan.FromSeconds(config.GetValue<int?>("Gateway:TableListCacheSeconds") ?? 300),
               log)
    {
    }

    /// <summary>テスト用: 列挙の関数を差し替える。</summary>
    public TableCatalog(Func<IReadOnlyList<string>> load, string? filter, TimeSpan ttl, ILogger log)
    {
        _load = load;
        _filter = ParseFilter(filter);
        _ttl = ttl;
        _log = log;
    }

    /// <summary>絞り込み後の論理名(昇順)。列挙に失敗したときは、前回の一覧があればそれを返す。</summary>
    public IReadOnlyList<string> ListTables()
    {
        lock (_gate)
        {
            if (_cached is not null && (_ttl <= TimeSpan.Zero || DateTime.UtcNow - _loadedAt < _ttl))
                return _cached;
            try
            {
                _cached = Apply(_load(), _filter);
                _loadedAt = DateTime.UtcNow;
                _log.LogInformation("テーブルの一覧を取得: {Count} 件(絞り込み {Rules} 項目)", _cached.Count, _filter.Count);
            }
            catch (Exception ex) when (_cached is not null)
            {
                _log.LogWarning(ex, "テーブルの一覧の取得に失敗。前回の一覧({Count} 件)を返す", _cached.Count);
            }
            return _cached;
        }
    }

    /// <summary>キャッシュを消す(CREATE TABLE のあとなど)。</summary>
    public void Invalidate()
    {
        lock (_gate) _cached = null;
    }

    /// <summary>
    /// <c>Gateway:TableFilter</c> を解析する。カンマ・セミコロン区切りの LIKE パターン。先頭が <c>!</c> なら除外。
    /// 例 <c>poc_%, account, contact</c>、<c>!msdyn_%, !adx_%</c>。空なら全件。
    /// </summary>
    public static IReadOnlyList<FilterRule> ParseFilter(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return Array.Empty<FilterRule>();
        var rules = new List<FilterRule>();
        foreach (var raw in filter.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var exclude = raw.StartsWith('!');
            var pattern = exclude ? raw[1..].Trim() : raw;
            if (pattern.Length > 0) rules.Add(new FilterRule(pattern, exclude));
        }
        return rules;
    }

    /// <summary>
    /// 絞り込みを当てる。含める項目が 1 つも無ければ全件を候補にし、除外の項目に合うものを外す。
    /// 結果は重複を除いて昇順(大文字・小文字を区別しない)。
    /// </summary>
    public static IReadOnlyList<string> Apply(IEnumerable<string> names, IReadOnlyList<FilterRule> rules)
    {
        var includes = rules.Where(r => !r.Exclude).ToList();
        var excludes = rules.Where(r => r.Exclude).ToList();
        return names
            .Where(n => !string.IsNullOrEmpty(n))
            .Where(n => includes.Count == 0 || includes.Any(r => LikeMatch(n, r.Pattern)))
            .Where(n => !excludes.Any(r => LikeMatch(n, r.Pattern)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>SQL の LIKE(<c>%</c>=任意の文字列、<c>_</c>=任意の 1 文字)。大文字・小文字を区別しない。</summary>
    public static bool LikeMatch(string value, string pattern)
    {
        var regex = "^" + Regex.Escape(pattern).Replace("%", ".*").Replace("_", ".") + "$";
        return Regex.IsMatch(value, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    // 全テーブルの論理名。内部用(IsPrivate)は SQL で読めないので外す
    private static IReadOnlyList<string> LoadFromDataverse(DataverseConnection connection)
    {
        var resp = (RetrieveAllEntitiesResponse)connection.Client.Execute(new RetrieveAllEntitiesRequest
        {
            EntityFilters = EntityFilters.Entity,
            RetrieveAsIfPublished = true,
        });
        return resp.EntityMetadata
            .Where(e => e.IsPrivate != true && !string.IsNullOrEmpty(e.LogicalName))
            .Select(e => e.LogicalName)
            .ToList();
    }
}
