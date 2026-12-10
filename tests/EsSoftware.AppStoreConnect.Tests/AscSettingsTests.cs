using System.Net;
using System.Security.Cryptography;

namespace EsSoftware.AppStoreConnect.Tests;

public sealed class AscSettingsTests
{
    [Fact]
    public void A_chosen_key_is_kept_in_the_secret_store_only()
    {
        using var harness = new Harness(setUp: false);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = key.ExportPkcs8PrivateKeyPem();
        var page = harness.CreateSettingsPage();

        page.UseKeyFile("AuthKey_ABCDE12345.p8", pem);

        Assert.True(page.HasKey);
        Assert.Equal("ABCDE12345", page.KeyId);
        Assert.Equal(pem, harness.Secrets.Secrets["es-app-store-connect/private-key"]);
        var stored = Assert.Single(harness.SettingsStore.Stored);
        Assert.Equal("es-app-store-connect", stored.Key);
        Assert.Contains("ABCDE12345", stored.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", stored.Value, StringComparison.Ordinal);
        Assert.False(page.KeyMessageIsError);
        Assert.True(harness.ViewModel.IsSetUp);
    }

    [Fact]
    public void A_file_without_a_key_is_not_stored()
    {
        using var harness = new Harness(setUp: false);
        using var rsa = RSA.Create(2048);
        var page = harness.CreateSettingsPage();

        page.UseKeyFile("AuthKey_ABCDE12345.p8", rsa.ExportPkcs8PrivateKeyPem());

        Assert.False(page.HasKey);
        Assert.True(page.KeyMessageIsError);
        Assert.Empty(harness.Secrets.Secrets);
        Assert.Empty(page.KeyId);
    }

    [Fact]
    public void A_typed_key_id_is_not_replaced_by_the_file_name()
    {
        using var harness = new Harness();
        var page = harness.CreateSettingsPage();

        page.UseKeyFile("AuthKey_OTHER00000.p8", harness.Key.ExportPkcs8PrivateKeyPem());

        Assert.Equal(Harness.KeyId, page.KeyId);
    }

    [Theory]
    [InlineData("AuthKey_2X9R4HXF34.p8", "2X9R4HXF34")]
    [InlineData("AuthKey_2X9R4HXF34 (1).p8", null)]
    [InlineData("key.p8", null)]
    public void Reads_the_key_id_from_the_file_name(string fileName, string? keyId) =>
        Assert.Equal(keyId, AppStoreConnectSettingsViewModel.KeyIdFromFileName(fileName));

    [Fact]
    public void Only_valid_ids_are_stored()
    {
        using var harness = new Harness();
        var page = harness.CreateSettingsPage();

        page.IssuerId = "not an issuer";
        page.KeyId = "2X9R-4HXF";

        Assert.NotNull(page.IssuerIdError);
        Assert.NotNull(page.KeyIdError);
        Assert.Equal(Harness.IssuerId, harness.Settings.Current.IssuerId);
        Assert.Equal(Harness.KeyId, harness.Settings.Current.KeyId);

        page.IssuerId = " 69a6de70-03db-47e3-e053-5b8c7c11a4d1 ";
        page.KeyId = "ZZ12345678";

        Assert.Null(page.IssuerIdError);
        Assert.Null(page.KeyIdError);
        Assert.Equal("69a6de70-03db-47e3-e053-5b8c7c11a4d1", harness.Settings.Current.IssuerId);
        Assert.Equal("ZZ12345678", harness.Settings.Current.KeyId);
        Assert.Contains("ZZ12345678", harness.SettingsStore.Stored["es-app-store-connect"], StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_issuer_id_means_an_individual_key()
    {
        using var harness = new Harness();
        var page = harness.CreateSettingsPage();

        page.IssuerId = string.Empty;

        Assert.Null(page.IssuerIdError);
        Assert.Equal(string.Empty, harness.Settings.Credentials!.IssuerId);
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
    public async Task Testing_without_a_key_asks_for_one()
    {
        using var harness = new Harness(setUp: false);
        var page = harness.CreateSettingsPage();

        await page.TestConnectionCommand.ExecuteAsync(null);

        Assert.True(page.TestFailed);
        Assert.Equal("Choose the key file first.", page.TestResult);
        Assert.Empty(harness.Server.Requests);
    }

    [Fact]
    public void Settings_changed_in_the_file_are_followed()
    {
        using var harness = new Harness();
        harness.SettingsStore.Save("es-app-store-connect", new AppStoreConnectSettings { IssuerId = Harness.IssuerId, KeyId = string.Empty });

        harness.SettingsStore.Reload();

        Assert.False(harness.ViewModel.IsSetUp);
        Assert.Null(harness.Settings.Credentials);
    }

    [Fact]
    public void The_link_opens_the_page_of_the_api_keys()
    {
        using var harness = new Harness(setUp: false);
        var page = harness.CreateSettingsPage();

        Assert.True(page.IsFormOpen);
        Assert.Equal("Not set up", page.ConnectionText);
        page.OpenKeysPageCommand.Execute(null);

        Assert.Equal(new Uri("https://appstoreconnect.apple.com/access/integrations/api"), Assert.Single(harness.Commands.Opened));
    }

    [Fact]
    public async Task A_key_that_works_shows_as_connected_until_something_changes()
    {
        using var harness = new Harness();
        harness.Server.On("/v1/apps?", Canned.Document([Canned.App("1", "Shop", "com.example.shop")]));
        var page = harness.CreateSettingsPage();
        Assert.False(page.IsFormOpen);
        Assert.Equal("Not tested yet", page.ConnectionText);

        page.TestOnOpen();
        await page.Testing;

        Assert.True(page.IsConnected);
        Assert.Equal("Connected. The key sees 1 app.", page.ConnectionText);

        page.KeyId = "OTHER00000";

        Assert.False(page.IsConnected);
        Assert.Equal("Not tested yet", page.ConnectionText);
    }
}
