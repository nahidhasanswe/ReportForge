using System.Data;
using AspNet.Core.ReportForge.Data;
using Microsoft.Data.SqlClient;

namespace AspNet.Core.ReportForge.EntityFrameworkCore.Tests;

public sealed class ParameterTypeTests
{
    [Fact]
    public void Dates_with_times_are_sent_with_full_precision()
    {
        using var command = new SqlCommand();

        ProcedureParameters.Add(command, new { To = new DateTime(2026, 2, 1).AddTicks(-1), Day = (DateTime?)null });

        // "datetime" would round the first value into February.
        Assert.Equal(SqlDbType.DateTime2, command.Parameters["@To"].SqlDbType);
    }
}
