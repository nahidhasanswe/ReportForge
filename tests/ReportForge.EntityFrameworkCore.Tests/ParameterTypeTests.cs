using System.Data;
using AspNet.Core.ReportForge.Data;
using Microsoft.Data.SqlClient;

namespace AspNet.Core.ReportForge.EntityFrameworkCore.Tests;

public sealed class ParameterTypeTests
{
    [Fact]
    public void Any_dictionary_of_names_gives_parameters_of_those_names()
    {
        using var text = new SqlCommand();
        using var numbers = new SqlCommand();

        ProcedureParameters.Add(text, new Dictionary<string, string> { ["From"] = "2026-01-01" });
        ProcedureParameters.Add(numbers, new Dictionary<string, int> { ["@Count"] = 3 });

        Assert.Equal(("@From", "2026-01-01"), (text.Parameters[0].ParameterName, text.Parameters[0].Value));
        Assert.Equal(("@Count", 3), (numbers.Parameters[0].ParameterName, numbers.Parameters[0].Value));
        Assert.Single(text.Parameters.Cast<SqlParameter>());
    }

    [Fact]
    public void A_list_is_not_taken_for_an_object_of_parameters()
    {
        using var command = new SqlCommand();

        Assert.Throws<ArgumentException>(() => ProcedureParameters.Add(command, new List<int> { 1 }));
    }

    [Fact]
    public void Dates_with_times_are_sent_with_full_precision()
    {
        using var command = new SqlCommand();

        ProcedureParameters.Add(command, new { To = new DateTime(2026, 2, 1).AddTicks(-1), Day = (DateTime?)null });

        // "datetime" would round the first value into February.
        Assert.Equal(SqlDbType.DateTime2, command.Parameters["@To"].SqlDbType);
    }
}
