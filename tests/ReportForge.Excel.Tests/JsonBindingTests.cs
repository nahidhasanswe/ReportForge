using Microsoft.Extensions.DependencyInjection;

namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class JsonBindingTests
{
    public sealed record TypedLine(string Name, int Qty, decimal Price);
    public sealed record TypedOrder(string Customer, DateTime Date, List<TypedLine> Items);

    private const string Good = """
        {"customer":"ACME","date":"2026-12-13","items":[{"name":"a","qty":2,"price":1.10},{"name":"b","qty":3,"price":2.5}]}
        """;

    private static async Task<byte[]> Render(string json, JsonModelBinding mode, byte[]? template = null)
    {
        await using var host = new ExcelHost();
        host.Write("R.xlsx", template ?? Templates.Table());
        return await host.Engine.RenderExcelFromJsonAsync("R.xlsx", json, new ExcelRenderOptions { JsonBinding = mode });
    }

    private static Task<ReportModelException> Refused(string json, JsonModelBinding mode, byte[]? template = null) =>
        Assert.ThrowsAsync<ReportModelException>(() => Render(json, mode, template));

    // ---- untyped -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(JsonModelBinding.Complete)]
    [InlineData(JsonModelBinding.Exact)]
    [InlineData(JsonModelBinding.Lenient)]
    public async Task Good_JSON_renders_in_every_mode(JsonModelBinding mode)
    {
        using var wb = Templates.Open(await Render(Good, mode));
        var ws = wb.Worksheet("S");

        Assert.Equal("ACME", ws.Cell("A1").GetString().Replace("Report for ", ""));
        Assert.Equal("a", ws.Cell("A5").GetString());
        Assert.Equal(3, ws.Cell("B6").GetDouble());
        Assert.Equal(2.5, ws.Cell("C6").GetDouble());
    }

    [Fact]
    public async Task Numbers_keep_their_digits_and_dates_stay_text()
    {
        var json = """{"customer":"c","date":"2026-12-13","items":[{"name":"n","qty":1,"price":0.1},{"name":"m","qty":9007199254740993,"price":12345678901234567890}]}""";

        using var wb = Templates.Open(await Render(json, JsonModelBinding.Complete));
        var ws = wb.Worksheet("S");

        Assert.Equal(0.1, ws.Cell("C5").GetDouble());
        Assert.Equal("9007199254740993", ws.Cell("B6").GetString());                 // beyond what a cell holds exactly: text, not a rounded number
        Assert.Equal("12345678901234567890", ws.Cell("C6").GetString());
        Assert.Equal("Generated 2026-12-13", ws.Cell("A2").GetString());
    }

    [Fact]
    public async Task Complete_refuses_a_missing_or_null_value_and_names_the_cell()
    {
        var json = """{"customer":"ACME","items":[{"name":"a","qty":null,"price":1}]}""";

        var error = await Refused(json, JsonModelBinding.Complete);

        Assert.Contains("S!A2", error.Message);                // date is missing
        Assert.Contains("S!B6", error.Message);                // qty is null
        Assert.Contains("(item 1)", error.Message);
    }

    [Fact]
    public async Task Complete_refuses_a_missing_or_null_list()
    {
        var missing = await Refused("""{"customer":"c","date":"2026-01-01"}""", JsonModelBinding.Complete);
        var nulled = await Refused("""{"customer":"c","date":"2026-01-01","items":null}""", JsonModelBinding.Complete);

        Assert.Contains("no list 'Items'", missing.Message);
        Assert.Contains("is null", nulled.Message);
    }

    [Fact]
    public async Task An_empty_list_is_fine_in_every_mode()
    {
        var json = """{"customer":"c","date":"2026-01-01","items":[]}""";

        foreach (var mode in Enum.GetValues<JsonModelBinding>())
            Assert.NotEmpty(await Render(json, mode));
    }

    [Fact]
    public async Task Complete_ignores_members_the_template_does_not_use_but_Exact_refuses_them()
    {
        var json = """{"customer":"c","date":"2026-01-01","extra":1,"items":[{"name":"a","qty":1,"price":1,"colour":"red"}]}""";

        Assert.NotEmpty(await Render(json, JsonModelBinding.Complete));
        var error = await Refused(json, JsonModelBinding.Exact);

        Assert.Contains("'extra'", error.Message);
        Assert.Contains("'items[].colour'", error.Message);
        Assert.DoesNotContain("red", error.Message);
    }

    [Fact]
    public async Task Exact_still_requires_everything_Complete_does()
    {
        var error = await Refused("""{"customer":"c","items":[]}""", JsonModelBinding.Exact);

        Assert.Contains("S!A2", error.Message);
    }

    [Fact]
    public async Task Lenient_renders_what_is_missing_as_empty_cells()
    {
        var json = """{"customer":"c","items":[{"name":"a"},{"name":"b","qty":4}]}""";

        using var wb = Templates.Open(await Render(json, JsonModelBinding.Lenient));
        var ws = wb.Worksheet("S");

        Assert.Equal("Generated ", ws.Cell("A2").GetString());
        Assert.True(ws.Cell("B5").IsEmpty(ClosedXML.Excel.XLCellsUsedOptions.Contents));
        Assert.Equal(4, ws.Cell("B6").GetDouble());
    }

    [Fact]
    public async Task Lenient_with_a_missing_list_removes_the_region()
    {
        using var wb = Templates.Open(await Render("""{"customer":"c"}""", JsonModelBinding.Lenient));

        Assert.Equal("End of report", wb.Worksheet("S").Cell("A6").GetString());
    }

    [Fact]
    public async Task JSON_names_match_in_any_letter_case()
    {
        using var wb = Templates.Open(await Render(
            """{"CUSTOMER":"c","Date":"2026-01-01","ITEMS":[{"NAME":"a","Qty":1,"price":1}]}""", JsonModelBinding.Exact));

        Assert.Equal("a", wb.Worksheet("S").Cell("A5").GetString());
    }

    [Fact]
    public async Task Values_that_are_not_scalars_are_refused_where_a_cell_needs_one()
    {
        var json = """{"customer":{"x":1},"date":"2026-01-01","items":[]}""";

        await Assert.ThrowsAsync<ReportModelException>(() => Render(json, JsonModelBinding.Complete));
    }

    [Fact]
    public async Task A_root_that_is_not_an_object_is_refused()
    {
        var error = await Refused("[1,2]", JsonModelBinding.Complete);

        Assert.Contains("must be an object", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("{\"a\":}")]
    [InlineData("not json")]
    public async Task Broken_JSON_is_a_model_error_that_does_not_echo_it(string json)
    {
        var error = await Refused(json, JsonModelBinding.Complete);

        Assert.DoesNotContain("not json", error.Message);
    }

    [Fact]
    public async Task JSON_nested_deeper_than_the_limit_is_refused()
    {
        await using var host = new ExcelHost(o => o.MaxJsonDepth = 5);
        host.Write("R.xlsx", Templates.Sheet(ws => ws.Cell("A1").Value = "{{a}}"));
        var json = string.Concat(Enumerable.Repeat("{\"a\":", 20)) + "1" + new string('}', 20);

        var error = await Assert.ThrowsAsync<ReportModelException>(() => host.Engine.RenderExcelFromJsonAsync("R.xlsx", json));

        Assert.Contains("deeper", error.Message);
    }

    [Fact]
    public async Task JSON_over_the_size_limit_is_refused_before_it_is_read()
    {
        await using var host = new ExcelHost(o => o.MaxJsonBytes = 100);
        host.Write("R.xlsx", Templates.Sheet(ws => ws.Cell("A1").Value = "{{a}}"));

        var error = await Assert.ThrowsAsync<ReportLimitExceededException>(() =>
            host.Engine.RenderExcelFromJsonAsync("R.xlsx", "{\"a\":\"" + new string('x', 500) + "\"}"));

        Assert.Equal("MaxJsonBytes", error.Limit);
    }

    [Fact]
    public async Task A_JSON_list_over_MaxRows_is_refused()
    {
        await using var host = new ExcelHost(o => o.MaxRows = 50);
        host.Write("R.xlsx", Templates.Table());
        var items = string.Join(",", Enumerable.Range(0, 100).Select(_ => """{"name":"a","qty":1,"price":1}"""));

        var error = await Assert.ThrowsAsync<ReportLimitExceededException>(() =>
            host.Engine.RenderExcelFromJsonAsync("R.xlsx", $$"""{"customer":"c","date":"2026-01-01","items":[{{items}}]}"""));

        Assert.Equal("MaxRows", error.Limit);
    }

    [Fact]
    public async Task Text_in_the_data_that_looks_like_a_placeholder_is_written_as_it_is()
    {
        var json = """{"customer":"{{Items}} {{#Items}}","date":"2026-01-01","items":[{"name":"{{Customer}}","qty":1,"price":1}]}""";

        using var wb = Templates.Open(await Render(json, JsonModelBinding.Exact));
        var ws = wb.Worksheet("S");

        Assert.Equal("Report for {{Items}} {{#Items}}", ws.Cell("A1").GetString());
        Assert.Equal("{{Customer}}", ws.Cell("A5").GetString());
    }

    [Fact]
    public async Task Formula_looking_JSON_text_is_text()
    {
        var json = """{"customer":"c","date":"2026-01-01","items":[{"name":"=1+1","qty":1,"price":1}]}""";

        using var wb = Templates.Open(await Render(json, JsonModelBinding.Complete));

        Assert.False(wb.Worksheet("S").Cell("A5").HasFormula);
        Assert.Equal("=1+1", wb.Worksheet("S").Cell("A5").GetString());
    }

    // ---- typed -------------------------------------------------------------------------------------------------------

    private static async Task<byte[]> RenderRegistered(string json, JsonModelBinding mode)
    {
        await using var host = new ExcelHost(reports: forge => forge.AddExcelReport<TypedOrder>("R.xlsx"));
        host.Write("R.xlsx", Templates.Table());
        return await host.Engine.RenderExcelFromJsonAsync("R.xlsx", json, new ExcelRenderOptions { JsonBinding = mode });
    }

    [Fact]
    public async Task A_registered_type_reads_the_JSON_with_the_Razor_rules()
    {
        using var wb = Templates.Open(await RenderRegistered(Good, JsonModelBinding.Complete));

        Assert.Equal("b", wb.Worksheet("S").Cell("A6").GetString());
        Assert.Equal(1.1, wb.Worksheet("S").Cell("C5").GetDouble());
    }

    [Fact]
    public async Task A_registered_type_refuses_a_missing_number_instead_of_writing_a_zero()
    {
        var json = """{"customer":"c","date":"2026-01-01","items":[{"name":"a","price":1}]}""";

        await Assert.ThrowsAsync<ReportModelException>(() => RenderRegistered(json, JsonModelBinding.Complete));
        // Lenient is the one mode that allows it to be left out.
        using var wb = Templates.Open(await RenderRegistered(json, JsonModelBinding.Lenient));
        Assert.Equal(0, wb.Worksheet("S").Cell("B5").GetDouble());
    }

    [Fact]
    public async Task A_registered_type_in_Exact_mode_refuses_members_it_does_not_have()
    {
        var json = """{"customer":"c","date":"2026-01-01","typo":1,"items":[]}""";

        Assert.NotEmpty(await RenderRegistered(json, JsonModelBinding.Complete));
        await Assert.ThrowsAsync<ReportModelException>(() => RenderRegistered(json, JsonModelBinding.Exact));
    }

    [Fact]
    public void Registering_one_template_with_two_types_is_refused()
    {
        var registry = new[] { new ExcelModelRegistration("A/R.xlsx", typeof(int)), new ExcelModelRegistration("a\\r.xlsx", typeof(string)) };

        Assert.Throws<InvalidOperationException>(() => new ExcelModelRegistry(registry));
    }

    [Theory]
    [InlineData("R.csv")]
    [InlineData("../R.xlsx")]
    [InlineData("/etc/R.xlsx")]
    public void Registration_paths_that_cannot_be_templates_are_refused(string path)
    {
        var builder = new ServiceCollection().AddReportForge();

        Assert.Throws<ArgumentException>(() => builder.AddExcelReport<TypedOrder>(path));
    }

    [Fact]
    public void The_model_contract_lists_what_the_template_reads()
    {
        using var wb = new ClosedXML.Excel.XLWorkbook(new MemoryStream(Templates.Table()));
        var contract = ModelContract.From(new TemplateParser().Analyse(wb));

        Assert.True(contract.Root.Children["customer"].Whole);
        Assert.True(contract.Root.Children["Date"].Whole);
        var items = contract.Root.Children["Items"].Item!;
        Assert.Equal(new[] { "Name", "Price", "Qty" }, items.Children.Keys.Order().ToArray());
    }

    // ---- dates ---------------------------------------------------------------------------------------------------------

    private static byte[] DateTemplate() => Templates.Sheet(ws =>
    {
        ws.Cell("A1").Value = "{{When}}"; ws.Cell("A1").Style.DateFormat.Format = "d mmm yyyy";
        ws.Cell("A2").Value = "{{Plain}}";                                                     // General: stays text
        ws.Cell("A3").Value = "{{Stamp:yyyy-mm-dd hh:mm}}";                                    // a format given in the placeholder
        ws.Cell("A4").Value = "Due {{When}}";                                                  // inside text: stays text
    });

    [Fact]
    public async Task An_ISO_date_in_JSON_becomes_a_real_date_in_a_cell_formatted_as_a_date_and_nowhere_else()
    {
        var json = """{"when":"2026-12-13","plain":"2026-12-13","stamp":"2026-12-13T14:30:00"}""";

        using var wb = Templates.Open(await Render(json, JsonModelBinding.Complete, DateTemplate()));
        var ws = wb.Worksheet("S");

        Assert.Equal(ClosedXML.Excel.XLDataType.DateTime, ws.Cell("A1").DataType);
        Assert.Equal(new DateTime(2026, 12, 13), ws.Cell("A1").GetDateTime());
        Assert.Equal("d mmm yyyy", ws.Cell("A1").Style.DateFormat.Format);
        Assert.Equal("13 Dec 2026", ws.Cell("A1").GetFormattedString());
        Assert.Equal(ClosedXML.Excel.XLDataType.Text, ws.Cell("A2").DataType);
        Assert.Equal(new DateTime(2026, 12, 13, 14, 30, 0), ws.Cell("A3").GetDateTime());
        Assert.Equal("Due 2026-12-13", ws.Cell("A4").GetString());
    }

    [Theory]
    [InlineData("13/12/2026")]
    [InlineData("12/13/2026")]
    [InlineData("December 13, 2026")]
    [InlineData("2026-13-45")]
    [InlineData("2026-12-13 and more")]
    [InlineData("20261213")]
    [InlineData("")]
    public async Task Text_that_is_not_an_ISO_date_stays_text_even_in_a_date_cell(string value)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { when = value, plain = "x", stamp = "x" });

        using var wb = Templates.Open(await Render(json, JsonModelBinding.Lenient, DateTemplate()));

        Assert.NotEqual(ClosedXML.Excel.XLDataType.DateTime, wb.Worksheet("S").Cell("A1").DataType);
    }

    [Fact]
    public async Task A_date_with_an_offset_follows_the_DateTimeOffset_policy()
    {
        var json = """{"when":"2026-12-13T23:30:00-05:00","plain":"x","stamp":"2026-12-13T23:30:00Z"}""";

        using var wb = Templates.Open(await Render(json, JsonModelBinding.Complete, DateTemplate()));

        Assert.Equal(new DateTime(2026, 12, 13, 23, 30, 0), wb.Worksheet("S").Cell("A1").GetDateTime());   // wall clock kept by default
        Assert.Equal(new DateTime(2026, 12, 13, 23, 30, 0), wb.Worksheet("S").Cell("A3").GetDateTime());
    }
}
