using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsSoftware.MacDev;
using Meerkat.Abstractions;

namespace EsSoftware.Ports;

public sealed partial class PortsViewModel : ObservableObject
{
    internal const string FreeActionId = "free-port";
    internal const string OpenActionId = "open-port";
    internal const int GroupFrom = 3;

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(20);

    private readonly PortScanner _scanner;
    private readonly PortsSettingsSource _settings;
    private readonly IOverlayCommands _commands;
    private readonly TimeProvider _timeProvider;
    private readonly Poller _poller;
    private readonly SinceTracker _missingSince = new();
    private IReadOnlyList<Listener> _listeners = [];
    private DateTimeOffset _messageAt;

    [ObservableProperty]
    private string? _problem;

    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private bool _messageIsError;

    [ObservableProperty]
    private string _checkedText = string.Empty;

    [ObservableProperty]
    private string? _hiddenText;

    [ObservableProperty]
    private bool _isEmpty;

    internal PortsViewModel(PortScanner scanner, PortsSettingsSource settings, IOverlayState overlayState, IOverlayCommands commands, TimeProvider timeProvider)
    {
        _scanner = scanner;
        _settings = settings;
        _commands = commands;
        _timeProvider = timeProvider;
        _poller = new Poller(overlayState, Interval, RefreshAsync);
        _settings.Changed += (_, _) => Apply();
    }

    public event EventHandler? StatusChanged;

    public ObservableCollection<ListenerRow> Listeners { get; } = [];

    public ObservableCollection<WatchedPort> Missing { get; } = [];

    public WidgetStatus? Status { get; private set; }

    public IReadOnlyList<WidgetAlert> Alerts { get; private set; } = [];

    public string ShowAllText => $"Show ports {Number(_scanner.HandedOut.First)} to {Number(_scanner.HandedOut.Last)}";

    public bool ShowAll
    {
        get => _settings.Current.ShowAll;
        set
        {
            if (value != _settings.Current.ShowAll)
            {
                _settings.Update(new PortsSettings { Watched = _settings.Current.Watched, ShowAll = value });
                OnPropertyChanged();
            }
        }
    }

    public IReadOnlyList<WidgetAction> Actions => _listeners.Count == 0
        ? []
        :
        [
            new WidgetAction
            {
                Id = FreeActionId,
                Title = "Free a port",
                TargetPrompt = "Which port?",
                Targets = () => [new WidgetActionTargetGroup("Listening ports", _listeners.Select(listener => Target(listener, listener.Pid == Environment.ProcessId ? "This is Meerkat" : listener.IsSystem ? "Part of Windows or a service" : listener.IsKnown ? null : "Belongs to another user")).ToList())],
                Confirm = target => Find(target) is { } listener
                    ? new WidgetActionConfirmation(
                        $"Stop {listener.Command} on port {Number(listener.Port)}?",
                        "It is asked to quit, and ended if it still runs after 3 seconds. What it has not saved is lost.",
                        "Stop")
                    : null,
                Run = (target, cancellationToken) => Find(target) is { } listener
                    ? FreeAsync(listener.Port, listener.Pid, cancellationToken)
                    : Task.FromResult(WidgetActionResult.Failure("That port is no longer taken.")),
            },
            new WidgetAction
            {
                Id = OpenActionId,
                Title = "Open a local port in the browser",
                TargetPrompt = "Which port?",
                Targets = () => [new WidgetActionTargetGroup("Listening ports", _listeners.Select(listener => Target(listener, null)).ToList())],
                Run = (target, _) =>
                {
                    if (Find(target) is not { } listener)
                    {
                        return Task.FromResult(WidgetActionResult.Failure("That port is no longer taken."));
                    }

                    _commands.OpenUrl(Url(listener.Port));
                    return Task.FromResult(WidgetActionResult.Done);
                },
            },
        ];

    internal TimeSpan StopPollDelay { get; set; } = TimeSpan.FromMilliseconds(250);

    public void Start() => _poller.Start();

    public Task StopAsync() => _poller.StopAsync();

    internal async Task RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            _listeners = await _scanner.ListenersAsync(cancellationToken);
            Problem = null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or TimeoutException or Win32Exception)
        {
            Problem = $"The ports could not be read: {exception.Message}";
        }

        var now = _timeProvider.GetLocalNow();
        if (Message is not null && now - _messageAt >= Interval)
        {
            Message = null;
        }

        CheckedText = $"Checked {now:HH:mm}";
        Apply();
    }

    internal async Task<WidgetActionResult> FreeAsync(int port, int pid, CancellationToken cancellationToken)
    {
        if (pid == Environment.ProcessId)
        {
            return WidgetActionResult.Failure("Meerkat does not stop itself.");
        }

        if (pid == Listener.UnknownPid)
        {
            return WidgetActionResult.Failure("The program belongs to another user", "The system does not say which one it is, so Meerkat cannot stop it.");
        }

        var current = await _scanner.ListenersAsync(cancellationToken);
        var listener = current.FirstOrDefault(found => found.Port == port && found.Pid == pid);
        if (listener is null)
        {
            await RefreshAsync(cancellationToken);
            return WidgetActionResult.Success($"Port {Number(port)} is free already");
        }

        if (listener.IsSystem)
        {
            return WidgetActionResult.Failure($"{listener.Command} is part of Windows or a service", "Meerkat leaves those alone. Stop a service in the Services app.");
        }

        var row = Listeners.FirstOrDefault(found => found.Port == port && found.Pid == pid);
        if (row is not null)
        {
            row.IsBusy = true;
        }

        try
        {
            var asked = await _scanner.AskToQuitAsync(pid, cancellationToken);
            if (!asked.Succeeded)
            {
                return WidgetActionResult.Failure($"{listener.Command} could not be stopped", asked.Explain());
            }

            for (var waited = TimeSpan.Zero;
                 waited < TimeSpan.FromSeconds(3) && StopPollDelay > TimeSpan.Zero && await _scanner.IsAliveAsync(pid, cancellationToken);
                 waited += StopPollDelay)
            {
                await Task.Delay(StopPollDelay, cancellationToken);
            }

            if (await _scanner.IsAliveAsync(pid, cancellationToken))
            {
                var killed = await _scanner.EndAsync(pid, cancellationToken);
                if (!killed.Succeeded)
                {
                    return WidgetActionResult.Failure($"{listener.Command} could not be ended", killed.Explain());
                }
            }

            await RefreshAsync(cancellationToken);
            var still = _listeners.FirstOrDefault(found => found.Port == port);
            return still is null
                ? WidgetActionResult.Success($"Port {Number(port)} is free")
                : WidgetActionResult.Failure($"Port {Number(port)} is still taken", $"{still.Command} (PID {Number(still.Pid)}) listens on it now.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or TimeoutException or Win32Exception)
        {
            return WidgetActionResult.Failure($"{listener.Command} could not be stopped", exception.Message);
        }
        finally
        {
            if (row is not null)
            {
                row.IsBusy = false;
            }
        }
    }

    [RelayCommand]
    private void Refresh() => _poller.RefreshNow();

    [RelayCommand]
    private void Open(ListenerRow row) => _commands.OpenUrl(Url(row.Port));

    [RelayCommand]
    private void Ask(ListenerRow row)
    {
        Message = null;
        foreach (var other in Listeners)
        {
            other.IsAsking = ReferenceEquals(other, row);
        }
    }

    [RelayCommand]
    private void Keep(ListenerRow row) => row.IsAsking = false;

    [RelayCommand]
    private async Task Free(ListenerRow row)
    {
        if (!row.IsAsking)
        {
            return;
        }

        row.IsAsking = false;
        Message = null;
        var result = await FreeAsync(row.Port, row.Pid, CancellationToken.None);
        MessageIsError = !result.Succeeded;
        Message = result.Succeeded || result.Detail is null ? result.Message : $"{result.Message}: {result.Detail}";
        _messageAt = _timeProvider.GetLocalNow();
    }

    [RelayCommand]
    private void OpenSettings() => _commands.OpenSettings();

    private void Apply()
    {
        var now = _timeProvider.GetLocalNow();
        var watched = _settings.Current.Watched;
        var listening = _listeners.Select(listener => listener.Port).ToHashSet();
        var missing = watched.Where(port => !listening.Contains(port.Port)).OrderBy(port => port.Port).ToList();
        var shown = _listeners.Where(listener => ShowAll || !_scanner.HandedOut.Holds(listener.Port) || watched.Any(port => port.Port == listener.Port)).ToList();

        var rows = shown
            .GroupBy(listener => listener.Pid)
            .SelectMany(group => group.Key != Listener.UnknownPid && group.Count() >= GroupFrom
                ? [new ListenerRow(group.First(), null, group.Select(listener => listener.Port).ToList())]
                : group.Select(listener => new ListenerRow(listener, watched.FirstOrDefault(port => port.Port == listener.Port)?.Name, null)))
            .OrderBy(row => row.Port)
            .ToList();
        Listeners.Clear();
        foreach (var row in rows)
        {
            Listeners.Add(row);
        }

        Missing.Clear();
        foreach (var port in missing)
        {
            Missing.Add(port);
        }

        var hidden = _listeners.Count - shown.Count;
        HiddenText = hidden > 0 ? $"{Format.Plural(hidden, "more port")} from {Number(_scanner.HandedOut.First)} to {Number(_scanner.HandedOut.Last)}" : null;
        IsEmpty = _listeners.Count == 0 && Problem is null;

        _missingSince.Retain(missing.Select(port => Number(port.Port)), now);
        Alerts = Problem is null
            ? missing
                .Select(port => new WidgetAlert(
                    WidgetSeverity.Error,
                    $"{port.Name} is not listening",
                    $"Nothing listens on port {Number(port.Port)}.",
                    _missingSince.Since(Number(port.Port), now)))
                .ToList()
            : [];

        Status = watched.Count == 0
            ? null
            : Problem is not null
                ? new WidgetStatus("Ports", "unknown", WidgetSeverity.Warning)
                : missing.Count > 0
                    ? new WidgetStatus("Ports", $"{missing.Count} down", WidgetSeverity.Error)
                    : new WidgetStatus("Ports", $"{watched.Count} up", WidgetSeverity.Ok);

        OnPropertyChanged(nameof(ShowAll));
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private Listener? Find(WidgetActionTarget? target) =>
        target is null ? null : _listeners.FirstOrDefault(listener => Id(listener) == target.Id);

    private static WidgetActionTarget Target(Listener listener, string? unavailable) =>
        new(Id(listener), $":{Number(listener.Port)} {listener.Command}", ListenerRow.Describe(listener), null, unavailable);

    private static string Id(Listener listener) => $"{Number(listener.Port)}:{Number(listener.Pid)}";

    private static Uri Url(int port) => new($"http://localhost:{Number(port)}/");

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}

public sealed partial class ListenerRow : ObservableObject
{
    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isAsking;

    internal ListenerRow(Listener listener, string? watchedName, IReadOnlyList<int>? ports)
    {
        Port = listener.Port;
        Pid = listener.Pid;
        PortText = $":{listener.Port.ToString(CultureInfo.InvariantCulture)}";
        Command = watchedName is null ? listener.Command : $"{listener.Command} · {watchedName}";
        Detail = ports is null
            ? Describe(listener)
            : $"{ports.Count.ToString(CultureInfo.InvariantCulture)} ports up to {ports.Max().ToString(CultureInfo.InvariantCulture)} · {Describe(listener)}";
        IsOwn = listener.Pid == Environment.ProcessId || !listener.IsKnown || listener.IsSystem;
    }

    public int Port { get; }

    public int Pid { get; }

    public string PortText { get; }

    public string Command { get; }

    public string Detail { get; }

    public bool IsOwn { get; }

    internal static string Describe(Listener listener)
    {
        var parts = new List<string>();
        if (listener.IsKnown)
        {
            parts.Add($"PID {listener.Pid.ToString(CultureInfo.InvariantCulture)}");
        }

        if (ProjectFolder(listener.Folder) is { } folder)
        {
            parts.Add(folder);
        }

        parts.Add(listener.IsLocalOnly ? "this computer only" : "reachable from the network");
        return string.Join(" · ", parts);
    }

    internal static string? ProjectFolder(string? folder)
    {
        if (string.IsNullOrEmpty(folder) || folder == "/")
        {
            return null;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.Equals(folder.TrimEnd('/'), home.TrimEnd('/'), StringComparison.Ordinal))
        {
            return null;
        }

        return folder.StartsWith(home + "/", StringComparison.Ordinal) ? "~" + folder[home.Length..] : folder;
    }
}
