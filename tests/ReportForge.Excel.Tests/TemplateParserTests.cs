using ClosedXML.Excel;

namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class TemplateGrammarTests
{
    private static List<Token> Scan(string text)
    {
        Assert.True(TemplateGrammar.TryScan(text, out var tokens, out var error), error);
        return tokens;
    }

    private static string Error(string text)
    {
        Assert.False(TemplateGrammar.TryScan(text, out _, out var error));
        return error!;
    }

    [Fact]
    public void Plain_text_has_no_placeholders()
    {
        Assert.Equal([new LiteralToken("Total")], Scan("Total"));
        Assert.Empty(Scan(""));
        Assert.Equal([new LiteralToken("a }} b")], Scan("a }} b"));
    }

    [Fact]
    public void A_placeholder_is_a_name_or_names_joined_by_dots()
    {
        var hole = Assert.IsType<HoleToken>(Assert.Single(Scan("{{ Customer.Address.City }}")));

        Assert.Equal(["Customer", "Address", "City"], hole.Path);
        Assert.Null(hole.Format);
    }

    [Fact]
    public void Text_around_placeholders_is_kept_in_order()
    {
        var tokens = Scan("Dear {{Name}}, you owe {{Amount}}.");

        Assert.Equal(5, tokens.Count);
        Assert.Equal(new LiteralToken("Dear "), tokens[0]);
        Assert.Equal(new LiteralToken(", you owe "), tokens[2]);
        Assert.Equal(new LiteralToken("."), tokens[4]);
    }

    [Fact]
    public void A_dot_alone_is_the_current_item()
    {
        Assert.Empty(Assert.IsType<HoleToken>(Assert.Single(Scan("{{.}}"))).Path);
    }

    [Theory]
    [InlineData("{{Amount:#,##0.00}}", "#,##0.00")]
    [InlineData("{{When:hh:mm:ss}}", "hh:mm:ss")]
    [InlineData("{{ When : yyyy-mm-dd }}", "yyyy-mm-dd")]
    public void A_format_follows_the_first_colon_and_may_contain_more(string text, string format)
    {
        Assert.Equal(format, Assert.IsType<HoleToken>(Assert.Single(Scan(text))).Format);
    }

    [Fact]
    public void Region_markers_start_and_end_with_a_name()
    {
        var start = Assert.IsType<MarkerToken>(Assert.Single(Scan("{{#Order.Lines}}")));
        var end = Assert.IsType<MarkerToken>(Assert.Single(Scan("{{/Order.Lines}}")));

        Assert.True(start.IsStart);
        Assert.False(end.IsStart);
        Assert.Equal(["Order", "Lines"], start.Path);
    }

    [Theory]
    [InlineData("{{Name", "never closed")]
    [InlineData("{{}}", "empty")]
    [InlineData("{{  }}", "empty")]
    [InlineData("{{1abc}}", "not a valid name")]
    [InlineData("{{a b}}", "not a valid name")]
    [InlineData("{{a..b}}", "not a valid name")]
    [InlineData("{{a.}}", "not a valid name")]
    [InlineData("{{Items[0].Name}}", "not a valid name")]
    [InlineData("{{Name()}}", "not a valid name")]
    [InlineData("{{a+b}}", "not a valid name")]
    [InlineData("{{Amount:}}", "format")]
    [InlineData("{{Amount:{x}}}", "format")]
    [InlineData("{{#.}}", "not a valid name")]
    [InlineData("{{#}}", "not a valid name")]
    [InlineData("{{a.b.c.d.e.f.g.h.i}}", "more than")]
    public void Anything_that_is_not_a_plain_lookup_is_refused_with_a_reason(string text, string reason)
    {
        Assert.Contains(reason, Error(text));
    }

    [Fact]
    public void Expressions_have_nowhere_to_go()
    {
        foreach (var text in new[] { "{{Price * Qty}}", "{{Customer.Name.ToUpper()}}", "{{ if x }}", "{{Items.Where(x => x.Qty > 1)}}", "{{System.IO.File}}" })
        {
            var scanned = TemplateGrammar.TryScan(text, out var tokens, out _);
            // Either refused, or a plain lookup that fails when the model has no such member: never evaluated.
            Assert.True(!scanned || tokens.All(t => t is HoleToken { Path.Length: > 0 }));
        }
    }

    [Fact]
    public void Very_long_input_is_scanned_without_trouble()
    {
        var text = string.Concat(Enumerable.Repeat("{{a}} ", 5_000)) + new string('{', 20_000);

        var scanned = TemplateGrammar.TryScan(text, out _, out _);

        Assert.False(scanned);     // the unclosed braces at the end, and quickly
    }
}

public sealed class TemplateParserTests
{
    private static TemplatePlan Analyse(Action<IXLWorksheet> build, Action<XLWorkbook>? more = null)
    {
        using var wb = new XLWorkbook();
        build(wb.AddWorksheet("S"));
        more?.Invoke(wb);
        return new TemplateParser().Analyse(wb);
    }

    private static ReportTemplateProblem[] Problems(Action<IXLWorksheet> build, Action<XLWorkbook>? more = null) =>
        Assert.Throws<ReportTemplateException>(() => Analyse(build, more)).Problems.ToArray();

    [Fact]
    public void Placeholders_and_regions_are_listed_with_their_places()
    {
        var plan = Analyse(ws =>
        {
            ws.Cell("A1").Value = "Report for {{Customer.Name}}";
            ws.Cell("B1").Value = "{{Total:#,##0}}";
            ws.Cell("A3").Value = "{{#Items}}";
            ws.Cell("A4").Value = "{{Items.Name}}";
            ws.Cell("B4").Value = "{{.}}";
            ws.Cell("C4").Value = "{{Currency}}";
            ws.Cell("A5").Value = "{{/Items}}";
        });

        var sheet = Assert.Single(plan.Sheets);
        var region = Assert.Single(sheet.Regions);
        Assert.Equal(("Items", 3, 5, 1), (region.Name, region.StartRow, region.EndRow, region.ItemRows));
        Assert.Equal(2, sheet.Scalars.Count);
        Assert.True(sheet.Scalars.Single(c => c.Address == "S!B1").WholeCell);
        Assert.Equal("#,##0", sheet.Scalars.Single(c => c.Address == "S!B1").Format);
        Assert.False(sheet.Scalars.Single(c => c.Address == "S!A1").WholeCell);

        Assert.Equal(
            [("Customer.Name", PlaceholderKind.Value, null), ("Total", PlaceholderKind.Value, null),
             ("Name", PlaceholderKind.ItemField, "Items"), (".", PlaceholderKind.Item, "Items"), ("Currency", PlaceholderKind.Value, "Items")],
            plan.Placeholders.Select(p => (p.Path == "Items.Name" ? "Name" : p.Path, p.Kind, p.Region)).ToArray());
    }

    [Fact]
    public void Inside_a_region_only_names_that_start_with_the_region_are_item_fields()
    {
        var plan = Analyse(ws =>
        {
            ws.Cell("A1").Value = "{{#Items}}";
            ws.Cell("A2").Value = "{{Items.Product.Name}}";
            ws.Cell("B2").Value = "{{Other.Name}}";
            ws.Cell("A3").Value = "{{/Items}}";
        });

        var cells = plan.Sheets[0].Regions[0].Cells;
        var field = (HolePart)cells.Single(c => c.Column == 1).Parts[0];
        var model = (HolePart)cells.Single(c => c.Column == 2).Parts[0];
        Assert.True(field.FromItem);
        Assert.Equal(new[] { "Product", "Name" }, field.Path);
        Assert.False(model.FromItem);
        Assert.Equal(new[] { "Other", "Name" }, model.Path);
    }

    [Fact]
    public void A_template_without_placeholders_is_fine()
    {
        var plan = Analyse(ws => ws.Cell("A1").Value = "Just text");

        Assert.Empty(plan.Placeholders);
        Assert.Empty(plan.Sheets[0].Scalars);
    }

    [Fact]
    public void Every_problem_is_reported_at_once_with_its_cell()
    {
        var problems = Problems(ws =>
        {
            ws.Cell("A1").Value = "{{Bad name}}";
            ws.Cell("B2").Value = "{{Unclosed";
            ws.Cell("C3").Value = "{{.}}";
            ws.Cell("D4").FormulaA1 = "\"{{x}}\"";
        });

        Assert.Equal(new[] { "S!A1", "S!B2", "S!C3", "S!D4" }, problems.Select(p => p.Location).Order().ToArray());
    }

    [Fact]
    public void A_format_inside_longer_text_is_refused()
    {
        var problem = Assert.Single(Problems(ws => ws.Cell("A1").Value = "Total: {{Amount:0.00}}"));

        Assert.Contains("whole cell", problem.Message);
    }

    [Theory]
    [InlineData("{{#Items}}", "A1", "{{/Other}}", "A3", "does not match")]
    [InlineData("{{/Items}}", "A1", "{{/Items}}", "A3", "no matching start")]
    [InlineData("{{#Items}}", "A1", "plain", "A3", "never closed")]
    [InlineData("{{#Items}}", "A1", "{{/Items}}", "A2", "no row between")]
    public void Regions_must_start_and_end_properly(string first, string firstCell, string second, string secondCell, string reason)
    {
        var problems = Problems(ws => { ws.Cell(firstCell).Value = first; ws.Cell(secondCell).Value = second; });

        Assert.Contains(problems, p => p.Message.Contains(reason));
    }

    [Fact]
    public void Regions_cannot_be_nested()
    {
        var problems = Problems(ws =>
        {
            ws.Cell("A1").Value = "{{#A}}"; ws.Cell("A2").Value = "{{#B}}"; ws.Cell("A3").Value = "x"; ws.Cell("A4").Value = "{{/B}}"; ws.Cell("A5").Value = "{{/A}}";
        });

        Assert.Contains(problems, p => p.Message.Contains("nested"));
    }

    [Fact]
    public void Markers_are_alone_in_their_cell_in_column_A_with_nothing_else_on_their_rows()
    {
        var problems = Problems(ws =>
        {
            ws.Cell("A1").Value = "{{#A}} and more";
            ws.Cell("B2").Value = "{{#B}}";
            ws.Cell("A3").Value = "{{#C}}"; ws.Cell("B3").Value = "text beside a marker"; ws.Cell("A4").Value = "row"; ws.Cell("A5").Value = "{{/C}}";
        });

        Assert.Contains(problems, p => p.Location == "S!A1" && p.Message.Contains("only thing"));
        Assert.Contains(problems, p => p.Location == "S!B2" && p.Message.Contains("column A"));
        Assert.Contains(problems, p => p.Message.Contains("cannot hold anything else"));
    }

    [Fact]
    public void Things_a_region_cannot_repeat_are_named_with_where_they_are()
    {
        var problems = Problems(ws =>
        {
            ws.Cell("A1").Value = "{{#Items}}";
            ws.Cell("A2").Value = "{{Items.Name}}";
            ws.Range("B2:C2").Merge();
            ws.Cell("D2").CreateDataValidation().WholeNumber.Between(1, 5);
            ws.Cell("A3").Value = "{{/Items}}";
        });

        Assert.Contains(problems, p => p.Message.Contains("Merged cells inside the repeating region 'Items'") && p.Location == "S!B2:C2");
        Assert.Contains(problems, p => p.Message.Contains("Data validation inside"));
    }

    [Fact]
    public void A_formula_on_another_sheet_that_points_into_a_region_is_refused()
    {
        var problems = Problems(ws =>
        {
            ws.Cell("A1").Value = "{{#Items}}"; ws.Cell("A2").Value = "{{Items.Qty}}"; ws.Cell("A3").Value = "{{/Items}}";
        }, wb =>
        {
            var other = wb.AddWorksheet("Totals");
            other.Cell("A1").FormulaA1 = "SUM(S!A2:A2)";          // into the region
            other.Cell("A2").FormulaA1 = "S!A9";                  // below it: fine
            other.Cell("A3").FormulaA1 = "'S'!A1+1";              // the marker row: also inside
        });

        Assert.Contains(problems, p => p.Location == "Totals!A1" && p.Message.Contains("'Items'"));
        Assert.Contains(problems, p => p.Location == "Totals!A3");
        Assert.DoesNotContain(problems, p => p.Location == "Totals!A2");
    }

    [Fact]
    public void Two_regions_on_one_sheet_and_regions_with_the_same_list_on_two_sheets_are_allowed()
    {
        var plan = Analyse(ws =>
        {
            ws.Cell("A1").Value = "{{#A}}"; ws.Cell("A2").Value = "{{A.X}}"; ws.Cell("A3").Value = "{{/A}}";
            ws.Cell("A5").Value = "{{#B}}"; ws.Cell("A6").Value = "{{B.X}}"; ws.Cell("A7").Value = "{{/B}}";
        }, wb =>
        {
            var second = wb.AddWorksheet("T");
            second.Cell("A1").Value = "{{#A}}"; second.Cell("A2").Value = "{{A.X}}"; second.Cell("A3").Value = "{{/A}}";
        });

        Assert.Equal(3, plan.RegionCount);
        Assert.Equal([0, 1, 2], plan.Sheets.SelectMany(s => s.Regions).Select(r => r.Id));
    }
}
