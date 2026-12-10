using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsSoftware.MacDev;
using Meerkat.Abstractions;

namespace EsSoftware.Xcode;

public sealed partial class XcodeViewModel : ObservableObject
{
    internal const string BootActionId = "boot-simulator";
    internal const string ShutdownActionId = "shutdown-simulator";
    internal const string ShutdownAllActionId = "shutdown-all-simulators";
    internal const string EraseActionId = "erase-simulator";
    internal const string DeleteUnavailableActionId = "delete-unavailable-simulators";
    internal const string EmptyDerivedDataActionId = "empty-derived-data";

    internal const string MissingProblem = "Xcode was not found on this Mac, so there are no simulators to show.";
    internal const string CommandLineToolsProblem = "xcode-select points to the Command Line Tools; run sudo xcode-select -s /Applications/Xcode.app to see the simulators.";

    private const string DerivedDataKey = "derived-data";

    private static readonly TimeSpan SimulatorInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DiskInterval = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan BootTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan ChangeTimeout = TimeSpan.FromMinutes(2);

    private static readonly WidgetActionConfirmation EmptyConfirmation =
        new("Empty DerivedData?", "Xcode rebuilds every project from scratch next time.", "Empty");

    private readonly SimctlClient _client;
    private readonly XcodeSettingsSource _settings;
    private readonly DerivedData _folder;
    private readonly TimeProvider _timeProvider;
    private readonly Poller _poller;
    private readonly SinceTracker _since = new();
    private readonly Dictionary<string, SimulatorRow> _rows = new(StringComparer.Ordinal);
    private IReadOnlyList<Simulator> _simulators = [];
    private XcodeSetup _setup = XcodeSetup.Missing;
    private DerivedDataUsage? _derivedData;
    private DateTimeOffset? _measuredAt;
    private DateTimeOffset _diskCheckedAt = DateTimeOffset.MinValue;
    private int _diskVersion;

    [ObservableProperty]
    private string? _problem;

    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private bool _messageIsError;

    [ObservableProperty]
    private string _checkedText = string.Empty;

    [ObservableProperty]
    private string? _summary;

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private string _simulatorDataText = string.Empty;

    [ObservableProperty]
    private string _derivedDataText = "Not measured yet";

    [ObservableProperty]
    private string _derivedDataHint = string.Empty;

    [ObservableProperty]
    private bool _derivedDataIsOver;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEmpty))]
    private bool _hasDerivedData;

    [ObservableProperty]
    private bool _isMeasuring;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEmpty))]
    private bool _isEmptying;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEmpty))]
    private bool _isConfirmingEmpty;

    [ObservableProperty]
    private string? _runtimesText;

    [ObservableProperty]
    private string? _diskProblem;

    internal XcodeViewModel(SimctlClient client, XcodeSettingsSource settings, DerivedData folder, IOverlayState overlayState, TimeProvider timeProvider)
    {
        _client = client;
        _settings = settings;
        _folder = folder;
        _timeProvider = timeProvider;
        _poller = new Poller(overlayState, SimulatorInterval, RefreshAsync);
        settings.Changed += (_, _) => ApplyStatus();
    }

    public event EventHandler? StatusChanged;

    public ObservableCollection<SimulatorGroup> Groups { get; } = [];

    public ObservableCollection<SizeRow> Projects { get; } = [];

    public ObservableCollection<SizeRow> Runtimes { get; } = [];

    public bool CanEmpty => HasDerivedData && !IsEmptying && !IsConfirmingEmpty;

    public WidgetStatus? Status { get; private set; }

    public IReadOnlyList<WidgetAlert> Alerts { get; private set; } = [];

    public IReadOnlyList<WidgetAction> Actions => BuildActions();

    public void Start() => _poller.Start();

    public Task StopAsync() => _poller.StopAsync();

    internal async Task RefreshAsync(CancellationToken cancellationToken)
    {
        await RefreshSimulatorsAsync(cancellationToken);
        var now = _timeProvider.GetUtcNow();
        if (now - _diskCheckedAt >= DiskInterval)
        {
            _diskCheckedAt = now;
            await RefreshDiskAsync(cancellationToken);
        }
    }

    internal async Task RefreshSimulatorsAsync(CancellationToken cancellationToken)
    {
        try
        {
            _setup = await _client.SetupAsync(cancellationToken);
            if (_setup != XcodeSetup.Ready)
            {
                Problem = _setup == XcodeSetup.CommandLineTools ? CommandLineToolsProblem : MissingProblem;
                ApplySimulators(null);
                return;
            }

            var simulators = await _client.DevicesAsync(cancellationToken);
            Problem = null;
            ApplySimulators(simulators);
        }
        catch (Exception exception) when (exception is SimctlException or TimeoutException or JsonException or Win32Exception)
        {
            Problem = $"xcrun simctl did not answer: {exception.Message}";
            ApplySimulators(null);
        }
    }

    internal async Task RefreshDiskAsync(CancellationToken cancellationToken)
    {
        var version = ++_diskVersion;
        IsMeasuring = true;
        try
        {
            var usage = await MeasureAsync(cancellationToken);
            if (version != _diskVersion)
            {
                return;
            }

            if (usage is not null)
            {
                ApplyDerivedData(usage);
            }

            await RefreshRuntimesAsync(cancellationToken);
        }
        finally
        {
            if (version == _diskVersion)
            {
                IsMeasuring = false;
            }
        }

        ApplyStatus();
    }

    internal Task<WidgetActionResult> BootAsync(string udid, CancellationToken cancellationToken) =>
        OnSimulatorAsync(udid, "could not be booted", async simulator =>
        {
            if (!simulator.IsBooted)
            {
                if (!simulator.CanBoot)
                {
                    return WidgetActionResult.Failure($"{simulator.Name} cannot be booted", simulator.AvailabilityError ?? $"It is {StateText(simulator.State)}.");
                }

                var boot = await _client.SimctlAsync(["boot", simulator.Udid], BootTimeout, cancellationToken);
                if (!boot.Succeeded)
                {
                    await RefreshSimulatorsAsync(cancellationToken);
                    return WidgetActionResult.Failure($"{simulator.Name} could not be booted", boot.Explain());
                }
            }

            var open = await _client.OpenSimulatorAppAsync(cancellationToken);
            await RefreshSimulatorsAsync(cancellationToken);
            if (Find(simulator.Udid) is { IsShutdown: true })
            {
                return WidgetActionResult.Failure($"{simulator.Name} did not boot", "simctl reports it as shut down.");
            }

            return open.Succeeded
                ? WidgetActionResult.Success($"{simulator.Name} booted")
                : WidgetActionResult.Failure($"{simulator.Name} booted, but Simulator did not open", open.Explain());
        });

    internal Task<WidgetActionResult> ShutdownAsync(string udid, CancellationToken cancellationToken) =>
        OnSimulatorAsync(udid, "could not be shut down", async simulator =>
        {
            if (!simulator.IsBooted)
            {
                return WidgetActionResult.Success($"{simulator.Name} is shut down already");
            }

            var result = await _client.SimctlAsync(["shutdown", simulator.Udid], ChangeTimeout, cancellationToken);
            await RefreshSimulatorsAsync(cancellationToken);
            if (!result.Succeeded)
            {
                return WidgetActionResult.Failure($"{simulator.Name} could not be shut down", result.Explain());
            }

            return Find(simulator.Udid) is { IsBooted: true }
                ? WidgetActionResult.Failure($"{simulator.Name} is still running", "simctl reports it as booted.")
                : WidgetActionResult.Success($"{simulator.Name} shut down");
        });

    internal async Task<WidgetActionResult> ShutdownAllAsync(CancellationToken cancellationToken)
    {
        var booted = _simulators.Count(simulator => simulator.IsBooted);
        try
        {
            var result = await _client.SimctlAsync(["shutdown", "all"], ChangeTimeout, cancellationToken);
            await RefreshSimulatorsAsync(cancellationToken);
            if (!result.Succeeded)
            {
                return WidgetActionResult.Failure("The simulators could not be shut down", result.Explain());
            }

            var running = _simulators.Count(simulator => simulator.IsBooted);
            return running > 0
                ? WidgetActionResult.Failure($"{Format.Plural(running, "simulator")} still running")
                : WidgetActionResult.Success($"{Format.Plural(booted, "simulator")} shut down");
        }
        catch (Exception exception) when (exception is SimctlException or TimeoutException or Win32Exception)
        {
            return WidgetActionResult.Failure("The simulators could not be shut down", exception.Message);
        }
    }

    internal Task<WidgetActionResult> EraseAsync(string udid, CancellationToken cancellationToken) =>
        OnSimulatorAsync(udid, "could not be erased", async simulator =>
        {
            if (!simulator.CanErase)
            {
                return WidgetActionResult.Failure(
                    $"{simulator.Name} cannot be erased",
                    simulator.IsBooted ? "Shut it down first." : simulator.AvailabilityError ?? $"It is {StateText(simulator.State)}.");
            }

            var result = await _client.SimctlAsync(["erase", simulator.Udid], ChangeTimeout, cancellationToken);
            await RefreshSimulatorsAsync(cancellationToken);
            return result.Succeeded
                ? WidgetActionResult.Success($"{simulator.Name} erased")
                : WidgetActionResult.Failure($"{simulator.Name} could not be erased", result.Explain());
        });

    internal async Task<WidgetActionResult> DeleteUnavailableAsync(CancellationToken cancellationToken)
    {
        var before = _simulators.Count(simulator => !simulator.IsAvailable);
        try
        {
            var result = await _client.SimctlAsync(["delete", "unavailable"], ChangeTimeout, cancellationToken);
            await RefreshSimulatorsAsync(cancellationToken);
            if (!result.Succeeded)
            {
                return WidgetActionResult.Failure("The unavailable simulators could not be deleted", result.Explain());
            }

            var left = _simulators.Count(simulator => !simulator.IsAvailable);
            return left > 0
                ? WidgetActionResult.Failure($"{Format.Plural(left, "unavailable simulator")} could not be deleted")
                : WidgetActionResult.Success($"{Format.Plural(before, "unavailable simulator")} deleted");
        }
        catch (Exception exception) when (exception is SimctlException or TimeoutException or Win32Exception)
        {
            return WidgetActionResult.Failure("The unavailable simulators could not be deleted", exception.Message);
        }
    }

    internal async Task<WidgetActionResult> EmptyDerivedDataAsync(CancellationToken cancellationToken)
    {
        if (IsEmptying)
        {
            return WidgetActionResult.Failure("DerivedData is being emptied already");
        }

        IsConfirmingEmpty = false;
        IsEmptying = true;
        try
        {
            var cleanup = await _folder.EmptyAsync();
            _diskCheckedAt = _timeProvider.GetUtcNow();
            await RefreshDiskAsync(cancellationToken);
            if (cleanup.Problems.Count > 0)
            {
                return WidgetActionResult.Failure(
                    $"{Format.Plural(cleanup.Problems.Count, "item")} in DerivedData could not be removed",
                    string.Join(Environment.NewLine, cleanup.Problems.Take(3)));
            }

            return WidgetActionResult.Success(cleanup.Removed == 0 ? "DerivedData is empty already" : "DerivedData emptied");
        }
        finally
        {
            IsEmptying = false;
        }
    }

    [RelayCommand]
    private void Refresh()
    {
        _diskCheckedAt = DateTimeOffset.MinValue;
        _poller.RefreshNow();
    }

    [RelayCommand]
    private Task Boot(SimulatorRow row) => RunFromPageAsync(() => BootAsync(row.Udid, CancellationToken.None));

    [RelayCommand]
    private Task ShutDown(SimulatorRow row) => RunFromPageAsync(() => ShutdownAsync(row.Udid, CancellationToken.None));

    [RelayCommand]
    private void AskEmpty() => IsConfirmingEmpty = true;

    [RelayCommand]
    private void CancelEmpty() => IsConfirmingEmpty = false;

    [RelayCommand]
    private Task Empty() => RunFromPageAsync(() => EmptyDerivedDataAsync(CancellationToken.None));

    private async Task RunFromPageAsync(Func<Task<WidgetActionResult>> run)
    {
        Message = null;
        var result = await run();
        MessageIsError = !result.Succeeded;
        Message = result.Detail is null || result.Succeeded ? result.Message : $"{result.Message}: {result.Detail}";
    }

    private async Task<WidgetActionResult> OnSimulatorAsync(string udid, string failure, Func<Simulator, Task<WidgetActionResult>> change)
    {
        if (Find(udid) is not { } simulator)
        {
            return WidgetActionResult.Failure("That simulator is no longer on this Mac");
        }

        var row = _rows.GetValueOrDefault(udid);
        if (row is not null)
        {
            row.IsBusy = true;
        }

        try
        {
            return await change(simulator);
        }
        catch (Exception exception) when (exception is SimctlException or TimeoutException or Win32Exception)
        {
            return WidgetActionResult.Failure($"{simulator.Name} {failure}", exception.Message);
        }
        finally
        {
            if (row is not null)
            {
                row.IsBusy = false;
            }
        }
    }

    private async Task<DerivedDataUsage?> MeasureAsync(CancellationToken cancellationToken)
    {
        try
        {
            var usage = await _folder.MeasureAsync(cancellationToken);
            DiskProblem = null;
            return usage;
        }
        catch (Exception exception) when (exception is DerivedDataException or TimeoutException or Win32Exception)
        {
            DiskProblem = $"DerivedData could not be measured: {exception.Message}";
            return null;
        }
    }

    private async Task RefreshRuntimesAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<SimulatorRuntime> runtimes = [];
        if (_setup == XcodeSetup.Ready)
        {
            try
            {
                runtimes = await _client.RuntimesAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is SimctlException or TimeoutException or JsonException or Win32Exception)
            {
                runtimes = [];
            }
        }

        var now = _timeProvider.GetUtcNow();
        Replace(Runtimes, runtimes.Select(runtime => new SizeRow(runtime.Name, RuntimeDetail(runtime, now), runtime.Size is long size ? Format.Bytes(size) : string.Empty)));
        RuntimesText = runtimes.Count == 0
            ? null
            : $"{Format.Plural(runtimes.Count, "runtime")}, {Format.Bytes(runtimes.Sum(runtime => runtime.Size ?? 0))}";
    }

    private void ApplySimulators(IReadOnlyList<Simulator>? simulators)
    {
        var now = _timeProvider.GetUtcNow();
        _simulators = simulators ?? [];
        var known = _simulators.Select(simulator => simulator.Udid).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _rows.Keys.Where(udid => !known.Contains(udid)).ToList())
        {
            _rows.Remove(gone);
        }

        var rows = _simulators
            .Select(simulator =>
            {
                if (!_rows.TryGetValue(simulator.Udid, out var row))
                {
                    row = new SimulatorRow(simulator.Udid);
                    _rows[simulator.Udid] = row;
                }

                row.Apply(simulator, now);
                return (Simulator: simulator, Row: row);
            })
            .ToList();

        var booted = rows
            .Where(entry => entry.Simulator.IsBooted)
            .OrderBy(entry => entry.Simulator.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var groups = new List<(string Title, string Hint, List<SimulatorRow> Rows)>();
        if (booted.Count > 0)
        {
            groups.Add(("Booted", GroupHint(booted.Select(entry => entry.Simulator).ToList()), booted.Select(entry => entry.Row).ToList()));
        }

        groups.AddRange(rows
            .Where(entry => !entry.Simulator.IsBooted)
            .GroupBy(entry => entry.Simulator.Runtime, StringComparer.Ordinal)
            .OrderBy(group => SimctlParser.Platform(group.First().Simulator.RuntimeId), StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(group => group.Max(entry => SimctlParser.RuntimeVersion(entry.Simulator.RuntimeId)))
            .Select(group => (
                group.Key,
                GroupHint(group.Select(entry => entry.Simulator).ToList()),
                group.OrderBy(entry => entry.Simulator.Name, StringComparer.OrdinalIgnoreCase).Select(entry => entry.Row).ToList())));

        var same = Groups.Count == groups.Count
            && Groups.Zip(groups).All(pair => pair.First.Title == pair.Second.Title && pair.First.Rows.SequenceEqual(pair.Second.Rows));
        if (same)
        {
            foreach (var (group, fresh) in Groups.Zip(groups))
            {
                group.Hint = fresh.Hint;
            }
        }
        else
        {
            Groups.Clear();
            foreach (var group in groups)
            {
                Groups.Add(new SimulatorGroup(group.Title, group.Hint, group.Rows));
            }
        }

        IsEmpty = simulators is { Count: 0 };
        Summary = simulators is null ? null : $"{Format.Plural(simulators.Count, "simulator")}, {booted.Count} booted";
        SimulatorDataText = Format.Bytes(_simulators.Sum(simulator => simulator.DataSize ?? 0));
        CheckedText = $"Checked {_timeProvider.GetLocalNow():HH:mm}";
        ApplyStatus();
    }

    private void ApplyDerivedData(DerivedDataUsage usage)
    {
        _derivedData = usage;
        _measuredAt = _timeProvider.GetLocalNow();
        HasDerivedData = usage.Size > 0;
        DerivedDataText = usage.Exists ? Format.Bytes(usage.Size) : "Not found";
        Replace(Projects, usage.Projects.Select(project => new SizeRow(project.Name, string.Empty, Format.Bytes(project.Size))));
    }

    private void ApplyStatus()
    {
        var now = _timeProvider.GetLocalNow();
        var limit = XcodeSettings.Text(_settings.WarningGigabytes);
        var size = _derivedData?.Size ?? 0;
        var over = _derivedData is not null && size > _settings.WarningBytes;
        _since.Retain(over ? [DerivedDataKey] : [], now);

        DerivedDataIsOver = over;
        DerivedDataHint = _measuredAt is { } measured
            ? $"Warns above {limit} GB · measured {measured:HH:mm}"
            : $"Warns above {limit} GB";

        Alerts = over
            ? [
                new WidgetAlert(
                    WidgetSeverity.Warning,
                    $"DerivedData takes {Format.Bytes(size)}",
                    $"That is more than the {limit} GB set for Xcode. Emptying it frees the space; Xcode rebuilds what it needs.",
                    _since.Since(DerivedDataKey, now))
                {
                    Action = new WidgetAlertAction("Empty", EmptyDerivedDataActionId),
                },
            ]
            : [];

        var booted = _simulators.Count(simulator => simulator.IsBooted);
        Status = over
            ? new WidgetStatus("Xcode", $"{Format.Bytes(size)} DerivedData", WidgetSeverity.Warning)
            : booted > 0
                ? new WidgetStatus("Xcode", $"{booted} booted", WidgetSeverity.Ok)
                : null;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private List<WidgetAction> BuildActions()
    {
        var now = _timeProvider.GetUtcNow();
        var actions = new List<WidgetAction>();

        var bootable = _simulators.Where(simulator => simulator.CanBoot).ToList();
        if (bootable.Count > 0)
        {
            actions.Add(new WidgetAction
            {
                Id = BootActionId,
                Title = "Boot simulator",
                TargetPrompt = "Which simulator?",
                Targets = () => ByRuntime(bootable, now),
                Run = (target, cancellationToken) => target is null ? NothingChosen() : BootAsync(target.Id, cancellationToken),
            });
        }

        var booted = _simulators.Where(simulator => simulator.IsBooted).ToList();
        if (booted.Count > 0)
        {
            actions.Add(new WidgetAction
            {
                Id = ShutdownActionId,
                Title = "Shut down simulator",
                TargetPrompt = "Which simulator?",
                Targets = () =>
                [
                    new WidgetActionTargetGroup(
                        "Booted",
                        booted.OrderBy(simulator => simulator.Name, StringComparer.OrdinalIgnoreCase)
                            .Select(simulator => new WidgetActionTarget(simulator.Udid, simulator.Name, simulator.Runtime))
                            .ToList()),
                ],
                Run = (target, cancellationToken) => target is null ? NothingChosen() : ShutdownAsync(target.Id, cancellationToken),
            });
            actions.Add(new WidgetAction
            {
                Id = ShutdownAllActionId,
                Title = "Shut down all simulators",
                Hint = $"{booted.Count} booted",
                Run = (_, cancellationToken) => ShutdownAllAsync(cancellationToken),
            });
        }

        var erasable = _simulators.Where(simulator => simulator.CanErase).ToList();
        if (erasable.Count > 0)
        {
            actions.Add(new WidgetAction
            {
                Id = EraseActionId,
                Title = "Erase simulator",
                TargetPrompt = "Which simulator?",
                Targets = () => ByRuntime(erasable, now),
                Confirm = target => target is null
                    ? null
                    : new WidgetActionConfirmation($"Erase {target.Title}?", "Every app on it is removed with its data, as on a new device.", "Erase"),
                Run = (target, cancellationToken) => target is null ? NothingChosen() : EraseAsync(target.Id, cancellationToken),
            });
        }

        var unavailable = _simulators.Count(simulator => !simulator.IsAvailable);
        if (unavailable > 0)
        {
            actions.Add(new WidgetAction
            {
                Id = DeleteUnavailableActionId,
                Title = "Delete unavailable simulators",
                Hint = Format.Plural(unavailable, "simulator"),
                Confirm = _ => new WidgetActionConfirmation(
                    $"Delete {Format.Plural(unavailable, "unavailable simulator")}?",
                    "Their runtime is no longer installed. They are deleted with their apps and data.",
                    "Delete"),
                Run = (_, cancellationToken) => DeleteUnavailableAsync(cancellationToken),
            });
        }

        if (_derivedData is { Size: > 0 } usage)
        {
            actions.Add(new WidgetAction
            {
                Id = EmptyDerivedDataActionId,
                Title = "Empty DerivedData",
                Hint = Format.Bytes(usage.Size),
                Confirm = _ => EmptyConfirmation,
                Run = (_, cancellationToken) => EmptyDerivedDataAsync(cancellationToken),
            });
        }

        return actions;
    }

    private Simulator? Find(string udid) => _simulators.FirstOrDefault(simulator => simulator.Udid == udid);

    private static List<WidgetActionTargetGroup> ByRuntime(IReadOnlyList<Simulator> simulators, DateTimeOffset now) =>
        simulators
            .GroupBy(simulator => simulator.Runtime, StringComparer.Ordinal)
            .OrderBy(group => SimctlParser.Platform(group.First().RuntimeId), StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(group => group.Max(simulator => SimctlParser.RuntimeVersion(simulator.RuntimeId)))
            .Select(group => new WidgetActionTargetGroup(
                group.Key,
                group.OrderBy(simulator => simulator.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(simulator => new WidgetActionTarget(simulator.Udid, simulator.Name, TargetHint(simulator, now)))
                    .ToList()))
            .ToList();

    private static string TargetHint(Simulator simulator, DateTimeOffset now)
    {
        var used = simulator.LastUsedAt is { } last ? $"used {Format.Relative(last, now)}" : "never used";
        return simulator.DataSize is long size ? $"{Format.Bytes(size)} · {used}" : used;
    }

    private static string GroupHint(IReadOnlyList<Simulator> simulators)
    {
        var count = Format.Plural(simulators.Count, "simulator");
        var size = simulators.Sum(simulator => simulator.DataSize ?? 0);
        return size > 0 ? $"{count} · {Format.Bytes(size)}" : count;
    }

    private static string RuntimeDetail(SimulatorRuntime runtime, DateTimeOffset now)
    {
        var parts = new List<string>();
        if (runtime.Build is { } build)
        {
            parts.Add(build);
        }

        if (runtime.State is { } state && state != "Ready")
        {
            parts.Add(state.ToLowerInvariant());
        }

        if (!runtime.Deletable)
        {
            parts.Add("comes with Xcode");
        }

        parts.Add(runtime.LastUsedAt is { } used ? $"used {Format.Relative(used, now)}" : "never used");
        return string.Join(" · ", parts);
    }

    internal static string StateText(string state) => state switch
    {
        "Shutdown" => "shut down",
        _ => state.ToLowerInvariant(),
    };

    private static Task<WidgetActionResult> NothingChosen() =>
        Task.FromResult(WidgetActionResult.Failure("No simulator was chosen"));

    private static void Replace(ObservableCollection<SizeRow> collection, IEnumerable<SizeRow> rows)
    {
        var fresh = rows.ToList();
        if (fresh.SequenceEqual(collection))
        {
            return;
        }

        collection.Clear();
        foreach (var row in fresh)
        {
            collection.Add(row);
        }
    }
}

public sealed record SizeRow(string Name, string Detail, string Size);

public sealed partial class SimulatorGroup(string title, string hint, IReadOnlyList<SimulatorRow> rows) : ObservableObject
{
    [ObservableProperty]
    private string _hint = hint;

    public string Title { get; } = title;

    public IReadOnlyList<SimulatorRow> Rows { get; } = rows;
}

public sealed partial class SimulatorRow(string udid) : ObservableObject
{
    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _detail = string.Empty;

    [ObservableProperty]
    private string _sizeText = string.Empty;

    [ObservableProperty]
    private bool _isBooted;

    [ObservableProperty]
    private bool _canBoot;

    [ObservableProperty]
    private bool _isUnavailable;

    [ObservableProperty]
    private bool _isBusy;

    public string Udid { get; } = udid;

    internal void Apply(Simulator simulator, DateTimeOffset now)
    {
        Name = simulator.Name;
        IsBooted = simulator.IsBooted;
        CanBoot = simulator.CanBoot;
        IsUnavailable = !simulator.IsAvailable;
        SizeText = simulator.DataSize is long size ? Format.Bytes(size) : string.Empty;
        Detail = simulator.IsBooted
            ? simulator.Runtime
            : !simulator.IsAvailable
                ? simulator.AvailabilityError ?? "unavailable"
                : !simulator.IsShutdown
                    ? XcodeViewModel.StateText(simulator.State)
                    : simulator.LastUsedAt is { } used ? $"used {Format.Relative(used, now)}" : "never used";
    }
}
