namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class ModelAccessorTests
{
    private sealed class Address { public string City { get; set; } = "Oslo"; public string? Region { get; set; } }
    private sealed class Customer
    {
        public string Name { get; set; } = "ACME";
        public Address? Home { get; set; } = new();
        public Address? Work { get; set; }
        public int[] Numbers { get; set; } = [1, 2, 3];
        public int this[int i] => i;
        public string Hidden => "x";
        private string Private => "no";
        public static string Static => "no";
        public Type Kind => typeof(Customer);
        public System.IO.Stream? Stream => null;
        public Func<int> Callback => () => 1;
        public object Boxed { get; set; } = typeof(string);
        public string WithBoth { get; set; } = "a";
        public string withboth { get; set; } = "b";
    }

    private static (bool Found, object? Value, string? Missing) Get(object? model, params string[] path)
    {
        var found = ModelAccessor.TryGet(model, path, out var value, out var missing);
        return (found, value, missing);
    }

    [Fact]
    public void Public_properties_are_read_including_nested_ones()
    {
        Assert.Equal((true, "ACME", null), Get(new Customer(), "Name"));
        Assert.Equal((true, "Oslo", null), Get(new Customer(), "Home", "City"));
        Assert.Equal((true, 3, null), Get(new Customer(), "Numbers", "Length"));
        Assert.Equal((true, "ACME", null), Get(new Customer(), "name"));     // any letter case
    }

    [Fact]
    public void A_null_on_the_way_is_an_empty_value_and_not_a_missing_name()
    {
        Assert.Equal((true, null, null), Get(new Customer(), "Work", "City"));
        Assert.Equal((true, null, null), Get(new Customer(), "Home", "Region"));
        Assert.Equal((true, null, null), Get(null, "Anything"));
    }

    [Fact]
    public void A_name_the_model_does_not_have_is_reported()
    {
        Assert.Equal((false, null, "Phone"), Get(new Customer(), "Phone"));
        Assert.Equal((false, null, "Zip"), Get(new Customer(), "Home", "Zip"));
    }

    [Theory]
    [InlineData("Private")]
    [InlineData("Static")]
    [InlineData("Item")]
    [InlineData("ToString")]
    [InlineData("GetType")]
    [InlineData("Equals")]
    public void Private_static_indexed_and_method_names_are_not_properties(string name)
    {
        Assert.False(Get(new Customer(), name).Found);
    }

    [Theory]
    [InlineData("Kind")]
    [InlineData("Stream")]
    [InlineData("Callback")]
    public void Properties_that_hold_reflection_streams_or_delegates_are_not_readable(string name)
    {
        Assert.False(Get(new Customer(), name).Found);
    }

    [Fact]
    public void A_value_that_is_a_type_at_run_time_is_not_readable_even_through_an_object_property()
    {
        Assert.False(Get(new Customer(), "Boxed").Found);
        Assert.False(Get(new Customer(), "Boxed", "Assembly").Found);
    }

    [Fact]
    public void An_exact_spelling_wins_over_a_differently_cased_one()
    {
        Assert.Equal((true, "a", null), Get(new Customer(), "WithBoth"));
        Assert.Equal((true, "b", null), Get(new Customer(), "withboth"));
        Assert.False(Get(new Customer(), "WITHBOTH").Found);      // ambiguous: refused, not guessed
    }

    [Fact]
    public void Dictionaries_are_read_by_key_with_any_value_type()
    {
        var model = new Dictionary<string, object?> { ["Name"] = "ACME", ["Counts"] = new Dictionary<string, int> { ["A"] = 4 } };

        Assert.Equal((true, "ACME", null), Get(model, "name"));
        Assert.Equal((true, 4, null), Get(model, "Counts", "a"));
        Assert.Equal((false, null, "Zip"), Get(model, "Zip"));
        Assert.Equal((true, "x", null), Get(new Dictionary<string, string> { ["K"] = "x" }, "k"));
        Assert.False(Get(new Dictionary<int, string> { [1] = "x" }, "1").Found);        // not text keys: not names
    }

    [Fact]
    public void Records_and_anonymous_objects_work()
    {
        Assert.Equal((true, "Item 1", null), Get(new Line("Item 1", 2, 3m), "Name"));
        Assert.Equal((true, 5, null), Get(new { Total = 5 }, "Total"));
    }

    // ---- lists -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Lists_of_every_shape_are_copied_up_to_the_limit()
    {
        Assert.Empty(ModelAccessor.Items(null, 10, "x"));
        Assert.Equal([1, 2, 3], ModelAccessor.Items(new[] { 1, 2, 3 }, 10, "x"));
        Assert.Equal([1, 2], ModelAccessor.Items(new List<int> { 1, 2 }, 10, "x"));
        Assert.Equal(["a"], ModelAccessor.Items(new HashSet<string> { "a" }, 10, "x"));
        Assert.Equal([1, 2, 3], ModelAccessor.Items(Enumerable.Range(1, 3).Select(i => i), 10, "x"));
    }

    [Fact]
    public void A_list_over_the_limit_is_refused_by_its_count_before_it_is_copied()
    {
        var error = Assert.Throws<ReportLimitExceededException>(() => ModelAccessor.Items(new int[1_000_000], 100, "x"));

        Assert.Equal("MaxRows", error.Limit);
    }

    [Fact]
    public void A_sequence_that_does_not_know_its_size_is_read_only_as_far_as_the_limit()
    {
        var read = 0;
        IEnumerable<int> Endless() { while (true) { read++; yield return read; } }

        Assert.Throws<ReportLimitExceededException>(() => ModelAccessor.Items(Endless(), 50, "x"));

        Assert.Equal(51, read);
    }

    [Theory]
    [InlineData("text")]
    public void Text_and_dictionaries_are_not_lists(string text)
    {
        Assert.Throws<ReportModelException>(() => ModelAccessor.Items(text, 10, "x"));
        Assert.Throws<ReportModelException>(() => ModelAccessor.Items(new Dictionary<string, object?>(), 10, "x"));
        Assert.Throws<ReportModelException>(() => ModelAccessor.Items(42, 10, "x"));
    }
}
