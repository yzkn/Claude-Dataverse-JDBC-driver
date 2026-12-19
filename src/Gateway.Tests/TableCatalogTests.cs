using Gateway.Dataverse;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Gateway.Tests;

/// <summary>ナビゲーターのテーブルの一覧(全件の列挙・Gateway:TableFilter・キャッシュ)。</summary>
public class TableCatalogTests
{
    private static readonly string[] All = { "contact", "account", "poc_gadget", "poc_widget", "msdyn_x", "adx_y", "new_book" };

    [Fact]
    public void 絞り込みが空なら全件を昇順で返す()
    {
        var r = TableCatalog.Apply(All, TableCatalog.ParseFilter(null));
        Assert.Equal(new[] { "account", "adx_y", "contact", "msdyn_x", "new_book", "poc_gadget", "poc_widget" }, r);
    }

    [Fact]
    public void 含めるパターンに合うものだけを返す()
    {
        var r = TableCatalog.Apply(All, TableCatalog.ParseFilter("poc_%, account; contact"));
        Assert.Equal(new[] { "account", "contact", "poc_gadget", "poc_widget" }, r);
    }

    [Fact]
    public void 除外だけなら全件から除く()
    {
        var r = TableCatalog.Apply(All, TableCatalog.ParseFilter("!msdyn_%, !adx_%"));
        Assert.Equal(new[] { "account", "contact", "new_book", "poc_gadget", "poc_widget" }, r);
    }

    [Fact]
    public void 含めると除外を組み合わせる()
    {
        var r = TableCatalog.Apply(All, TableCatalog.ParseFilter("poc_%, !poc_widget"));
        Assert.Equal(new[] { "poc_gadget" }, r);
    }

    [Theory]
    [InlineData("POC_Gadget", "poc_%", true)]
    [InlineData("poc_gadget", "poc_gadge_", true)]
    [InlineData("poc_gadget", "poc_gadge", false)]
    [InlineData("a.b", "a_b", true)]
    [InlineData("axb", "a.b", false)]
    public void LIKE_の一致(string value, string pattern, bool expected)
        => Assert.Equal(expected, TableCatalog.LikeMatch(value, pattern));

    [Fact]
    public void 期限内はキャッシュを返し_Invalidate_で取り直す()
    {
        var calls = 0;
        var names = new List<string> { "account" };
        var cat = new TableCatalog(() => { calls++; return names.ToList(); }, null, TimeSpan.FromMinutes(5), NullLogger.Instance);

        Assert.Equal(new[] { "account" }, cat.ListTables());
        names.Add("new_book");
        Assert.Equal(new[] { "account" }, cat.ListTables());
        Assert.Equal(1, calls);

        cat.Invalidate();
        Assert.Equal(new[] { "account", "new_book" }, cat.ListTables());
        Assert.Equal(2, calls);
    }

    [Fact]
    public void 取り直しに失敗したら前回の一覧を返す()
    {
        var fail = false;
        var cat = new TableCatalog(() => fail ? throw new InvalidOperationException("x") : new[] { "account" },
            null, TimeSpan.Zero.Add(TimeSpan.FromTicks(1)), NullLogger.Instance);
        Assert.Equal(new[] { "account" }, cat.ListTables());
        fail = true;
        Thread.Sleep(5);
        Assert.Equal(new[] { "account" }, cat.ListTables());
    }

    [Fact]
    public void 初回の取得に失敗したら例外を投げる()
    {
        var cat = new TableCatalog(() => throw new InvalidOperationException("x"), null, TimeSpan.FromMinutes(5), NullLogger.Instance);
        Assert.Throws<InvalidOperationException>(() => cat.ListTables());
    }
}
