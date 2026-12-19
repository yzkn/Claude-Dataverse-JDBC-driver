using Gateway.Flight;
using Xunit;

namespace Gateway.Tests;

/// <summary>進捗仮想テーブル gateway_progress の判定(3.1.5)。JDBC の準備文でも横取りするため。</summary>
public class ProgressQueryTests
{
    [Theory]
    [InlineData("SELECT * FROM gateway_progress")]
    [InlineData("select id, rows_done\nfrom   GATEWAY_PROGRESS where status = 'running'")]
    public void Progress_queries_are_detected(string sql)
        => Assert.True(FlightSqlService.IsProgressQuery(sql));

    [Theory]
    [InlineData("SELECT * FROM poc_gadget")]
    [InlineData("SELECT * FROM gateway_progress_archive")]
    public void Other_queries_are_not_detected(string sql)
        => Assert.False(FlightSqlService.IsProgressQuery(sql));
}
