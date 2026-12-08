using System.Data;
using System.Dynamic;
using System.Text.Json;
using AspNet.Core.ReportForge.Data;

namespace AspNet.Core.ReportForge.EntityFrameworkCore.Tests;

/// <summary>The shaping rules, with an in-memory reader instead of a database.</summary>
public sealed class MappingTests
{
    private static DataTable Table(string[] columns, params object?[][] rows)
    {
        var table = new DataTable($"t{Guid.NewGuid():N}");
        for (var i = 0; i < columns.Length; i++) table.Columns.Add($"c{i}", typeof(object)).Caption = columns[i];
        foreach (var row in rows) table.Rows.Add(row.Select(v => v ?? DBNull.Value).ToArray());
        return table;
    }

    private static async Task<IDictionary<string, object?>> Map(DataTable[] tables, params ResultSet[] sets)
    {
        var data = new DataSet();
        data.Tables.AddRange(tables);
        await using var reader = data.CreateDataReader();
        return await DbDataReaderMapper.ReadAsync(reader, "proc", sets, default);
    }

    private static List<ExpandoObject> List(object? value) => Assert.IsType<List<ExpandoObject>>(value);

    [Fact]
    public async Task One_unnamed_result_set_becomes_rows_and_a_count()
    {
        var model = await Map([Table(["a"], [1], [null])]);

        Assert.Equal(2, model["RowCount"]);
        Assert.Equal([1, null], List(model["Rows"]).Select(r => ((IDictionary<string, object?>)r)["c0"]));
    }

    [Fact]
    public async Task Named_sets_are_a_row_or_a_list_even_when_empty()
    {
        var model = await Map([Table(["a"]), Table(["a"], [1]), Table(["a"])],
            ResultSet.Single("Header"), ResultSet.List("Items"), ResultSet.List("Notes"));

        Assert.Null(model["Header"]);
        Assert.Single(List(model["Items"]));
        Assert.Empty(List(model["Notes"]));
    }

    [Fact]
    public async Task A_shape_that_differs_from_the_declaration_is_refused()
    {
        await Assert.ThrowsAsync<ReportDataException>(() => Map([Table(["a"]), Table(["a"])]));
        await Assert.ThrowsAsync<ReportDataException>(() => Map([Table(["a"])], ResultSet.List("x"), ResultSet.List("y")));
        await Assert.ThrowsAsync<ReportDataException>(() => Map([Table(["a"], [1], [2])], ResultSet.Single("x")));
        await Assert.ThrowsAsync<ReportDataException>(() => Map([Table(["a"]), Table(["a"])], ResultSet.List("x"), ResultSet.List("x")));
    }

    [Fact]
    public void Parameter_json_accepts_single_values_only()
    {
        using var document = JsonDocument.Parse("""{ "a": 1, "b": 5000000000, "c": 1.50, "d": "x", "e": null, "f": true }""");

        var values = ProcedureParameters.FromJson(document.RootElement);

        Assert.Equal(new object?[] { 1, 5000000000L, 1.50m, "x", null, true }, values.Values);
        using var nested = JsonDocument.Parse("""{ "a": [1] }""");
        Assert.Throws<ReportDataException>(() => ProcedureParameters.FromJson(nested.RootElement));
    }

    [Fact]
    public void A_sidecar_is_read_and_a_broken_one_explained()
    {
        var procedure = ReportProcedure.Parse("""
            { // comments are fine
              "storedProcedure": "dbo.p", "parameters": { "Id": 1 },
              "resultSets": [ { "name": "H", "singleRow": true }, { "name": "I" }, ],
            }
            """, "x.sp.json");

        Assert.Equal("dbo.p", procedure.Name);
        Assert.Equal([ResultSet.Single("H"), ResultSet.List("I")], procedure.ResultSets);
        foreach (var broken in new[] { "{", "{}", "[]", """{ "storedProcedure": "p", "resultSets": [ {} ] }""" })
            Assert.Contains("x.sp.json", Assert.Throws<ReportDataException>(() => ReportProcedure.Parse(broken, "x.sp.json")).Message);
    }
}
