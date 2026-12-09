using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Tests;

public sealed class ReportPathResolverTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-paths-");
    private readonly ReportPathResolver _resolver;
    private readonly string _root;
    private readonly string _outside;

    public ReportPathResolverTests()
    {
        _root = _temp.CreateSubdirectory("Reports").FullName;
        _outside = _temp.CreateSubdirectory("Reports-secret").FullName;
        File.WriteAllText(Path.Combine(_outside, "x.cshtml"), "secret");
        _resolver = new ReportPathResolver(_root);
    }

    public void Dispose() => _temp.Delete(recursive: true);

    [Theory]
    [InlineData("Invoice/Invoice.cshtml", "Invoice/Invoice.cshtml")]
    [InlineData("Invoice\\Invoice.cshtml", "Invoice/Invoice.cshtml")]
    [InlineData("a/../b.cshtml", "b.cshtml")]
    [InlineData("..name.cshtml", "..name.cshtml")]
    public void Accepts_paths_inside_the_root(string requested, string expected) =>
        Assert.Equal(expected, _resolver.Resolve(requested, ".cshtml"));

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("../Reports-secret/x.cshtml")]
    [InlineData("..\\Reports-secret\\x.cshtml")]
    [InlineData("a/../../x.cshtml")]
    [InlineData("/etc/hosts.cshtml")]
    [InlineData("~/x.cshtml")]
    [InlineData("C:\\x.cshtml")]
    [InlineData("x.cshtml\0.css")]
    [InlineData("appsettings.json")]
    public void Rejects_everything_else(string requested) =>
        Assert.Throws<ReportPathException>(() => _resolver.Resolve(requested, ".cshtml"));

    // Creating symlinks needs extra rights on Windows.
    [Fact]
    public void Rejects_symlinks_that_leave_the_root()
    {
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateSymbolicLink(Path.Combine(_root, "dir-link"), _outside);
        File.CreateSymbolicLink(Path.Combine(_root, "file-link.cshtml"), Path.Combine("..", "Reports-secret", "x.cshtml"));

        Assert.Throws<ReportPathException>(() => _resolver.Resolve("dir-link/x.cshtml", ".cshtml"));
        Assert.Throws<ReportPathException>(() => _resolver.Resolve("file-link.cshtml", ".cshtml"));
    }

    [Fact]
    public void Remembers_only_so_many_folder_listings()
    {
        for (var i = 0; i < 1300; i++)
        {
            var folder = Directory.CreateDirectory(Path.Combine(_root, $"d{i}"));
            File.WriteAllText(Path.Combine(folder.FullName, "f.txt"), "x");
            Directory.SetLastWriteTimeUtc(folder.FullName, DateTime.UtcNow.AddHours(-1));
            Assert.Equal($"d{i}/f.txt", _resolver.AsOnDisk($"d{i}/f.txt"));
        }

        Assert.InRange(_resolver.CachedListings, 1, 1024);
    }

    [Fact]
    public void Forgets_a_folder_that_has_been_deleted()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "gone"));
        File.WriteAllText(Path.Combine(folder.FullName, "f.txt"), "x");
        Directory.SetLastWriteTimeUtc(folder.FullName, DateTime.UtcNow.AddHours(-1));
        Assert.Equal("gone/f.txt", _resolver.AsOnDisk("gone/f.txt"));
        var before = _resolver.CachedListings;

        folder.Delete(recursive: true);

        Assert.Null(_resolver.AsOnDisk("gone/f.txt"));
        Assert.Equal(before - 1, _resolver.CachedListings);
        // Made again with the same time stamp, as a restore from a backup would.
        Directory.CreateDirectory(folder.FullName);
        File.WriteAllText(Path.Combine(folder.FullName, "g.txt"), "x");
        Assert.Equal("gone/g.txt", _resolver.AsOnDisk("gone/g.txt"));
    }

    [Fact]
    public void Accepts_a_root_that_is_itself_a_symlink()
    {
        if (OperatingSystem.IsWindows()) return;
        var link = Path.Combine(_temp.FullName, "linked-root");
        Directory.CreateSymbolicLink(link, _root);

        Assert.Equal("a.cshtml", new ReportPathResolver(link).Resolve("a.cshtml", ".cshtml"));
    }
}
