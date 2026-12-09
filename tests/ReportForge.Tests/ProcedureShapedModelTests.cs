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

public sealed class Settings
{
    public int Page { get; private set; } = 1;
    public int rowIndex;
    public int count;
    public int Count => count;
}

public sealed class Strict
{
    public required string Customer { get; init; }
    public required decimal? Discount { get; init; }
    [System.Text.Json.Serialization.JsonRequired] public string? Number { get; set; }
}

public sealed record Marked([property: System.Text.Json.Serialization.JsonRequired] decimal? Total);

public readonly struct Money
{
    public Money(decimal amount) => Amount = amount;
    public decimal Amount { get; }
}

public struct Mixed
{
    public Mixed(string text) { Text = text; Amount = 0; }
    public string Text { get; set; }
    public decimal? Amount { get; set; }
}

public sealed class Pairs
{
    public List<KeyValuePair<string, decimal?>> Items { get; set; } = [];
}

#nullable disable
public sealed record Oblivious(string Number);
#nullable restore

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
        _fixture.Write("Settings.cshtml", "@model Settings\n<p>@Model.Page|@Model.Count</p>");
        _fixture.Write("Strict.cshtml", "@model Strict\n<p>@Model.Customer</p>");
        _fixture.Write("Marked.cshtml", "@model Marked\n<p>@Model.Total</p>");
        _fixture.Write("Money.cshtml", "@model Money\n<p>@Model.Amount</p>");
        _fixture.Write("Mixed.cshtml", "@model Mixed\n<p>@Model.Text|@Model.Amount</p>");
        _fixture.Write("Pairs.cshtml", "@model Pairs\n@foreach (var p in Model.Items) { <p>@p.Key=@p.Value</p> }");
        _fixture.Write("Oblivious.cshtml", "@model Oblivious\n<p>@Model.Number</p>");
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
    public async Task What_the_type_says_is_required_stays_required()
    {
        await Assert.ThrowsAsync<ReportModelException>(
            () => _fixture.Engine.RenderHtmlAsync("Strict.cshtml", Row(("Custmer", "x"), ("Discount", 1m), ("Number", "n"))));
        await Assert.ThrowsAsync<ReportModelException>(
            () => _fixture.Engine.RenderHtmlAsync("Strict.cshtml", Row(("Customer", "x"), ("Discont", 1m), ("Number", "n"))));
        await Assert.ThrowsAsync<ReportModelException>(
            () => _fixture.Engine.RenderHtmlAsync("Strict.cshtml", Row(("Customer", "x"), ("Discount", 1m))));
        await Assert.ThrowsAsync<ReportModelException>(
            () => _fixture.Engine.RenderHtmlAsync("Marked.cshtml", Row(("Totl", 1m))));
        Assert.Contains("<p>x</p>", await _fixture.Engine.RenderHtmlAsync("Strict.cshtml",
            Row(("Customer", "x"), ("Discount", 1m), ("Number", "n"))));
    }

    [Fact]
    public async Task State_that_is_not_filled_by_name_is_not_asked_for()
    {
        // Private setters, fields and computed values are the type's own business, as for any JSON.
        var html = await _fixture.Engine.RenderHtmlAsync("Settings.cshtml", Row(("Other", 1)));

        Assert.Contains("<p>1|0</p>", html);
    }

    [Fact]
    public async Task Structs_fill_as_they_always_did()
    {
        Assert.Contains("<p>a|</p>", await _fixture.Engine.RenderHtmlAsync("Mixed.cshtml", Row(("Text", "a"))));
        Assert.Contains("<p>k=2</p>", await _fixture.Engine.RenderHtmlAsync("Pairs.cshtml",
            Row(("Items", new List<ExpandoObject> { Row(("Key", "k"), ("Value", 2m)) }))));
    }

    [Fact]
    public async Task Code_without_nullable_annotations_asks_for_its_constructor_values()
    {
        await Assert.ThrowsAsync<ReportModelException>(
            () => _fixture.Engine.RenderHtmlAsync("Oblivious.cshtml", Row(("Numbr", "1"))));
        Assert.Contains("<p>1</p>", await _fixture.Engine.RenderHtmlAsync("Oblivious.cshtml", Row(("Number", "1"))));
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
