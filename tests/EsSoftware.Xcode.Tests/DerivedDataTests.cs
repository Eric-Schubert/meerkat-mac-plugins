using System.Runtime.Versioning;
using EsSoftware.MacDev;
using EsSoftware.MacDev.Tests;

namespace EsSoftware.Xcode.Tests;

[UnsupportedOSPlatform("windows")]
public sealed class DerivedDataTests
{
    private const string Du = """
        1263208	/Users/someone/Library/Developer/Xcode/DerivedData/Runner-fhtfmqmevpvvsgatupmfxjxxmvpb
        28	/Users/someone/Library/Developer/Xcode/DerivedData/CompilationCache.noindex
        64	/Users/someone/Library/Developer/Xcode/DerivedData/Files-ecytrbiudbssfmdmjakapnczwhrz
        64	/Users/someone/Library/Developer/Xcode/DerivedData/Files-ffuloaktinhrqkfpivboiwlsawbq
        104	/Users/someone/Library/Developer/Xcode/DerivedData/Files-gklgnvcwnexheycqhibvpvzutmto
        20460	/Users/someone/Library/Developer/Xcode/DerivedData/ModuleCache.noindex
        102332	/Users/someone/Library/Developer/Xcode/DerivedData/SDKExplicitPrecompiledModules
        1584	/Users/someone/Library/Developer/Xcode/DerivedData/SDKStatCaches.noindex
        21696	/Users/someone/Library/Developer/Xcode/DerivedData/SymbolCache.noindex
        3482110	/Users/someone/Library/Developer/Xcode/DerivedData/Packbay-gokwyetphqkflagnvistngjxrmui
        """;

    [Fact]
    public void Reads_what_du_says_and_names_the_projects()
    {
        var usage = DerivedData.Summarize(DerivedData.ParseDu(Du));

        Assert.True(usage.Exists);
        Assert.Equal((1263208L + 28 + 64 + 64 + 104 + 20460 + 102332 + 1584 + 21696 + 3482110) * 1024, usage.Size);
        Assert.Equal(
            [
                new DerivedDataProject("Packbay", 3482110L * 1024),
                new DerivedDataProject("Runner", 1263208L * 1024),
                new DerivedDataProject("Files", 232L * 1024),
            ],
            usage.Projects);
    }

    [Fact]
    public void Keeps_the_five_biggest_projects()
    {
        var sizes = Enumerable.Range(1, 7).ToDictionary(index => $"Project{index}-abcdefghijklmnopqrstuvwxyzab", index => index * 100L);

        var usage = DerivedData.Summarize(sizes);

        Assert.Equal(2800, usage.Size);
        Assert.Equal(["Project7", "Project6", "Project5", "Project4", "Project3"], usage.Projects.Select(project => project.Name));
    }

    [UnixFact]
    public async Task Asks_du_about_each_entry_but_not_about_links()
    {
        using var root = new TempFolder();
        using var outside = new TempFolder();
        root.File("Packbay-gklgnvcwnexheycqhibvpvzutmto/Build/app", 3000);
        root.File("info.plist", 100);
        Directory.CreateSymbolicLink(root.Combine("Linked-cccccccccccccccccccccccccccc"), outside.Path);
        File.CreateSymbolicLink(root.Combine("main.swift"), outside.File("main.swift", 10));
        var packbay = root.Combine("Packbay-gklgnvcwnexheycqhibvpvzutmto");
        var plist = root.Combine("info.plist");
        var runner = new FakeCommandRunner().Answer($"du -sk {packbay} {plist}", $"4\t{packbay}\n4\t{plist}\n");

        var usage = await new DerivedData(runner, root.Path).MeasureAsync(CancellationToken.None);

        Assert.Equal(8192, usage.Size);
        Assert.Equal([new DerivedDataProject("Packbay", 4096)], usage.Projects);
    }

    [UnixFact]
    public async Task Measures_a_real_folder_without_following_links_and_past_what_it_cannot_read()
    {
        using var root = new TempFolder();
        using var outside = new TempFolder();
        root.File("Packbay-gklgnvcwnexheycqhibvpvzutmto/Build/Products/app", 400_000);
        root.File("Packbay-gklgnvcwnexheycqhibvpvzutmto/Index.noindex/units", 100_000);
        root.File("Shop-app-fhtfmqmevpvvsgatupmfxjxxmvpb/Logs/build.log", 120_000);
        root.File("Shop-app-fhtfmqmevpvvsgatupmfxjxxmvpb/Locked/secret", 900_000);
        root.File("ModuleCache.noindex/Foundation.pcm", 50_000);
        outside.File("big/blob", 5_000_000);
        Directory.CreateSymbolicLink(root.Combine("Linked-cccccccccccccccccccccccccccc"), outside.Combine("big"));
        Directory.CreateSymbolicLink(root.Combine("Shop-app-fhtfmqmevpvvsgatupmfxjxxmvpb", "Packages"), outside.Combine("big"));
        var locked = root.Combine("Shop-app-fhtfmqmevpvvsgatupmfxjxxmvpb", "Locked");
        File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            var usage = await new DerivedData(CommandRunner.Instance, root.Path).MeasureAsync(CancellationToken.None);

            Assert.InRange(usage.Size, 670_000, 1_400_000);
            Assert.Equal(["Packbay", "Shop-app"], usage.Projects.Select(project => project.Name));
            Assert.InRange(usage.Projects[1].Size, 120_000, 400_000);
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task A_missing_or_empty_folder_needs_no_du()
    {
        using var root = new TempFolder();
        var runner = new FakeCommandRunner();

        var missing = await new DerivedData(runner, root.Combine("DerivedData")).MeasureAsync(CancellationToken.None);
        var empty = await new DerivedData(runner, root.Path).MeasureAsync(CancellationToken.None);

        Assert.Equal(DerivedDataUsage.Missing, missing);
        Assert.True(empty.Exists);
        Assert.Equal(0, empty.Size);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task A_du_that_says_nothing_is_an_error()
    {
        using var root = new TempFolder();
        root.File("info.plist", 100);
        var runner = new FakeCommandRunner().Answer($"du -sk {root.Combine("info.plist")}", string.Empty, 1, "du: fts_read: Operation not permitted");

        var error = await Assert.ThrowsAsync<DerivedDataException>(() => new DerivedData(runner, root.Path).MeasureAsync(CancellationToken.None));

        Assert.Equal("du: fts_read: Operation not permitted", error.Message);
    }

    [Theory]
    [InlineData("Packbay-gklgnvcwnexheycqhibvpvzutmto", "Packbay")]
    [InlineData("my-app-gklgnvcwnexheycqhibvpvzutmto", "my-app")]
    [InlineData("Runner-fhtfmqmevpvvsgatupmfxjxxmvpb", "Runner")]
    [InlineData("ModuleCache.noindex", null)]
    [InlineData("SDKExplicitPrecompiledModules", null)]
    [InlineData("Build-Logs", null)]
    [InlineData("-gklgnvcwnexheycqhibvpvzutmto", null)]
    [InlineData("Packbay-", null)]
    public void Takes_the_project_name_from_the_folder(string folder, string? expected) =>
        Assert.Equal(expected, DerivedData.ProjectName(folder));

    [UnixFact]
    public void Emptying_removes_the_contents_but_keeps_the_folder_and_what_links_point_to()
    {
        using var root = new TempFolder();
        using var outside = new TempFolder();
        root.File("Packbay-gklgnvcwnexheycqhibvpvzutmto/Build/Products/app", 3000);
        root.File("ModuleCache.noindex/Foundation.pcm", 700);
        root.File("info.plist", 100);
        var kept = outside.File("sources/main.swift", 200);
        Directory.CreateSymbolicLink(root.Combine("Linked-cccccccccccccccccccccccccccc"), outside.Combine("sources"));
        Directory.CreateSymbolicLink(root.Combine("Packbay-gklgnvcwnexheycqhibvpvzutmto", "SourcePackages"), outside.Combine("sources"));
        File.CreateSymbolicLink(root.Combine("main.swift"), kept);

        var cleanup = DerivedData.Empty(root.Path);

        Assert.Empty(cleanup.Problems);
        Assert.Equal(5, cleanup.Removed);
        Assert.True(Directory.Exists(root.Path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root.Path));
        Assert.True(File.Exists(kept));
        Assert.Equal(200, new FileInfo(kept).Length);
    }

    [UnixFact]
    public void Emptying_says_what_could_not_be_removed()
    {
        using var root = new TempFolder();
        root.File("Packbay-gklgnvcwnexheycqhibvpvzutmto/Build/app", 3000);
        root.File("Shop-fhtfmqmevpvvsgatupmfxjxxmvpb/file", 100);
        var locked = root.Combine("Packbay-gklgnvcwnexheycqhibvpvzutmto", "Build");
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var cleanup = DerivedData.Empty(root.Path);

            Assert.Equal(1, cleanup.Removed);
            var problem = Assert.Single(cleanup.Problems);
            Assert.StartsWith("Packbay-gklgnvcwnexheycqhibvpvzutmto: ", problem, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
