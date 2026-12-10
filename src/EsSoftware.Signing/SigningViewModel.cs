using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsSoftware.MacDev;
using Meerkat.Abstractions;

namespace EsSoftware.Signing;

public sealed partial class SigningViewModel : ObservableObject
{
    internal const string PortalActionId = "open-developer-portal";
    internal const string TrashActionId = "trash-expired-profiles";
    internal const string StatusLabel = "Signing";

    internal static readonly Uri PortalUrl = new("https://developer.apple.com/account/resources/certificates/list");

    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly KeychainClient _keychain;
    private readonly ProvisioningProfiles _profiles;
    private readonly SigningSettingsSource _settings;
    private readonly IOverlayCommands _commands;
    private readonly TimeProvider _timeProvider;
    private readonly Poller _poller;
    private readonly SinceTracker _since = new();
    private IReadOnlyList<SigningCertificate> _certificateList = [];
    private IReadOnlyList<ProvisioningProfile> _profileList = [];
    private bool _scanned;

    [ObservableProperty]
    private string? _problem;

    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private bool _messageIsError;

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _checkedText = string.Empty;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    [ObservableProperty]
    private string? _trashText;

    internal SigningViewModel(
        KeychainClient keychain,
        ProvisioningProfiles profiles,
        SigningSettingsSource settings,
        IOverlayCommands commands,
        IOverlayState overlayState,
        TimeProvider timeProvider)
    {
        _keychain = keychain;
        _profiles = profiles;
        _settings = settings;
        _commands = commands;
        _timeProvider = timeProvider;
        _poller = new Poller(overlayState, Interval, RefreshAsync);
        _settings.Changed += OnSettingsChanged;
    }

    public event EventHandler? StatusChanged;

    public ObservableCollection<SigningRow> Certificates { get; } = [];

    public ObservableCollection<SigningRow> Profiles { get; } = [];

    public WidgetStatus? Status { get; private set; }

    public IReadOnlyList<WidgetAlert> Alerts { get; private set; } = [];

    public IReadOnlyList<WidgetAction> Actions =>
    [
        new()
        {
            Id = PortalActionId,
            Title = "Open certificates in the developer portal",
            Run = (_, _) =>
            {
                _commands.OpenUrl(PortalUrl);
                return Task.FromResult(WidgetActionResult.Done);
            },
        },
        .. TrashAction(),
    ];

    public void Start() => _poller.Start();

    public Task StopAsync() => _poller.StopAsync();

    internal async Task RefreshAsync(CancellationToken cancellationToken)
    {
        string? problem = null;
        try
        {
            _certificateList = await _keychain.CertificatesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is KeychainException or TimeoutException or Win32Exception)
        {
            problem = $"The keychain could not be read: {exception.Message}";
        }

        _profileList = await Task.Run(_profiles.Read, cancellationToken);
        Problem = problem;
        _scanned = true;
        Apply();
    }

    internal WidgetActionConfirmation? ConfirmTrash()
    {
        var count = ExpiredProfiles().Count;
        return count == 0
            ? null
            : new WidgetActionConfirmation(
                $"Move {Format.Plural(count, "expired provisioning profile")} to the Trash?",
                "You can put them back from the Trash.",
                "Move to Trash");
    }

    internal async Task<WidgetActionResult> MoveExpiredProfilesAsync(CancellationToken cancellationToken)
    {
        var expired = ExpiredProfiles();
        if (expired.Count == 0)
        {
            return WidgetActionResult.Success("No provisioning profile has expired");
        }

        IsBusy = true;
        try
        {
            var files = expired.SelectMany(profile => profile.Files).ToList();
            var result = await Task.Run(() => _profiles.MoveToTrash(files), cancellationToken);
            _profileList = await Task.Run(_profiles.Read, cancellationToken);
            Apply();
            return result.Failures.Count == 0
                ? WidgetActionResult.Success($"Moved {Format.Plural(expired.Count, "provisioning profile")} to the Trash")
                : WidgetActionResult.Failure(
                    $"{Format.Plural(result.Failures.Count, "file")} could not be moved to the Trash",
                    string.Join(Environment.NewLine, result.Failures.Take(6)));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Refresh() => _poller.RefreshNow();

    [RelayCommand]
    private void OpenPortal() => _commands.OpenUrl(PortalUrl);

    [RelayCommand]
    private async Task MoveExpiredProfiles()
    {
        Message = null;
        var result = await MoveExpiredProfilesAsync(CancellationToken.None);
        MessageIsError = !result.Succeeded;
        Message = result.Detail is null || result.Succeeded ? result.Message : $"{result.Message}: {result.Detail}";
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (_scanned)
        {
            Apply();
        }
    }

    private List<ProvisioningProfile> ExpiredProfiles()
    {
        var now = _timeProvider.GetUtcNow();
        return _profileList.Where(profile => profile.Expires <= now).ToList();
    }

    private IEnumerable<WidgetAction> TrashAction()
    {
        var count = ExpiredProfiles().Count;
        if (count == 0)
        {
            yield break;
        }

        yield return new WidgetAction
        {
            Id = TrashActionId,
            Title = "Move expired provisioning profiles to the Trash",
            Hint = $"{count} expired",
            Confirm = _ => ConfirmTrash(),
            Run = (_, cancellationToken) => MoveExpiredProfilesAsync(cancellationToken),
        };
    }

    private void Apply()
    {
        var now = _timeProvider.GetUtcNow();
        var warnDays = _settings.WarnDays;
        var certificates = Expiry.Judge(_certificateList, now, warnDays);
        var profiles = Expiry.Judge(_profileList, now, warnDays);

        Replace(Certificates, certificates.Select(judged => SigningRow.For(judged, now)));
        Replace(Profiles, profiles.Select(judged => SigningRow.For(judged, now)));

        var drafts = certificates.Where(judged => judged.Decides && judged.IsProblem).Select(judged => CertificateAlert(judged, now))
            .Concat(profiles.Where(judged => judged.Decides && judged.IsProblem).Select(judged => ProfileAlert(judged, now)))
            .OrderByDescending(draft => draft.Severity)
            .ThenBy(draft => draft.Expires)
            .ToList();
        _since.Retain(drafts.Select(draft => draft.Key), now);
        Alerts = drafts
            .Select(draft => new WidgetAlert(draft.Severity, draft.Title, draft.Detail, _since.Since(draft.Key, now), draft.Prominent) { Action = draft.Action })
            .ToList();

        Status = StatusOf(
            certificates.Where(judged => judged.Decides).Select(judged => (judged.State, judged.Item.Expires))
                .Concat(profiles.Where(judged => judged.Decides).Select(judged => (judged.State, judged.Item.Expires)))
                .ToList(),
            now);

        var expired = ExpiredProfiles().Count;
        TrashText = expired == 0 ? null : $"Move {expired} expired to Trash";
        var found = Certificates.Count + Profiles.Count > 0;
        SummaryText = found ? $"{Format.Plural(Certificates.Count, "certificate")} · {Format.Plural(Profiles.Count, "provisioning profile")}" : string.Empty;
        IsEmpty = !found && Problem is null;
        CheckedText = $"Checked {_timeProvider.GetLocalNow():HH:mm}";
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private static WidgetStatus? StatusOf(List<(ExpiryState State, DateTimeOffset Expires)> deciding, DateTimeOffset now)
    {
        if (deciding.Count == 0)
        {
            return null;
        }

        var broken = deciding.Where(item => item.State is ExpiryState.Expired or ExpiryState.Revoked).ToList();
        if (broken.Count > 0)
        {
            var word = broken.TrueForAll(item => item.State == ExpiryState.Expired) ? "expired" : "invalid";
            return new WidgetStatus(StatusLabel, $"{broken.Count} {word}", WidgetSeverity.Error);
        }

        var next = deciding.MinBy(item => item.Expires);
        return new WidgetStatus(StatusLabel, Format.Span(next.Expires - now), Expiry.SeverityOf(next.State) ?? WidgetSeverity.Ok);
    }

    private static AlertDraft CertificateAlert(Judged<SigningCertificate> judged, DateTimeOffset now)
    {
        var certificate = judged.Item;
        var name = $"{certificate.Kind} certificate for {certificate.Subject}";
        var key = $"certificate|{certificate.GroupKey}";
        var action = new WidgetAlertAction("Open portal", PortalActionId);
        return judged.State switch
        {
            ExpiryState.Expired => new AlertDraft(
                $"{key}|expired",
                WidgetSeverity.Error,
                false,
                $"{name} has expired",
                $"It expired on {Format.Date(certificate.Expires)}. Create a new one in the developer portal.",
                action,
                certificate.Expires),
            ExpiryState.Revoked => new AlertDraft(
                $"{key}|revoked",
                WidgetSeverity.Error,
                false,
                $"{name} was revoked",
                "Xcode can no longer sign with it. Create a new one in the developer portal.",
                action,
                certificate.Expires),
            _ => new AlertDraft(
                $"{key}|soon",
                WidgetSeverity.Warning,
                judged.State == ExpiryState.Urgent,
                $"{name} expires soon",
                $"It expires on {Format.Date(certificate.Expires)}, {Format.Relative(certificate.Expires, now)}. Create a new one in the developer portal before then.",
                action,
                certificate.Expires),
        };
    }

    private static AlertDraft ProfileAlert(Judged<ProvisioningProfile> judged, DateTimeOffset now)
    {
        var profile = judged.Item;
        var key = $"profile|{profile.GroupKey}";
        return judged.State == ExpiryState.Expired
            ? new AlertDraft(
                $"{key}|expired",
                WidgetSeverity.Error,
                false,
                $"Provisioning profile {profile.Name} has expired",
                $"{profile.KindText} profile for {profile.BundleId}, expired on {Format.Date(profile.Expires)}. Make a new one, or move the expired profiles to the Trash.",
                new WidgetAlertAction("Move to Trash", TrashActionId),
                profile.Expires)
            : new AlertDraft(
                $"{key}|soon",
                WidgetSeverity.Warning,
                judged.State == ExpiryState.Urgent,
                $"Provisioning profile {profile.Name} expires soon",
                $"{profile.KindText} profile for {profile.BundleId}, expires on {Format.Date(profile.Expires)}, {Format.Relative(profile.Expires, now)}.",
                null,
                profile.Expires);
    }

    private static void Replace(ObservableCollection<SigningRow> collection, IEnumerable<SigningRow> rows)
    {
        var list = rows.ToList();
        if (list.SequenceEqual(collection))
        {
            return;
        }

        collection.Clear();
        foreach (var row in list)
        {
            collection.Add(row);
        }
    }

    private sealed record AlertDraft(
        string Key,
        WidgetSeverity Severity,
        bool Prominent,
        string Title,
        string Detail,
        WidgetAlertAction? Action,
        DateTimeOffset Expires);
}

public sealed record SigningRow(
    string Key,
    string Title,
    string Subtitle,
    string? Note,
    string DateText,
    string RelativeText,
    bool IsError,
    bool IsWarning,
    bool IsFine,
    bool IsMuted)
{
    internal static SigningRow For(Judged<SigningCertificate> judged, DateTimeOffset now)
    {
        var certificate = judged.Item;
        var team = certificate.TeamName.Length == 0 ? certificate.TeamId : $"{certificate.TeamName} ({certificate.TeamId})";
        return Create(certificate.Sha1, certificate.Kind, $"{certificate.Holder} · {team}", certificate.Note, judged, now);
    }

    internal static SigningRow For(Judged<ProvisioningProfile> judged, DateTimeOffset now)
    {
        var profile = judged.Item;
        return Create(profile.Uuid, profile.Name, $"{profile.KindText} · {profile.BundleId} · {profile.Team}", null, judged, now);
    }

    private static SigningRow Create<T>(string key, string title, string subtitle, string? note, Judged<T> judged, DateTimeOffset now)
        where T : IExpiring
    {
        var expires = judged.Item.Expires;
        var when = expires <= now ? $"expired {Format.Span(now - expires)} ago" : $"in {Format.Span(expires - now)}";
        var relative = judged.State switch
        {
            ExpiryState.Revoked => "revoked",
            ExpiryState.Replaced => judged.Item.IsRevoked ? "replaced · revoked" : $"replaced · {when}",
            _ => when,
        };
        var severity = judged.Severity;
        return new SigningRow(
            key,
            title,
            subtitle,
            note,
            Format.Date(expires),
            relative,
            severity == WidgetSeverity.Error,
            severity == WidgetSeverity.Warning,
            judged.State == ExpiryState.Fine,
            judged.State == ExpiryState.Replaced);
    }
}
