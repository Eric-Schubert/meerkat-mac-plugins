using System.Globalization;
using System.Text.Json;
using EsSoftware.MacDev;

namespace EsSoftware.Xcode;

internal enum XcodeSetup
{
    Ready,
    CommandLineTools,
    Missing,
}

internal sealed record Simulator(
    string Udid,
    string Name,
    string RuntimeId,
    string State,
    bool IsAvailable,
    long? DataSize,
    DateTimeOffset? LastUsedAt,
    string? AvailabilityError)
{
    public string Runtime => SimctlParser.RuntimeName(RuntimeId);

    public bool IsBooted => State == "Booted";

    public bool IsShutdown => State == "Shutdown";

    public bool CanBoot => IsAvailable && IsShutdown;

    public bool CanErase => IsAvailable && IsShutdown;
}

internal sealed record SimulatorRuntime(
    string Identifier,
    string Name,
    string? Build,
    long? Size,
    string? State,
    bool Deletable,
    DateTimeOffset? LastUsedAt);

internal sealed class SimctlException(string message) : Exception(message);

internal sealed class SimctlClient(ICommandRunner runner, string? xcrunPath, string? xcodeSelectPath)
{
    public const string XcrunPath = "/usr/bin/xcrun";
    public const string XcodeSelectPath = "/usr/bin/xcode-select";
    public const string OpenPath = "/usr/bin/open";

    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(30);

    public static SimctlClient Create(ICommandRunner runner) =>
        new(runner, Tools.Find(XcrunPath), Tools.Find(XcodeSelectPath));

    public async Task<XcodeSetup> SetupAsync(CancellationToken cancellationToken)
    {
        if (xcrunPath is null || xcodeSelectPath is null)
        {
            return XcodeSetup.Missing;
        }

        var result = await runner.RunAsync(new Command(xcodeSelectPath, ["-p"]) { Timeout = TimeSpan.FromSeconds(10) }, cancellationToken);
        var path = result.Output.Trim();
        return !result.Succeeded || path.Length == 0
            ? XcodeSetup.Missing
            : path.Contains("CommandLineTools", StringComparison.Ordinal) ? XcodeSetup.CommandLineTools : XcodeSetup.Ready;
    }

    public async Task<IReadOnlyList<Simulator>> DevicesAsync(CancellationToken cancellationToken)
    {
        var result = await SimctlAsync(["list", "devices", "--json"], ListTimeout, cancellationToken);
        return result.Succeeded
            ? SimctlParser.ParseDevices(result.Output)
            : throw new SimctlException(result.Explain());
    }

    public async Task<IReadOnlyList<SimulatorRuntime>> RuntimesAsync(CancellationToken cancellationToken)
    {
        var result = await SimctlAsync(["runtime", "list", "--json"], ListTimeout, cancellationToken);
        return result.Succeeded
            ? SimctlParser.ParseRuntimes(result.Output)
            : throw new SimctlException(result.Explain());
    }

    public Task<CommandResult> SimctlAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken) =>
        xcrunPath is null
            ? throw new SimctlException("xcrun was not found.")
            : runner.RunAsync(new Command(xcrunPath, ["simctl", .. arguments]) { Timeout = timeout }, cancellationToken);

    public Task<CommandResult> OpenSimulatorAppAsync(CancellationToken cancellationToken) =>
        runner.RunAsync(new Command(OpenPath, ["-a", "Simulator"]) { Timeout = TimeSpan.FromSeconds(30) }, cancellationToken);
}

internal static class SimctlParser
{
    private const string RuntimePrefix = "com.apple.CoreSimulator.SimRuntime.";

    public static IReadOnlyList<Simulator> ParseDevices(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("devices", out var runtimes)
            || runtimes.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var simulators = new List<Simulator>();
        foreach (var runtime in runtimes.EnumerateObject().Where(runtime => runtime.Value.ValueKind == JsonValueKind.Array))
        {
            foreach (var device in runtime.Value.EnumerateArray().Where(device => device.ValueKind == JsonValueKind.Object))
            {
                if (String(device, "udid") is not { } udid)
                {
                    continue;
                }

                simulators.Add(new Simulator(
                    udid,
                    String(device, "name") ?? udid,
                    runtime.Name,
                    String(device, "state") ?? "Unknown",
                    !(device.TryGetProperty("isAvailable", out var available) && available.ValueKind == JsonValueKind.False),
                    Long(device, "dataPathSize"),
                    Date(device, "lastUsedAt"),
                    String(device, "availabilityError")));
            }
        }

        return simulators;
    }

    public static IReadOnlyList<SimulatorRuntime> ParseRuntimes(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        return document.RootElement.EnumerateObject()
            .Where(entry => entry.Value.ValueKind == JsonValueKind.Object)
            .Select(entry =>
            {
                var element = entry.Value;
                var identifier = String(element, "runtimeIdentifier");
                var name = identifier is not null ? RuntimeName(identifier) : $"Runtime {String(element, "version") ?? entry.Name}";
                return new SimulatorRuntime(
                    identifier ?? entry.Name,
                    name,
                    String(element, "build"),
                    Long(element, "sizeBytes"),
                    String(element, "state"),
                    element.TryGetProperty("deletable", out var deletable) && deletable.ValueKind == JsonValueKind.True,
                    Date(element, "lastUsedAt"));
            })
            .OrderBy(runtime => Platform(runtime.Identifier), StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(runtime => RuntimeVersion(runtime.Identifier))
            .ThenBy(runtime => runtime.Build, StringComparer.Ordinal)
            .ToList();
    }

    public static string RuntimeName(string runtimeId)
    {
        var (platform, numbers) = Split(runtimeId);
        return numbers.Count == 0 ? platform : $"{platform} {string.Join('.', numbers)}";
    }

    public static string Platform(string runtimeId) => Split(runtimeId).Platform;

    public static Version RuntimeVersion(string runtimeId)
    {
        var numbers = Split(runtimeId).Numbers;
        return new Version(Part(numbers, 0), Part(numbers, 1), Part(numbers, 2));
    }

    private static (string Platform, IReadOnlyList<string> Numbers) Split(string runtimeId)
    {
        var name = runtimeId.StartsWith(RuntimePrefix, StringComparison.Ordinal) ? runtimeId[RuntimePrefix.Length..] : runtimeId;
        var parts = name.Split('-');
        var numbers = parts.Skip(1).TakeWhile(part => part.Length > 0 && part.All(char.IsAsciiDigit)).ToList();
        var platform = parts[0] == "xrOS" ? "visionOS" : parts[0];
        return (platform, numbers);
    }

    private static int Part(IReadOnlyList<string> numbers, int index) =>
        index < numbers.Count && int.TryParse(numbers[index], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;

    private static string? String(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Long(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    private static DateTimeOffset? Date(JsonElement element, string property) =>
        String(element, property) is { } text
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date
            : null;
}
