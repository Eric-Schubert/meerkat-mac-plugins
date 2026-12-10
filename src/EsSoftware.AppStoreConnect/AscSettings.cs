using Avalonia.Threading;
using EsSoftware.MacDev;
using Meerkat.Abstractions;
using Meerkat.Abstractions.Accounts;

namespace EsSoftware.AppStoreConnect;

public sealed class AppStoreConnectSettings
{
    public string? AccountId { get; set; }

    public string IssuerId { get; set; } = string.Empty;

    public string KeyId { get; set; } = string.Empty;
}

internal sealed class AscSettingsSource
{
    public const string WidgetId = "es-app-store-connect";
    public const string KeySecret = "es-app-store-connect/private-key";
    public const string Title = "App Store Connect";

    internal static readonly IReadOnlyList<string> IdLabels = ["Issuer ID", "Key ID"];

    private readonly IWidgetSettingsStore _store;
    private readonly IWidgetSecretStore _secrets;
    private AppStoreConnectSettings? _current;

    public AscSettingsSource(IWidgetSettingsStore store, IWidgetSecretStore secrets, IMeerkatAccounts accounts)
    {
        _store = store;
        _secrets = secrets;
        Accounts = accounts;
        store.Reloaded += (_, _) =>
        {
            _current = null;
            TellUse();
            Changed?.Invoke(this, EventArgs.Empty);
        };
        accounts.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? Changed;

    public IMeerkatAccounts Accounts { get; }

    public AppStoreConnectSettings Current => _current ??= _store.Load<AppStoreConnectSettings>(WidgetId);

    public string? AccountId => Current.AccountId;

    public bool HasAccount => Accounts.Find(AccountId) is not null;

    public AscCredentials? Credentials =>
        Accounts.Read(AccountId) is { Kind: AccountKind.KeyFile } account && account.Id(1).Trim() is { Length: > 0 } keyId
            ? new AscCredentials(account.Id(0).Trim(), keyId, account.Secret)
            : null;

    public void Choose(string? accountId)
    {
        if (Current.AccountId == accountId)
        {
            return;
        }

        _current = new AppStoreConnectSettings { AccountId = accountId, IssuerId = Current.IssuerId, KeyId = Current.KeyId };
        _store.Save(WidgetId, _current);
        TellUse();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Start()
    {
        HandOver();
        TellUse();
    }

    private void TellUse() => Accounts.Uses([AccountId], Title);

    private void HandOver()
    {
        var old = Current;
        if (old.AccountId is not null || old.KeyId.Trim().Length == 0 || old.IssuerId.Trim().Length == 0)
        {
            return;
        }

        if (_secrets.Read(KeySecret) is not { Length: > 0 } key)
        {
            return;
        }

        var added = Accounts.Add(new AccountDraft
        {
            Name = Title,
            Kind = AccountKind.KeyFile,
            Secret = key,
            Ids = [old.IssuerId.Trim(), old.KeyId.Trim()],
            IdLabels = IdLabels,
        });
        if (added.Account is not { } account)
        {
            return;
        }

        _current = new AppStoreConnectSettings { AccountId = account.Id };
        _store.Save(WidgetId, _current);
        _secrets.Delete(KeySecret);
    }
}

internal sealed class AscWidgetSettings : IWidgetSettings
{
    internal static readonly Uri KeysPage = new("https://appstoreconnect.apple.com/access/integrations/api");

    private readonly AscSettingsSource _source;
    private readonly AscClient _client;

    public AscWidgetSettings(AscSettingsSource source, AscClient client)
    {
        _source = source;
        _client = client;
        source.Changed += (_, _) =>
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                Dispatcher.UIThread.Post(() => Changed?.Invoke(this, EventArgs.Empty));
            }
        };
    }

    public event EventHandler? Changed;

    public string Description => "What App Store Connect says about your apps: review results, TestFlight builds and Xcode Cloud runs.";

    public IReadOnlyList<WidgetOption> Options =>
    [
        new WidgetAccountOption
        {
            Title = "Account",
            Hint = "An API key of App Store Connect, with its Key ID and, for a team key, its Issuer ID. Meerkat sends requests signed with it to api.appstoreconnect.apple.com and nowhere else.",
            Kind = AccountKind.KeyFile,
            IdLabels = AscSettingsSource.IdLabels,
            OptionalIdLabels = ["Issuer ID"],
            Get = () => _source.AccountId,
            Set = _source.Choose,
        },
        new WidgetActionOption
        {
            Title = "Connection",
            Hint = "Asks App Store Connect which apps the key sees.",
            Label = "Test connection",
            Run = TestAsync,
        },
        new WidgetActionOption
        {
            Title = "Where to get a key",
            Hint = "In App Store Connect, open Users and Access, then Integrations, then Team Keys, and generate a key with the access Developer; Meerkat only reads with it. Apple offers the .p8 file once. Add it above as a new account.",
            Label = "Open App Store Connect",
            Url = KeysPage,
        },
    ];

    internal async Task<WidgetActionResult> TestAsync(CancellationToken cancellationToken)
    {
        if (_source.Credentials is not { } credentials)
        {
            return WidgetActionResult.Failure(_source.HasAccount
                ? "The keyring holds no key for this account. Enter it again on the page Accounts."
                : "Choose an account first.");
        }

        try
        {
            var apps = await _client.ListAppsAsync(credentials, cancellationToken);
            return WidgetActionResult.Success(apps.Count == 0
                ? "Connected. The key sees no apps yet."
                : $"Connected. The key sees {Format.Plural(apps.Count, "app")}.");
        }
        catch (AscException exception)
        {
            return WidgetActionResult.Failure(exception.Message);
        }
    }
}
