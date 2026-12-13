using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Dynamic;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AspNet.Core.ReportForge.Data;

namespace AspNet.Core.ReportForge.EntityFrameworkCore.Tests;

public sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
    public string Tenant { get; set; } = "";
}

/// <summary>A context with a global filter, as a multi-tenant application has.</summary>
public sealed class ShopDb(DbContextOptions<ShopDb> options, ShopDb.CurrentTenant tenant) : DbContext(options)
{
    public sealed class CurrentTenant { public string Name { get; set; } = "acme"; }

    public DbSet<Product> Products => Set<Product>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Product>().HasQueryFilter(p => p.Tenant == tenant.Name);
}

internal sealed class SqlLog : DbCommandInterceptor
{
    public ConcurrentQueue<string> Commands { get; } = new();

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Commands.Enqueue(command.CommandText + " | " + string.Join(",", command.Parameters.Cast<DbParameter>().Select(p => p.Value)));
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Commands.Enqueue(command.CommandText + " | " + string.Join(",", command.Parameters.Cast<DbParameter>().Select(p => p.Value)));
        return ValueTask.FromResult(result);
    }
}

/// <summary>The real Excel engine and an in-memory SQLite database holding a few products.</summary>
internal sealed class ExcelShop : IAsyncDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("reportforge-excel-ef-");
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly WebApplication _app;
    public SqlLog Log { get; } = new();

    public ExcelShop(int maxRows = 100_000)
    {
        var reports = Directory.CreateDirectory(Path.Combine(_folder.FullName, "Reports")).FullName;
        using (var book = new XLWorkbook())
        {
            var sheet = book.AddWorksheet("Products");
            sheet.Cell("A1").Value = "{{Title}}";
            sheet.Cell("A2").Value = "{{#Rows}}";
            sheet.Cell("A3").Value = "{{Rows.Name}}"; sheet.Cell("B3").Value = "{{Rows.Price}}";
            sheet.Cell("A4").Value = "{{/Rows}}";
            book.SaveAs(Path.Combine(reports, "Products.xlsx"));
        }
        using (var book = new XLWorkbook())
        {
            var sheet = book.AddWorksheet("Stock");
            sheet.Cell("A1").Value = "Name"; sheet.Cell("B1").Value = "Price";
            sheet.Cell("A2").Value = "{{Name}}"; sheet.Cell("B2").Value = "{{Price:0.00}}";
            book.SaveAs(Path.Combine(reports, "Stock.xlsx"));
            File.WriteAllText(Path.Combine(reports, "Stock.xlsx.meta.json"), """{ "mode": "stream" }""");
        }

        _connection.Open();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ExcelShop).Assembly.GetName().Name, ContentRootPath = _folder.FullName,
        });
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ShopDb.CurrentTenant>();
        builder.Services.AddDbContext<ShopDb>(o => o.UseSqlite(_connection).AddInterceptors(Log));
        builder.Services.AddReportForge().AddExcelReports(o => o.MaxRows = maxRows);
        _app = builder.Build();

        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
        db.Database.EnsureCreated();
        db.Products.AddRange(
            new Product { Name = "Pen", Price = 1.5m, Tenant = "acme" },
            new Product { Name = "Ink", Price = 9.25m, Tenant = "acme" },
            new Product { Name = "Rope", Price = 4m, Tenant = "acme" },
            new Product { Name = "Secret", Price = 99m, Tenant = "other" });
        db.SaveChanges();
        Log.Commands.Clear();          // what the tests look at is what the report runs, not the set-up
    }

    public IExcelExportEngine Exporter => _app.Services.GetRequiredService<IExcelExportEngine>();
    public IExcelReportEngine Engine => _app.Services.GetRequiredService<IExcelReportEngine>();
    public AsyncServiceScope Scope() => _app.Services.CreateAsyncScope();

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _connection.Dispose();
        try { _folder.Delete(recursive: true); } catch (IOException) { }
    }
}

public sealed class ExcelReportTests
{
    private static XLWorkbook Open(byte[] bytes) => new(new MemoryStream(bytes));

    [Fact]
    public async Task A_query_becomes_a_workbook_with_its_rows_and_header()
    {
        await using var shop = new ExcelShop();
        await using var scope = shop.Scope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();

        var bytes = await db.Products.OrderBy(p => p.Name).ToExcelReportAsync(shop.Engine, "Products.xlsx", new { Title = "Stock" });

        using var book = Open(bytes);
        var sheet = book.Worksheet("Products");
        Assert.Equal("Stock", sheet.Cell("A1").GetString());
        Assert.Equal(["Ink", "Pen", "Rope"], new[] { sheet.Cell("A2").GetString(), sheet.Cell("A3").GetString(), sheet.Cell("A4").GetString() });
        Assert.Equal(9.25m, sheet.Cell("B2").GetValue<decimal>());
    }

    [Fact]
    public async Task Global_query_filters_stay_on_so_another_tenants_rows_never_reach_the_workbook()
    {
        await using var shop = new ExcelShop();
        await using var scope = shop.Scope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();

        var bytes = await db.Products.ToExcelReportAsync(shop.Engine, "Products.xlsx", new { Title = "t" });

        using var book = Open(bytes);
        Assert.DoesNotContain(book.Worksheet("Products").CellsUsed(), c => c.GetString() == "Secret");
        Assert.Equal(3, book.Worksheet("Products").CellsUsed().Count(c => c.Address.ColumnNumber == 1) - 1);     // minus the title
    }

    [Fact]
    public async Task A_query_over_the_row_limit_is_refused_after_reading_only_one_row_more()
    {
        await using var shop = new ExcelShop(maxRows: 2);
        await using var scope = shop.Scope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();

        var error = await Assert.ThrowsAsync<ReportLimitExceededException>(() =>
            db.Products.ToExcelReportAsync(shop.Engine, "Products.xlsx", new { Title = "t" }));

        Assert.Equal("MaxRows", error.Limit);
        Assert.Equal(2, error.Maximum);
        Assert.True(shop.Log.Commands.Any(sql => sql.Contains("LIMIT @") && sql.EndsWith(",3")), string.Join("\n", shop.Log.Commands));      // Take(MaxRows + 1)
    }

    [Fact]
    public async Task A_workbook_exactly_at_the_row_limit_is_rendered()
    {
        // The limit is on the rows of the workbook: the title and the three products.
        await using var shop = new ExcelShop(maxRows: 4);
        await using var scope = shop.Scope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();

        var bytes = await db.Products.ToExcelReportAsync(shop.Engine, "Products.xlsx", new { Title = "t" });

        Assert.NotEmpty(bytes);
    }

    [Fact]
    public async Task Cancelling_reaches_the_database_call()
    {
        await using var shop = new ExcelShop();
        await using var scope = shop.Scope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            db.Products.ToExcelReportAsync(shop.Engine, "Products.xlsx", null, null, cancelled.Token));
    }

    [Fact]
    public async Task The_timeout_of_the_options_also_bounds_the_query()
    {
        await using var shop = new ExcelShop();
        await using var scope = shop.Scope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            db.Products.ToExcelReportAsync(shop.Engine, "Products.xlsx", null, new ExcelRenderOptions { Timeout = TimeSpan.FromTicks(1) }));
    }

    [Fact]
    public async Task The_header_cannot_take_the_place_of_the_rows()
    {
        await using var shop = new ExcelShop();
        await using var scope = shop.Scope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            db.Products.ToExcelReportAsync(shop.Engine, "Products.xlsx", new { Rows = "x" }));
        var fromDictionary = await db.Products.ToExcelReportAsync(shop.Engine, "Products.xlsx",
            new Dictionary<string, object?> { ["Title"] = "From a dictionary" });
        using var book = Open(fromDictionary);
        Assert.Equal("From a dictionary", book.Worksheet("Products").Cell("A1").GetString());
    }

    [Fact]
    public async Task A_query_is_streamed_into_an_export_with_the_filter_applied_and_without_tracking()
    {
        await using var shop = new ExcelShop();
        await using var scope = shop.Scope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
        using var output = new MemoryStream();

        await db.Products.OrderBy(p => p.Name).ExportToExcelAsync(shop.Exporter, "Stock.xlsx", output);

        using var book = Open(output.ToArray());
        var sheet = book.Worksheet("Stock");
        Assert.Equal(["Name", "Ink", "Pen", "Rope"], new[] { "A1", "A2", "A3", "A4" }.Select(a => sheet.Cell(a).GetString()));
        Assert.Equal(4, sheet.LastRowUsed()!.RowNumber());             // the other tenant's row is not there
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Cancelling_a_streamed_export_leaves_the_destination_empty()
    {
        await using var shop = new ExcelShop();
        await using var scope = shop.Scope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
        using var output = new MemoryStream();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            db.Products.ExportToExcelAsync(shop.Exporter, "Stock.xlsx", output, null, cancelled.Token));
        Assert.Equal(0, output.Length);
    }

    // ---- stored procedures ----------------------------------------------------------------------------------------------

    private sealed class RecordingExecutor : IStoredProcedureExecutor, IRowLimitedProcedureExecutor
    {
        public List<(string Procedure, int? Max)> Calls { get; } = [];

        private static ExpandoObject Model()
        {
            IDictionary<string, object?> model = new ExpandoObject();
            model["Title"] = "From a procedure";
            model["Rows"] = new List<ExpandoObject>();
            return (ExpandoObject)model;
        }

        public Task<ExpandoObject> ExecuteAsync(string procedure, object? parameters = null, IReadOnlyList<ResultSet>? resultSets = null,
            CancellationToken cancellationToken = default) { Calls.Add((procedure, null)); return Task.FromResult(Model()); }

        public Task<ExpandoObject> ExecuteAsync(string procedure, object? parameters, IReadOnlyList<ResultSet>? resultSets, int maxRowsPerSet,
            CancellationToken cancellationToken) { Calls.Add((procedure, maxRowsPerSet)); return Task.FromResult(Model()); }

        public Task<ReportProcedure?> FindReportProcedureAsync(string reportPath, CancellationToken cancellationToken = default) =>
            Task.FromResult<ReportProcedure?>(null);

        public Task<string> ExecuteJsonAsync(string procedure, object? parameters = null, IReadOnlyList<ResultSet>? resultSets = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("usp_Report")]
    [InlineData("dbo.usp_Report")]
    [InlineData("[dbo].[usp_Report]")]
    public async Task A_procedure_name_that_is_an_identifier_runs_with_the_engines_row_limit(string name)
    {
        await using var shop = new ExcelShop(maxRows: 50);
        var executor = new RecordingExecutor();

        var bytes = await shop.Engine.RenderExcelFromProcedureAsync(executor, name, "Products.xlsx");

        Assert.NotEmpty(bytes);
        Assert.Equal((name, 50), Assert.Single(executor.Calls));
    }

    [Theory]
    [InlineData("usp_X; DROP TABLE Products")]
    [InlineData("dbo.usp_X --")]
    [InlineData("a.b.c")]
    [InlineData("usp X")]
    [InlineData("")]
    [InlineData("usp_X'")]
    public async Task A_procedure_name_that_is_not_an_identifier_never_reaches_the_database(string name)
    {
        await using var shop = new ExcelShop();
        var executor = new RecordingExecutor();

        await Assert.ThrowsAsync<ArgumentException>(() => shop.Engine.RenderExcelFromProcedureAsync(executor, name, "Products.xlsx"));
        Assert.Empty(executor.Calls);
    }

    [Fact]
    public async Task A_result_set_past_the_limit_stops_the_reader_with_the_limit_error()
    {
        var table = new DataTable();
        table.Columns.Add("Id", typeof(int));
        for (var i = 0; i < 5; i++) table.Rows.Add(i);
        await using var reader = table.CreateDataReader();

        var error = await Assert.ThrowsAsync<ReportLimitExceededException>(() =>
            DbDataReaderMapper.ReadAsync(reader, "dbo.usp_X", [ResultSet.List("Lines")], CancellationToken.None, maxRowsPerSet: 3));

        Assert.Equal(3, error.Maximum);
        Assert.Equal(4, error.Observed);
    }

    [Fact]
    public async Task Several_result_sets_each_get_the_limit_and_a_set_at_the_limit_is_read()
    {
        var header = new DataTable(); header.Columns.Add("Title", typeof(string)); header.Rows.Add("T");
        var lines = new DataTable(); lines.Columns.Add("Id", typeof(int));
        for (var i = 0; i < 3; i++) lines.Rows.Add(i);
        await using var reader = new DataTableReader([header, lines]);

        var model = (IDictionary<string, object?>)await DbDataReaderMapper.ReadAsync(
            reader, "dbo.usp_X", [ResultSet.Single("Header"), ResultSet.List("Lines")], CancellationToken.None, maxRowsPerSet: 3);

        Assert.Equal(3, ((List<ExpandoObject>)model["Lines"]!).Count);
    }
}
