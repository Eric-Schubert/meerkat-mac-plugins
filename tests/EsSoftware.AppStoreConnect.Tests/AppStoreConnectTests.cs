using System.Net;
using System.Text.Json;
using Meerkat.Abstractions;

namespace EsSoftware.AppStoreConnect.Tests;

public sealed class AppStoreConnectTests
{
    private const string Packbay = "6443000001";
    private const string Shiftplan = "6443000002";
    private const string AppsUrl = "/v1/apps?";
    private const string ProductsUrl = "/v1/ciProducts?";

    [Fact]
    public void Prefers_the_app_version_state_and_falls_back_to_the_store_state()
    {
        using var json = JsonDocument.Parse(Canned.VersionsDocument);

        var versions = AscParser.ParseVersions(json.RootElement);
        var newest = AscReview.NewestPerPlatform(versions).ToList();

        Assert.Equal(3, versions.Count);
        Assert.Equal("READY_FOR_DISTRIBUTION", versions[2].State);
        Assert.Equal("WAITING_FOR_REVIEW", versions[1].State);
        Assert.Equal(["v-ios-21", "v-mac-20"], newest.Select(version => version.Id));
    }

    [Fact]
    public void Reads_apps_builds_products_and_runs()
    {
        using var apps = JsonDocument.Parse(Canned.AppsDocument);
        using var builds = JsonDocument.Parse(Canned.BuildsDocument);
        using var products = JsonDocument.Parse(Canned.ProductsDocument);
        using var runs = JsonDocument.Parse(Canned.RunsDocument);

        Assert.Equal(new AscApp(Shiftplan, "Shiftplan", "eu.es-software.shiftplan"), AscParser.ParseApps(apps.RootElement)[1]);
        var build = AscParser.ParseBuilds(builds.RootElement)[1];
        Assert.Equal("45", build.Number);
        Assert.Equal("2.1", build.Version);
        Assert.Equal("IOS", build.Platform);
        Assert.Equal("VALID", build.ProcessingState);
        Assert.False(build.Expired);
        Assert.Equal(new DateTimeOffset(2027, 3, 1, 17, 0, 0, TimeSpan.Zero), build.ExpirationDate);
        Assert.Equal("ci-product-1", AscParser.ParseProducts(products.RootElement)[Packbay]);
        var parsed = AscParser.ParseRuns(runs.RootElement);
        Assert.Equal([128, 127], parsed.Select(run => run.Number));
        Assert.True(parsed[1].Failed);
        Assert.Equal("main", parsed[1].Reference);
        Assert.Equal("4f1c2a9be0d14a7f8a5e3c2b1d0e9f8a7b6c5d4e", parsed[1].CommitSha);
        Assert.Equal("Fix the packing list sync\n\nLonger description", parsed[1].CommitMessage);
        Assert.Null(parsed[0].CompletionStatus);
    }

    [Fact]
    public async Task Asks_for_few_fields_with_a_signed_token()
    {
        using var harness = Packbay_with(runs: []);

        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        var urls = harness.Server.Requests.Select(request => request.Url).ToList();
        Assert.Contains("/v1/apps?fields[apps]=name,bundleId&sort=name&limit=200", urls);
        Assert.Contains("/v1/ciProducts?filter[productType]=APP&fields[ciProducts]=name,app&include=app&fields[apps]=name&limit=200", urls);
        Assert.Contains($"/v1/apps/{Packbay}/appStoreVersions?fields[appStoreVersions]=platform,versionString,appStoreState,appVersionState,createdDate&limit=10", urls);
        Assert.Contains(
            $"/v1/builds?filter[app]={Packbay}&sort=-uploadedDate&limit=5&fields[builds]=version,uploadedDate,expirationDate,expired,processingState,preReleaseVersion&include=preReleaseVersion&fields[preReleaseVersions]=version,platform",
            urls);
        Assert.Contains(
            "/v1/ciProducts/ci-product-1/buildRuns?sort=-number&limit=5&fields[ciBuildRuns]=number,createdDate,executionProgress,completionStatus,sourceCommit,sourceBranchOrTag&include=sourceBranchOrTag&fields[scmGitReferences]=name",
            urls);
        Assert.Equal(5, urls.Count);
        var authorizations = harness.Server.Requests.Select(request => request.Authorization).Distinct().ToList();
        var authorization = Assert.Single(authorizations);
        Assert.StartsWith("Bearer ", authorization, StringComparison.Ordinal);
        Assert.Equal(3, authorization!["Bearer ".Length..].Split('.').Length);
    }

    [Fact]
    public async Task A_rejected_version_is_an_error_that_opens_the_app()
    {
        using var harness = Packbay_with(versions:
        [
            Canned.Version("v21", "IOS", "2.1", "REJECTED", "REJECTED", "2026-12-05T10:00:00-08:00"),
            Canned.Version("v20", "IOS", "2.0", "READY_FOR_DISTRIBUTION", "READY_FOR_SALE", "2026-10-01T10:00:00-07:00"),
        ]);

        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(new WidgetStatus("ASC", "1 rejected", WidgetSeverity.Error), harness.ViewModel.Status);
        var alert = Assert.Single(harness.ViewModel.Alerts);
        Assert.Equal("Packbay iOS 2.1 was rejected", alert.Title);
        Assert.Equal(new WidgetAlertAction("Open", AppStoreConnectViewModel.OpenActionId, Packbay), alert.Action);
        Assert.Contains(harness.ViewModel.Apps[0].Lines, line => line is { Label: "iOS", Text: "2.1 · rejected", IsError: true });

        var open = harness.ViewModel.Actions.Single(action => action.Id == AppStoreConnectViewModel.OpenActionId);
        var target = open.Targets!().Single().Targets.Single(app => app.Id == Packbay);
        var result = await open.Run(target, CancellationToken.None);

        Assert.Same(WidgetActionResult.Done, result);
        Assert.Equal(new Uri($"https://appstoreconnect.apple.com/apps/{Packbay}/distribution"), Assert.Single(harness.Commands.Opened));
    }

    [Theory]
    [InlineData("METADATA_REJECTED", null, "The metadata of Packbay iOS 2.1 was rejected")]
    [InlineData(null, "INVALID_BINARY", "Packbay iOS 2.1 has an invalid binary")]
    public async Task Other_rejections_are_errors_too(string? appVersionState, string? appStoreState, string title)
    {
        using var harness = Packbay_with(versions: [Canned.Version("v21", "IOS", "2.1", appVersionState, appStoreState, "2026-12-05T10:00:00-08:00")]);

        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(title, Assert.Single(harness.ViewModel.Alerts).Title);
        Assert.Equal(WidgetSeverity.Error, harness.ViewModel.Status!.Severity);
    }

    [Fact]
    public async Task A_version_ready_for_release_is_a_warning()
    {
        using var harness = Packbay_with(versions:
        [
            Canned.Version("v21", "MAC_OS", "2.1", "PENDING_DEVELOPER_RELEASE", "PENDING_DEVELOPER_RELEASE", "2026-12-05T10:00:00-08:00"),
        ]);

        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(new WidgetStatus("ASC", "ready to release", WidgetSeverity.Warning), harness.ViewModel.Status);
        var alert = Assert.Single(harness.ViewModel.Alerts);
        Assert.Equal((WidgetSeverity.Warning, "Packbay macOS 2.1 is ready to be released"), (alert.Severity, alert.Title));
    }

    [Fact]
    public async Task Without_problems_the_status_counts_reviews_or_apps()
    {
        using var harness = Packbay_with(versions:
        [
            Canned.Version("v21", "IOS", "2.1", "WAITING_FOR_REVIEW", "WAITING_FOR_REVIEW", "2026-12-05T10:00:00-08:00"),
            Canned.Version("v20", "IOS", "2.0", "READY_FOR_DISTRIBUTION", "READY_FOR_SALE", "2026-10-01T10:00:00-07:00"),
        ]);

        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(new WidgetStatus("ASC", "in review", WidgetSeverity.Ok), harness.ViewModel.Status);
        Assert.Empty(harness.ViewModel.Alerts);
        Assert.Contains(harness.ViewModel.Apps[0].Lines, line => line is { Label: "iOS", Text: "2.1 · waiting for review", Severity: null });

        harness.Server.On(
            $"/v1/apps/{Packbay}/appStoreVersions",
            Canned.Document([Canned.Version("v21", "IOS", "2.1", "READY_FOR_DISTRIBUTION", "READY_FOR_SALE", "2026-12-05T10:00:00-08:00")]));
        await harness.RefreshAsync();

        Assert.Equal(new WidgetStatus("ASC", "1 app", WidgetSeverity.Ok), harness.ViewModel.Status);
    }

    [Fact]
    public async Task Unknown_states_are_shown_as_they_are()
    {
        using var harness = Packbay_with(versions: [Canned.Version("v21", "IOS", "2.1", "IN_LEGAL_REVIEW", null, "2026-12-05T10:00:00-08:00")]);

        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        Assert.Contains(harness.ViewModel.Apps[0].Lines, line => line is { Label: "iOS", Text: "2.1 · in legal review", Severity: null });
        Assert.Equal(WidgetSeverity.Ok, harness.ViewModel.Status!.Severity);
    }

    [Fact]
    public async Task Only_the_newest_build_counts_as_failed()
    {
        using var harness = Packbay_with(builds:
        [
            Canned.Build("b46", "46", "r21", "VALID", "2026-12-06T10:00:00Z", "2027-03-06T10:00:00Z"),
            Canned.Build("b45", "45", "r21", "FAILED", "2026-12-05T10:00:00Z", "2027-03-05T10:00:00Z"),
        ]);

        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        Assert.Empty(harness.ViewModel.Alerts);
        Assert.Contains(harness.ViewModel.Apps[0].Lines, line => line is { Label: "TestFlight", Text: "2.1 (46) · expires in 89 days" });
        Assert.Contains(harness.ViewModel.Apps[0].Lines, line => line is { Label: "", Text: "2.1 (45) · processing failed", Severity: null });

        harness.Server.On(
            $"/v1/builds?filter[app]={Packbay}",
            Canned.Document(
                [Canned.Build("b47", "47", "r21", "INVALID", "2026-12-07T09:00:00Z", "2027-03-07T09:00:00Z")],
                [Canned.Release("r21", "2.1", "IOS")]));
        await harness.RefreshAsync();

        Assert.Equal(new WidgetStatus("ASC", "build failed", WidgetSeverity.Error), harness.ViewModel.Status);
        Assert.Equal("Packbay 2.1 (47) is invalid", Assert.Single(harness.ViewModel.Alerts).Title);
    }

    [Fact]
    public async Task A_build_that_expires_within_a_week_is_a_warning()
    {
        using var harness = Packbay_with(builds:
        [
            Canned.Build("b46", "46", "r21", "PROCESSING", "2026-12-07T09:00:00Z", "2027-03-07T09:00:00Z"),
            Canned.Build("b45", "45", "r21", "VALID", "2026-09-10T10:00:00Z", "2026-12-09T10:00:00Z"),
            Canned.Build("b44", "44", "r21", "VALID", "2026-09-01T10:00:00Z", "2026-11-30T10:00:00Z", expired: true),
        ]);

        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(new WidgetStatus("ASC", "build expires", WidgetSeverity.Warning), harness.ViewModel.Status);
        var alert = Assert.Single(harness.ViewModel.Alerts);
        Assert.Equal("Packbay 2.1 (45) expires soon", alert.Title);
        var lines = harness.ViewModel.Apps[0].Lines.Select(line => line.Text).ToList();
        Assert.Contains("2.1 (46) · processing", lines);
        Assert.Contains("2.1 (45) · expires in 2 days", lines);
        Assert.Contains("2.1 (44) · expired", lines);
    }

    [Fact]
    public async Task A_failed_xcode_cloud_run_is_an_error_while_the_next_one_runs()
    {
        using var harness = Packbay_with(runs:
        [
            Canned.Run("r128", 128, "RUNNING", null, "2026-12-07T09:40:00Z", "main"),
            Canned.Run("r127", 127, "COMPLETE", "ERRORED", "2026-12-07T07:00:00Z", "main", "4f1c2a9be0d14a7f", "Fix the sync\nmore"),
        ]);

        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(new WidgetStatus("ASC", "CI failed", WidgetSeverity.Error), harness.ViewModel.Status);
        var alert = Assert.Single(harness.ViewModel.Alerts);
        Assert.Equal("Xcode Cloud build 127 of Packbay ended with an error", alert.Title);
        Assert.Equal("main · 4f1c2a9 · Fix the sync", alert.Detail);
        var lines = harness.ViewModel.Apps[0].Lines;
        Assert.Contains(lines, line => line is { Label: "Xcode Cloud", Text: "#128 · running · main · 20 minutes ago", Severity: null });
        Assert.Contains(lines, line => line is { Label: "", Text: "#127 · error · main · 4f1c2a9 · 3 hours ago", IsError: true });
    }

    [Fact]
    public async Task An_app_without_xcode_cloud_shows_no_run()
    {
        using var harness = Packbay_with();

        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        Assert.DoesNotContain(harness.ViewModel.Apps[0].Lines, line => line.Label == "Xcode Cloud");
        Assert.DoesNotContain(harness.Server.Requests, request => request.Url.Contains("buildRuns", StringComparison.Ordinal));
        Assert.Equal(WidgetSeverity.Ok, harness.ViewModel.Status!.Severity);
    }

    [Fact]
    public async Task Problems_come_first_and_mixed_problems_are_counted()
    {
        using var harness = Packbay_with(
            versions: [Canned.Version("v21", "IOS", "2.1", "REJECTED", null, "2026-12-05T10:00:00-08:00")],
            runs: [Canned.Run("r127", 127, "COMPLETE", "FAILED", "2026-12-07T07:00:00Z")]);
        harness.Server
            .On(AppsUrl, Canned.Document([Canned.App(Packbay, "Packbay", "app.packbay.ios"), Canned.App(Shiftplan, "Atlas", "eu.atlas")]))
            .On($"/v1/apps/{Shiftplan}/appStoreVersions", Canned.Document([]))
            .On($"/v1/builds?filter[app]={Shiftplan}", Canned.Document([], []));

        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(new WidgetStatus("ASC", "2 problems", WidgetSeverity.Error), harness.ViewModel.Status);
        Assert.Equal(["Packbay", "Atlas"], harness.ViewModel.Apps.Select(app => app.Name));
        Assert.True(harness.ViewModel.Apps[0].IsError);
    }

    [Fact]
    public async Task The_alert_keeps_the_moment_it_was_first_seen()
    {
        using var harness = Packbay_with(versions: [Canned.Version("v21", "IOS", "2.1", "REJECTED", null, "2026-12-05T10:00:00-08:00")]);
        await harness.ViewModel.RefreshAsync(CancellationToken.None);
        var first = harness.ViewModel.Alerts[0].Since;

        await harness.RefreshAsync();

        Assert.Equal(first, harness.ViewModel.Alerts[0].Since);
        Assert.Equal(harness.Time.Now - AppStoreConnectViewModel.Interval, first);
    }

    [Fact]
    public async Task A_refused_key_is_explained_without_alerts()
    {
        using var harness = Packbay_with(versions: [Canned.Version("v21", "IOS", "2.1", "REJECTED", null, "2026-12-05T10:00:00-08:00")]);
        await harness.ViewModel.RefreshAsync(CancellationToken.None);
        harness.Server.On(AppsUrl, Canned.Unauthorized, HttpStatusCode.Unauthorized);

        await harness.RefreshAsync();

        Assert.Equal(new WidgetStatus("ASC", "key refused", WidgetSeverity.Warning), harness.ViewModel.Status);
        Assert.Empty(harness.ViewModel.Alerts);
        Assert.Contains("refused the key", harness.ViewModel.Problem, StringComparison.Ordinal);
        var token = harness.Server.Requests[^1].Authorization!["Bearer ".Length..];
        Assert.DoesNotContain(token, harness.ViewModel.Problem!, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", harness.ViewModel.Problem!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_forbidden_key_is_refused_too()
    {
        using var harness = Packbay_with();
        harness.Server.On(AppsUrl, """{"errors":[{"status":"403","code":"FORBIDDEN_ERROR","title":"This request is forbidden for security reasons"}]}""", HttpStatusCode.Forbidden);

        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(new WidgetStatus("ASC", "key refused", WidgetSeverity.Warning), harness.ViewModel.Status);
        Assert.Contains("role", harness.ViewModel.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_app_store_connect_cannot_be_reached_the_last_answer_stays()
    {
        using var harness = Packbay_with(versions: [Canned.Version("v21", "IOS", "2.1", "REJECTED", null, "2026-12-05T10:00:00-08:00")]);
        await harness.ViewModel.RefreshAsync(CancellationToken.None);
        var status = harness.ViewModel.Status;
        var alerts = harness.ViewModel.Alerts;
        harness.Server.Failure = new HttpRequestException("No such host is known. (api.appstoreconnect.apple.com:443)");

        await harness.RefreshAsync();

        Assert.Equal(status, harness.ViewModel.Status);
        Assert.Same(alerts, harness.ViewModel.Alerts);
        Assert.Single(harness.ViewModel.Apps);
        Assert.StartsWith("App Store Connect could not be reached.", harness.ViewModel.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_any_answer_yet_an_unreachable_server_is_a_warning()
    {
        using var harness = Packbay_with();
        harness.Server.Failure = new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 30 seconds elapsing.");

        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(new WidgetStatus("ASC", "unreachable", WidgetSeverity.Warning), harness.ViewModel.Status);
        Assert.Contains("30 seconds", harness.ViewModel.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rate_limit_keeps_the_last_answer_and_pauses_the_checks()
    {
        using var harness = Packbay_with(versions: [Canned.Version("v21", "IOS", "2.1", "WAITING_FOR_REVIEW", null, "2026-12-05T10:00:00-08:00")]);
        await harness.ViewModel.RefreshAsync(CancellationToken.None);
        var status = harness.ViewModel.Status;
        harness.Server.On(AppsUrl, Canned.RateLimited, HttpStatusCode.TooManyRequests);

        await harness.RefreshAsync();
        var asked = harness.Server.Requests.Count;
        await harness.RefreshAsync();

        Assert.Equal(asked, harness.Server.Requests.Count);
        Assert.Equal(status, harness.ViewModel.Status);
        Assert.Contains("slow down", harness.ViewModel.Problem, StringComparison.Ordinal);

        await harness.RefreshAsync(TimeSpan.FromMinutes(21));

        Assert.True(harness.Server.Requests.Count > asked);
    }

    [Fact]
    public async Task Opening_the_panel_often_does_not_ask_every_time()
    {
        using var harness = Packbay_with();
        await harness.ViewModel.RefreshAsync(CancellationToken.None);
        var asked = harness.Server.Requests.Count;

        await harness.RefreshAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(asked, harness.Server.Requests.Count);

        Assert.True(await harness.ViewModel.CheckNowAsync(CancellationToken.None));
        Assert.Equal(2 * asked, harness.Server.Requests.Count);
    }

    [Fact]
    public async Task Nothing_is_asked_or_shown_until_set_up()
    {
        using var harness = new Harness(setUp: false);

        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        Assert.False(harness.ViewModel.IsSetUp);
        Assert.Null(harness.ViewModel.Status);
        Assert.Empty(harness.ViewModel.Alerts);
        Assert.Empty(harness.ViewModel.Actions);
        Assert.Empty(harness.Server.Requests);

        harness.ViewModel.OpenSettingsCommand.Execute(null);
        Assert.Equal(1, harness.Commands.SettingsOpened);
    }

    [Fact]
    public async Task The_check_action_reports_how_it_ended()
    {
        using var harness = Packbay_with(versions: [Canned.Version("v21", "IOS", "2.1", "REJECTED", null, "2026-12-05T10:00:00-08:00")]);
        await harness.ViewModel.RefreshAsync(CancellationToken.None);
        var check = harness.ViewModel.Actions.Single(action => action.Id == AppStoreConnectViewModel.CheckActionId);

        var result = await check.Run(null, CancellationToken.None);
        Assert.Equal(WidgetActionResult.Success("App Store Connect checked: 1 rejected"), result);

        harness.Server.On(AppsUrl, Canned.Unauthorized, HttpStatusCode.Unauthorized);
        result = await check.Run(null, CancellationToken.None);
        Assert.False(result.Succeeded);
        Assert.Contains("refused the key", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Removing_the_key_takes_the_widget_back_to_not_set_up()
    {
        using var harness = Packbay_with(versions: [Canned.Version("v21", "IOS", "2.1", "REJECTED", null, "2026-12-05T10:00:00-08:00")]);
        await harness.ViewModel.RefreshAsync(CancellationToken.None);
        var changes = 0;
        harness.ViewModel.StatusChanged += (_, _) => changes++;

        harness.CreateSettingsPage().RemoveKeyCommand.Execute(null);

        Assert.Equal(1, changes);
        Assert.False(harness.ViewModel.IsSetUp);
        Assert.Null(harness.ViewModel.Status);
        Assert.Empty(harness.ViewModel.Alerts);
        Assert.Empty(harness.ViewModel.Apps);
        Assert.Empty(harness.Secrets.Secrets);
    }

    private static Harness Packbay_with(object[]? versions = null, object[]? builds = null, object[]? runs = null)
    {
        var harness = new Harness();
        harness.Server
            .On(AppsUrl, Canned.Document([Canned.App(Packbay, "Packbay", "app.packbay.ios")]))
            .On($"/v1/apps/{Packbay}/appStoreVersions", Canned.Document(versions ?? []))
            .On($"/v1/builds?filter[app]={Packbay}", Canned.Document(builds ?? [], [Canned.Release("r21", "2.1", "IOS")]));
        if (runs is not null)
        {
            harness.Server
                .On(ProductsUrl, Canned.Document([Canned.Product("ci-product-1", Packbay)], [Canned.App(Packbay, "Packbay", "app.packbay.ios")]))
                .On("/v1/ciProducts/ci-product-1/buildRuns", Canned.Document(runs ?? [], [Canned.Reference("main", "main")]));
        }

        return harness;
    }
}
