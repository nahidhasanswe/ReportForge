using System.Dynamic;

namespace AspNet.Core.ReportForge.Tests;

public sealed record Totals(decimal TotalAmount, int Orders, string? Note = null);

public sealed class TotalsClass
{
    public decimal TotalAmount { get; set; }
    public decimal? Discount { get; set; }
    public string Caption { get; set; } = "default caption";
}

public sealed record Optional(string Name, string? Note, decimal? Discount);

public sealed class Hidden
{
    public decimal Total { get; private set; }
    public int Count;
    public decimal Twice => Total * 2;
}

public readonly struct Money
{
    public Money(decimal amount) => Amount = amount;
    public decimal Amount { get; }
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
        _fixture.Write("Optional.cshtml", "@model Optional\n<p>@Model.Name|@Model.Note|@Model.Discount</p>");
        _fixture.Write("Hidden.cshtml", "@model Hidden\n<p>@Model.Total|@Model.Count|@Model.Twice</p>");
        _fixture.Write("Money.cshtml", "@model Money\n<p>@Model.Amount</p>");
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
    public async Task Nullable_values_need_no_column() =>
        Assert.Contains("<p>a||</p>", await _fixture.Engine.RenderHtmlAsync("Optional.cshtml", Row(("Name", "a"))));

    [Fact]
    public async Task Private_setters_and_fields_are_filled_and_missed_when_absent()
    {
        var html = await _fixture.Engine.RenderHtmlAsync("Hidden.cshtml", Row(("Total", 5m), ("Count", 2)));

        Assert.Contains("<p>5|2|10</p>", html);
        var ex = await Assert.ThrowsAsync<ReportModelException>(
            () => _fixture.Engine.RenderHtmlAsync("Hidden.cshtml", Row(("Totl", 5m))));
        Assert.Contains("total", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("count", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_struct_that_could_only_be_left_empty_is_an_error()
    {
        var ex = await Assert.ThrowsAsync<ReportModelException>(
            () => _fixture.Engine.RenderHtmlAsync("Money.cshtml", Row(("Amount", 5m))));

        Assert.Contains("JsonConstructor", ex.Message);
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
