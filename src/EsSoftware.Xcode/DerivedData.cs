using System.Globalization;
using System.Security;
using EsSoftware.MacDev;

namespace EsSoftware.Xcode;

internal sealed record DerivedDataProject(string Name, long Size);

internal sealed record DerivedDataUsage(bool Exists, long Size, IReadOnlyList<DerivedDataProject> Projects)
{
    public static DerivedDataUsage Missing { get; } = new(false, 0, []);
}

internal sealed record DerivedDataCleanup(int Removed, IReadOnlyList<string> Problems);

internal sealed class DerivedDataException(string message) : Exception(message);

internal sealed class DerivedData(ICommandRunner runner, string folder)
{
    public const string DuPath = "/usr/bin/du";

    private const int ProjectCount = 5;

    private static readonly TimeSpan MeasureTimeout = TimeSpan.FromMinutes(10);

    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
    };

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Developer", "Xcode", "DerivedData");

    public async Task<DerivedDataUsage> MeasureAsync(CancellationToken cancellationToken)
    {
        var children = await Task.Run(() => Children(folder), cancellationToken);
        if (children is null)
        {
            return DerivedDataUsage.Missing;
        }

        if (children.Count == 0)
        {
            return new DerivedDataUsage(true, 0, []);
        }

        var result = await runner.RunAsync(new Command(DuPath, ["-sk", .. children]) { Timeout = MeasureTimeout }, cancellationToken);
        var sizes = ParseDu(result.Output);
        return sizes.Count > 0 ? Summarize(sizes) : throw new DerivedDataException(result.Explain());
    }

    public Task<DerivedDataCleanup> EmptyAsync() => Task.Run(() => Empty(folder));

    internal static List<string>? Children(string path) =>
        Directory.Exists(path)
            ? Entries(path).Where(entry => !IsLink(entry)).Select(entry => entry.FullName).Order(StringComparer.Ordinal).ToList()
            : null;

    internal static Dictionary<string, long> ParseDu(string output)
    {
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = line.IndexOf('\t', StringComparison.Ordinal);
            if (tab > 0 && long.TryParse(line.AsSpan(0, tab), NumberStyles.None, CultureInfo.InvariantCulture, out var kilobytes))
            {
                sizes[Path.GetFileName(line[(tab + 1)..].TrimEnd('\r', '/'))] = kilobytes * 1024;
            }
        }

        return sizes;
    }

    internal static DerivedDataUsage Summarize(IReadOnlyDictionary<string, long> sizes)
    {
        var projects = sizes
            .Select(entry => (Name: ProjectName(entry.Key), Size: entry.Value))
            .Where(entry => entry.Name is not null)
            .GroupBy(entry => entry.Name!, StringComparer.Ordinal)
            .Select(group => new DerivedDataProject(group.Key, group.Sum(entry => entry.Size)))
            .OrderByDescending(project => project.Size)
            .ThenBy(project => project.Name, StringComparer.OrdinalIgnoreCase)
            .Take(ProjectCount)
            .ToList();
        return new DerivedDataUsage(true, sizes.Values.Sum(), projects);
    }

    internal static string? ProjectName(string folderName)
    {
        var dash = folderName.LastIndexOf('-');
        return dash > 0 && dash < folderName.Length - 1 && !folderName.AsSpan(dash + 1).ContainsAnyExceptInRange('a', 'z')
            ? folderName[..dash]
            : null;
    }

    internal static DerivedDataCleanup Empty(string path)
    {
        if (!Directory.Exists(path))
        {
            return new DerivedDataCleanup(0, []);
        }

        List<FileSystemInfo> entries;
        try
        {
            entries = new DirectoryInfo(path).EnumerateFileSystemInfos("*", Options).ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return new DerivedDataCleanup(0, [exception.Message]);
        }

        var removed = 0;
        var problems = new List<string>();
        foreach (var entry in entries)
        {
            try
            {
                if (IsLink(entry) || entry is FileInfo)
                {
                    File.Delete(entry.FullName);
                }
                else
                {
                    Directory.Delete(entry.FullName, recursive: true);
                }

                removed++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
            {
                problems.Add($"{entry.Name}: {exception.Message}");
            }
        }

        return new DerivedDataCleanup(removed, problems);
    }

    private static List<FileSystemInfo> Entries(string directory)
    {
        try
        {
            return new DirectoryInfo(directory).EnumerateFileSystemInfos("*", Options).ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return [];
        }
    }

    private static bool IsLink(FileSystemInfo entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0;
}
