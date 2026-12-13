namespace AspNet.Core.ReportForge.Excel.Tests;

public sealed class ModelAccessorFixesTests
{
    private sealed class Item { public string Name { get; set; } = "pen"; }

    [Fact]
    public void Lookups_keep_working_after_the_cache_is_full()
    {
        var item = new Item();
        // Far more distinct names than the cache holds; each unknown name is a miss.
        for (var i = 0; i < 6_000; i++)
            Assert.False(ModelAccessor.TryGet(item, [$"Unknown{i}"], out _, out var missing) || missing is null);

        Assert.True(ModelAccessor.TryGet(item, ["Name"], out var value, out _));
        Assert.Equal("pen", value);
        Assert.True(ModelAccessor.TryGet(item, ["name"], out value, out _));
        Assert.Equal("pen", value);
    }

    [Fact]
    public void A_name_already_cached_stays_cached_when_the_cache_is_full()
    {
        var first = ModelAccessor.AccessorFor(typeof(Item), "Name");
        for (var i = 0; i < 6_000; i++) ModelAccessor.AccessorFor(typeof(Item), $"Other{i}");
        Assert.Same(first, ModelAccessor.AccessorFor(typeof(Item), "Name"));
    }
}
