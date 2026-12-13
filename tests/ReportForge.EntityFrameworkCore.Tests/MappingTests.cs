using System.Data;
using System.Dynamic;
using System.Text.Json;
using AspNet.Core.ReportForge.Data;
using Microsoft.Extensions.DependencyInjection;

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
    public void The_format_column_defaults_to_PDF_so_a_migration_gives_old_rows_a_value()
    {
        var builder = new Microsoft.EntityFrameworkCore.ModelBuilder();
        builder.ApplyReportForgeJobs();

        var format = builder.Model.GetEntityTypes().Single(t => t.ClrType.Name == "ReportJobRecord").FindProperty("Format")!;

        Assert.Equal(ReportFormat.Pdf, Microsoft.EntityFrameworkCore.RelationalPropertyExtensions.GetDefaultValue(format));
        Assert.False(format.IsNullable);
    }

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

    [Theory]
    [InlineData("v1.2/Invoice.cshtml", "v1.2/Invoice.sp.json")]
    [InlineData("Invoice/Invoice.cshtml", "Invoice/Invoice.sp.json")]
    [InlineData("a.b/c.d/Report.razor", "a.b/c.d/Report.sp.json")]
    [InlineData("Plain.cshtml", "Plain.sp.json")]
    public void The_sidecar_sits_beside_the_report_whatever_the_folders_are_called(string report, string sidecar) =>
        Assert.Equal(sidecar, ReportProcedure.PathOf(report));

    [Fact]
    public async Task A_path_without_an_extension_is_not_a_report_even_if_a_folder_has_a_dot()
    {
        // Needs no database: nothing must reach it.
        await using var app = await SpApp.StartAsync("Server=127.0.0.1,1;Connect Timeout=1;Encrypt=false");
        app.Write("v1.sp.json", """{ "storedProcedure": "dbo.wrong" }""");
        Directory.CreateDirectory(Path.Combine(app.Root, "v1.2"));
        await using var scope = app.Services.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<IStoredProcedureExecutor>();

        await Assert.ThrowsAsync<ReportPathException>(() => executor.FindReportProcedureAsync("v1.2/Invoice"));
    }

    [Fact]
    public void Only_a_transaction_that_the_procedure_ended_is_reported_as_such()
    {
        Assert.True(SpPreviewHandler<TestDb>.EndedByProcedure(new InvalidOperationException("This SqlTransaction has completed; it is no longer usable.")));
        Assert.True(SpPreviewHandler<TestDb>.EndedByProcedure(new Gone()));
        Assert.False(SpPreviewHandler<TestDb>.EndedByProcedure(new InvalidOperationException("Invalid operation. The connection is closed.")));
        Assert.False(SpPreviewHandler<TestDb>.EndedByProcedure(new NullReferenceException()));
    }

    [Fact]
    public void A_second_context_type_is_not_silently_ignored()
    {
        var services = new ServiceCollection();
        services.AddReportForgeEfCore<TestDb>();

        // The same one again is harmless.
        services.AddReportForgeEfCore<TestDb>();
        var ex = Assert.Throws<InvalidOperationException>(
            () => services.AddReportForgeEfCore<OtherDb>());

        Assert.Contains(nameof(OtherDb), ex.Message);
        Assert.Contains(nameof(TestDb), ex.Message);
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

public sealed class Gone : System.Data.Common.DbException;

public sealed class OtherDb(Microsoft.EntityFrameworkCore.DbContextOptions<OtherDb> options) : Microsoft.EntityFrameworkCore.DbContext(options);
