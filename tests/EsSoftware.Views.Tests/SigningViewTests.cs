using EsSoftware.MacDev.Tests;
using EsSoftware.Signing;
using EsSoftware.Signing.Tests;

namespace EsSoftware.Views.Tests;

public sealed class SigningViewTests
{
    [Fact]
    public Task Signing_page_puts_what_expires_first() => Headless.Run(async () =>
    {
        var now = DateTimeOffset.Now;
        var keychain = new FakeKeychain()
            .Add("CN=Apple Development: Jane Doe (ABCDE12345), OU=TEAM000001, O=Example Team", now.AddYears(-1), now.AddDays(12))
            .Add("CN=Apple Distribution: Example Team (TEAM000001), OU=TEAM000001, O=Example Team", now.AddYears(-1), now.AddDays(200));
        using var folder = new TempFolder();
        var development = Guid.NewGuid().ToString().ToUpperInvariant();
        var store = Guid.NewGuid().ToString().ToUpperInvariant();
        folder.Write(folder.Profiles, development, Blobs.Profile("Shop Development", development, now.AddDays(-3), devices: ["00008110-000A"], getTaskAllow: true));
        folder.Write(folder.Profiles, store, Blobs.Profile("Shop App Store", store, now.AddDays(300)));
        var settings = new SigningSettingsSource(new FakeSettingsStore());
        var viewModel = new SigningViewModel(new KeychainClient(keychain.Runner()), folder.Library(), settings, new FakeOverlayCommands(), new FakeOverlayState(), TimeProvider.System);
        await viewModel.RefreshAsync(CancellationToken.None);

        var window = Headless.Show(new SigningView { DataContext = viewModel }, height: 620);
        Headless.Capture(window, "signing");
        Assert.Contains("Shop Development", window.Texts());
        window.Close();
    });
}
