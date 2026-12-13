using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using AspNet.Core.ReportForge.Preview;
using AspNet.Core.ReportForge.Rendering;
using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Tests;

public sealed class StudioTemplateUploadTests : IDisposable
{
    private sealed class Environment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("reportforge-upload-");
    private readonly StudioFileService _files;
    private string Root => Path.Combine(_temp.FullName, "Reports");

    public StudioTemplateUploadTests()
    {
        Directory.CreateDirectory(Root);
        _files = new StudioFileService(new ReportPathResolver(Root), Options.Create(new ReportForgeOptions()),
            new Environment(_temp.FullName), new ComponentReports([]));
    }

    public void Dispose() => _temp.Delete(recursive: true);

    private static readonly byte[] Zip = [0x50, 0x4B, 0x03, 0x04, 1, 2, 3];
    private static readonly byte[] Other = [0x50, 0x4B, 0x03, 0x04, 9, 9, 9, 9];

    private static Task Accept(byte[] _, CancellationToken __) => Task.CompletedTask;

    private string PathOf(string relative) => Path.Combine(Root, relative);

    private static async Task<StudioFileException> Refused(Task<StudioFile> save) => await Assert.ThrowsAsync<StudioFileException>(() => save);

    private string[] Leftovers() => Directory.GetFiles(Root, "*", SearchOption.AllDirectories).Where(f => f.EndsWith(".tmp", StringComparison.Ordinal)).ToArray();

    [Fact]
    public async Task A_new_file_is_created_with_its_missing_folders_and_its_version_is_the_hash_of_the_bytes()
    {
        var saved = await _files.SaveTemplateAsync("Sales/2026/New.xlsx", Zip, null, Accept, default);

        Assert.Equal("Sales/2026/New.xlsx", saved.Path);
        Assert.Equal(StudioFileService.VersionOf(Zip), saved.Version);
        Assert.Equal(Zip, await File.ReadAllBytesAsync(PathOf("Sales/2026/New.xlsx")));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task A_file_is_replaced_when_the_version_is_the_one_that_was_seen()
    {
        Directory.CreateDirectory(PathOf("Sales"));
        await File.WriteAllBytesAsync(PathOf("Sales/R.xlsx"), Zip);

        var saved = await _files.SaveTemplateAsync("Sales/R.xlsx", Other, StudioFileService.VersionOf(Zip), Accept, default);

        Assert.Equal(StudioFileService.VersionOf(Other), saved.Version);
        Assert.Equal(Other, await File.ReadAllBytesAsync(PathOf("Sales/R.xlsx")));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task A_stale_version_is_a_conflict_and_the_file_is_unchanged()
    {
        await File.WriteAllBytesAsync(PathOf("R.xlsx"), Zip);
        var called = false;

        var error = await Refused(_files.SaveTemplateAsync("R.xlsx", Other, "STALE", (_, _) => { called = true; return Task.CompletedTask; }, default));

        Assert.Equal(409, error.Status);
        Assert.Equal(StudioFileService.VersionOf(Zip), error.CurrentVersion);
        Assert.False(called);                                   // the version is checked before the content
        Assert.Equal(Zip, await File.ReadAllBytesAsync(PathOf("R.xlsx")));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task A_version_for_a_file_that_is_gone_is_a_conflict_and_nothing_is_created()
    {
        var error = await Refused(_files.SaveTemplateAsync("Gone.xlsx", Other, "ABC", Accept, default));

        Assert.Equal(409, error.Status);
        Assert.False(File.Exists(PathOf("Gone.xlsx")));
    }

    [Fact]
    public async Task A_new_file_over_an_existing_one_is_a_conflict()
    {
        await File.WriteAllBytesAsync(PathOf("R.xlsx"), Zip);

        var error = await Refused(_files.SaveTemplateAsync("R.xlsx", Other, null, Accept, default));

        Assert.Equal(409, error.Status);
        Assert.Equal(Zip, await File.ReadAllBytesAsync(PathOf("R.xlsx")));
    }

    [Fact]
    public async Task A_folder_with_the_name_is_a_conflict()
    {
        Directory.CreateDirectory(PathOf("Dir.xlsx"));

        var error = await Refused(_files.SaveTemplateAsync("Dir.xlsx", Other, null, Accept, default));

        Assert.Equal(409, error.Status);
    }

    [Fact]
    public async Task When_validation_refuses_the_content_nothing_is_written_and_no_temporary_file_is_left()
    {
        var failure = new InvalidOperationException("no");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _files.SaveTemplateAsync("New/R.xlsx", Other, null, (_, _) => throw failure, default));

        Assert.Same(failure, thrown);
        Assert.False(File.Exists(PathOf("New/R.xlsx")));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task When_validation_refuses_a_replacement_the_old_file_stays()
    {
        await File.WriteAllBytesAsync(PathOf("R.xlsx"), Zip);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _files.SaveTemplateAsync("R.xlsx", Other, StudioFileService.VersionOf(Zip), (_, _) => throw new InvalidOperationException(), default));

        Assert.Equal(Zip, await File.ReadAllBytesAsync(PathOf("R.xlsx")));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task Validation_gets_the_uploaded_bytes()
    {
        byte[]? seen = null;

        await _files.SaveTemplateAsync("R.xlsx", Other, null, (bytes, _) => { seen = bytes; return Task.CompletedTask; }, default);

        Assert.Equal(Other, seen);
    }

    [Theory]
    [InlineData("R.cshtml")]
    [InlineData("R.xlsm")]
    [InlineData("R.xls")]
    [InlineData("R.json")]
    [InlineData("R.xlsx.json")]
    [InlineData("R.css")]
    [InlineData("R")]
    public async Task Only_xlsx_is_accepted(string path)
    {
        var error = await Refused(_files.SaveTemplateAsync(path, Other, null, Accept, default));

        Assert.Equal(422, error.Status);
        Assert.Empty(Directory.GetFileSystemEntries(Root));
    }

    [Fact]
    public async Task The_extension_is_not_case_sensitive()
    {
        var saved = await _files.SaveTemplateAsync("Upper.XLSX", Other, null, Accept, default);

        Assert.Equal("Upper.XLSX", saved.Path);
    }

    [Theory]
    [InlineData(".hidden.xlsx")]
    [InlineData("Sales/.hidden/R.xlsx")]
    [InlineData("Sales/CON.xlsx")]
    [InlineData("nul.xlsx")]
    [InlineData("Sales/LPT1.xlsx")]
    [InlineData("a:b.xlsx")]
    [InlineData("a*b.xlsx")]
    [InlineData("a?b.xlsx")]
    [InlineData("Sales/ trailing /R.xlsx")]
    [InlineData("Sales./R.xlsx")]
    public async Task Hidden_reserved_and_unsafe_names_are_refused(string path)
    {
        var error = await Refused(_files.SaveTemplateAsync(path, Other, null, Accept, default));

        Assert.Equal(422, error.Status);
        Assert.Empty(Directory.GetFileSystemEntries(Root));
    }

    [Theory]
    [InlineData("../Out.xlsx")]
    [InlineData("Sales/../../Out.xlsx")]
    [InlineData("..\\Out.xlsx")]
    [InlineData("/etc/Out.xlsx")]
    [InlineData("C:/Out.xlsx")]
    [InlineData("~/Out.xlsx")]
    [InlineData("")]
    public async Task Paths_outside_the_reports_directory_are_refused(string path)
    {
        var error = await Refused(_files.SaveTemplateAsync(path, Other, null, Accept, default));

        Assert.Equal(422, error.Status);
        Assert.False(File.Exists(Path.Combine(_temp.FullName, "Out.xlsx")));
    }

    [Fact]
    public async Task A_link_to_a_file_or_a_folder_is_refused()
    {
        if (OperatingSystem.IsWindows()) return; // links need a privilege there
        var outside = Directory.CreateDirectory(Path.Combine(_temp.FullName, "Outside"));
        var target = Path.Combine(outside.FullName, "Target.xlsx");
        await File.WriteAllBytesAsync(target, Zip);
        File.CreateSymbolicLink(PathOf("Link.xlsx"), target);
        Directory.CreateSymbolicLink(PathOf("Alias"), outside.FullName);

        var file = await Refused(_files.SaveTemplateAsync("Link.xlsx", Other, StudioFileService.VersionOf(Zip), Accept, default));
        var folder = await Refused(_files.SaveTemplateAsync("Alias/New.xlsx", Other, null, Accept, default));

        Assert.Equal(422, file.Status);
        Assert.Equal(422, folder.Status);
        Assert.Equal(Zip, await File.ReadAllBytesAsync(target));
        Assert.False(File.Exists(Path.Combine(outside.FullName, "New.xlsx")));
    }

    [Fact]
    public async Task Saving_a_template_does_not_make_xlsx_files_editable_as_text()
    {
        await _files.SaveTemplateAsync("R.xlsx", Other, null, Accept, default);

        Assert.DoesNotContain(_files.List(), p => p.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase));
        var read = await Assert.ThrowsAsync<StudioFileException>(() => _files.ReadAsync("R.xlsx", default));
        Assert.Equal(422, read.Status);
        var write = await Assert.ThrowsAsync<StudioFileException>(() => _files.SaveAsync("R.xlsx", "text", StudioFileService.VersionOf(Other), default));
        Assert.Equal(422, write.Status);
        Assert.Equal(Other, await File.ReadAllBytesAsync(PathOf("R.xlsx")));
    }

    [Fact]
    public async Task A_replacement_keeps_the_unix_file_mode()
    {
        if (OperatingSystem.IsWindows()) return;
        await File.WriteAllBytesAsync(PathOf("R.xlsx"), Zip);
        File.SetUnixFileMode(PathOf("R.xlsx"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);

        await _files.SaveTemplateAsync("R.xlsx", Other, StudioFileService.VersionOf(Zip), Accept, default);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(PathOf("R.xlsx")));
    }

    [Fact]
    public async Task Concurrent_replacements_of_one_version_let_only_one_win()
    {
        await File.WriteAllBytesAsync(PathOf("R.xlsx"), Zip);
        var version = StudioFileService.VersionOf(Zip);

        var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
        {
            try { await _files.SaveTemplateAsync("R.xlsx", [0x50, 0x4B, 0x03, 0x04, (byte)i], version, Accept, default); return true; }
            catch (StudioFileException e) when (e.Status == 409) { return false; }
        })));

        Assert.Single(attempts, won => won);
        Assert.Empty(Leftovers());
    }
}
