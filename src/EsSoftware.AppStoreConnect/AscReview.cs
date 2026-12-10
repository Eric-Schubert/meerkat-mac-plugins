using System.Globalization;
using EsSoftware.MacDev;
using Meerkat.Abstractions;

namespace EsSoftware.AppStoreConnect;

internal enum AscFindingKind
{
    Rejected,
    BuildFailed,
    RunFailed,
    ReadyForRelease,
    BuildExpiring,
}

internal sealed record AscFinding(string Key, WidgetSeverity Severity, AscFindingKind Kind, string AppId, string Title, string Detail);

public sealed record AscLine(string Label, string Text, WidgetSeverity? Severity = null)
{
    public bool IsError => Severity == WidgetSeverity.Error;

    public bool IsWarning => Severity == WidgetSeverity.Warning;
}

public sealed class AscAppRow(string id, string name, string bundleId, IReadOnlyList<AscLine> lines, WidgetSeverity? severity)
{
    public string Id { get; } = id;

    public string Name { get; } = name;

    public string BundleId { get; } = bundleId;

    public IReadOnlyList<AscLine> Lines { get; } = lines;

    public WidgetSeverity? Severity { get; } = severity;

    public bool IsError => Severity == WidgetSeverity.Error;

    public bool IsWarning => Severity == WidgetSeverity.Warning;

    public string Hint => Lines.Count > 0 ? $"{Lines[0].Label} {Lines[0].Text}" : BundleId;
}

internal static class AscReview
{
    private const int BuildsShown = 3;
    internal static readonly TimeSpan ExpiryWarning = TimeSpan.FromDays(7);

    public static (AscAppRow Row, IReadOnlyList<AscFinding> Findings) Review(AscAppReport report, DateTimeOffset now)
    {
        var app = report.App;
        var lines = new List<AscLine>();
        var findings = new List<AscFinding>();

        foreach (var version in NewestPerPlatform(report.Versions))
        {
            var platform = Platform(version.Platform);
            var severity = VersionSeverity(version.State);
            lines.Add(new AscLine(platform, $"{version.VersionString} · {VersionState(version.State)}", severity));
            if (severity is { } found)
            {
                findings.Add(VersionFinding(app, version, platform, found));
            }
        }

        var flagged = new Dictionary<string, WidgetSeverity>(StringComparer.Ordinal);
        var platforms = report.Builds.GroupBy(build => build.Platform ?? string.Empty).ToList();
        foreach (var group in platforms)
        {
            var builds = group.OrderByDescending(build => build.UploadedDate ?? DateTimeOffset.MinValue).ToList();
            var newest = builds[0];
            if (newest.ProcessingState is "FAILED" or "INVALID")
            {
                flagged[newest.Id] = WidgetSeverity.Error;
                findings.Add(BuildFailedFinding(app, newest));
            }

            var usable = builds.FirstOrDefault(build => build.ProcessingState == "VALID" && !IsExpired(build, now));
            if (usable?.ExpirationDate is { } expires && expires - now <= ExpiryWarning)
            {
                flagged.TryAdd(usable.Id, WidgetSeverity.Warning);
                findings.Add(new AscFinding(
                    $"{app.Id}/build/{usable.Id}/expiring",
                    WidgetSeverity.Warning,
                    AscFindingKind.BuildExpiring,
                    app.Id,
                    $"{app.Name} {BuildName(usable)} expires soon",
                    $"The TestFlight build expires on {Format.Date(expires)}. Upload a new one to keep testing."));
            }
        }

        var namePlatform = platforms.Count > 1;
        foreach (var (build, index) in report.Builds
            .OrderByDescending(build => build.UploadedDate ?? DateTimeOffset.MinValue)
            .Take(BuildsShown)
            .Select((build, index) => (build, index)))
        {
            var text = $"{(namePlatform && build.Platform is not null ? $"{Platform(build.Platform)} " : string.Empty)}{BuildName(build)} · {BuildState(build, now)}";
            lines.Add(new AscLine(index == 0 ? "TestFlight" : string.Empty, text, flagged.TryGetValue(build.Id, out var severity) ? severity : null));
        }

        if (report.Runs.Count > 0)
        {
            var latest = report.Runs[0];
            var completed = report.Runs.FirstOrDefault(run => run.IsComplete);
            if (completed is { Failed: true })
            {
                findings.Add(RunFinding(app, completed));
            }

            lines.Add(new AscLine("Xcode Cloud", RunText(latest, now), latest == completed && latest.Failed ? WidgetSeverity.Error : null));
            if (completed is not null && completed != latest)
            {
                lines.Add(new AscLine(string.Empty, RunText(completed, now), completed.Failed ? WidgetSeverity.Error : null));
            }
        }

        WidgetSeverity? worst = findings.Count == 0 ? null : findings.Max(finding => finding.Severity);
        return (new AscAppRow(app.Id, app.Name, app.BundleId, lines, worst), findings);
    }

    public static bool IsInReview(AscVersion version) => version.State is "WAITING_FOR_REVIEW" or "IN_REVIEW";

    public static IEnumerable<AscVersion> NewestPerPlatform(IReadOnlyList<AscVersion> versions) =>
        versions
            .Select((version, index) => (version, index))
            .GroupBy(entry => entry.version.Platform)
            .Select(group => group
                .OrderByDescending(entry => entry.version.CreatedDate ?? DateTimeOffset.MinValue)
                .ThenBy(entry => entry.index)
                .First().version)
            .OrderBy(version => PlatformOrder(version.Platform));

    public static string Summary(IReadOnlyList<AscFinding> findings)
    {
        var count = findings.Count;
        var kinds = findings.Select(finding => finding.Kind).Distinct().ToList();
        if (kinds.Count > 1)
        {
            return findings[0].Severity == WidgetSeverity.Error ? Format.Plural(count, "problem") : $"{count} to check";
        }

        return kinds[0] switch
        {
            AscFindingKind.Rejected => $"{count} rejected",
            AscFindingKind.BuildFailed => count == 1 ? "build failed" : $"{count} builds failed",
            AscFindingKind.RunFailed => count == 1 ? "CI failed" : $"{count} CI runs failed",
            AscFindingKind.ReadyForRelease => count == 1 ? "ready to release" : $"{count} to release",
            _ => count == 1 ? "build expires" : $"{count} builds expire",
        };
    }

    public static string Platform(string platform) => platform switch
    {
        "IOS" => "iOS",
        "MAC_OS" => "macOS",
        "TV_OS" => "tvOS",
        "VISION_OS" => "visionOS",
        "" => "App",
        _ => Words(platform),
    };

    public static WidgetSeverity? VersionSeverity(string state) => state switch
    {
        "REJECTED" or "METADATA_REJECTED" or "INVALID_BINARY" => WidgetSeverity.Error,
        "PENDING_DEVELOPER_RELEASE" => WidgetSeverity.Warning,
        _ => null,
    };

    public static string VersionState(string state) => state switch
    {
        "PENDING_DEVELOPER_RELEASE" => "ready to be released",
        "PENDING_APPLE_RELEASE" => "pending Apple release",
        "PROCESSING_FOR_DISTRIBUTION" or "PROCESSING_FOR_APP_STORE" => "processing",
        "REPLACED_WITH_NEW_VERSION" => "replaced with a new version",
        "DEVELOPER_REMOVED_FROM_SALE" => "removed from sale",
        "PREORDER_READY_FOR_SALE" => "ready for pre-order",
        _ => Words(state),
    };

    private static AscFinding VersionFinding(AscApp app, AscVersion version, string platform, WidgetSeverity severity)
    {
        var name = $"{app.Name} {platform} {version.VersionString}";
        var (kind, title, detail) = version.State switch
        {
            "METADATA_REJECTED" => (
                AscFindingKind.Rejected,
                $"The metadata of {name} was rejected",
                "App Review rejected the metadata. Fix it in App Store Connect; no new build is needed."),
            "INVALID_BINARY" => (
                AscFindingKind.Rejected,
                $"{name} has an invalid binary",
                "The build of this version is invalid. Choose another build in App Store Connect."),
            "PENDING_DEVELOPER_RELEASE" => (
                AscFindingKind.ReadyForRelease,
                $"{name} is ready to be released",
                "App Review approved it. It goes on sale when you release it."),
            _ => (
                AscFindingKind.Rejected,
                $"{name} was rejected",
                "App Review rejected the version. The App Review messages in App Store Connect say why."),
        };
        return new AscFinding($"{app.Id}/version/{version.Id}/{version.State}", severity, kind, app.Id, title, detail);
    }

    private static AscFinding BuildFailedFinding(AscApp app, AscBuild build)
    {
        var invalid = build.ProcessingState == "INVALID";
        return new AscFinding(
            $"{app.Id}/build/{build.Id}/{build.ProcessingState}",
            WidgetSeverity.Error,
            AscFindingKind.BuildFailed,
            app.Id,
            invalid ? $"{app.Name} {BuildName(build)} is invalid" : $"{app.Name} {BuildName(build)} could not be processed",
            invalid
                ? "App Store Connect found the uploaded build invalid. The email Apple sent about it says why."
                : "App Store Connect could not process the uploaded build. Upload it again.");
    }

    private static AscFinding RunFinding(AscApp app, AscBuildRun run)
    {
        var details = new[] { run.Reference, ShortSha(run.CommitSha), FirstLine(run.CommitMessage) }.OfType<string>().ToList();
        return new AscFinding(
            $"{app.Id}/run/{run.Id}",
            WidgetSeverity.Error,
            AscFindingKind.RunFailed,
            app.Id,
            run.CompletionStatus == "ERRORED"
                ? string.Create(CultureInfo.InvariantCulture, $"Xcode Cloud build {run.Number} of {app.Name} ended with an error")
                : string.Create(CultureInfo.InvariantCulture, $"Xcode Cloud build {run.Number} of {app.Name} failed"),
            details.Count > 0 ? string.Join(" · ", details) : "The logs are in App Store Connect.");
    }

    private static string BuildName(AscBuild build) =>
        build.Version is null ? $"build {build.Number}" : $"{build.Version} ({build.Number})";

    private static string BuildState(AscBuild build, DateTimeOffset now) => build.ProcessingState switch
    {
        "PROCESSING" => "processing",
        "FAILED" => "processing failed",
        "INVALID" => "invalid",
        "VALID" when IsExpired(build, now) => "expired",
        "VALID" => build.ExpirationDate is { } expires ? $"expires {Format.Relative(expires, now)}" : "ready to test",
        _ => Words(build.ProcessingState),
    };

    private static bool IsExpired(AscBuild build, DateTimeOffset now) =>
        build.Expired || build.ExpirationDate <= now;

    private static string RunText(AscBuildRun run, DateTimeOffset now)
    {
        var state = run.ExecutionProgress switch
        {
            "PENDING" => "waiting",
            "RUNNING" => "running",
            "COMPLETE" => run.CompletionStatus switch
            {
                "ERRORED" => "error",
                null => "done",
                { } status => Words(status),
            },
            _ => Words(run.ExecutionProgress),
        };
        var parts = new[]
        {
            string.Create(CultureInfo.InvariantCulture, $"#{run.Number}"),
            state,
            run.Reference,
            ShortSha(run.CommitSha),
            run.CreatedDate is { } created ? Format.Relative(created, now) : null,
        };
        return string.Join(" · ", parts.OfType<string>());
    }

    private static string? ShortSha(string? sha) => sha is { Length: > 7 } ? sha[..7] : sha;

    private static string? FirstLine(string? text) =>
        text?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();

    private static int PlatformOrder(string platform) => platform switch
    {
        "IOS" => 0,
        "MAC_OS" => 1,
        "TV_OS" => 2,
        "VISION_OS" => 3,
        _ => 4,
    };

    private static string Words(string value) =>
        value.Replace('_', ' ').ToLowerInvariant();
}
