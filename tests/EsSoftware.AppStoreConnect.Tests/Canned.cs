using System.Text.Json;

namespace EsSoftware.AppStoreConnect.Tests;

internal static class Canned
{
    public const string AppsDocument = """
        {
          "data": [
            {
              "type": "apps",
              "id": "6443000001",
              "attributes": { "name": "Packbay", "bundleId": "app.packbay.ios" },
              "links": { "self": "https://api.appstoreconnect.apple.com/v1/apps/6443000001" }
            },
            {
              "type": "apps",
              "id": "6443000002",
              "attributes": { "name": "Shiftplan", "bundleId": "eu.es-software.shiftplan" },
              "links": { "self": "https://api.appstoreconnect.apple.com/v1/apps/6443000002" }
            }
          ],
          "links": { "self": "https://api.appstoreconnect.apple.com/v1/apps?fields%5Bapps%5D=name%2CbundleId&sort=name&limit=200" },
          "meta": { "paging": { "total": 2, "limit": 200 } }
        }
        """;

    public const string VersionsDocument = """
        {
          "data": [
            {
              "type": "appStoreVersions",
              "id": "v-ios-21",
              "attributes": {
                "platform": "IOS",
                "versionString": "2.1",
                "appStoreState": "PENDING_DEVELOPER_RELEASE",
                "appVersionState": "PENDING_DEVELOPER_RELEASE",
                "createdDate": "2026-12-01T09:12:44-08:00"
              },
              "links": { "self": "https://api.appstoreconnect.apple.com/v1/appStoreVersions/v-ios-21" }
            },
            {
              "type": "appStoreVersions",
              "id": "v-mac-20",
              "attributes": {
                "platform": "MAC_OS",
                "versionString": "2.0",
                "appStoreState": "WAITING_FOR_REVIEW",
                "createdDate": "2026-11-20T10:00:00-08:00"
              },
              "links": { "self": "https://api.appstoreconnect.apple.com/v1/appStoreVersions/v-mac-20" }
            },
            {
              "type": "appStoreVersions",
              "id": "v-ios-20",
              "attributes": {
                "platform": "IOS",
                "versionString": "2.0",
                "appStoreState": "READY_FOR_SALE",
                "appVersionState": "READY_FOR_DISTRIBUTION",
                "createdDate": "2026-10-02T08:00:00-07:00"
              },
              "links": { "self": "https://api.appstoreconnect.apple.com/v1/appStoreVersions/v-ios-20" }
            }
          ],
          "links": { "self": "https://api.appstoreconnect.apple.com/v1/apps/6443000001/appStoreVersions" },
          "meta": { "paging": { "total": 3, "limit": 10 } }
        }
        """;

    public const string BuildsDocument = """
        {
          "data": [
            {
              "type": "builds",
              "id": "b-46",
              "attributes": {
                "version": "46",
                "uploadedDate": "2026-12-06T14:03:11-08:00",
                "expirationDate": "2027-03-06T14:03:11-08:00",
                "expired": false,
                "processingState": "PROCESSING"
              },
              "relationships": {
                "preReleaseVersion": {
                  "data": { "type": "preReleaseVersions", "id": "pre-21" },
                  "links": { "self": "https://api.appstoreconnect.apple.com/v1/builds/b-46/relationships/preReleaseVersion" }
                }
              },
              "links": { "self": "https://api.appstoreconnect.apple.com/v1/builds/b-46" }
            },
            {
              "type": "builds",
              "id": "b-45",
              "attributes": {
                "version": "45",
                "uploadedDate": "2026-12-01T09:00:00-08:00",
                "expirationDate": "2027-03-01T09:00:00-08:00",
                "expired": false,
                "processingState": "VALID"
              },
              "relationships": {
                "preReleaseVersion": { "data": { "type": "preReleaseVersions", "id": "pre-21" } }
              },
              "links": { "self": "https://api.appstoreconnect.apple.com/v1/builds/b-45" }
            }
          ],
          "included": [
            {
              "type": "preReleaseVersions",
              "id": "pre-21",
              "attributes": { "version": "2.1", "platform": "IOS" },
              "links": { "self": "https://api.appstoreconnect.apple.com/v1/preReleaseVersions/pre-21" }
            }
          ],
          "links": { "self": "https://api.appstoreconnect.apple.com/v1/builds?filter%5Bapp%5D=6443000001&sort=-uploadedDate&limit=5" },
          "meta": { "paging": { "total": 46, "limit": 5 } }
        }
        """;

    public const string ProductsDocument = """
        {
          "data": [
            {
              "type": "ciProducts",
              "id": "ci-product-1",
              "attributes": { "name": "Packbay" },
              "relationships": {
                "app": {
                  "data": { "type": "apps", "id": "6443000001" },
                  "links": { "self": "https://api.appstoreconnect.apple.com/v1/ciProducts/ci-product-1/relationships/app" }
                }
              },
              "links": { "self": "https://api.appstoreconnect.apple.com/v1/ciProducts/ci-product-1" }
            }
          ],
          "included": [
            { "type": "apps", "id": "6443000001", "attributes": { "name": "Packbay" } }
          ],
          "links": { "self": "https://api.appstoreconnect.apple.com/v1/ciProducts" },
          "meta": { "paging": { "total": 1, "limit": 200 } }
        }
        """;

    public const string RunsDocument = """
        {
          "data": [
            {
              "type": "ciBuildRuns",
              "id": "run-127",
              "attributes": {
                "number": 127,
                "createdDate": "2026-12-07T08:10:00.000Z",
                "executionProgress": "COMPLETE",
                "completionStatus": "FAILED",
                "sourceCommit": {
                  "commitSha": "4f1c2a9be0d14a7f8a5e3c2b1d0e9f8a7b6c5d4e",
                  "message": "Fix the packing list sync\n\nLonger description",
                  "author": { "displayName": "Eric" },
                  "webUrl": "https://github.com/es/packbay/commit/4f1c2a9"
                }
              },
              "relationships": {
                "sourceBranchOrTag": { "data": { "type": "scmGitReferences", "id": "ref-main" } }
              },
              "links": { "self": "https://api.appstoreconnect.apple.com/v1/ciBuildRuns/run-127" }
            },
            {
              "type": "ciBuildRuns",
              "id": "run-128",
              "attributes": {
                "number": 128,
                "createdDate": "2026-12-07T09:40:00.000Z",
                "executionProgress": "RUNNING"
              },
              "relationships": {
                "sourceBranchOrTag": { "data": { "type": "scmGitReferences", "id": "ref-main" } }
              },
              "links": { "self": "https://api.appstoreconnect.apple.com/v1/ciBuildRuns/run-128" }
            }
          ],
          "included": [
            {
              "type": "scmGitReferences",
              "id": "ref-main",
              "attributes": { "name": "main", "canonicalName": "refs/heads/main", "kind": "BRANCH" }
            }
          ],
          "links": { "self": "https://api.appstoreconnect.apple.com/v1/ciProducts/ci-product-1/buildRuns" },
          "meta": { "paging": { "total": 128, "limit": 5 } }
        }
        """;

    public const string Unauthorized = """
        {"errors":[{"id":"e1","status":"401","code":"NOT_AUTHORIZED","title":"Authentication credentials are missing or invalid.","detail":"Provide a properly configured and signed bearer token, and make sure that it has not expired."}]}
        """;

    public const string RateLimited = """
        {"errors":[{"id":"e2","status":"429","code":"RATE_LIMIT_EXCEEDED","title":"The request rate limit has been reached.","detail":"We've received too many requests for this API. Please wait and try again or slow down your request rate."}]}
        """;

    public static object App(string id, string name, string bundleId) =>
        Resource("apps", id, new() { ["name"] = name, ["bundleId"] = bundleId });

    public static object Version(string id, string platform, string version, string? appVersionState, string? appStoreState, string created) =>
        Resource("appStoreVersions", id, new()
        {
            ["platform"] = platform,
            ["versionString"] = version,
            ["appStoreState"] = appStoreState,
            ["appVersionState"] = appVersionState,
            ["createdDate"] = created,
        });

    public static object Build(string id, string number, string releaseId, string state, string uploaded, string expires, bool expired = false) =>
        Resource(
            "builds",
            id,
            new()
            {
                ["version"] = number,
                ["uploadedDate"] = uploaded,
                ["expirationDate"] = expires,
                ["expired"] = expired,
                ["processingState"] = state,
            },
            new() { ["preReleaseVersion"] = Link("preReleaseVersions", releaseId) });

    public static object Release(string id, string version, string platform) =>
        Resource("preReleaseVersions", id, new() { ["version"] = version, ["platform"] = platform });

    public static object Product(string id, string appId) =>
        Resource("ciProducts", id, new() { ["name"] = "Product" }, new() { ["app"] = Link("apps", appId) });

    public static object Run(string id, int number, string progress, string? completion, string created, string? referenceId = null, string? sha = null, string? message = null) =>
        Resource(
            "ciBuildRuns",
            id,
            new()
            {
                ["number"] = number,
                ["createdDate"] = created,
                ["executionProgress"] = progress,
                ["completionStatus"] = completion,
                ["sourceCommit"] = sha is null ? null : new { commitSha = sha, message, author = new { displayName = "Eric" } },
            },
            referenceId is null ? null : new() { ["sourceBranchOrTag"] = Link("scmGitReferences", referenceId) });

    public static object Reference(string id, string name) =>
        Resource("scmGitReferences", id, new() { ["name"] = name, ["canonicalName"] = $"refs/heads/{name}", ["kind"] = "BRANCH" });

    public static string Document(IEnumerable<object> data, IEnumerable<object>? included = null)
    {
        var items = data.ToList();
        var document = new Dictionary<string, object?>
        {
            ["data"] = items,
            ["links"] = new { self = "https://api.appstoreconnect.apple.com/v1/" },
            ["meta"] = new { paging = new { total = items.Count, limit = 200 } },
        };
        if (included is not null)
        {
            document["included"] = included.ToList();
        }

        return JsonSerializer.Serialize(document);
    }

    private static object Link(string type, string id) => new { data = new { type, id } };

    private static Dictionary<string, object?> Resource(string type, string id, Dictionary<string, object?> attributes, Dictionary<string, object?>? relationships = null)
    {
        var resource = new Dictionary<string, object?>
        {
            ["type"] = type,
            ["id"] = id,
            ["attributes"] = attributes.Where(attribute => attribute.Value is not null).ToDictionary(),
            ["links"] = new { self = $"https://api.appstoreconnect.apple.com/v1/{type}/{id}" },
        };
        if (relationships is not null)
        {
            resource["relationships"] = relationships;
        }

        return resource;
    }
}
