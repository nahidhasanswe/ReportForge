using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AspNet.Core.ReportForge.EntityFrameworkCore.Tests;

/// <summary>Skipped, visibly, unless REPORTFORGE_TEST_SQL names a SQL Server (see docker-compose.sqlserver.yml).</summary>
public sealed class SqlServerFactAttribute : FactAttribute
{
    public static readonly string? Server = Environment.GetEnvironmentVariable("REPORTFORGE_TEST_SQL");

    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Server)) Skip = "REPORTFORGE_TEST_SQL is not set.";
    }
}

public sealed class TestDb(DbContextOptions<TestDb> options) : DbContext(options);

/// <summary>A database of its own, created once and dropped afterwards.</summary>
public sealed class SqlDatabase : IAsyncLifetime
{
    private readonly string _name = $"ReportForgeTests_{Guid.NewGuid():N}";

    public string ConnectionString =>
        new SqlConnectionStringBuilder(SqlServerFactAttribute.Server) { InitialCatalog = _name }.ConnectionString;

    private static readonly string[] Schema =
    [
        "CREATE TABLE dbo.Audit (Note nvarchar(100) NOT NULL)",
        """
        CREATE PROCEDURE dbo.usp_Invoice @InvoiceId int AS
        BEGIN
            SET NOCOUNT ON;
            SELECT N'INV-' + CAST(@InvoiceId AS nvarchar(10)) AS Number, N'Northwind' AS Customer,
                   CAST('2026-12-08' AS date) AS IssuedOn, CAST(NULL AS nvarchar(50)) AS Notes
            WHERE @InvoiceId > 0;
            SELECT v.Description, v.Quantity, v.Price
            FROM (VALUES (N'Widget', 3, CAST(19.99 AS decimal(10,2))), (N'বিস্কুট', 1, CAST(5.00 AS decimal(10,2))))
                 v(Description, Quantity, Price)
            WHERE @InvoiceId > 0;
        END
        """,
        """
        CREATE PROCEDURE dbo.usp_Rows @Count int, @Text nvarchar(200) = NULL AS
        SELECT TOP (@Count) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) AS Id, @Text AS Echo, 1 AS Id, COUNT_BIG(*) OVER ()
        FROM sys.all_columns;
        """,
        """
        CREATE PROCEDURE dbo.usp_FailsLate AS
        BEGIN
            SET NOCOUNT ON;
            SELECT 1 AS A;
            THROW 50001, 'failed after the first result', 1;
        END
        """,
        """
        CREATE PROCEDURE dbo.usp_ReadAudit AS SELECT Note FROM dbo.Audit
        """,
        """
        CREATE PROCEDURE dbo.usp_Writes @Note nvarchar(100) AS
        BEGIN
            INSERT dbo.Audit (Note) VALUES (@Note);
            SELECT Note FROM dbo.Audit;
        END
        """,
        """
        CREATE PROCEDURE dbo.usp_CommitsItself @Note nvarchar(100) AS
        BEGIN
            INSERT dbo.Audit (Note) VALUES (@Note);
            COMMIT;
            SELECT 1 AS Done;
        END
        """,
        "CREATE PROCEDURE dbo.usp_Waits AS BEGIN SELECT 1 AS Started; WAITFOR DELAY '00:00:30'; END",
        "CREATE PROCEDURE dbo.usp_Geo AS SELECT 1 AS Ok, geography::Point(47.6, -122.3, 4326) AS Place",
        "CREATE PROCEDURE dbo.usp_Small @Name varchar(5), @Count tinyint AS SELECT @Name AS Name, @Count AS Count",
        """
        CREATE PROCEDURE dbo.usp_Typed @Id int, @Day date, @Flag bit, @Money decimal(18,4), @Missing nvarchar(10) = N'default' AS
        SELECT @Id AS Id, @Day AS Day, @Flag AS Flag, @Money AS Money, @Missing AS Missing
        """,
    ];

    public async Task InitializeAsync()
    {
        if (SqlServerFactAttribute.Server is null) return;
        await using (var server = new SqlConnection(SqlServerFactAttribute.Server))
        {
            await server.OpenAsync();
            await using var create = new SqlCommand($"CREATE DATABASE [{_name}]", server);
            await create.ExecuteNonQueryAsync();
        }
        await using var database = new SqlConnection(ConnectionString);
        await database.OpenAsync();
        foreach (var statement in Schema)
        {
            await using var command = new SqlCommand(statement, database);
            await command.ExecuteNonQueryAsync();
        }
    }

    public async Task DisposeAsync()
    {
        if (SqlServerFactAttribute.Server is null) return;
        SqlConnection.ClearAllPools();
        await using var server = new SqlConnection(SqlServerFactAttribute.Server);
        await server.OpenAsync();
        await using var drop = new SqlCommand(
            $"ALTER DATABASE [{_name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_name}]", server);
        await drop.ExecuteNonQueryAsync();
    }
}

/// <summary>An application using the database, with its own reports folder and optionally the studio.</summary>
public sealed class SpApp : IAsyncDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-sp-");
    private WebApplication _app = null!;

    public IServiceProvider Services => _app.Services;
    public IReportEngine Engine => _app.Services.GetRequiredService<IReportEngine>();
    public HttpClient Client { get; private set; } = null!;
    public string Url { get; private set; } = "";
    public string Root => Path.Combine(_temp.FullName, "Reports");

    public void Write(string relativePath, string content)
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public static async Task<SpApp> StartAsync(
        string connectionString, bool allowInPreview = true, string environment = "Development")
    {
        var host = new SpApp();
        host.Write("Invoice/Invoice.cshtml", """
            <h1>@Model.Header.Number for @Model.Header.Customer</h1>
            @* A date from the database, text from sample data: Convert handles both. *@
            <p>@(Convert.ToDateTime(Model.Header.IssuedOn.ToString()).Year) [@Model.Header.Notes]</p>
            <ul>@foreach (var item in Model.Items) { <li>@item.Description x @item.Quantity</li> }</ul>
            """);
        host.Write("Invoice/Invoice.sp.json", """
            { "storedProcedure": "dbo.usp_Invoice", "parameters": { "InvoiceId": 1042 },
              "resultSets": [ { "name": "Header", "singleRow": true }, { "name": "Items" } ] }
            """);
        host.Write("Audit.cshtml", "<p>@Model.RowCount</p>");
        host.Write("Audit.sp.json", """{ "storedProcedure": "dbo.usp_Writes", "parameters": { "Note": "preview" } }""");
        host.Write("Plain.cshtml", "<p>plain</p>");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(SpApp).Assembly.GetName().Name,
            ContentRootPath = host._temp.FullName,
            EnvironmentName = environment,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddReportForge().AddPlaywrightPdfConverter();
        builder.Services.AddDbContext<TestDb>(o => o.UseSqlServer(connectionString));
        builder.Services.AddReportForgeEfCore<TestDb>(allowSpExecutionInPreview: allowInPreview);
        builder.Services.AddAuthorization(o => o.AddPolicy("Open", p => p.RequireAssertion(_ => true)));

        var app = host._app = builder.Build();
        var studio = app.MapReportForgeStudio();
        // Outside Development the studio itself needs a policy; Run SP must stay off even then.
        if (environment != "Development") studio.RequireAuthorization("Open");
        await app.StartAsync();

        host.Url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        host.Client = new HttpClient { BaseAddress = new Uri($"{host.Url}/report-studio/") };
        return host;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
        _temp.Delete(recursive: true);
    }
}
