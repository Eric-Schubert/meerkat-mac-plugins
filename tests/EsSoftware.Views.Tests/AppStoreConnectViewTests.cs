using EsSoftware.AppStoreConnect;
using EsSoftware.AppStoreConnect.Tests;

namespace EsSoftware.Views.Tests;

public sealed class AppStoreConnectViewTests
{
    [Fact]
    public Task App_Store_Connect_page_shows_each_app_with_its_problems_first() => Headless.Run(async () =>
    {
        using var harness = new Harness();
        harness.Server
            .On("/v1/apps?", Canned.Document([Canned.App("1", "Shop", "com.example.shop"), Canned.App("2", "Atlas", "eu.example.atlas")]))
            .On("/v1/apps/1/appStoreVersions", Canned.Document([Canned.Version("v1", "IOS", "2.1", "REJECTED", "REJECTED", "2026-12-05T10:00:00-08:00")]))
            .On("/v1/apps/2/appStoreVersions", Canned.Document([Canned.Version("v2", "IOS", "1.4", "WAITING_FOR_REVIEW", "WAITING_FOR_REVIEW", "2026-12-06T10:00:00-08:00")]))
            .On("/v1/builds?filter[app]=1", Canned.Document([Canned.Build("b1", "46", "r21", "VALID", "2026-12-01T10:00:00-08:00", "2026-12-11T10:00:00-08:00")], [Canned.Release("r21", "2.1", "IOS")]))
            .On("/v1/builds?filter[app]=2", Canned.Document([Canned.Build("b2", "12", "r14", "VALID", "2026-12-06T09:00:00-08:00", "2027-03-06T09:00:00-08:00")], [Canned.Release("r14", "1.4", "IOS")]))
            .On("/v1/ciProducts?", Canned.Document([Canned.Product("p1", "1")], [Canned.App("1", "Shop", "com.example.shop")]))
            .On("/v1/ciProducts/p1/buildRuns", Canned.Document([Canned.Run("run1", 127, "COMPLETE", "FAILED", "2026-12-06T10:00:00Z", "main", "3f2a9c1")], [Canned.Reference("main", "main")]));
        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        var window = Headless.Show(new AppStoreConnectView { DataContext = harness.ViewModel }, height: 640);
        Headless.Capture(window, "app-store-connect");
        Assert.Contains("Shop", window.Texts());
        window.Close();

        var section = new AscWidgetSettings(harness.Settings, harness.Client, harness.Commands).CreateSection();
        await ((AppStoreConnectSettingsViewModel)section.DataContext!).Testing;
        var settingsWindow = Headless.Show(section, height: 120);
        Headless.Capture(settingsWindow, "app-store-connect-settings");
        Assert.Contains("Connected. The key sees 2 apps.", settingsWindow.Texts());
        Assert.DoesNotContain("How to get a key", settingsWindow.Texts());
        settingsWindow.Close();
    });

    [Fact]
    public Task App_Store_Connect_page_before_it_is_set_up() => Headless.Run(async () =>
    {
        using var harness = new Harness(setUp: false);
        await harness.ViewModel.RefreshAsync(CancellationToken.None);

        var window = Headless.Show(new AppStoreConnectView { DataContext = harness.ViewModel }, height: 300);
        Headless.Capture(window, "app-store-connect-empty");
        window.Close();

        var settingsWindow = Headless.Show(new AscWidgetSettings(harness.Settings, harness.Client, harness.Commands).CreateSection(), height: 520);
        Headless.Capture(settingsWindow, "app-store-connect-settings-empty");
        var texts = settingsWindow.Texts();
        Assert.Contains("Not set up", texts);
        Assert.Contains("How to get a key", texts);
        settingsWindow.Close();
    });
}
