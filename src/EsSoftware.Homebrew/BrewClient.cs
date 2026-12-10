using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using EsSoftware.MacDev;

namespace EsSoftware.Homebrew;

public enum BrewServiceState
{
    Failed,
    Running,
    Scheduled,
    Stopped,
    NotStarted,
    Unknown,
}

internal sealed record BrewService(string Name, string Status, bool Running, int? Pid, int? ExitCode, string? User, string? File)
{
    public BrewServiceState State => Status switch
    {
        "started" when Running => BrewServiceState.Running,
        "started" when ExitCode is not null and not 0 => BrewServiceState.Failed,
        "started" => BrewServiceState.Running,
        "error" => BrewServiceState.Failed,
        "scheduled" => BrewServiceState.Scheduled,
        "stopped" => BrewServiceState.Stopped,
        "none" => BrewServiceState.NotStarted,
        _ => BrewServiceState.Unknown,
    };

    public bool RunsAsRoot => string.Equals(User, "root", StringComparison.Ordinal);
}

internal sealed record BrewOutdated(IReadOnlyList<string> Formulae, IReadOnlyList<string> Casks)
{
    public int Count => Formulae.Count + Casks.Count;
}

internal sealed class BrewException(string message) : Exception(message);

internal sealed class BrewClient(ICommandRunner runner, string? brewPath)
{
    private static readonly Dictionary<string, string> Quiet = new(StringComparer.Ordinal)
    {
        ["HOMEBREW_NO_AUTO_UPDATE"] = "1",
        ["HOMEBREW_NO_ENV_HINTS"] = "1",
        ["HOMEBREW_NO_INSTALL_CLEANUP"] = "1",
        ["HOMEBREW_NO_ANALYTICS"] = "1",
    };

    public bool IsInstalled => brewPath is not null;

    public static string? Find() =>
        Tools.Find("/opt/homebrew/bin/brew", "/usr/local/bin/brew", "/home/linuxbrew/.linuxbrew/bin/brew");

    public async Task<IReadOnlyList<BrewService>> ServicesAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync(["services", "info", "--all", "--json"], TimeSpan.FromSeconds(60), cancellationToken);
        return result.Succeeded
            ? BrewParser.ParseServices(result.Output)
            : throw new BrewException($"brew services failed: {result.Explain()}");
    }

    public async Task<BrewOutdated> OutdatedAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync(["outdated", "--json=v2"], TimeSpan.FromMinutes(2), cancellationToken);
        return result.Succeeded
            ? BrewParser.ParseOutdated(result.Output)
            : throw new BrewException($"brew outdated failed: {result.Explain()}");
    }

    public Task<CommandResult> ServiceCommandAsync(string verb, string name, CancellationToken cancellationToken) =>
        RunAsync(["services", verb, name], TimeSpan.FromSeconds(60), cancellationToken);

    private Task<CommandResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken) =>
        brewPath is null
            ? throw new BrewException("Homebrew was not found.")
            : runner.RunAsync(new Command(brewPath, arguments) { Timeout = timeout, Environment = Quiet }, cancellationToken);
}

internal static class BrewParser
{
    public static IReadOnlyList<BrewService> ParseServices(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateArray()
            .Select(element => new BrewService(
                String(element, "name") ?? "?",
                String(element, "status") ?? "unknown",
                element.TryGetProperty("running", out var running) && running.ValueKind == JsonValueKind.True,
                Integer(element, "pid"),
                Integer(element, "exit_code"),
                String(element, "user"),
                String(element, "loaded_file") ?? String(element, "file")))
            .OrderBy(service => service.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static BrewOutdated ParseOutdated(string json)
    {
        using var document = JsonDocument.Parse(json);
        return new BrewOutdated(Names(document.RootElement, "formulae"), Names(document.RootElement, "casks"));
    }

    private static List<string> Names(JsonElement root, string property) =>
        root.TryGetProperty(property, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(item => String(item, "name")).OfType<string>().ToList()
            : [];

    private static string? String(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Integer(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
}

internal static class BrewLogs
{
    private const int TailBytes = 16 * 1024;

    public static string? LogPath(string? plistFile)
    {
        if (plistFile is null || !File.Exists(plistFile))
        {
            return null;
        }

        try
        {
            var keys = XDocument.Load(plistFile).Descendants("key").ToList();
            return Value(keys, "StandardErrorPath") ?? Value(keys, "StandardOutPath");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return null;
        }
    }

    public static string? Tail(string? path, int lines)
    {
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            stream.Seek(Math.Max(0, stream.Length - TailBytes), SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var text = reader.ReadToEnd();
            var last = text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0).TakeLast(lines).ToList();
            return last.Count == 0 ? null : string.Join(Environment.NewLine, last);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? Value(List<XElement> keys, string name) =>
        keys.FirstOrDefault(key => key.Value == name)?.ElementsAfterSelf().FirstOrDefault() is { Name.LocalName: "string" } value
            ? value.Value
            : null;
}
