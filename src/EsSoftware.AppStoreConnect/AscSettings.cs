using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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

internal sealed class AscWidgetSettings(AscSettingsSource source, AscClient client, IOverlayCommands commands) : IWidgetSettings
{
    public string Description => "What App Store Connect says about your apps: review results, TestFlight builds and Xcode Cloud runs.";

    public Control CreateSection()
    {
        var viewModel = new AppStoreConnectSettingsViewModel(source, client, commands);
        viewModel.TestOnOpen();
        return new AppStoreConnectSettingsView { DataContext = viewModel };
    }
}

public sealed partial class AppStoreConnectSettingsViewModel : ObservableObject
{
    internal static readonly Uri KeysPage = new("https://appstoreconnect.apple.com/access/integrations/api");

    private readonly AscSettingsSource _source;
    private readonly AscClient _client;
    private readonly IOverlayCommands? _commands;

    [ObservableProperty]
    private string? _accountId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionText), nameof(IsConnected))]
    private string? _testResult;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected))]
    private bool _testFailed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionText), nameof(IsConnected))]
    private bool _isTesting;

    internal AppStoreConnectSettingsViewModel(AscSettingsSource source, AscClient client, IOverlayCommands? commands = null)
    {
        _source = source;
        _client = client;
        _commands = commands;
        _accountId = source.AccountId;
    }

    public Task Testing { get; private set; } = Task.CompletedTask;

    public IMeerkatAccounts Accounts => _source.Accounts;

    public IReadOnlyList<string> IdLabels => AscSettingsSource.IdLabels;

    public string Purpose => "App Store Connect reads review results, builds and Xcode Cloud runs with this account.";

    public bool CanOpenKeysPage => _commands is not null;

    public bool HasAccount => _source.HasAccount;

    public string ConnectionText => IsTesting
        ? "Connecting …"
        : TestResult ?? (HasAccount ? "Not tested yet" : "No account chosen");

    public bool IsConnected => !IsTesting && !TestFailed && TestResult is not null;

    internal void TestOnOpen()
    {
        if (_source.Credentials is not null)
        {
            Testing = TestConnectionAsync();
        }
    }

    partial void OnAccountIdChanged(string? value)
    {
        _source.Choose(value);
        TestFailed = false;
        TestResult = null;
        OnPropertyChanged(nameof(HasAccount));
        OnPropertyChanged(nameof(ConnectionText));
        TestConnectionCommand.NotifyCanExecuteChanged();
        if (_source.Credentials is not null)
        {
            Testing = TestConnectionAsync();
        }
    }

    [RelayCommand]
    private void OpenKeysPage() => _commands?.OpenUrl(KeysPage);

    [RelayCommand(CanExecute = nameof(HasAccount))]
    private async Task TestConnectionAsync()
    {
        var credentials = _source.Credentials;
        if (credentials is null)
        {
            TestFailed = true;
            TestResult = HasAccount
                ? "The keyring holds no key for this account. Enter it again on the page Accounts."
                : "Choose an account first.";
            return;
        }

        IsTesting = true;
        TestResult = null;
        try
        {
            var apps = await _client.ListAppsAsync(credentials, CancellationToken.None);
            TestFailed = false;
            TestResult = apps.Count == 0
                ? "Connected. The key sees no apps yet."
                : $"Connected. The key sees {Format.Plural(apps.Count, "app")}.";
        }
        catch (AscException exception)
        {
            TestFailed = true;
            TestResult = exception.Message;
        }
        finally
        {
            IsTesting = false;
        }
    }
}
