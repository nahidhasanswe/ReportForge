using AspNet.Core.ReportForge.Testing;

namespace AspNet.Core.ReportForge.Tests;

public sealed class JsonStamped
{
    public DateTime When { get; set; }
}

public sealed class JsonAmounts
{
    public decimal Total { get; set; }
    public string? Note { get; set; }
}

public readonly struct FrozenMoney
{
    public FrozenMoney(decimal amount) => Amount = amount;
    public decimal Amount { get; }
}

public sealed class PointHolder
{
    public System.Drawing.Point P { get; set; }
    public KeyValuePair<string, int> Pair { get; set; }
}

public sealed class FrozenHolder
{
    public List<FrozenMoney> Items { get; set; } = [];
}

/// <summary>JSON that is used for a real document must be as complete as object data; typing it by hand in the studio may not be.</summary>
public sealed class JsonModelTests : IAsyncLifetime
{
    private readonly ReportFixture _fixture = new();
    private IReportEngine Engine => _fixture.Engine;

    public async Task InitializeAsync()
    {
        await _fixture.InitializeAsync();
        _fixture.Write("Totals.cshtml", "@model Totals\n<p>@Model.TotalAmount|@Model.Orders|@Model.Note</p>");
        _fixture.Write("Amounts.cshtml", "@model JsonAmounts\n<p>@Model.Total|@Model.Note</p>");
        _fixture.Write("Stamped.cshtml", "@model JsonStamped\n<p>@Model.When.ToString(\"yyyy-MM-dd HH:mm\")|@Model.When.Kind</p>");
        _fixture.Write("Frozen.cshtml", "@model FrozenMoney\n<p>@Model.Amount</p>");
        _fixture.Write("FrozenHolder.cshtml", "@model FrozenHolder\n<p>@Model.Items.Count</p>");
        _fixture.Write("Divide.cshtml", "<p>@(Model.a / Model.b)</p>");
        _fixture.Write("Show.cshtml", "<p>@Model.a</p>");
        _fixture.Write("Invoice/_ViewImports.cshtml", "@using System.Globalization\n");
        _fixture.Write("Invoice/_ViewStart.cshtml", "@{ ViewData[\"Start\"] = \"folder-start\"; }\n");
        _fixture.Write("Invoice/Branded.cshtml", "<p>@ViewData[\"Start\"]|@typeof(CultureInfo).Name</p>");
        _fixture.Write("_Tenants/acme/Invoice/Branded.cshtml", "<p>acme|@ViewData[\"Start\"]|@typeof(CultureInfo).Name</p>");
    }

    public Task DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task A_misspelt_or_missing_number_is_an_error()
    {
        var ex = await Assert.ThrowsAsync<ReportModelException>(
            () => Engine.RenderHtmlFromJsonAsync("Totals.cshtml", """{"TotalAmont":125.5,"Orders":3}"""));
        Assert.Contains("TotalAmount", ex.Message, StringComparison.OrdinalIgnoreCase);
        await Assert.ThrowsAsync<ReportModelException>(
            () => Engine.RenderHtmlFromJsonAsync("Amounts.cshtml", """{"Totl":125.5}"""));
        await Assert.ThrowsAsync<ReportModelException>(() => Engine.RenderHtmlFromJsonAsync("Amounts.cshtml", "{}"));
        Assert.Contains("<p>125.5|</p>", await Engine.RenderHtmlFromJsonAsync("Amounts.cshtml", """{"total":125.5}"""));
    }

    [Fact]
    public async Task The_studio_way_stays_lenient()
    {
        var html = await Engine.RenderHtmlFromJsonAsync("Amounts.cshtml", """{"Totl":1}""",
            new RenderOptions { JsonBinding = JsonModelBinding.Lenient });

        Assert.Contains("<p>0|</p>", html);
    }

    [Fact]
    public async Task Unknown_members_are_refused_only_when_asked_for()
    {
        const string json = """{"Total":1,"Extra":2}""";

        Assert.Contains("<p>1|</p>", await Engine.RenderHtmlFromJsonAsync("Amounts.cshtml", json));
        var ex = await Assert.ThrowsAsync<ReportModelException>(() => Engine.RenderHtmlFromJsonAsync(
            "Amounts.cshtml", json, new RenderOptions { JsonBinding = JsonModelBinding.Exact }));
        Assert.Contains("Extra", ex.Message);
    }

    [Fact]
    public async Task The_verifier_fails_a_sample_with_wrong_column_names()
    {
        var options = new ReportVerifierOptions { RequireSampleData = false, Filter = p => p == "Amounts.cshtml" };

        _fixture.Write("Amounts.sample.json", """{"Totl":1}""");
        Assert.False((await ReportVerifier.VerifyAsync(_fixture.Services, options)).Succeeded);
        _fixture.Write("Amounts.sample.json", """{"Total":1,"Note":"x"}""");
        Assert.True((await ReportVerifier.VerifyAsync(_fixture.Services, options)).Succeeded);
        _fixture.Write("Amounts.sample.json", """{"Total":1,"Notte":"x"}""");
        Assert.False((await ReportVerifier.VerifyAsync(_fixture.Services, options)).Succeeded);
    }

    [Fact]
    public async Task Untyped_numbers_are_decimals_whatever_their_spelling()
    {
        Assert.Contains("<p>3.5</p>", await Engine.RenderHtmlFromJsonAsync("Divide.cshtml", """{"a":7,"b":2}"""));
        Assert.Contains("<p>3.5</p>", await Engine.RenderHtmlFromJsonAsync("Divide.cshtml", """{"a":7.0,"b":2}"""));
        Assert.Contains("<p>12345678901234567890123</p>",
            await Engine.RenderHtmlFromJsonAsync("Show.cshtml", """{"a":12345678901234567890123}"""));
    }

    [Theory]
    [InlineData("1e400")]
    [InlineData("1234567890123456789012345678901")]
    public async Task Untyped_numbers_that_do_not_fit_are_an_error(string number) =>
        await Assert.ThrowsAsync<ReportModelException>(
            () => Engine.RenderHtmlFromJsonAsync("Show.cshtml", "{\"a\":" + number + "}"));

    [Fact]
    public async Task A_date_with_an_offset_keeps_the_time_it_was_written_with()
    {
        var html = await Engine.RenderHtmlFromJsonAsync("Stamped.cshtml", """{"when":"2024-03-05T23:30:00-05:00"}""");
        var utc = await Engine.RenderHtmlFromJsonAsync("Stamped.cshtml", """{"when":"2024-03-05T23:30:00Z"}""");
        var plain = await Engine.RenderHtmlFromJsonAsync("Stamped.cshtml", """{"when":"2024-03-05T23:30:00"}""");

        Assert.Contains("<p>2024-03-05 23:30|Unspecified</p>", html);
        Assert.Contains("<p>2024-03-05 23:30|Utc</p>", utc);
        Assert.Contains("<p>2024-03-05 23:30|Unspecified</p>", plain);
    }

    [Fact]
    public async Task A_template_for_a_tenant_inherits_the_view_start_and_imports_of_its_folder()
    {
        var shared = await Engine.RenderHtmlAsync("Invoice/Branded.cshtml");
        var acme = await Engine.RenderHtmlAsync("Invoice/Branded.cshtml", null, new RenderOptions { Tenant = "acme" });

        Assert.Contains("<p>folder-start|CultureInfo</p>", shared);
        Assert.Contains("<p>acme|folder-start|CultureInfo</p>", acme);
    }

    [Fact]
    public async Task Structs_with_settable_members_still_fill_from_json()
    {
        _fixture.Write("Pt.cshtml", "@model PointHolder\n<p>@Model.P.X,@Model.P.Y|@Model.Pair.Key=@Model.Pair.Value</p>");

        var html = await Engine.RenderHtmlFromJsonAsync("Pt.cshtml", """{"P":{"X":1,"Y":2},"Pair":{"Key":"k","Value":3}}""");

        Assert.Contains("<p>1,2|k=3</p>", html);
    }

    [Fact]
    public async Task A_struct_that_cannot_be_filled_is_an_error_instead_of_zero()
    {
        var ex = await Assert.ThrowsAsync<ReportModelException>(
            () => Engine.RenderHtmlFromJsonAsync("Frozen.cshtml", """{"Amount":5}"""));
        Assert.Contains("FrozenMoney", ex.Message);
        await Assert.ThrowsAsync<ReportModelException>(
            () => Engine.RenderHtmlFromJsonAsync("FrozenHolder.cshtml", """{"Items":[{"Amount":5}]}"""));
    }
}
