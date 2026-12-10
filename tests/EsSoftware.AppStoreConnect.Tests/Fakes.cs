using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EsSoftware.MacDev.Tests;
using Meerkat.Abstractions;
using Meerkat.Abstractions.Accounts;

namespace EsSoftware.AppStoreConnect.Tests;

internal sealed class FakeAppStoreConnect : HttpMessageHandler
{
    private const string NotFound = """
        {"errors":[{"id":"a1b2","status":"404","code":"NOT_FOUND","title":"The specified resource does not exist","detail":"There is no resource of type 'ciProducts' with id 'x'"}]}
        """;

    private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

    public List<(string Url, string? Authorization)> Requests { get; } = [];

    public Exception? Failure { get; set; }

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public FakeAppStoreConnect On(string urlStart, string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        _routes[urlStart] = () => Json(body, status);
        return this;
    }

    public FakeAppStoreConnect On(string urlStart, Func<HttpResponseMessage> answer)
    {
        _routes[urlStart] = answer;
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
        Requests.Add((url, request.Headers.Authorization?.ToString()));
        if (Failure is { } failure)
        {
            throw failure;
        }

        var route = _routes
            .Where(entry => url.StartsWith(entry.Key, StringComparison.Ordinal))
            .OrderByDescending(entry => entry.Key.Length)
            .Select(entry => entry.Value)
            .FirstOrDefault();
        return Task.FromResult(route is null ? Json(NotFound, HttpStatusCode.NotFound) : route());
    }
}

internal sealed class FakeSecretStore : IWidgetSecretStore
{
    public Dictionary<string, string> Secrets { get; } = new(StringComparer.Ordinal);

    public string? Read(string key) => Secrets.TryGetValue(key, out var secret) ? secret : null;

    public void Write(string key, string secret) => Secrets[key] = secret;

    public void Delete(string key) => Secrets.Remove(key);
}

internal sealed class FakeAccounts : IMeerkatAccounts
{
    private readonly List<Account> _accounts = [];
    private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);

    public event EventHandler? Changed;

    public IReadOnlyList<string?> Used { get; private set; } = [];

    public string? UsedBy { get; private set; }

    public string? AddError { get; set; }

    public IReadOnlyList<Account> All() => [.. _accounts];

    public AccountCredentials? Read(string? accountId) =>
        _accounts.FirstOrDefault(account => account.Id == accountId) is { } account && _secrets.TryGetValue(account.Id, out var secret)
            ? new AccountCredentials(account.Kind, secret, account.Ids)
            : null;

    public AccountAddResult Add(AccountDraft draft)
    {
        if (AddError is { } error)
        {
            return AccountAddResult.Failed(error);
        }

        var account = new Account($"account-{_accounts.Count + 1}", draft.Name) { Kind = draft.Kind, Ids = draft.Ids, IdLabels = draft.IdLabels };
        _accounts.Add(account);
        _secrets[account.Id] = draft.Secret;
        Changed?.Invoke(this, EventArgs.Empty);
        return AccountAddResult.Added(account);
    }

    public void Uses(IEnumerable<string?> accountIds, string? by = null)
    {
        Used = [.. accountIds];
        UsedBy = by;
    }

    public void Remove(string accountId)
    {
        _accounts.RemoveAll(account => account.Id == accountId);
        _secrets.Remove(accountId);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void LoseSecret(string accountId)
    {
        _secrets.Remove(accountId);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class FakeSettingsStore : IWidgetSettingsStore
{
    public Dictionary<string, string> Stored { get; } = new(StringComparer.Ordinal);

    public event EventHandler? Reloaded;

    public T Load<T>(string widgetId)
        where T : class, new() =>
        Stored.TryGetValue(widgetId, out var json) ? JsonSerializer.Deserialize<T>(json) ?? new T() : new T();

    public void Save<T>(string widgetId, T settings)
        where T : class =>
        Stored[widgetId] = JsonSerializer.Serialize(settings);

    public void Reload() => Reloaded?.Invoke(this, EventArgs.Empty);
}

internal sealed class FakeCommands : IOverlayCommands
{
    public List<Uri> Opened { get; } = [];

    public int SettingsOpened { get; private set; }

    public void OpenSettings() => SettingsOpened++;

    public void OpenUrl(Uri url) => Opened.Add(url);
}

internal sealed class Harness : IDisposable
{
    public const string IssuerId = "57246542-96fe-1a63-e053-0824d011072a";
    public const string KeyId = "2X9R4HXF34";

    private readonly HttpClient _http;

    public Harness(bool setUp = true)
    {
        Time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero));
        _http = new HttpClient(Server) { Timeout = TimeSpan.FromSeconds(30) };
        Client = new AscClient(_http, Time);
        if (setUp)
        {
            AccountId = AddAccount(KeyId).Id;
            SettingsStore.Save(AscSettingsSource.WidgetId, new AppStoreConnectSettings { AccountId = AccountId });
        }

        Settings = new AscSettingsSource(SettingsStore, Secrets, Accounts);
        Settings.Start();
        ViewModel = new AppStoreConnectViewModel(Client, Settings, Commands, new FakeOverlayState(), Time);
    }

    public ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public FakeAppStoreConnect Server { get; } = new();

    public FakeSecretStore Secrets { get; } = new();

    public FakeAccounts Accounts { get; } = new();

    public string? AccountId { get; }

    public FakeSettingsStore SettingsStore { get; } = new();

    public FakeCommands Commands { get; } = new();

    public FakeTimeProvider Time { get; }

    public AscClient Client { get; }

    public AscSettingsSource Settings { get; }

    public AppStoreConnectViewModel ViewModel { get; }

    public AscWidgetSettings CreateSettings() => new(Settings, Client);

    public WidgetAccountOption AccountOption() => CreateSettings().Options.OfType<WidgetAccountOption>().Single();

    public Account AddAccount(string keyId, string name = "Acme team key") =>
        Accounts.Add(new AccountDraft
        {
            Name = name,
            Kind = AccountKind.KeyFile,
            Secret = Key.ExportPkcs8PrivateKeyPem(),
            Ids = [IssuerId, keyId],
            IdLabels = AscSettingsSource.IdLabels,
        }).Account!;

    public async Task RefreshAsync(TimeSpan? after = null)
    {
        Time.Now += after ?? AppStoreConnectViewModel.Interval;
        await ViewModel.RefreshAsync(CancellationToken.None);
    }

    public void Dispose()
    {
        _http.Dispose();
        Server.Dispose();
        Key.Dispose();
    }
}

