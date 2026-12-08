using Microsoft.EntityFrameworkCore;

namespace ReportForge.DemoApp.Data;

/// <summary>Only a connection: the demo reads through a stored procedure.</summary>
public sealed class DemoDb(DbContextOptions<DemoDb> options) : DbContext(options);
