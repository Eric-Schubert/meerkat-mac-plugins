using System.Net;
using Meerkat.Abstractions.Accounts;

namespace EsSoftware.AppStoreConnect.Tests;

public sealed class AscSettingsTests
{
    [Fact]
    public void Choosing_an_account_stores_which_one_and_never_its_key()
    {
        using var harness = new Harness(setUp: false);
        var account = harness.AddAccount("ABCDE12345");
        var page = harness.CreateSettingsPage();

        page.AccountId = account.Id;

        var stored = Assert.Single(harness.SettingsStore.Stored);
        Assert.Equal("es-app-store-connect", stored.Key);
        Assert.Contains(account.Id, stored.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", stored.Value, StringComparison.Ordinal);
        Assert.Empty(harness.Secrets.Secrets);
        Assert.True(harness.ViewModel.IsSetUp);
        Assert.Equal(new AscCredentials(Harness.IssuerId, "ABCDE12345", harness.Key.ExportPkcs8PrivateKeyPem()), harness.Settings.Credentials);
    }

    [Fact]
    public void Meerkat_is_told_which_account_is_in_use()
    {
        using var harness = new Harness();

        Assert.Equal([harness.AccountId], harness.Accounts.Used);
        Assert.Equal("App Store Connect", harness.Accounts.UsedBy);

        harness.CreateSettingsPage().AccountId = null;

        Assert.Equal([null], harness.Accounts.Used);
        Assert.False(harness.ViewModel.IsSetUp);
    }

    [Fact]
    public void A_key_stored_by_an_earlier_version_becomes_an_account()
    {
        using var harness = new Harness(setUp: false);
        var pem = harness.Key.ExportPkcs8PrivateKeyPem();
        harness.SettingsStore.Save("es-app-store-connect", new AppStoreConnectSettings { IssuerId = Harness.IssuerId, KeyId = Harness.KeyId });
        harness.Secrets.Write("es-app-store-connect/private-key", pem);
        harness.SettingsStore.Reload();

        harness.Settings.Start();

        var account = Assert.Single(harness.Accounts.All());
        Assert.Equal("App Store Connect", account.Name);
        Assert.Equal(AccountKind.KeyFile, account.Kind);
        Assert.Equal(["Issuer ID", "Key ID"], account.IdLabels);
        Assert.Equal(account.Id, harness.Settings.AccountId);
        Assert.Equal(new AscCredentials(Harness.IssuerId, Harness.KeyId, pem), harness.Settings.Credentials);
        Assert.Empty(harness.Secrets.Secrets);
        Assert.DoesNotContain(Harness.KeyId, harness.SettingsStore.Stored["es-app-store-connect"], StringComparison.Ordinal);

        harness.Settings.Start();

        Assert.Single(harness.Accounts.All());
    }

    [Fact]
    public void A_key_that_cannot_be_handed_over_stays_where_it_is()
    {
        using var harness = new Harness(setUp: false);
        harness.SettingsStore.Save("es-app-store-connect", new AppStoreConnectSettings { IssuerId = Harness.IssuerId, KeyId = Harness.KeyId });
        harness.Secrets.Write("es-app-store-connect/private-key", harness.Key.ExportPkcs8PrivateKeyPem());
        harness.Accounts.AddError = "The keyring is locked.";
        harness.SettingsStore.Reload();

        harness.Settings.Start();

        Assert.Empty(harness.Accounts.All());
        Assert.Null(harness.Settings.AccountId);
        Assert.Single(harness.Secrets.Secrets);
        Assert.Contains(Harness.KeyId, harness.SettingsStore.Stored["es-app-store-connect"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Testing_the_connection_says_what_happened()
    {
        using var harness = new Harness();
        harness.Server.On("/v1/apps?", Canned.AppsDocument);
        var page = harness.CreateSettingsPage();

        await page.TestConnectionCommand.ExecuteAsync(null);

        Assert.False(page.TestFailed);
        Assert.Equal("Connected. The key sees 2 apps.", page.TestResult);
        Assert.Single(harness.Server.Requests);

        harness.Server.On("/v1/apps?", Canned.Unauthorized, HttpStatusCode.Unauthorized);
        await page.TestConnectionCommand.ExecuteAsync(null);

        Assert.True(page.TestFailed);
        Assert.StartsWith("App Store Connect refused the key.", page.TestResult, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_an_account_there_is_nothing_to_test()
    {
        using var harness = new Harness(setUp: false);
        var page = harness.CreateSettingsPage();

        Assert.Equal("No account chosen", page.ConnectionText);
        Assert.False(page.TestConnectionCommand.CanExecute(null));
        Assert.Empty(harness.Server.Requests);
    }

    [Fact]
    public async Task An_account_whose_key_the_keyring_lost_says_where_to_enter_it_again()
    {
        using var harness = new Harness();
        harness.Accounts.LoseSecret(harness.AccountId!);
        var page = harness.CreateSettingsPage();

        await page.TestConnectionCommand.ExecuteAsync(null);

        Assert.True(page.TestFailed);
        Assert.Equal("The keyring holds no key for this account. Enter it again on the page Accounts.", page.TestResult);
        Assert.False(harness.ViewModel.IsSetUp);
        Assert.Empty(harness.Server.Requests);
    }

    [Fact]
    public void Settings_changed_in_the_file_are_followed()
    {
        using var harness = new Harness();
        harness.SettingsStore.Save("es-app-store-connect", new AppStoreConnectSettings());

        harness.SettingsStore.Reload();

        Assert.False(harness.ViewModel.IsSetUp);
        Assert.Null(harness.Settings.Credentials);
        Assert.Equal([null], harness.Accounts.Used);
    }

    [Fact]
    public void The_link_opens_the_page_of_the_api_keys()
    {
        using var harness = new Harness(setUp: false);
        var page = harness.CreateSettingsPage();

        page.OpenKeysPageCommand.Execute(null);

        Assert.Equal(new Uri("https://appstoreconnect.apple.com/access/integrations/api"), Assert.Single(harness.Commands.Opened));
    }

    [Fact]
    public async Task A_key_that_works_shows_as_connected_until_another_account_is_chosen()
    {
        using var harness = new Harness();
        harness.Server.On("/v1/apps?", Canned.Document([Canned.App("1", "Shop", "com.example.shop")]));
        var page = harness.CreateSettingsPage();
        Assert.Equal("Not tested yet", page.ConnectionText);

        page.TestOnOpen();
        await page.Testing;

        Assert.True(page.IsConnected);
        Assert.Equal("Connected. The key sees 1 app.", page.ConnectionText);

        harness.Server.On("/v1/apps?", Canned.Unauthorized, HttpStatusCode.Unauthorized);
        page.AccountId = harness.AddAccount("OTHER00000", "Other key").Id;
        await page.Testing;

        Assert.False(page.IsConnected);
        Assert.True(page.TestFailed);
    }
}
