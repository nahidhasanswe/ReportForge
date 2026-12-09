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

    private sealed class ReadOnlyParameters(Dictionary<string, int> inner) : IReadOnlyDictionary<string, int>
    {
        public int this[string key] => inner[key];
        public IEnumerable<string> Keys => inner.Keys;
        public IEnumerable<int> Values => inner.Values;
        public int Count => inner.Count;
        public bool ContainsKey(string key) => inner.ContainsKey(key);
        public bool TryGetValue(string key, out int value) => inner.TryGetValue(key, out value);
        public IEnumerator<KeyValuePair<string, int>> GetEnumerator() => inner.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void A_read_only_dictionary_is_a_set_of_parameters_too()
    {
        using var command = new SqlCommand();

        ProcedureParameters.Add(command, new ReadOnlyParameters(new() { ["Count"] = 3, ["@Skip"] = 1 }));

        Assert.Equal([("@Count", 3), ("@Skip", 1)], command.Parameters.Cast<SqlParameter>().Select(p => (p.ParameterName, (int)p.Value)));
    }

    [Fact]
    public void A_json_number_too_large_for_any_parameter_is_explained_by_name()
    {
        using var document = System.Text.Json.JsonDocument.Parse("""{ "Amount": 1e30, "Fine": 1e5 }""");

        var ex = Assert.Throws<ReportDataException>(() => ProcedureParameters.FromJson(document.RootElement));

        Assert.Contains("Amount", ex.Message);
        using var command = new SqlCommand();
        Assert.Throws<ReportDataException>(() => ProcedureParameters.Add(command, document.RootElement));
    }

    [Fact]
    public void Json_numbers_that_fit_are_kept_exact()
    {
        using var document = System.Text.Json.JsonDocument.Parse("""{ "a": 1e5, "b": 79228162514264337593543950335, "c": -0.0000001 }""");

        var values = ProcedureParameters.FromJson(document.RootElement);

        Assert.Equal(100000m, values["a"]);
        Assert.Equal(decimal.MaxValue, values["b"]);
        Assert.Equal(-0.0000001m, values["c"]);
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
