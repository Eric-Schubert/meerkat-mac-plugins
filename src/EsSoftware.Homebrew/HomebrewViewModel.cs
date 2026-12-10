using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsSoftware.MacDev;
using Meerkat.Abstractions;

namespace EsSoftware.Homebrew;

public sealed partial class HomebrewViewModel : ObservableObject
{
    internal const string StartActionId = "start-service";
    internal const string StopActionId = "stop-service";
    internal const string RestartActionId = "restart-service";

    private static readonly TimeSpan ServiceInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan OutdatedInterval = TimeSpan.FromHours(6);

    internal static readonly Uri HomebrewPage = new("https://brew.sh");

    private readonly BrewClient _client;
    private readonly HomebrewSettingsSource? _settings;
    private readonly IOverlayCommands? _commands;
    private readonly TimeProvider _timeProvider;
    private readonly Poller _poller;
    private readonly SinceTracker _failedSince = new();
    private DateTimeOffset _outdatedCheckedAt = DateTimeOffset.MinValue;

    [ObservableProperty]
    private string? _problem;

    [ObservableProperty]
    private string? _outdatedText;

    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private bool _messageIsError;

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private bool _isMissing;

    [ObservableProperty]
    private string _checkedText = string.Empty;

    internal HomebrewViewModel(
        BrewClient client,
        IOverlayState overlayState,
        TimeProvider timeProvider,
        HomebrewSettingsSource? settings = null,
        IOverlayCommands? commands = null)
    {
        _client = client;
        _settings = settings;
        _commands = commands;
        _timeProvider = timeProvider;
        _poller = new Poller(overlayState, ServiceInterval, RefreshAsync);
        if (settings is not null)
        {
            settings.Changed += (_, _) =>
            {
                _outdatedCheckedAt = DateTimeOffset.MinValue;
                if (!settings.Current.ShowOutdated)
                {
                    OutdatedText = null;
                }

                _poller.RefreshNow();
            };
        }
    }

    public bool CanOpenHomebrewPage => _commands is not null;

    public event EventHandler? StatusChanged;

    public ObservableCollection<BrewServiceRow> Services { get; } = [];

    public WidgetStatus? Status { get; private set; }

    public IReadOnlyList<WidgetAlert> Alerts { get; private set; } = [];

    public IReadOnlyList<WidgetAction> Actions =>
    [
        .. ServiceAction(RestartActionId, "Restart Homebrew service", "restart", row => row.CanStop),
        .. ServiceAction(StartActionId, "Start Homebrew service", "start", row => row.CanStart),
        .. ServiceAction(StopActionId, "Stop Homebrew service", "stop", row => row.CanStop),
    ];

    internal TimeSpan SettleDelay { get; set; } = TimeSpan.FromSeconds(2);

    public void Start() => _poller.Start();

    public Task StopAsync() => _poller.StopAsync();

    internal async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (!_client.IsInstalled)
        {
            Problem = null;
            IsMissing = true;
            Apply([], new Dictionary<string, string?>());
            return;
        }

        try
        {
            var services = await _client.ServicesAsync(cancellationToken);
            var failed = services.Where(service => service.State == BrewServiceState.Failed).ToList();
            var logs = await Task.Run(
                () => failed.ToDictionary(service => service.Name, service => BrewLogs.Tail(BrewLogs.LogPath(service.File), 12)),
                cancellationToken);
            Problem = null;
            Apply(services, logs);
        }
        catch (Exception exception) when (exception is BrewException or TimeoutException or JsonException or Win32Exception)
        {
            Problem = $"Homebrew could not be asked: {exception.Message}";
            Status = new WidgetStatus("Brew", "unknown", WidgetSeverity.Warning);
            Alerts = [];
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }

        await RefreshOutdatedAsync(cancellationToken);
    }

    internal async Task<WidgetActionResult> RunServiceAsync(string verb, string name, CancellationToken cancellationToken)
    {
        var row = Services.FirstOrDefault(service => service.Name == name);
        if (row is null)
        {
            return WidgetActionResult.Failure($"{name} is not a Homebrew service on this Mac.");
        }

        if (row.RunsAsRoot)
        {
            return WidgetActionResult.Failure($"{name} runs as root", $"Use sudo brew services {verb} {name} in a terminal.");
        }

        row.IsBusy = true;
        try
        {
            var result = await _client.ServiceCommandAsync(verb, name, cancellationToken);
            if (!result.Succeeded)
            {
                return WidgetActionResult.Failure($"{name} could not be {Past(verb)}", result.Explain());
            }

            if (verb != "stop" && SettleDelay > TimeSpan.Zero)
            {
                await Task.Delay(SettleDelay, cancellationToken);
            }

            await RefreshAsync(cancellationToken);
            var after = Services.FirstOrDefault(service => service.Name == name);
            return verb != "stop" && after is { IsFailed: true }
                ? WidgetActionResult.Failure($"{name} failed right after it was {Past(verb)}", after.LogTail ?? after.StateText)
                : WidgetActionResult.Success($"{name} {Past(verb)}");
        }
        catch (Exception exception) when (exception is BrewException or TimeoutException or Win32Exception)
        {
            return WidgetActionResult.Failure($"{name} could not be {Past(verb)}", exception.Message);
        }
        finally
        {
            row.IsBusy = false;
        }
    }

    [RelayCommand]
    private void Refresh() => _poller.RefreshNow();

    [RelayCommand]
    private void OpenHomebrewPage() => _commands?.OpenUrl(HomebrewPage);

    [RelayCommand]
    private Task StartService(BrewServiceRow row) => RunFromPageAsync("start", row);

    [RelayCommand]
    private Task StopService(BrewServiceRow row) => RunFromPageAsync("stop", row);

    [RelayCommand]
    private Task RestartService(BrewServiceRow row) => RunFromPageAsync("restart", row);

    private async Task RunFromPageAsync(string verb, BrewServiceRow row)
    {
        Message = null;
        var result = await RunServiceAsync(verb, row.Name, CancellationToken.None);
        MessageIsError = !result.Succeeded;
        Message = result.Detail is null || result.Succeeded ? result.Message : $"{result.Message}: {result.Detail}";
    }

    private async Task RefreshOutdatedAsync(CancellationToken cancellationToken)
    {
        if (_settings is { Current.ShowOutdated: false })
        {
            OutdatedText = null;
            return;
        }

        var now = _timeProvider.GetUtcNow();
        if (now - _outdatedCheckedAt < OutdatedInterval)
        {
            return;
        }

        _outdatedCheckedAt = now;
        try
        {
            var outdated = await _client.OutdatedAsync(cancellationToken);
            OutdatedText = outdated.Count == 0
                ? "Every package is up to date"
                : $"{Format.Plural(outdated.Count, "package")} can be upgraded";
        }
        catch (Exception exception) when (exception is BrewException or TimeoutException or JsonException or Win32Exception)
        {
            OutdatedText = null;
        }
    }

    private void Apply(IReadOnlyList<BrewService> services, IReadOnlyDictionary<string, string?> logs)
    {
        var now = _timeProvider.GetLocalNow();
        var existing = Services.ToDictionary(row => row.Name, StringComparer.Ordinal);
        var rows = services
            .Select(service =>
            {
                var row = existing.TryGetValue(service.Name, out var known) ? known : new BrewServiceRow(service.Name);
                row.Apply(service, logs.TryGetValue(service.Name, out var log) ? log : null);
                return row;
            })
            .OrderBy(row => row.State)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!rows.SequenceEqual(Services))
        {
            Services.Clear();
            foreach (var row in rows)
            {
                Services.Add(row);
            }
        }

        var failed = rows.Where(row => row.IsFailed).ToList();
        var running = rows.Count(row => row.IsRunning);
        _failedSince.Retain(failed.Select(row => row.Name), now);

        Alerts = failed
            .Select(row => new WidgetAlert(
                WidgetSeverity.Error,
                $"{row.Name} has failed",
                row.ExitCode is int code ? $"The Homebrew service exited with code {code}." : "The Homebrew service is not running.",
                _failedSince.Since(row.Name, now))
            {
                Action = row.RunsAsRoot ? null : new WidgetAlertAction("Restart", RestartActionId, row.Name),
            })
            .ToList();

        Status = failed.Count > 0
            ? new WidgetStatus("Brew", $"{failed.Count} failed", WidgetSeverity.Error)
            : running > 0
                ? new WidgetStatus("Brew", $"{running} running", WidgetSeverity.Ok)
                : null;

        IsEmpty = rows.Count == 0 && Problem is null && !IsMissing;
        CheckedText = $"Checked {now:HH:mm}";
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private IEnumerable<WidgetAction> ServiceAction(string id, string title, string verb, Func<BrewServiceRow, bool> applies)
    {
        var targets = Services
            .Where(applies)
            .Select(row => new WidgetActionTarget(
                row.Name,
                row.Name,
                row.StateText,
                row.IsFailed ? WidgetSeverity.Error : null,
                row.RunsAsRoot ? "Runs as root; use sudo brew services in a terminal" : null))
            .ToList();
        if (targets.Count == 0)
        {
            yield break;
        }

        yield return new WidgetAction
        {
            Id = id,
            Title = title,
            TargetPrompt = "Which service?",
            Targets = () => [new WidgetActionTargetGroup("Homebrew services", targets)],
            Run = (target, cancellationToken) => target is null
                ? Task.FromResult(WidgetActionResult.Failure("No service was chosen."))
                : RunServiceAsync(verb, target.Id, cancellationToken),
        };
    }

    private static string Past(string verb) => verb switch
    {
        "stop" => "stopped",
        "restart" => "restarted",
        _ => "started",
    };
}

public sealed partial class BrewServiceRow(string name) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsFailed), nameof(CanStart), nameof(CanStop))]
    private BrewServiceState _state;

    [ObservableProperty]
    private string _stateText = string.Empty;

    [ObservableProperty]
    private string? _logTail;

    [ObservableProperty]
    private bool _isBusy;

    public string Name { get; } = name;

    public int? ExitCode { get; private set; }

    public bool RunsAsRoot { get; private set; }

    public bool IsRunning => State == BrewServiceState.Running;

    public bool IsFailed => State == BrewServiceState.Failed;

    public bool CanStart => State is BrewServiceState.Stopped or BrewServiceState.NotStarted or BrewServiceState.Unknown;

    public bool CanStop => State is BrewServiceState.Running or BrewServiceState.Failed or BrewServiceState.Scheduled;

    internal void Apply(BrewService service, string? logTail)
    {
        State = service.State;
        ExitCode = service.ExitCode;
        RunsAsRoot = service.RunsAsRoot;
        LogTail = service.State == BrewServiceState.Failed ? logTail : null;
        var owner = service.RunsAsRoot ? " · as root" : string.Empty;
        StateText = service.State switch
        {
            BrewServiceState.Running => service.Pid is int pid ? $"running · PID {pid}{owner}" : $"running{owner}",
            BrewServiceState.Failed => service.ExitCode is int code ? $"failed · exit code {code}{owner}" : $"failed{owner}",
            BrewServiceState.Scheduled => $"scheduled{owner}",
            BrewServiceState.Stopped => "stopped",
            BrewServiceState.NotStarted => "not started",
            _ => service.Status,
        };
    }
}
