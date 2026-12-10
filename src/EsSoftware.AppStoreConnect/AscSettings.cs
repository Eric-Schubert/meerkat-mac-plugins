using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsSoftware.MacDev;
using Meerkat.Abstractions;

namespace EsSoftware.AppStoreConnect;

public sealed class AppStoreConnectSettings
{
    public string IssuerId { get; set; } = string.Empty;

    public string KeyId { get; set; } = string.Empty;
}

internal sealed class AscSettingsSource
{
    public const string WidgetId = "es-app-store-connect";
    public const string KeySecret = "es-app-store-connect/private-key";

    private readonly IWidgetSettingsStore _store;
    private readonly IWidgetSecretStore _secrets;
    private AppStoreConnectSettings? _current;
    private string? _key;
    private bool _keyRead;

    public AscSettingsSource(IWidgetSettingsStore store, IWidgetSecretStore secrets)
    {
        _store = store;
        _secrets = secrets;
        store.Reloaded += (_, _) =>
        {
            _current = null;
            Changed?.Invoke(this, EventArgs.Empty);
        };
    }

    public event EventHandler? Changed;

    public AppStoreConnectSettings Current => _current ??= _store.Load<AppStoreConnectSettings>(WidgetId);

    public bool HasKey => !string.IsNullOrWhiteSpace(Key);

    public AscCredentials? Credentials =>
        Current is { KeyId.Length: > 0 } settings && Key is { } key && !string.IsNullOrWhiteSpace(key)
            ? new AscCredentials(settings.IssuerId.Trim(), settings.KeyId.Trim(), key)
            : null;

    private string? Key
    {
        get
        {
            if (!_keyRead)
            {
                _key = _secrets.Read(KeySecret);
                _keyRead = true;
            }

            return _key;
        }
    }

    public void Save(AppStoreConnectSettings settings)
    {
        _current = settings;
        _store.Save(WidgetId, settings);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void StoreKey(string pem)
    {
        _secrets.Write(KeySecret, pem);
        _key = pem;
        _keyRead = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void RemoveKey()
    {
        _secrets.Delete(KeySecret);
        _key = null;
        _keyRead = true;
        Changed?.Invoke(this, EventArgs.Empty);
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
    internal const int MaxKeyFileLength = 16 * 1024;

    internal static readonly Uri KeysPage = new("https://appstoreconnect.apple.com/access/integrations/api");

    private readonly AscSettingsSource _source;
    private readonly AscClient _client;
    private readonly IOverlayCommands? _commands;

    [ObservableProperty]
    private bool _isFormOpen;

    [ObservableProperty]
    private string _issuerId;

    [ObservableProperty]
    private string? _issuerIdError;

    [ObservableProperty]
    private string _keyId;

    [ObservableProperty]
    private string? _keyIdError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyText))]
    private bool _hasKey;

    [ObservableProperty]
    private string? _keyMessage;

    [ObservableProperty]
    private bool _keyMessageIsError;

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
        var current = source.Current;
        _issuerId = current.IssuerId;
        _keyId = current.KeyId;
        _hasKey = source.HasKey;
        _isFormOpen = source.Credentials is null;
    }

    public Task Testing { get; private set; } = Task.CompletedTask;

    public bool CanOpenKeysPage => _commands is not null;

    public string ConnectionText => IsTesting
        ? "Connecting …"
        : TestResult ?? (_source.Credentials is null ? "Not set up" : "Not tested yet");

    public bool IsConnected => !IsTesting && !TestFailed && TestResult is not null;

    internal void TestOnOpen()
    {
        if (_source.Credentials is not null)
        {
            Testing = TestConnectionAsync();
        }
    }

    public string KeyText => HasKey ? "A key is stored in the keychain. Choose another file to replace it." : "No key yet.";

    internal void UseKeyFile(string fileName, string content)
    {
        TestResult = null;
        if (content.Length > MaxKeyFileLength)
        {
            ShowKeyMessage("This file is too large to be a key. Choose the .p8 file App Store Connect gave you.", isError: true);
            return;
        }

        if (AscKey.Check(content) is { } problem)
        {
            ShowKeyMessage(problem, isError: true);
            return;
        }

        if (KeyIdFromFileName(fileName) is { } keyId && (KeyId.Trim().Length == 0 || KeyIdError is not null))
        {
            KeyId = keyId;
        }

        try
        {
            _source.StoreKey(content.Trim());
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            ShowKeyMessage($"The key could not be stored: {exception.Message}", isError: true);
            return;
        }

        HasKey = true;
        Untested();
        ShowKeyMessage($"The key from {fileName} is stored in the keychain. Test the connection to see that it works.", isError: false);
    }

    internal void ShowKeyMessage(string message, bool isError)
    {
        KeyMessage = message;
        KeyMessageIsError = isError;
    }

    internal static string? KeyIdFromFileName(string fileName)
    {
        const string Prefix = "AuthKey_";
        const string Suffix = ".p8";
        if (!fileName.StartsWith(Prefix, StringComparison.Ordinal) || !fileName.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var id = fileName[Prefix.Length..^Suffix.Length];
        return IsKeyId(id) ? id : null;
    }

    partial void OnIssuerIdChanged(string value)
    {
        var issuer = value.Trim();
        if (issuer.Length > 0 && !Guid.TryParse(issuer, out _))
        {
            IssuerIdError = "An issuer ID looks like 57246542-96fe-1a63-e053-0824d011072a.";
            return;
        }

        IssuerIdError = null;
        var stored = _source.Current;
        if (stored.IssuerId != issuer)
        {
            _source.Save(new AppStoreConnectSettings { IssuerId = issuer, KeyId = stored.KeyId });
            Untested();
        }
    }

    partial void OnKeyIdChanged(string value)
    {
        var keyId = value.Trim();
        if (keyId.Length > 0 && !IsKeyId(keyId))
        {
            KeyIdError = "A key ID has letters and digits only, such as 2X9R4HXF34.";
            return;
        }

        KeyIdError = null;
        var stored = _source.Current;
        if (stored.KeyId != keyId)
        {
            _source.Save(new AppStoreConnectSettings { IssuerId = stored.IssuerId, KeyId = keyId });
            Untested();
        }
    }

    [RelayCommand]
    private void ToggleForm() => IsFormOpen = !IsFormOpen;

    [RelayCommand]
    private void OpenKeysPage() => _commands?.OpenUrl(KeysPage);

    [RelayCommand]
    private void RemoveKey()
    {
        _source.RemoveKey();
        HasKey = false;
        TestFailed = false;
        TestResult = null;
        IsFormOpen = true;
        ShowKeyMessage("The key was removed from the keychain.", isError: false);
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        var credentials = _source.Credentials;
        if (credentials is null)
        {
            TestFailed = true;
            TestResult = HasKey ? "Enter the key ID first." : "Choose the key file first.";
            IsFormOpen = true;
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

    private void Untested()
    {
        TestFailed = false;
        TestResult = null;
        OnPropertyChanged(nameof(ConnectionText));
    }

    private static bool IsKeyId(string value) => value.Length > 0 && value.All(char.IsAsciiLetterOrDigit);
}
