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
    public void Accepts_a_root_that_is_itself_a_symlink()
    {
        if (OperatingSystem.IsWindows()) return;
        var link = Path.Combine(_temp.FullName, "linked-root");
        Directory.CreateSymbolicLink(link, _root);

        Assert.Equal("a.cshtml", new ReportPathResolver(link).Resolve("a.cshtml", ".cshtml"));
    }
}
