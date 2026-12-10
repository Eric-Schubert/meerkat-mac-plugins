using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsSoftware.MacDev;
using Meerkat.Abstractions;

namespace EsSoftware.AppStoreConnect;

public sealed partial class AppStoreConnectViewModel : ObservableObject
{
    internal const string OpenActionId = "open-in-app-store-connect";
    internal const string CheckActionId = "check-app-store-connect";
    internal const string StatusLabel = "ASC";

    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan MinimumGap = TimeSpan.FromMinutes(2);
    internal static readonly TimeSpan RateLimitPause = TimeSpan.FromMinutes(30);

    private readonly AscClient _client;
    private readonly AscSettingsSource _settings;
    private readonly IOverlayCommands _commands;
    private readonly TimeProvider _timeProvider;
    private readonly Poller _poller;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SinceTracker _since = new();
    private AscSnapshot? _snapshot;
    private DateTimeOffset? _checkedAt;
    private DateTimeOffset _lastAttempt = DateTimeOffset.MinValue;
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;
    private int _generation;
    private bool _forceNext;

    [ObservableProperty]
    private bool _isSetUp;

    [ObservableProperty]
    private string? _problem;

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private string _checkedText = string.Empty;

    [ObservableProperty]
    private string? _summaryText;

    internal AppStoreConnectViewModel(
        AscClient client,
        AscSettingsSource settings,
        IOverlayCommands commands,
        IOverlayState overlayState,
        TimeProvider timeProvider)
    {
        _client = client;
        _settings = settings;
        _commands = commands;
        _timeProvider = timeProvider;
        _poller = new Poller(overlayState, Interval, RefreshAsync);
        _isSetUp = settings.Credentials is not null;
        settings.Changed += OnSettingsChanged;
    }

    public event EventHandler? StatusChanged;

    public ObservableCollection<AscAppRow> Apps { get; } = [];

    public WidgetStatus? Status { get; private set; }

    public IReadOnlyList<WidgetAlert> Alerts { get; private set; } = [];

    public IReadOnlyList<WidgetAction> Actions => [.. CheckAction(), .. OpenAction()];

    public void Start() => _poller.Start();

    public Task StopAsync() => _poller.StopAsync();

    internal async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var forced = _forceNext;
        _forceNext = false;
        await CheckAsync(forced, cancellationToken);
    }

    internal Task<bool> CheckNowAsync(CancellationToken cancellationToken) => CheckAsync(forced: true, cancellationToken);

    private async Task<bool> CheckAsync(bool forced, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var credentials = _settings.Credentials;
            if (credentials is null)
            {
                ShowNotSetUp();
                return false;
            }

            IsSetUp = true;
            var now = _timeProvider.GetUtcNow();
            if (!forced && (now < _pausedUntil || now - _lastAttempt < MinimumGap))
            {
                return Problem is null;
            }

            _lastAttempt = now;
            var generation = _generation;
            try
            {
                var snapshot = await _client.ReadAsync(credentials, cancellationToken);
                if (generation != _generation)
                {
                    return false;
                }

                _snapshot = snapshot;
                _checkedAt = _timeProvider.GetUtcNow();
                _pausedUntil = DateTimeOffset.MinValue;
                Problem = null;
                Apply();
                return true;
            }
            catch (AscException exception)
            {
                if (generation == _generation)
                {
                    Fail(exception);
                }

                return false;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    [RelayCommand]
    private void Refresh()
    {
        _forceNext = true;
        _poller.RefreshNow();
    }

    [RelayCommand]
    private void OpenSettings() => _commands.OpenSettings();

    [RelayCommand]
    private void OpenApp(AscAppRow? row) => _commands.OpenUrl(row is null ? new Uri("https://appstoreconnect.apple.com/apps") : AscClient.AppPage(row.Id));

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        _generation++;
        _snapshot = null;
        _checkedAt = null;
        _lastAttempt = DateTimeOffset.MinValue;
        _pausedUntil = DateTimeOffset.MinValue;
        Apps.Clear();
        Problem = null;
        IsEmpty = false;
        SummaryText = null;
        CheckedText = string.Empty;
        IsSetUp = _settings.Credentials is not null;
        Status = null;
        Alerts = [];
        StatusChanged?.Invoke(this, EventArgs.Empty);
        _forceNext = true;
        _poller.RefreshNow();
    }

    private void ShowNotSetUp()
    {
        var changed = Status is not null || Alerts.Count > 0;
        IsSetUp = false;
        Problem = null;
        IsEmpty = false;
        SummaryText = null;
        Apps.Clear();
        Status = null;
        Alerts = [];
        if (changed)
        {
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Fail(AscException exception)
    {
        if (exception.IsRefusal)
        {
            Problem = exception.Message;
            Status = new WidgetStatus(StatusLabel, exception.Failure == AscFailure.KeyUnusable ? "key unusable" : "key refused", WidgetSeverity.Warning);
            Alerts = [];
            _since.Retain([], _timeProvider.GetUtcNow());
        }
        else if (exception.Failure == AscFailure.RateLimited)
        {
            _pausedUntil = exception.RetryAt ?? _timeProvider.GetUtcNow() + RateLimitPause;
            Problem = $"App Store Connect asked to slow down. The next check is at {Local(_pausedUntil):HH:mm}.";
            if (_snapshot is null)
            {
                Status = new WidgetStatus(StatusLabel, "paused", WidgetSeverity.Warning);
            }
        }
        else
        {
            Problem = _checkedAt is { } checkedAt
                ? $"{exception.Message} This is what it said at {Local(checkedAt):HH:mm}."
                : exception.Message;
            if (_snapshot is null)
            {
                Status = new WidgetStatus(StatusLabel, "unreachable", WidgetSeverity.Warning);
                Alerts = [];
            }
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Apply()
    {
        var snapshot = _snapshot!;
        var now = _timeProvider.GetUtcNow();
        var reviewed = snapshot.Apps.Select(report => AscReview.Review(report, now)).ToList();
        var findings = reviewed.SelectMany(entry => entry.Findings).ToList();

        Apps.Clear();
        foreach (var row in reviewed
            .Select(entry => entry.Row)
            .OrderBy(row => row.Severity switch
            {
                WidgetSeverity.Error => 0,
                WidgetSeverity.Warning => 1,
                _ => 2,
            })
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase))
        {
            Apps.Add(row);
        }

        _since.Retain(findings.Select(finding => finding.Key), now);
        Alerts =
        [
            .. findings
                .OrderByDescending(finding => finding.Severity)
                .Select(finding => new WidgetAlert(finding.Severity, finding.Title, finding.Detail, _since.Since(finding.Key, now))
                {
                    Action = new WidgetAlertAction("Open", OpenActionId, finding.AppId),
                }),
        ];

        var errors = findings.Where(finding => finding.Severity == WidgetSeverity.Error).ToList();
        var warnings = findings.Where(finding => finding.Severity == WidgetSeverity.Warning).ToList();
        var inReview = snapshot.Apps.Sum(report => AscReview.NewestPerPlatform(report.Versions).Count(AscReview.IsInReview));
        Status = errors.Count > 0
            ? new WidgetStatus(StatusLabel, AscReview.Summary(errors), WidgetSeverity.Error)
            : warnings.Count > 0
                ? new WidgetStatus(StatusLabel, AscReview.Summary(warnings), WidgetSeverity.Warning)
                : new WidgetStatus(
                    StatusLabel,
                    inReview switch
                    {
                        0 => Format.Plural(snapshot.Apps.Count, "app"),
                        1 => "in review",
                        _ => $"{inReview} in review",
                    },
                    WidgetSeverity.Ok);

        IsEmpty = snapshot.Apps.Count == 0;
        SummaryText = snapshot.Apps.Count == 0 ? null : Format.Plural(snapshot.Apps.Count, "app");
        CheckedText = $"Checked {Local(_checkedAt ?? now):HH:mm}";
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private DateTimeOffset Local(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, _timeProvider.LocalTimeZone);

    private IEnumerable<WidgetAction> CheckAction()
    {
        if (!IsSetUp)
        {
            yield break;
        }

        yield return new WidgetAction
        {
            Id = CheckActionId,
            Title = "Check App Store Connect now",
            Hint = CheckedText.Length > 0 ? CheckedText : null,
            Run = async (_, cancellationToken) => await CheckNowAsync(cancellationToken)
                ? WidgetActionResult.Success($"App Store Connect checked: {Status?.Summary}")
                : WidgetActionResult.Failure("App Store Connect could not be checked", Problem),
        };
    }

    private IEnumerable<WidgetAction> OpenAction()
    {
        var targets = Apps
            .Select(row => new WidgetActionTarget(row.Id, row.Name, row.Hint, row.Severity is WidgetSeverity.Ok ? null : row.Severity))
            .ToList();
        if (targets.Count == 0)
        {
            yield break;
        }

        yield return new WidgetAction
        {
            Id = OpenActionId,
            Title = "Open in App Store Connect",
            TargetPrompt = "Which app?",
            Targets = () => [new WidgetActionTargetGroup("Apps", targets)],
            Run = (target, _) =>
            {
                _commands.OpenUrl(target is null ? new Uri("https://appstoreconnect.apple.com/apps") : AscClient.AppPage(target.Id));
                return Task.FromResult(WidgetActionResult.Done);
            },
        };
    }
}
