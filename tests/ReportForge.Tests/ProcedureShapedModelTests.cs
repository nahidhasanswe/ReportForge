using System.Dynamic;

namespace AspNet.Core.ReportForge.Tests;

public sealed record Totals(decimal TotalAmount, int Orders, string? Note = null);

public sealed class TotalsClass
{
    public decimal TotalAmount { get; set; }
    public decimal? Discount { get; set; }
    public string Caption { get; set; } = "default caption";
}

/// <summary>
/// Data shaped at run time, such as stored procedure results, must fill a typed model. A column that does not match
/// must not turn into a zero on an issued document.
/// </summary>
public sealed class ProcedureShapedModelTests : IAsyncLifetime
{
    private readonly ReportFixture _fixture = new();

    public async Task InitializeAsync()
    {
        await _fixture.InitializeAsync();
        _fixture.Write("Record.cshtml", "@model Totals\n<p>@Model.TotalAmount|@Model.Orders|@Model.Note</p>");
        _fixture.Write("Class.cshtml", "@model TotalsClass\n<p>@Model.TotalAmount|@Model.Discount|@Model.Caption</p>");
    }

    public Task DisposeAsync() => _fixture.DisposeAsync();

    private static ExpandoObject Row(params (string Name, object? Value)[] columns)
    {
        IDictionary<string, object?> row = new ExpandoObject();
        foreach (var (name, value) in columns) row[name] = value;
        return (ExpandoObject)row;
    }

    [Theory]
    [InlineData("Record.cshtml")]
    [InlineData("Class.cshtml")]
    public async Task A_column_that_does_not_match_is_an_error(string report)
    {
        var data = Row(("Total_Amount", 125.50m), ("Orders", 3));

        var ex = await Assert.ThrowsAsync<ReportModelException>(() => _fixture.Engine.RenderHtmlAsync(report, data));

        Assert.Contains("totalAmount", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Optional_values_may_be_left_out_and_extra_columns_are_ignored()
    {
        var record = await _fixture.Engine.RenderHtmlAsync("Record.cshtml",
            Row(("totalamount", 125.50m), ("ORDERS", 3), ("Unused", "x")));
        var type = await _fixture.Engine.RenderHtmlAsync("Class.cshtml", Row(("TotalAmount", 9m)));

        Assert.Contains("<p>125.50|3|</p>", record);
        Assert.Contains("<p>9||default caption</p>", type);
    }
}
