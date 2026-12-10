using System.Net;
using Meerkat.Abstractions;
using Meerkat.Abstractions.Accounts;

namespace EsSoftware.AppStoreConnect.Tests;

public sealed class AscSettingsTests
{
    [Fact]
    public void Choosing_an_account_stores_which_one_and_never_its_key()
    {
        using var harness = new Harness(setUp: false);
        var account = harness.AddAccount("ABCDE12345");
        var option = harness.AccountOption();
        Assert.Equal(AccountKind.KeyFile, option.Kind);
        Assert.Equal(["Issuer ID", "Key ID"], option.IdLabels);

        option.Set(account.Id);

        Assert.Equal(account.Id, option.Get());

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

        harness.AccountOption().Set(null);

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
        var test = harness.CreateSettings().Options.OfType<WidgetActionOption>().Single(option => option.Run is not null);

        var result = await test.Run!(CancellationToken.None);

        Assert.Equal("Test connection", test.Label);
        Assert.Equal(WidgetActionResult.Success("Connected. The key sees 2 apps."), result);
        Assert.Single(harness.Server.Requests);

        harness.Server.On("/v1/apps?", Canned.Unauthorized, HttpStatusCode.Unauthorized);
        result = await test.Run!(CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.StartsWith("App Store Connect refused the key.", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Testing_without_an_account_asks_for_one()
    {
        using var harness = new Harness(setUp: false);

        var result = await harness.CreateSettings().TestAsync(CancellationToken.None);

        Assert.Equal(WidgetActionResult.Failure("Choose an account first."), result);
        Assert.Empty(harness.Server.Requests);
    }

    [Fact]
    public async Task An_account_whose_key_the_keyring_lost_says_where_to_enter_it_again()
    {
        using var harness = new Harness();
        harness.Accounts.LoseSecret(harness.AccountId!);

        var result = await harness.CreateSettings().TestAsync(CancellationToken.None);

        Assert.Equal(WidgetActionResult.Failure("The keyring holds no key for this account. Enter it again on the page Accounts."), result);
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
    public void A_link_leads_to_the_page_of_the_api_keys()
    {
        using var harness = new Harness(setUp: false);

        var link = harness.CreateSettings().Options.OfType<WidgetActionOption>().Single(option => option.Url is not null);

        Assert.Equal(new Uri("https://appstoreconnect.apple.com/access/integrations/api"), link.Url);
        Assert.Null(link.Run);
    }

    [Fact]
    public void The_page_is_told_when_the_account_changes()
    {
        using var harness = new Harness();
        var settings = harness.CreateSettings();
        var changes = 0;
        settings.Changed += (_, _) => changes++;

        harness.Accounts.Remove(harness.AccountId!);

        Assert.Equal(1, changes);
    }
}
