using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace EsSoftware.AppStoreConnect;

internal sealed record AscApp(string Id, string Name, string BundleId);

internal sealed record AscVersion(
    string Id,
    string Platform,
    string VersionString,
    string? AppVersionState,
    string? AppStoreState,
    DateTimeOffset? CreatedDate)
{
    public string State => AppVersionState ?? AppStoreState ?? "UNKNOWN";
}

internal sealed record AscBuild(
    string Id,
    string Number,
    string? Version,
    string? Platform,
    DateTimeOffset? UploadedDate,
    DateTimeOffset? ExpirationDate,
    bool Expired,
    string ProcessingState);

internal sealed record AscBuildRun(
    string Id,
    int Number,
    DateTimeOffset? CreatedDate,
    string ExecutionProgress,
    string? CompletionStatus,
    string? Reference,
    string? CommitSha,
    string? CommitMessage)
{
    public bool IsComplete => ExecutionProgress == "COMPLETE";

    public bool Failed => IsComplete && CompletionStatus is "FAILED" or "ERRORED";
}

internal sealed record AscAppReport(AscApp App, IReadOnlyList<AscVersion> Versions, IReadOnlyList<AscBuild> Builds, IReadOnlyList<AscBuildRun> Runs);

internal sealed record AscSnapshot(IReadOnlyList<AscAppReport> Apps);

internal enum AscFailure
{
    Unauthorized,
    Forbidden,
    KeyUnusable,
    NotFound,
    RateLimited,
    Unreachable,
}

internal sealed class AscException(AscFailure failure, string message, DateTimeOffset? retryAt = null) : Exception(message)
{
    public AscFailure Failure { get; } = failure;

    public DateTimeOffset? RetryAt { get; } = retryAt;

    public bool IsRefusal => Failure is AscFailure.Unauthorized or AscFailure.Forbidden or AscFailure.KeyUnusable;
}

internal sealed class AscClient(HttpClient http, TimeProvider timeProvider)
{
    public static readonly Uri ApiAddress = new("https://api.appstoreconnect.apple.com/");

    internal const int VersionsRead = 10;
    internal const int BuildsRead = 5;
    internal const int RunsRead = 5;
    private const int Parallel = 4;

    private readonly AscTokens _tokens = new(timeProvider);

    public static Uri AppPage(string appId) => new($"https://appstoreconnect.apple.com/apps/{Uri.EscapeDataString(appId)}/distribution");

    public async Task<IReadOnlyList<AscApp>> ListAppsAsync(AscCredentials credentials, CancellationToken cancellationToken)
    {
        using var json = await GetAsync(credentials, "v1/apps?fields[apps]=name,bundleId&sort=name&limit=200", cancellationToken);
        return AscParser.ParseApps(json.RootElement);
    }

    public async Task<AscSnapshot> ReadAsync(AscCredentials credentials, CancellationToken cancellationToken)
    {
        var apps = await ListAppsAsync(credentials, cancellationToken);
        var products = apps.Count == 0
            ? new Dictionary<string, string>()
            : await ListProductsAsync(credentials, cancellationToken);
        using var gate = new SemaphoreSlim(Parallel);
        var reports = await Task.WhenAll(apps.Select(app => ReadAppAsync(credentials, app, products.GetValueOrDefault(app.Id), gate, cancellationToken)));
        return new AscSnapshot(reports);
    }

    private async Task<AscAppReport> ReadAppAsync(
        AscCredentials credentials,
        AscApp app,
        string? productId,
        SemaphoreSlim gate,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var versions = ListVersionsAsync(credentials, app.Id, cancellationToken);
            var builds = ListBuildsAsync(credentials, app.Id, cancellationToken);
            var runs = productId is null
                ? Task.FromResult<IReadOnlyList<AscBuildRun>>([])
                : ListRunsAsync(credentials, productId, cancellationToken);
            await Task.WhenAll(versions, builds, runs);
            return new AscAppReport(app, await versions, await builds, await runs);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<IReadOnlyList<AscVersion>> ListVersionsAsync(AscCredentials credentials, string appId, CancellationToken cancellationToken)
    {
        using var json = await FindAsync(
            credentials,
            $"v1/apps/{Uri.EscapeDataString(appId)}/appStoreVersions?fields[appStoreVersions]=platform,versionString,appStoreState,appVersionState,createdDate&limit={VersionsRead}",
            cancellationToken);
        return json is null ? [] : AscParser.ParseVersions(json.RootElement);
    }

    private async Task<IReadOnlyList<AscBuild>> ListBuildsAsync(AscCredentials credentials, string appId, CancellationToken cancellationToken)
    {
        using var json = await FindAsync(
            credentials,
            $"v1/builds?filter[app]={Uri.EscapeDataString(appId)}&sort=-uploadedDate&limit={BuildsRead}"
            + "&fields[builds]=version,uploadedDate,expirationDate,expired,processingState,preReleaseVersion"
            + "&include=preReleaseVersion&fields[preReleaseVersions]=version,platform",
            cancellationToken);
        return json is null ? [] : AscParser.ParseBuilds(json.RootElement);
    }

    private async Task<IReadOnlyDictionary<string, string>> ListProductsAsync(AscCredentials credentials, CancellationToken cancellationToken)
    {
        try
        {
            using var json = await GetAsync(
                credentials,
                "v1/ciProducts?filter[productType]=APP&fields[ciProducts]=name,app&include=app&fields[apps]=name&limit=200",
                cancellationToken);
            return AscParser.ParseProducts(json.RootElement);
        }
        catch (AscException exception) when (exception.Failure is AscFailure.Forbidden or AscFailure.NotFound)
        {
            return new Dictionary<string, string>();
        }
    }

    private async Task<IReadOnlyList<AscBuildRun>> ListRunsAsync(AscCredentials credentials, string productId, CancellationToken cancellationToken)
    {
        try
        {
            using var json = await FindAsync(
                credentials,
                $"v1/ciProducts/{Uri.EscapeDataString(productId)}/buildRuns?sort=-number&limit={RunsRead}"
                + "&fields[ciBuildRuns]=number,createdDate,executionProgress,completionStatus,sourceCommit,sourceBranchOrTag"
                + "&include=sourceBranchOrTag&fields[scmGitReferences]=name",
                cancellationToken);
            return json is null ? [] : AscParser.ParseRuns(json.RootElement);
        }
        catch (AscException exception) when (exception.Failure == AscFailure.Forbidden)
        {
            return [];
        }
    }

    private async Task<JsonDocument?> FindAsync(AscCredentials credentials, string path, CancellationToken cancellationToken)
    {
        try
        {
            return await GetAsync(credentials, path, cancellationToken);
        }
        catch (AscException exception) when (exception.Failure == AscFailure.NotFound)
        {
            return null;
        }
    }

    private async Task<JsonDocument> GetAsync(AscCredentials credentials, string path, CancellationToken cancellationToken)
    {
        string token;
        try
        {
            token = _tokens.Get(credentials);
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            throw new AscException(AscFailure.KeyUnusable, "The key of this account could not be used. Renew the account with the .p8 file on the page Accounts.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(ApiAddress, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        HttpStatusCode status;
        RetryConditionHeaderValue? retryAfter;
        string body;
        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            status = response.StatusCode;
            retryAfter = response.Headers.RetryAfter;
            body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            throw new AscException(AscFailure.Unreachable, "App Store Connect could not be reached.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AscException(AscFailure.Unreachable, "App Store Connect could not be reached: it did not answer within 30 seconds.");
        }

        if ((int)status is >= 200 and < 300)
        {
            try
            {
                return JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                throw new AscException(AscFailure.Unreachable, "App Store Connect sent an answer that could not be read.");
            }
        }

        throw status switch
        {
            HttpStatusCode.Unauthorized => new AscException(
                AscFailure.Unauthorized,
                "App Store Connect refused the key. Check the issuer ID and the key ID, and that the key was not revoked."),
            HttpStatusCode.Forbidden => new AscException(
                AscFailure.Forbidden,
                "App Store Connect refused the key: its role does not allow reading the apps. Give it a role such as Developer or App Manager."),
            HttpStatusCode.NotFound => new AscException(AscFailure.NotFound, "App Store Connect answered 404."),
            HttpStatusCode.TooManyRequests => new AscException(
                AscFailure.RateLimited,
                "App Store Connect asked to slow down.",
                RetryTime(retryAfter)),
            _ => new AscException(AscFailure.Unreachable, Describe((int)status, body)),
        };
    }

    private DateTimeOffset? RetryTime(RetryConditionHeaderValue? retryAfter) =>
        retryAfter?.Delta is { } delay ? timeProvider.GetUtcNow() + delay : retryAfter?.Date;

    private static string Describe(int status, string body) =>
        AscParser.ErrorTitle(body) is { } title
            ? string.Create(CultureInfo.InvariantCulture, $"App Store Connect answered {status}: {title}")
            : string.Create(CultureInfo.InvariantCulture, $"App Store Connect answered {status}.");
}

internal static class AscParser
{
    public static IReadOnlyList<AscApp> ParseApps(JsonElement root) =>
    [
        .. Data(root).Select(item => new AscApp(Id(item), Attribute(item, "name") ?? Id(item), Attribute(item, "bundleId") ?? string.Empty)),
    ];

    public static IReadOnlyList<AscVersion> ParseVersions(JsonElement root) =>
    [
        .. Data(root).Select(item => new AscVersion(
            Id(item),
            Attribute(item, "platform") ?? string.Empty,
            Attribute(item, "versionString") ?? "?",
            Attribute(item, "appVersionState"),
            Attribute(item, "appStoreState"),
            Time(item, "createdDate"))),
    ];

    public static IReadOnlyList<AscBuild> ParseBuilds(JsonElement root)
    {
        var releases = Included(root, "preReleaseVersions");
        return
        [
            .. Data(root).Select(item =>
            {
                var release = Related(item, "preReleaseVersion") is { } id && releases.TryGetValue(id, out var found) ? found : default;
                return new AscBuild(
                    Id(item),
                    Attribute(item, "version") ?? "?",
                    Attribute(release, "version"),
                    Attribute(release, "platform"),
                    Time(item, "uploadedDate"),
                    Time(item, "expirationDate"),
                    Attributes(item).TryGetProperty("expired", out var expired) && expired.ValueKind == JsonValueKind.True,
                    Attribute(item, "processingState") ?? "UNKNOWN");
            }),
        ];
    }

    public static IReadOnlyDictionary<string, string> ParseProducts(JsonElement root)
    {
        var products = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in Data(root))
        {
            if (Related(item, "app") is { } appId)
            {
                products.TryAdd(appId, Id(item));
            }
        }

        return products;
    }

    public static IReadOnlyList<AscBuildRun> ParseRuns(JsonElement root)
    {
        var references = Included(root, "scmGitReferences");
        return
        [
            .. Data(root)
                .Select(item =>
                {
                    var commit = Attributes(item).TryGetProperty("sourceCommit", out var found) && found.ValueKind == JsonValueKind.Object ? found : default;
                    var reference = Related(item, "sourceBranchOrTag") is { } id && references.TryGetValue(id, out var gitReference)
                        ? Attribute(gitReference, "name")
                        : null;
                    return new AscBuildRun(
                        Id(item),
                        Attributes(item).TryGetProperty("number", out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var value) ? value : 0,
                        Time(item, "createdDate"),
                        Attribute(item, "executionProgress") ?? "UNKNOWN",
                        Attribute(item, "completionStatus"),
                        reference,
                        Text(commit, "commitSha"),
                        Text(commit, "message"));
                })
                .OrderByDescending(run => run.Number),
        ];
    }

    public static string? ErrorTitle(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("errors", out var errors)
                && errors.ValueKind == JsonValueKind.Array
                && errors.GetArrayLength() > 0
                    ? Text(errors[0], "title")
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<JsonElement> Data(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
            ? data.EnumerateArray()
            : [];

    private static Dictionary<string, JsonElement> Included(JsonElement root, string type)
    {
        var found = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("included", out var included) && included.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in included.EnumerateArray().Where(item => Text(item, "type") == type))
            {
                found.TryAdd(Id(item), item);
            }
        }

        return found;
    }

    private static string? Related(JsonElement item, string relationship) =>
        item.ValueKind == JsonValueKind.Object
        && item.TryGetProperty("relationships", out var relationships)
        && relationships.ValueKind == JsonValueKind.Object
        && relationships.TryGetProperty(relationship, out var related)
        && related.ValueKind == JsonValueKind.Object
        && related.TryGetProperty("data", out var data)
            ? Text(data, "id")
            : null;

    private static string Id(JsonElement item) => Text(item, "id") ?? string.Empty;

    private static JsonElement Attributes(JsonElement item) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty("attributes", out var attributes) && attributes.ValueKind == JsonValueKind.Object
            ? attributes
            : default;

    private static string? Attribute(JsonElement item, string name) => Text(Attributes(item), name);

    private static DateTimeOffset? Time(JsonElement item, string name) =>
        DateTimeOffset.TryParse(Attribute(item, name), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time) ? time : null;

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
