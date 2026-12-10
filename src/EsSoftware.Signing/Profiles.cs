using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace EsSoftware.Signing;

public enum ProfileKind
{
    Development,
    AdHoc,
    AppStore,
    Enterprise,
    DeveloperId,
}

internal sealed record ProvisioningProfile(
    string Uuid,
    string Name,
    string TeamId,
    string TeamName,
    string AppId,
    ProfileKind Kind,
    DateTimeOffset Expires,
    IReadOnlyList<string> Files) : IExpiring
{
    public string GroupKey => $"{Name}|{AppId}";

    public bool IsRevoked => false;

    public string Team => TeamName.Length == 0 ? TeamId : TeamName;

    public string BundleId
    {
        get
        {
            var dot = AppId.IndexOf('.', StringComparison.Ordinal);
            return dot < 0 ? AppId : AppId[(dot + 1)..];
        }
    }

    public string KindText => Kind switch
    {
        ProfileKind.Development => "Development",
        ProfileKind.AdHoc => "Ad Hoc",
        ProfileKind.AppStore => "App Store",
        ProfileKind.Enterprise => "Enterprise",
        _ => "Developer ID",
    };
}

internal sealed record TrashResult(int Moved, IReadOnlyList<string> Failures);

internal sealed class ProvisioningProfiles(IReadOnlyList<string> folders, string trashFolder, Func<string, string?>? systemTrash = null)
{
    private const string SystemTrash = "/usr/bin/trash";

    private static readonly string[] Extensions = [".mobileprovision", ".provisionprofile"];

    public IReadOnlyList<string> Folders => folders;

    public static ProvisioningProfiles ForCurrentUser()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new ProvisioningProfiles(
            [
                Path.Combine(home, "Library", "Developer", "Xcode", "UserData", "Provisioning Profiles"),
                Path.Combine(home, "Library", "MobileDevice", "Provisioning Profiles"),
            ],
            Path.Combine(home, ".Trash"),
            File.Exists(SystemTrash) ? MoveWithSystemTrash : null);
    }

    public IReadOnlyList<ProvisioningProfile> Read() =>
        folders
            .SelectMany(Files)
            .Select(ProfileReader.Read)
            .OfType<ProvisioningProfile>()
            .GroupBy(profile => profile.Uuid, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First() with { Files = group.SelectMany(profile => profile.Files).ToList() })
            .ToList();

    public TrashResult MoveToTrash(IEnumerable<string> files)
    {
        var moved = 0;
        var failures = new List<string>();
        foreach (var file in files)
        {
            try
            {
                if (systemTrash is not null && systemTrash(file) is { } error)
                {
                    failures.Add($"{Path.GetFileName(file)}: {error}");
                    continue;
                }

                if (systemTrash is null)
                {
                    File.Move(file, UniqueTarget(trashFolder, Path.GetFileName(file)));
                }

                moved++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
            {
                failures.Add($"{Path.GetFileName(file)}: {exception.Message}");
            }
        }

        return new TrashResult(moved, failures);
    }

    private static string? MoveWithSystemTrash(string file)
    {
        using var process = Process.Start(new ProcessStartInfo(SystemTrash)
        {
            ArgumentList = { file },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        }) ?? throw new Win32Exception("trash could not be started.");
        var error = process.StandardError.ReadToEnd().Trim();
        process.WaitForExit();
        return process.ExitCode == 0 ? null : error.Length > 0 ? error : $"trash ended with exit code {process.ExitCode}";
    }

    internal static string UniqueTarget(string folder, string fileName)
    {
        var target = Path.Combine(folder, fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var number = 2; File.Exists(target) || Directory.Exists(target); number++)
        {
            target = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{stem} {number}{extension}"));
        }

        return target;
    }

    private static IEnumerable<string> Files(string folder)
    {
        try
        {
            return Directory.Exists(folder)
                ? Directory.GetFiles(folder).Where(file => Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)).ToList()
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

internal static class ProfileReader
{
    private static readonly byte[] Start = "<?xml"u8.ToArray();
    private static readonly byte[] End = "</plist>"u8.ToArray();

    public static ProvisioningProfile? Read(string path)
    {
        try
        {
            return Parse(File.ReadAllBytes(path), path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static ProvisioningProfile? Parse(ReadOnlySpan<byte> bytes, string path)
    {
        var plist = ExtractPlist(bytes);
        if (plist is null)
        {
            return null;
        }

        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(plist), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            document = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }

        if (document.Root?.Element("dict") is not { } root)
        {
            return null;
        }

        var values = Dict(root);
        var name = Text(values, "Name");
        var uuid = Text(values, "UUID");
        if (name is null || uuid is null || !DateTimeOffset.TryParse(
                Text(values, "ExpirationDate"),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var expires))
        {
            return null;
        }

        var entitlements = values.TryGetValue("Entitlements", out var element) && element.Name.LocalName == "dict"
            ? Dict(element)
            : new Dictionary<string, XElement>(StringComparer.Ordinal);
        var appId = Text(entitlements, "application-identifier") ?? Text(entitlements, "com.apple.application-identifier") ?? string.Empty;
        var teamId = Strings(values, "TeamIdentifier").FirstOrDefault() ?? Text(entitlements, "com.apple.developer.team-identifier") ?? string.Empty;

        return new ProvisioningProfile(uuid, name, teamId, Text(values, "TeamName") ?? string.Empty, appId, KindOf(values, entitlements), expires, [path]);
    }

    public static string? ExtractPlist(ReadOnlySpan<byte> bytes)
    {
        var start = bytes.IndexOf(Start);
        if (start < 0)
        {
            return null;
        }

        var length = bytes[start..].IndexOf(End);
        return length < 0 ? null : Encoding.UTF8.GetString(bytes.Slice(start, length + End.Length));
    }

    private static ProfileKind KindOf(Dictionary<string, XElement> values, Dictionary<string, XElement> entitlements)
    {
        var isMac = Strings(values, "Platform").Contains("OSX", StringComparer.Ordinal);
        if (IsTrue(values, "ProvisionsAllDevices"))
        {
            return isMac ? ProfileKind.DeveloperId : ProfileKind.Enterprise;
        }

        if (Strings(values, "ProvisionedDevices").Count > 0)
        {
            return isMac || IsTrue(entitlements, "get-task-allow") || IsTrue(entitlements, "com.apple.security.get-task-allow")
                ? ProfileKind.Development
                : ProfileKind.AdHoc;
        }

        return ProfileKind.AppStore;
    }

    private static Dictionary<string, XElement> Dict(XElement dict)
    {
        var values = new Dictionary<string, XElement>(StringComparer.Ordinal);
        string? key = null;
        foreach (var element in dict.Elements())
        {
            if (element.Name.LocalName == "key")
            {
                key = element.Value;
            }
            else if (key is not null)
            {
                values.TryAdd(key, element);
                key = null;
            }
        }

        return values;
    }

    private static string? Text(Dictionary<string, XElement> values, string key) =>
        values.TryGetValue(key, out var element) && element.Name.LocalName is "string" or "date" ? element.Value.Trim() : null;

    private static List<string> Strings(Dictionary<string, XElement> values, string key) =>
        values.TryGetValue(key, out var element) && element.Name.LocalName == "array"
            ? element.Elements("string").Select(item => item.Value.Trim()).ToList()
            : [];

    private static bool IsTrue(Dictionary<string, XElement> values, string key) =>
        values.TryGetValue(key, out var element) && element.Name.LocalName == "true";
}
