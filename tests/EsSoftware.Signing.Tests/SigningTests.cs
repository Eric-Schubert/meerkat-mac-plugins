using System.Text;
using EsSoftware.MacDev.Tests;
using Meerkat.Abstractions;

namespace EsSoftware.Signing.Tests;

public sealed class SigningTests
{
    private const string Distribution = "CN=Apple Distribution: Jane Doe (ABCDE12345), OU=TEAM000001, O=Example Team, C=US";
    private const string Development = "CN=Apple Development: Jane Doe (FGHIJ67890), OU=TEAM000001, O=Example Team, C=US";

    private static readonly DateTimeOffset Now = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Reads_identities_with_the_reason_they_are_not_valid()
    {
        const string output = """

            Policy: X.509 Basic
              Matching identities
              1) 1111111111111111111111111111111111111111 "Apple Development: Jane Doe (ABCDE12345)"
              2) 2222222222222222222222222222222222222222 "Apple Distribution: Example (Team) GmbH (TEAM000001)" (CSSMERR_TP_CERT_EXPIRED)
              3) 3333333333333333333333333333333333333333 "localhost" (CSSMERR_TP_NOT_TRUSTED)
                 3 identities found

              Valid identities only
              1) 1111111111111111111111111111111111111111 "Apple Development: Jane Doe (ABCDE12345)"
                 1 valid identities found
            """;

        var identities = KeychainParser.ParseIdentities(output);

        Assert.Equal(3, identities.Count);
        Assert.Null(identities[0].Reason);
        Assert.Equal("Apple Distribution: Example (Team) GmbH (TEAM000001)", identities[1].Name);
        Assert.Equal("CSSMERR_TP_CERT_EXPIRED", identities[1].Reason);
        Assert.Equal("CSSMERR_TP_NOT_TRUSTED", identities[2].Reason);
    }

    [Fact]
    public void Matches_identities_to_certificates_by_their_sha1()
    {
        var keychain = new FakeKeychain()
            .Add(Distribution, Now.AddDays(-300), Now.AddDays(65), "CSSMERR_TP_NOT_TRUSTED")
            .Add("CN=localhost", Now.AddDays(-1), Now.AddDays(300))
            .Add("CN=Apple Development: Someone Else (KLMNO12345), OU=TEAM000009, O=Other, C=US", Now.AddDays(-1), Now.AddDays(300), withKey: false);

        var certificates = KeychainParser.Combine(KeychainParser.ParseIdentities(keychain.Identities), keychain.Pems);

        var certificate = Assert.Single(certificates);
        Assert.Equal("Apple Distribution", certificate.Kind);
        Assert.Equal("Jane Doe (ABCDE12345)", certificate.Holder);
        Assert.Equal("TEAM000001", certificate.TeamId);
        Assert.Equal("Example Team", certificate.TeamName);
        Assert.Equal(Now.AddDays(65), certificate.Expires);
        Assert.Equal("not trusted", certificate.Note);
    }

    [Theory]
    [InlineData("Apple Development: Jane Doe (ABCDE12345)", "Apple Development")]
    [InlineData("Apple Development IOS Push Services: com.example.app", "Apple Development IOS Push Services")]
    [InlineData("Apple Push Services: com.example.app", "Apple Push Services")]
    [InlineData("3rd Party Mac Developer Installer: Example Team (TEAM000001)", "3rd Party Mac Developer Installer")]
    [InlineData("Developer ID Application: Example Team (TEAM000001)", "Developer ID Application")]
    [InlineData("Apple Worldwide Developer Relations Certification Authority", null)]
    [InlineData("Apple Developmentx: Jane Doe", null)]
    public void Knows_the_kinds_of_signing_certificates(string commonName, string? kind) =>
        Assert.Equal(kind, KeychainParser.SplitCommonName(commonName)?.Kind);

    [Fact]
    public async Task Asks_the_keychain_only_for_what_it_needs()
    {
        var runner = new FakeCommandRunner().Answer(FakeKeychain.IdentityCommand, "\n     0 identities found\n");

        var certificates = await new KeychainClient(runner).CertificatesAsync(CancellationToken.None);

        Assert.Empty(certificates);
        Assert.Equal([FakeKeychain.IdentityCommand], runner.Calls);
    }

    [Fact]
    public void Reads_a_profile_from_its_signed_envelope()
    {
        var blob = Blobs.Profile("Example App Store", "0A1B2C3D-0000-4000-8000-000000000001", Now.AddDays(200), appId: "TEAM000001.com.example.app");

        var profile = ProfileReader.Parse(blob, "/x/example.mobileprovision");

        Assert.NotNull(profile);
        Assert.Equal("Example App Store", profile.Name);
        Assert.Equal("0A1B2C3D-0000-4000-8000-000000000001", profile.Uuid);
        Assert.Equal("Example Team", profile.TeamName);
        Assert.Equal("TEAM000001", profile.TeamId);
        Assert.Equal("TEAM000001.com.example.app", profile.AppId);
        Assert.Equal("com.example.app", profile.BundleId);
        Assert.Equal(Now.AddDays(200), profile.Expires);
        Assert.Equal(ProfileKind.AppStore, profile.Kind);
        Assert.Equal(["/x/example.mobileprovision"], profile.Files);
    }

    [Theory]
    [InlineData(true, true, false, "iOS", ProfileKind.Development)]
    [InlineData(true, false, false, "iOS", ProfileKind.AdHoc)]
    [InlineData(false, false, false, "iOS", ProfileKind.AppStore)]
    [InlineData(false, false, true, "iOS", ProfileKind.Enterprise)]
    [InlineData(false, false, true, "OSX", ProfileKind.DeveloperId)]
    [InlineData(true, false, false, "OSX", ProfileKind.Development)]
    public void Tells_the_kind_of_a_profile(bool devices, bool getTaskAllow, bool allDevices, string platform, ProfileKind expected)
    {
        var blob = Blobs.Profile("P", "U", Now, devices: devices ? ["00008030-000000000000001A"] : null, getTaskAllow: getTaskAllow, allDevices: allDevices, platform: platform);

        Assert.Equal(expected, ProfileReader.Parse(blob, "p")?.Kind);
    }

    [Fact]
    public void Skips_what_is_no_profile()
    {
        Assert.Null(ProfileReader.ExtractPlist(Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><plist><dict>")));
        Assert.Null(ProfileReader.Parse([0x30, 0x82, 0x01, 0x00], "p"));
        Assert.Null(ProfileReader.Parse(Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><plist><dict><key>Name</key><string>x</string></dict></plist>"), "p"));
    }

    [Fact]
    public void The_newest_of_a_group_decides()
    {
        var old = Certificate("Apple Distribution", "TEAM000001", Now.AddDays(-3));
        var current = Certificate("Apple Distribution", "TEAM000001", Now.AddDays(200));
        var spare = Certificate("Apple Development", "TEAM000001", Now.AddDays(90));
        var newest = Certificate("Apple Development", "TEAM000001", Now.AddDays(300));
        var otherTeam = Certificate("Apple Distribution", "TEAM000002", Now.AddDays(-1));

        var judged = Expiry.Judge([old, current, spare, newest, otherTeam], Now, 30).ToDictionary(item => item.Item);

        Assert.Equal(ExpiryState.Replaced, judged[old].State);
        Assert.Equal(ExpiryState.Fine, judged[current].State);
        Assert.True(judged[current].Decides);
        Assert.Equal(ExpiryState.Older, judged[spare].State);
        Assert.False(judged[spare].Decides);
        Assert.Equal(ExpiryState.Expired, judged[otherTeam].State);
    }

    [Fact]
    public void A_revoked_certificate_does_not_decide_while_another_is_valid()
    {
        var valid = Certificate("Apple Distribution", "TEAM000001", Now.AddDays(100));
        var revoked = Certificate("Apple Distribution", "TEAM000001", Now.AddDays(300), SigningCertificate.RevokedReason);
        var alone = Certificate("Developer ID Application", "TEAM000001", Now.AddDays(300), SigningCertificate.RevokedReason);

        var judged = Expiry.Judge([valid, revoked, alone], Now, 30).ToDictionary(item => item.Item);

        Assert.Equal(ExpiryState.Fine, judged[valid].State);
        Assert.Equal(ExpiryState.Replaced, judged[revoked].State);
        Assert.Equal(ExpiryState.Revoked, judged[alone].State);
    }

    [Fact]
    public void Push_certificates_are_grouped_by_their_app()
    {
        var first = Certificate("Apple Push Services", "TEAM000001", Now.AddDays(-2), holder: "com.example.one");
        var second = Certificate("Apple Push Services", "TEAM000001", Now.AddDays(200), holder: "com.example.two");

        var judged = Expiry.Judge([first, second], Now, 30).ToDictionary(item => item.Item);

        Assert.Equal(ExpiryState.Expired, judged[first].State);
        Assert.True(judged[first].Decides);
    }

    [Theory]
    [InlineData(40, 30, ExpiryState.Fine)]
    [InlineData(30, 30, ExpiryState.Soon)]
    [InlineData(8, 30, ExpiryState.Soon)]
    [InlineData(7, 30, ExpiryState.Urgent)]
    [InlineData(0.5, 30, ExpiryState.Urgent)]
    [InlineData(0, 30, ExpiryState.Expired)]
    [InlineData(-3, 30, ExpiryState.Expired)]
    [InlineData(6, 5, ExpiryState.Fine)]
    [InlineData(5, 5, ExpiryState.Urgent)]
    public void The_state_follows_the_days_left(double days, int warnDays, ExpiryState expected) =>
        Assert.Equal(expected, Expiry.StateOf(Now.AddDays(days), Now, warnDays));

    [Fact]
    public async Task An_expired_certificate_is_an_error_and_the_one_it_replaced_is_muted()
    {
        var keychain = new FakeKeychain()
            .Add(Distribution, Now.AddDays(-400), Now.AddDays(-35), "CSSMERR_TP_CERT_EXPIRED")
            .Add(Distribution, Now.AddDays(-370), Now.AddDays(-5), "CSSMERR_TP_CERT_EXPIRED")
            .Add(Development, Now.AddDays(-10), Now.AddDays(355));
        var viewModel = Create(keychain.Runner(), Nowhere());

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(new WidgetStatus("Signing", "1 expired", WidgetSeverity.Error), viewModel.Status);
        var alert = Assert.Single(viewModel.Alerts);
        Assert.Equal(WidgetSeverity.Error, alert.Severity);
        Assert.Equal("Apple Distribution certificate for Example Team has expired", alert.Title);
        Assert.Equal(new WidgetAlertAction("Open portal", SigningViewModel.PortalActionId), alert.Action);
        Assert.Equal(["Apple Distribution", "Apple Development", "Apple Distribution"], viewModel.Certificates.Select(row => row.Title));
        Assert.Equal("expired 5 days ago", viewModel.Certificates[0].RelativeText);
        Assert.True(viewModel.Certificates[0].IsError);
        Assert.True(viewModel.Certificates[2].IsMuted);
        Assert.Equal("replaced · expired 35 days ago", viewModel.Certificates[2].RelativeText);
        Assert.Equal("Jane Doe (FGHIJ67890) · Example Team (TEAM000001)", viewModel.Certificates[1].Subtitle);
    }

    [Fact]
    public async Task The_last_week_is_a_prominent_warning_that_keeps_its_title_and_age()
    {
        var time = new FakeTimeProvider(Now);
        var keychain = new FakeKeychain().Add(Distribution, Now.AddDays(-360), Now.AddDays(12));
        var viewModel = Create(keychain.Runner(), Nowhere(), time);
        await viewModel.RefreshAsync(CancellationToken.None);

        var early = Assert.Single(viewModel.Alerts);
        Assert.False(early.Prominent);
        Assert.Equal(new WidgetStatus("Signing", "12 days", WidgetSeverity.Warning), viewModel.Status);

        time.Now = Now.AddDays(6);
        await viewModel.RefreshAsync(CancellationToken.None);

        var late = Assert.Single(viewModel.Alerts);
        Assert.True(late.Prominent);
        Assert.Equal(WidgetSeverity.Warning, late.Severity);
        Assert.Equal(early.Title, late.Title);
        Assert.Equal(early.Since, late.Since);
        Assert.Equal("Apple Distribution certificate for Example Team expires soon", late.Title);
        Assert.Equal(new WidgetStatus("Signing", "6 days", WidgetSeverity.Warning), viewModel.Status);
    }

    [Fact]
    public async Task Far_away_expiry_is_fine_and_raises_nothing()
    {
        var keychain = new FakeKeychain().Add(Development, Now.AddDays(-10), Now.AddDays(45));
        var viewModel = Create(keychain.Runner(), Nowhere());

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(new WidgetStatus("Signing", "45 days", WidgetSeverity.Ok), viewModel.Status);
        Assert.Empty(viewModel.Alerts);
        Assert.True(viewModel.Certificates[0].IsFine);
        Assert.Equal("in 45 days", viewModel.Certificates[0].RelativeText);
    }

    [Fact]
    public async Task A_longer_warning_period_applies_at_once()
    {
        var store = new FakeSettingsStore();
        var settings = new SigningSettingsSource(store);
        var keychain = new FakeKeychain().Add(Development, Now.AddDays(-10), Now.AddDays(45));
        var viewModel = Create(keychain.Runner(), Nowhere(), settings: settings);
        await viewModel.RefreshAsync(CancellationToken.None);
        var raised = 0;
        viewModel.StatusChanged += (_, _) => raised++;

        var option = Assert.IsType<WidgetTextOption>(Assert.Single(new SigningWidgetSettings(settings).Options));
        var refusal = option.Set("60");

        Assert.Equal(60, store.Load<SigningSettings>(SigningWidget.WidgetId).WarnDays);
        Assert.Equal(1, raised);
        Assert.Equal(WidgetSeverity.Warning, Assert.Single(viewModel.Alerts).Severity);
        Assert.Null(refusal);
        Assert.Equal("60", option.Get());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("366")]
    [InlineData("abc")]
    [InlineData("")]
    public void The_settings_page_keeps_what_is_not_valid_out_of_the_store(string text)
    {
        var store = new FakeSettingsStore();
        var option = Assert.IsType<WidgetTextOption>(Assert.Single(new SigningWidgetSettings(new SigningSettingsSource(store)).Options));

        Assert.NotNull(option.Set(text));
        Assert.Equal("30", option.Get());
        Assert.Equal(30, store.Load<SigningSettings>(SigningWidget.WidgetId).WarnDays);
    }

    [Fact]
    public void Settings_edited_by_hand_are_taken_over()
    {
        var store = new FakeSettingsStore();
        var settings = new SigningSettingsSource(store);
        var changed = 0;
        settings.Changed += (_, _) => changed++;

        store.EditByHand(SigningWidget.WidgetId, new SigningSettings { WarnDays = 14 });
        store.EditByHand(SigningWidget.WidgetId, new SigningSettings { WarnDays = -4 });

        Assert.Equal(30, settings.WarnDays);
        Assert.Equal(2, changed);
    }

    [Fact]
    public async Task Nothing_found_shows_nothing_in_the_status_bar()
    {
        var runner = new FakeCommandRunner().Answer(FakeKeychain.IdentityCommand, "\n     0 identities found\n");
        var viewModel = Create(runner, Nowhere());

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Null(viewModel.Status);
        Assert.Empty(viewModel.Alerts);
        Assert.True(viewModel.IsEmpty);
        Assert.Equal([SigningViewModel.PortalActionId], viewModel.Actions.Select(action => action.Id));
    }

    [Fact]
    public async Task A_keychain_that_cannot_be_read_is_said_on_the_page()
    {
        var runner = new FakeCommandRunner().Answer(FakeKeychain.IdentityCommand, string.Empty, 1, "security: SecKeychainSearchCopyNext: failed");
        var viewModel = Create(runner, Nowhere());

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Contains("SecKeychainSearchCopyNext", viewModel.Problem, StringComparison.Ordinal);
        Assert.False(viewModel.IsEmpty);
    }

    [Fact]
    public async Task The_portal_action_opens_the_list_of_certificates()
    {
        var commands = new FakeOverlayCommands();
        var viewModel = Create(new FakeKeychain().Runner(), Nowhere(), commands: commands);

        var action = viewModel.Actions.Single(action => action.Id == SigningViewModel.PortalActionId);
        var result = await action.Run(null, CancellationToken.None);

        Assert.Same(WidgetActionResult.Done, result);
        Assert.Equal([new Uri("https://developer.apple.com/account/resources/certificates/list")], commands.Opened);
    }

    [Fact]
    public void A_file_moved_to_the_trash_gets_a_name_of_its_own()
    {
        using var folder = new TempFolder();
        var first = folder.Write(folder.Profiles, "same", [1]);
        var second = folder.Write(folder.Legacy, "same", [2]);
        File.WriteAllBytes(Path.Combine(folder.Trash, "same.mobileprovision"), [0]);

        var result = folder.Library().MoveToTrash([first, second, Path.Combine(folder.Profiles, "missing.mobileprovision")]);

        Assert.Equal(2, result.Moved);
        Assert.Single(result.Failures);
        Assert.False(File.Exists(first));
        Assert.False(File.Exists(second));
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Path.Combine(folder.Trash, "same 2.mobileprovision")));
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(Path.Combine(folder.Trash, "same 3.mobileprovision")));
    }

    [Fact]
    public async Task Expired_profiles_are_moved_to_the_trash_and_the_rest_stays()
    {
        using var folder = new TempFolder();
        var replaced = folder.Write(folder.Profiles, "old", Blobs.Profile("Example Dev", "old", Now.AddDays(-30), devices: ["d"], getTaskAllow: true));
        var current = folder.Write(folder.Profiles, "new", Blobs.Profile("Example Dev", "new", Now.AddDays(300), devices: ["d"], getTaskAllow: true));
        var abandoned = folder.Write(folder.Legacy, "gone", Blobs.Profile("Old App Store", "gone", Now.AddDays(-2), appId: "TEAM000001.com.example.old"));
        var copy = folder.Write(folder.Profiles, "gone", Blobs.Profile("Old App Store", "gone", Now.AddDays(-2), appId: "TEAM000001.com.example.old"));
        var viewModel = Create(new FakeKeychain().Runner(), folder.Library());
        await viewModel.RefreshAsync(CancellationToken.None);

        var alert = Assert.Single(viewModel.Alerts);
        Assert.Equal("Provisioning profile Old App Store has expired", alert.Title);
        Assert.Equal(new WidgetAlertAction("Move to Trash", SigningViewModel.TrashActionId), alert.Action);
        Assert.Equal(3, viewModel.Profiles.Count);
        Assert.True(viewModel.Profiles.Single(row => row.Key == "old").IsMuted);
        Assert.Equal("Move 2 expired to Trash", viewModel.TrashText);

        var action = viewModel.Actions.Single(action => action.Id == SigningViewModel.TrashActionId);
        Assert.Equal("2 expired", action.Hint);
        Assert.Equal("Move 2 expired provisioning profiles to the Trash?", action.Confirm!(null)!.Question);

        var result = await action.Run(null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("Moved 2 provisioning profiles to the Trash", result.Message);
        Assert.True(File.Exists(current));
        Assert.False(File.Exists(replaced));
        Assert.False(File.Exists(abandoned));
        Assert.False(File.Exists(copy));
        Assert.Equal(3, Directory.GetFiles(folder.Trash).Length);
        Assert.Empty(viewModel.Alerts);
        Assert.Equal(["new"], viewModel.Profiles.Select(row => row.Key));
        Assert.Null(viewModel.TrashText);
        Assert.DoesNotContain(viewModel.Actions, action => action.Id == SigningViewModel.TrashActionId);
        Assert.Equal(new WidgetStatus("Signing", "300 days", WidgetSeverity.Ok), viewModel.Status);
    }

    private static SigningCertificate Certificate(string kind, string team, DateTimeOffset expires, string? reason = null, string holder = "Jane Doe (ABCDE12345)") =>
        new(Guid.NewGuid().ToString("N"), kind, holder, team, "Example Team", expires.AddYears(-1), expires, reason);

    private static ProvisioningProfiles Nowhere() =>
        new([Path.Combine(Path.GetTempPath(), "es-signing-none-" + Guid.NewGuid().ToString("N"))], Path.GetTempPath());

    private static SigningViewModel Create(
        FakeCommandRunner runner,
        ProvisioningProfiles profiles,
        TimeProvider? time = null,
        SigningSettingsSource? settings = null,
        FakeOverlayCommands? commands = null) =>
        new(
            new KeychainClient(runner),
            profiles,
            settings ?? new SigningSettingsSource(new FakeSettingsStore()),
            commands ?? new FakeOverlayCommands(),
            new FakeOverlayState(),
            time ?? new FakeTimeProvider(Now));
}
