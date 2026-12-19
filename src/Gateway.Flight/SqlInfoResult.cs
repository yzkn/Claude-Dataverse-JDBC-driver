using Apache.Arrow;
using System.Reflection;
using Apache.Arrow.Types;

namespace Gateway.Flight;

/// <summary>
/// Flight SQL の CommandGetSqlInfo 応答(最小限の値)。JDBC ドライバーは接続時に
/// GetSqlInfo を呼び、エラーだと接続が中断する。値が無いと DatabaseMetaData の
/// supportsBatchUpdates などが偽になり、DBeaver が 1 行ずつ更新するため、
/// サーバー名・版数と、バッチ更新・DDL などの真偽を返す。番号は apache/arrow の format/FlightSql.proto の SqlInfo。
/// </summary>
public static class SqlInfoResult
{
    public static Schema Schema { get; } = BuildSchema();

    // SqlInfo の番号(format/FlightSql.proto)
    public const uint ServerName = 0;            // utf8
    public const uint ServerVersion = 1;         // utf8
    public const uint ServerArrowVersion = 2;    // utf8
    public const uint ServerReadOnly = 3;        // bool
    public const uint ServerSql = 4;             // bool
    public const uint ServerSubstrait = 5;       // bool
    public const uint DdlCatalog = 500;          // bool
    public const uint DdlSchema = 501;           // bool
    public const uint DdlTable = 502;            // bool
    public const uint AllTablesAreSelectable = 506; // bool
    public const uint TransactionsSupported = 563;  // bool
    public const uint BatchUpdatesSupported = 572;  // bool
    public const uint SavepointsSupported = 573;    // bool

    // union の子の番号(BuildSchema の順)
    private const sbyte StringChild = 0;
    private const sbyte BoolChild = 1;

    /// <summary>このサーバーが返す値(番号 → 文字列か真偽)。</summary>
    public static IReadOnlyDictionary<uint, object> Values { get; } = BuildValues();

    private static IReadOnlyDictionary<uint, object> BuildValues()
    {
        var asm = typeof(SqlInfoResult).Assembly;
        var version = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? asm.GetName().Version?.ToString() ?? "0.0.0";
        var plus = version.IndexOf('+');
        if (plus >= 0) version = version[..plus]; // ビルドのメタデータ(+コミット)は外す
        var arrow = typeof(RecordBatch).Assembly.GetName().Version?.ToString() ?? "";
        return new SortedDictionary<uint, object>
        {
            [ServerName] = "DataverseGW",
            [ServerVersion] = version,
            [ServerArrowVersion] = arrow,
            [ServerReadOnly] = false,
            [ServerSql] = true,
            [ServerSubstrait] = false,
            [DdlCatalog] = false,
            [DdlSchema] = false,
            [DdlTable] = true,           // CREATE TABLE / ALTER TABLE ADD(DdlExecutor)
            [AllTablesAreSelectable] = true,
            [TransactionsSupported] = false,
            [BatchUpdatesSupported] = true, // 準備文の DoPut に複数行をまとめて受ける
            [SavepointsSupported] = false,
        };
    }

    /// <summary>
    /// 求められた番号の値を返す。<paramref name="requested"/> が空なら、持っている値をすべて返す
    /// (仕様: info を省略したら全件)。知らない番号は返さない。
    /// </summary>
    public static RecordBatch Build(IEnumerable<uint>? requested)
    {
        var ids = requested?.ToList() is { Count: > 0 } list
            ? list.Distinct().Where(Values.ContainsKey).ToList()
            : Values.Keys.ToList();

        var infoName = new UInt32Array.Builder();
        var typeIds = new ArrowBuffer.Builder<sbyte>();
        var offsets = new ArrowBuffer.Builder<int>();
        var strings = new StringArray.Builder();
        var bools = new BooleanArray.Builder();
        foreach (var id in ids)
        {
            infoName.Append(id);
            switch (Values[id])
            {
                case string str:
                    typeIds.Append(StringChild);
                    offsets.Append(strings.Length);
                    strings.Append(str);
                    break;
                case bool b:
                    typeIds.Append(BoolChild);
                    offsets.Append(bools.Length);
                    bools.Append(b);
                    break;
                default:
                    throw new NotSupportedException($"SqlInfo {id}: 値の型 {Values[id].GetType().Name} は未対応");
            }
        }

        var valueField = (Field)Schema.GetFieldByName("value");
        var unionType = (UnionType)valueField.DataType;
        var children = unionType.Fields.Select((f, i) => i switch
        {
            StringChild => (IArrowArray)strings.Build(),
            BoolChild => bools.Build(),
            _ => BuildEmpty(f),
        }).ToArray();
        var unionData = new ArrayData(
            unionType, length: ids.Count, nullCount: 0, offset: 0,
            buffers: new[] { typeIds.Build(), offsets.Build() },
            children: children.Select(c => c.Data).ToArray());
        var valueArray = new DenseUnionArray(unionData);
        return new RecordBatch(Schema, new IArrowArray[] { infoName.Build(), valueArray }, ids.Count);
    }

    private static Schema BuildSchema()
    {
        var valueUnion = new UnionType(
            new[]
            {
                new Field("string_value", StringType.Default, true),
                new Field("bool_value", BooleanType.Default, true),
                new Field("bigint_value", Int64Type.Default, true),
                new Field("int32_bitmask", Int32Type.Default, true),
                new Field("string_list", new ListType(new Field("item", StringType.Default, true)), true),
                new Field("int32_to_int32_list_map",
                    new ListType(new Field("entries",
                        new StructType(new[]
                        {
                            new Field("key", Int32Type.Default, false),
                            new Field("value", new ListType(new Field("item", Int32Type.Default, true)), true),
                        }), false)), true),
            },
            new[] { 0, 1, 2, 3, 4, 5 },
            UnionMode.Dense);

        return new Schema.Builder()
            .Field(new Field("info_name", UInt32Type.Default, false))
            .Field(new Field("value", valueUnion, true))
            .Build();
    }

    public static RecordBatch Empty()
    {
        var infoName = new UInt32Array.Builder().Build();
        var valueField = (Field)Schema.GetFieldByName("value");
        var unionType = (UnionType)valueField.DataType;
        var children = unionType.Fields.Select(BuildEmpty).ToArray();
        var unionData = new ArrayData(
            unionType, length: 0, nullCount: 0, offset: 0,
            buffers: new[] { ArrowBuffer.Empty, ArrowBuffer.Empty },
            children: children.Select(c => c.Data).ToArray());
        var valueArray = new DenseUnionArray(unionData);
        return new RecordBatch(Schema, new IArrowArray[] { infoName, valueArray }, 0);
    }

    private static IArrowArray BuildEmpty(Field field) => field.DataType.TypeId switch
    {
        ArrowTypeId.String => new StringArray.Builder().Build(),
        ArrowTypeId.Boolean => new BooleanArray.Builder().Build(),
        ArrowTypeId.Int64 => new Int64Array.Builder().Build(),
        ArrowTypeId.Int32 => new Int32Array.Builder().Build(),
        ArrowTypeId.List => EmptyList((ListType)field.DataType),
        _ => throw new NotSupportedException($"SqlInfo union member not handled: {field.DataType.TypeId}"),
    };

    private static IArrowArray EmptyList(ListType type)
    {
        var valueChild = BuildEmptyByType(type.ValueDataType);
        var offsets = new ArrowBuffer.Builder<int>().Append(0).Build();
        var data = new ArrayData(
            type, length: 0, nullCount: 0, offset: 0,
            buffers: new[] { ArrowBuffer.Empty, offsets },
            children: new[] { valueChild.Data });
        return new ListArray(data);
    }

    private static IArrowArray BuildEmptyByType(IArrowType type) => type.TypeId switch
    {
        ArrowTypeId.String => new StringArray.Builder().Build(),
        ArrowTypeId.Int32 => new Int32Array.Builder().Build(),
        ArrowTypeId.List => EmptyList((ListType)type),
        ArrowTypeId.Struct => EmptyStruct((StructType)type),
        _ => throw new NotSupportedException($"SqlInfo nested type not handled: {type.TypeId}"),
    };

    private static IArrowArray EmptyStruct(StructType type)
    {
        var children = type.Fields.Select(f => BuildEmptyByType(f.DataType)).ToArray();
        var data = new ArrayData(
            type, length: 0, nullCount: 0, offset: 0,
            buffers: new[] { ArrowBuffer.Empty },
            children: children.Select(c => c.Data).ToArray());
        return new StructArray(data);
    }
}
