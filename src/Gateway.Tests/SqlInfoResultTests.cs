using Apache.Arrow;
using Apache.Arrow.Ipc;
using Gateway.Flight;
using Xunit;

namespace Gateway.Tests;

/// <summary>GetSqlInfo の値(バッチ更新・DDL など。DBeaver が 1 行ずつ更新しないため)。</summary>
public class SqlInfoResultTests
{
    // info_name → 値(文字列か真偽)を読み出す
    private static Dictionary<uint, object?> Decode(RecordBatch batch)
    {
        var names = (UInt32Array)batch.Column(0);
        var union = (DenseUnionArray)batch.Column(1);
        var map = new Dictionary<uint, object?>();
        for (var i = 0; i < batch.Length; i++)
        {
            var child = union.Fields[union.TypeIds[i]];
            var off = union.ValueOffsets[i];
            map[names.GetValue(i)!.Value] = child switch
            {
                StringArray s => s.GetString(off),
                BooleanArray b => b.GetValue(off),
                _ => throw new InvalidOperationException(child.GetType().Name),
            };
        }
        return map;
    }

    [Fact]
    public void 求めが空なら持っている値をすべて返す()
    {
        var batch = SqlInfoResult.Build(null);
        var map = Decode(batch);
        Assert.Equal(SqlInfoResult.Values.Count, batch.Length);
        Assert.Equal("DataverseGW", map[SqlInfoResult.ServerName]);
        Assert.Equal(true, map[SqlInfoResult.BatchUpdatesSupported]);
        Assert.Equal(true, map[SqlInfoResult.DdlTable]);
        Assert.Equal(false, map[SqlInfoResult.ServerReadOnly]);
        Assert.Equal(false, map[SqlInfoResult.TransactionsSupported]);
        Assert.False(string.IsNullOrEmpty((string?)map[SqlInfoResult.ServerVersion]));
        Assert.DoesNotContain('+', (string)map[SqlInfoResult.ServerVersion]!);
    }

    [Fact]
    public void 求めた番号だけを返し_知らない番号は返さない()
    {
        var map = Decode(SqlInfoResult.Build(new uint[] { 572, 0, 99999, 572 }));
        Assert.Equal(2, map.Count);
        Assert.Equal(true, map[572]);
        Assert.Equal("DataverseGW", map[0]);
    }

    [Fact]
    public void 知らない番号だけなら0行()
    {
        var batch = SqlInfoResult.Build(new uint[] { 99999 });
        Assert.Equal(0, batch.Length);
    }

    [Fact]
    public void IPC_で書いて読み戻せる()
    {
        var batch = SqlInfoResult.Build(null);
        using var ms = new MemoryStream();
        using (var w = new ArrowStreamWriter(ms, batch.Schema, leaveOpen: true))
        {
            w.WriteRecordBatch(batch);
            w.WriteEnd();
        }
        ms.Position = 0;
        using var r = new ArrowStreamReader(ms);
        var back = r.ReadNextRecordBatch();
        Assert.NotNull(back);
        Assert.Equal(Decode(batch), Decode(back!));
    }
}
