using System.Data;
using System.Dynamic;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using UglyToad.PdfPig;

namespace AspNet.Core.ReportForge.EntityFrameworkCore.Tests;

public sealed record Misspelt(int RowCont);
public sealed record InvoiceHeader(string Number, string Customer, DateOnly IssuedOn, string? Notes);
public sealed record InvoiceItem(string Description, int Quantity, decimal Price);
public sealed record InvoiceModel(InvoiceHeader Header, List<InvoiceItem> Items);

public sealed class SqlServerTests(SqlDatabase database) : IClassFixture<SqlDatabase>
{
    private static string Text(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return string.Concat(document.GetPages().SelectMany(p => p.Letters).Select(l => l.Value)).Replace(" ", "");
    }

    private static IDictionary<string, object?> Row(object? row) => (IDictionary<string, object?>)row!;

    private async Task WithExecutor(Func<IStoredProcedureExecutor, TestDb, Task> test)
    {
        await using var app = await SpApp.StartAsync(database.ConnectionString);
        await using var scope = app.Services.CreateAsyncScope();
        await test(scope.ServiceProvider.GetRequiredService<IStoredProcedureExecutor>(),
            scope.ServiceProvider.GetRequiredService<TestDb>());
    }

    [SqlServerFact]
    public Task Column_names_nulls_and_types_survive() => WithExecutor(async (sp, db) =>
    {
        var model = Row(await sp.ExecuteAsync("dbo.usp_Rows", new { Count = 2 }));

        Assert.Equal(2, model["RowCount"]);
        var first = Row(((List<ExpandoObject>)model["Rows"]!)[0]);
        Assert.Equal(["Id", "Echo", "Id_1", "Column4"], first.Keys);
        Assert.Null(first["Echo"]);
        Assert.IsType<long>(first["Id"]);
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    });

    [SqlServerFact]
    public Task Parameters_come_from_objects_or_dictionaries_and_are_only_data() => WithExecutor(async (sp, _) =>
    {
        const string hostile = "'; DROP TABLE dbo.Audit; --";
        var echoed = Row(await sp.ExecuteAsync("dbo.usp_Rows",
            new Dictionary<string, object?> { ["@Count"] = 1, ["Text"] = hostile }));
        var typed = Row(await sp.ExecuteAsync("dbo.usp_Typed",
            new { Id = 7, Day = new DateOnly(2026, 12, 8), Flag = true, Money = 12.3456m }, [ResultSet.Single("Row")]));

        Assert.Equal(hostile, Row(((List<ExpandoObject>)echoed["Rows"]!)[0])["Echo"]);
        var row = Row(typed["Row"]);
        Assert.Equal((7, new DateOnly(2026, 12, 8), true, 12.3456m, "default"),
            ((int)row["Id"]!, (DateOnly)row["Day"]!, (bool)row["Flag"]!, (decimal)row["Money"]!, (string)row["Missing"]!));
        await Assert.ThrowsAsync<ArgumentException>(() => sp.ExecuteAsync("dbo.usp_Rows", 5));
    });

    [SqlServerFact]
    public Task Errors_raised_after_a_result_set_are_not_swallowed() => WithExecutor(async (sp, db) =>
    {
        var ex = await Assert.ThrowsAsync<SqlException>(() => sp.ExecuteAsync("dbo.usp_FailsLate"));

        Assert.Contains("failed after the first result", ex.Message);
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    });

    [SqlServerFact]
    public Task The_procedure_runs_inside_the_applications_transaction() => WithExecutor(async (sp, db) =>
    {
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlRawAsync("INSERT dbo.Audit (Note) VALUES (N'uncommitted')");
            var inside = Row(await sp.ExecuteAsync("dbo.usp_ReadAudit"));
            Assert.Equal(1, inside["RowCount"]);
            Assert.Equal(ConnectionState.Open, db.Database.GetDbConnection().State);
            await transaction.RollbackAsync();
        }

        Assert.Equal(0, Row(await sp.ExecuteAsync("dbo.usp_ReadAudit"))["RowCount"]);
    });

    [SqlServerFact]
    public async Task A_report_renders_to_pdf_and_stream_from_its_procedure()
    {
        await using var app = await SpApp.StartAsync(database.ConnectionString);
        await using var scope = app.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider.GetRequiredService<IStoredProcedureExecutor>();

        var pdf = await app.Engine.RenderPdfFromSpAsync(sp, "Invoice/Invoice.cshtml", new { InvoiceId = 5 });
        var destination = new MemoryStream();
        await app.Engine.RenderPdfFromSpToStreamAsync(sp, "Invoice/Invoice.cshtml", destination, new { InvoiceId = 6 });
        var preview = await app.Engine.PreviewFromSpAsync(sp, "Invoice/Invoice.cshtml");

        Assert.Contains("INV-5forNorthwind", Text(pdf));
        Assert.Contains("2026[]", Text(pdf));
        // Ordinal: a Bengali vowel sign follows in the extracted text.
        Assert.Contains("Widgetx3", Text(pdf), StringComparison.Ordinal);
        Assert.Contains("INV-6forNorthwind", Text(destination.ToArray()));
        Assert.Contains("<h1>INV-1042 for Northwind</h1>", preview);
    }

    [SqlServerFact]
    public async Task The_sample_values_are_never_used_for_a_real_document()
    {
        await using var app = await SpApp.StartAsync(database.ConnectionString);
        await using var scope = app.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider.GetRequiredService<IStoredProcedureExecutor>();

        var ex = await Assert.ThrowsAsync<SqlException>(() => app.Engine.RenderPdfFromSpAsync(sp, "Invoice/Invoice.cshtml"));

        Assert.Contains("@InvoiceId", ex.Message);
        await Assert.ThrowsAsync<ReportDataException>(() => app.Engine.RenderPdfFromSpAsync(sp, "Plain.cshtml"));
        await Assert.ThrowsAsync<ReportPathException>(() => sp.FindReportProcedureAsync("../Invoice/Invoice.cshtml"));
    }

    [SqlServerFact]
    public async Task Rows_fill_a_typed_model_by_name()
    {
        await using var app = await SpApp.StartAsync(database.ConnectionString);
        app.Write("Typed.cshtml", """
            @using AspNet.Core.ReportForge.EntityFrameworkCore.Tests
            @model InvoiceModel
            <p>@Model.Header.Number @Model.Header.IssuedOn.Year @Model.Items.Sum(i => i.Quantity * i.Price)</p>
            """);
        await using var scope = app.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider.GetRequiredService<IStoredProcedureExecutor>();
        var model = await sp.ExecuteAsync("dbo.usp_Invoice", new { InvoiceId = 1 },
            [ResultSet.Single("Header"), ResultSet.List("Items")]);

        Assert.IsType<DateOnly>(Row(Row(model)["Header"])["IssuedOn"]);
        Assert.Contains("INV-1 2026 64.97", await app.Engine.RenderHtmlAsync("Typed.cshtml", model));
    }

    [SqlServerFact]
    public async Task A_sidecar_skeleton_is_written_from_the_procedures_parameters()
    {
        await using var app = await SpApp.StartAsync(database.ConnectionString);
        await using var scope = app.Services.CreateAsyncScope();
        var inspector = scope.ServiceProvider.GetRequiredService<ISpSchemaInspector>();

        var json = await inspector.ScaffoldAsync("dbo.usp_Typed");

        using var document = JsonDocument.Parse(json);
        Assert.Equal("dbo.usp_Typed", document.RootElement.GetProperty("storedProcedure").GetString());
        Assert.Equal("""{"Id":0,"Day":"2026-01-01","Flag":false,"Money":0,"Missing":""}""",
            JsonSerializer.Serialize(document.RootElement.GetProperty("parameters")));
        await Assert.ThrowsAsync<ReportDataException>(() => inspector.ScaffoldAsync("dbo.Audit"));
        await Assert.ThrowsAsync<ReportDataException>(() => inspector.ScaffoldAsync("nope'; DROP TABLE dbo.Audit; --"));
    }

    [SqlServerFact]
    public async Task Run_sp_reports_data_that_would_not_fill_the_reports_model()
    {
        await using var app = await SpApp.StartAsync(database.ConnectionString);
        app.Write("Typed.cshtml", "@model AspNet.Core.ReportForge.EntityFrameworkCore.Tests.Misspelt\n<p>@Model.RowCont</p>");
        app.Write("Typed.sp.json", """{ "storedProcedure": "dbo.usp_ReadAudit", "parameters": {} }""");

        var response = await Run(app, new { report = "Typed.cshtml" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("rowCont", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    private static Task<HttpResponseMessage> Run(SpApp app, object body, bool header = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "api/sp/run") { Content = JsonContent.Create(body) };
        if (header) request.Headers.Add("X-ReportForge", "1");
        return app.Client.SendAsync(request);
    }

    private async Task<int> AuditRows()
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT COUNT(*) FROM dbo.Audit", connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    [SqlServerFact]
    public async Task Run_sp_in_the_studio_returns_data_and_changes_nothing()
    {
        await using var app = await SpApp.StartAsync(database.ConnectionString);

        var described = await app.Client.GetFromJsonAsync<JsonElement>("api/sp?report=Audit.cshtml");
        var response = await Run(app, new { report = "Audit.cshtml", parameters = """{ "Note": "from studio" }""" });
        var json = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("json").GetString()!;

        Assert.Equal("dbo.usp_Writes", described.GetProperty("procedure").GetString());
        Assert.Contains("from studio", json);
        Assert.Equal(0, await AuditRows());
    }

    [SqlServerFact]
    public async Task Run_sp_cannot_be_pointed_at_anything_else()
    {
        await using var app = await SpApp.StartAsync(database.ConnectionString);

        // A procedure name sent by the caller is ignored; only the report's own sidecar counts.
        var chosen = await Run(app, new { report = "Plain.cshtml", storedProcedure = "dbo.usp_Writes", parameters = "{}" });
        var notAReport = await Run(app, new { report = "../Audit.cshtml" });
        var crossSite = await Run(app, new { report = "Audit.cshtml" }, header: false);
        var badParameters = await Run(app, new { report = "Audit.cshtml", parameters = "{ \"Note\": [1] }" });
        var plain = await app.Client.GetFromJsonAsync<JsonElement>("api/sp?report=Plain.cshtml");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, chosen.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notAReport.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, crossSite.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badParameters.StatusCode);
        Assert.False(plain.GetProperty("available").GetBoolean());
        Assert.Equal(0, await AuditRows());
    }

    private async Task<int> AuditRows(string note)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT COUNT(*) FROM dbo.Audit WHERE Note = @n", connection);
        command.Parameters.AddWithValue("@n", note);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private async Task DeleteAudit(string note)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("DELETE dbo.Audit WHERE Note = @n", connection);
        command.Parameters.AddWithValue("@n", note);
        await command.ExecuteNonQueryAsync();
    }

    [SqlServerFact]
    public async Task A_commit_inside_the_procedure_does_not_make_a_preview_permanent()
    {
        const string Note = "commit-in-preview";
        await using var app = await SpApp.StartAsync(database.ConnectionString);
        app.Write("Commits.cshtml", "<p>@Model.RowCount</p>");
        app.Write("Commits.sp.json", $$"""{ "storedProcedure": "dbo.usp_CommitsItself", "parameters": { "Note": "{{Note}}" } }""");
        await using var scope = app.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<ISpPreviewHandler>();

        try
        {
            // SQL Server may complain afterwards that the procedure ended with another transaction count.
            try { await handler.RunAsync("Commits.cshtml", null); }
            catch (SqlException) { }

            Assert.Equal(0, await AuditRows(Note));
        }
        finally
        {
            await DeleteAudit(Note);
        }
    }

    [SqlServerFact]
    public Task Cancelling_a_running_procedure_is_a_cancellation_not_a_sql_error() => WithExecutor(async (sp, db) =>
    {
        // At different moments: before the command is sent, while it waits, while the first rows come.
        foreach (var milliseconds in new[] { 1, 5, 20, 60, 150, 400, 1000 })
        {
            using var cancel = new CancellationTokenSource(milliseconds);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => sp.ExecuteAsync("dbo.usp_Waits", cancellationToken: cancel.Token));
        }

        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    });

    [SqlServerFact]
    public async Task Cancelling_a_preview_is_a_cancellation_too()
    {
        await using var app = await SpApp.StartAsync(database.ConnectionString);
        app.Write("Waits.cshtml", "<p>@Model.RowCount</p>");
        app.Write("Waits.sp.json", """{ "storedProcedure": "dbo.usp_Waits" }""");
        await using var scope = app.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<ISpPreviewHandler>();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => handler.RunAsync("Waits.cshtml", null, cancel.Token));
    }

    [SqlServerFact]
    public Task A_column_the_provider_cannot_read_is_named_in_the_error() => WithExecutor(async (sp, db) =>
    {
        var ex = await Assert.ThrowsAsync<ReportDataException>(() => sp.ExecuteAsync("dbo.usp_Geo"));

        Assert.Contains("Place", ex.Message);
        Assert.Contains("dbo.usp_Geo", ex.Message);
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    });

    [SqlServerFact]
    public Task A_caller_supplied_parameter_can_be_used_again_after_a_failed_call() => WithExecutor(async (sp, _) =>
    {
        using var nested = JsonDocument.Parse("""{ "list": [1] }""");
        var ready = new SqlParameter("@InvoiceId", 5);

        await Assert.ThrowsAsync<ReportDataException>(() => sp.ExecuteAsync("dbo.usp_Invoice",
            new Dictionary<string, object?> { ["InvoiceId"] = ready, ["Other"] = nested.RootElement.GetProperty("list").Clone() }));
        var model = Row(await sp.ExecuteAsync("dbo.usp_Invoice", new { InvoiceId = ready }, [ResultSet.Single("Header"), ResultSet.List("Items")]));

        Assert.Equal("INV-5", Row(model["Header"])["Number"]);
    });

    [SqlServerFact]
    public Task Text_longer_than_a_varchar_parameter_is_cut_by_sql_server_and_numbers_that_do_not_fit_are_refused() => WithExecutor(async (sp, _) =>
    {
        // Documented behaviour of SQL Server, not of this library: the parameter takes the procedure's type.
        var cut = Row(await sp.ExecuteAsync("dbo.usp_Small", new { Name = "abcdefgh", Count = 3 }, [ResultSet.Single("R")]));

        Assert.Equal("abcde", Row(cut["R"])["Name"]);
        await Assert.ThrowsAsync<SqlException>(() => sp.ExecuteAsync("dbo.usp_Small", new { Name = "a", Count = 300 }));
    });

    [Theory]
    [InlineData(false, "Development")]
    [InlineData(true, "Production")]
    public async Task Run_sp_is_off_unless_allowed_and_in_development(bool allowed, string environment)
    {
        // Needs no database: nothing must reach it.
        await using var app = await SpApp.StartAsync(
            "Server=127.0.0.1,1;Connect Timeout=1;Encrypt=false", allowed, environment);

        var described = await app.Client.GetFromJsonAsync<JsonElement>("api/sp?report=Audit.cshtml");
        var response = await Run(app, new { report = "Audit.cshtml" });

        Assert.False(described.GetProperty("available").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [SqlServerFact]
    public async Task The_run_sp_button_fills_the_sample_and_the_preview()
    {
        await using var app = await SpApp.StartAsync(database.ConnectionString);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync();
        var page = await browser.NewPageAsync();

        await page.GotoAsync($"{app.Url}/report-studio#Invoice%2FInvoice.cshtml");
        await Assertions.Expect(page.Locator("#spName")).ToHaveTextAsync("dbo.usp_Invoice");
        await Assertions.Expect(page.Locator("#spParams")).ToHaveValueAsync("{\"InvoiceId\":1042}");
        await page.Locator("#spParams").FillAsync("{\"InvoiceId\":77}");
        await page.Locator("#spRun").ClickAsync();

        await Assertions.Expect(page.FrameLocator("#sheet").Locator("h1")).ToHaveTextAsync("INV-77 for Northwind",
            new() { Timeout = 15000 });
        var json = await page.Locator("#json").InputValueAsync();
        Assert.Contains("\"Number\": \"INV-77\"", json);
        Assert.Contains("বিস্কুট", json);

        await page.GotoAsync($"{app.Url}/report-studio#Plain.cshtml");
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator("#spBar")).ToBeHiddenAsync();
    }
}
