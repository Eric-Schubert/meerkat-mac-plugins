using EsSoftware.MacDev;
using EsSoftware.MacDev.Tests;
using Meerkat.Abstractions;

namespace EsSoftware.Xcode.Tests;

public sealed class XcodeViewModelTests : IDisposable
{
    private const string SelectCommand = "xcode-select -p";
    private const string DevicesCommand = "xcrun simctl list devices --json";
    private const string RuntimesCommand = "xcrun simctl runtime list --json";
    private const string XcodePath = "/Applications/Xcode.app/Contents/Developer\n";
    private const string Packbay = "Packbay-gklgnvcwnexheycqhibvpvzutmto";

    private readonly TempFolder _derivedData = new();
    private readonly MemorySettingsStore _store = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero));
    private string _devices = Samples.Devices;

    public void Dispose() => _derivedData.Dispose();

    [Fact]
    public async Task Booted_simulators_come_first_and_the_others_by_runtime()
    {
        var viewModel = Create(Runner());

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(["Booted", "iOS 27.2", "iOS 27.0", "iOS 17.5"], viewModel.Groups.Select(group => group.Title));
        Assert.Equal(["iPhone 17"], viewModel.Groups[0].Rows.Select(row => row.Name));
        Assert.Equal(["iPhone 18 Pro Max", "iPhone Duo"], viewModel.Groups[1].Rows.Select(row => row.Name));
        Assert.Equal("iOS 27.2", viewModel.Groups[0].Rows[0].Detail);
        Assert.Equal("3.8 GB", viewModel.Groups[1].Rows[0].SizeText);
        Assert.Equal("used 11 days ago", viewModel.Groups[1].Rows[0].Detail);
        Assert.Equal("never used", viewModel.Groups[1].Rows[1].Detail);
        Assert.True(viewModel.Groups[3].Rows[0].IsUnavailable);
        Assert.Equal("5 simulators, 1 booted", viewModel.Summary);
        Assert.Equal("17.0 GB", viewModel.SimulatorDataText);
        Assert.Equal(new WidgetStatus("Xcode", "1 booted", WidgetSeverity.Ok), viewModel.Status);
        Assert.Empty(viewModel.Alerts);
        Assert.Null(viewModel.Problem);
    }

    [Fact]
    public async Task Nothing_shows_in_the_status_bar_while_no_simulator_runs()
    {
        _devices = Samples.Devices.Replace("\"state\" : \"Booted\"", "\"state\" : \"Shutdown\"", StringComparison.Ordinal);
        var viewModel = Create(Runner());

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Null(viewModel.Status);
        Assert.DoesNotContain(viewModel.Groups, group => group.Title == "Booted");
        Assert.DoesNotContain(viewModel.Actions, action => action.Id is XcodeViewModel.ShutdownActionId or XcodeViewModel.ShutdownAllActionId);
    }

    [Fact]
    public async Task Without_Xcode_the_page_says_so_and_the_status_bar_stays_quiet()
    {
        var runner = new FakeCommandRunner().Answer(SelectCommand, "/Library/Developer/CommandLineTools\n");
        var viewModel = Create(runner);

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(XcodeViewModel.CommandLineToolsProblem, viewModel.Problem);
        Assert.Null(viewModel.Status);
        Assert.Empty(viewModel.Groups);
        Assert.False(viewModel.IsEmpty);
        Assert.Empty(viewModel.Actions);
        Assert.DoesNotContain(runner.Calls, call => call.StartsWith("xcrun", StringComparison.Ordinal));
    }

    [Fact]
    public async Task When_xcode_select_has_nothing_Xcode_is_missing()
    {
        var runner = new FakeCommandRunner().Answer(SelectCommand, string.Empty, 2, "xcode-select: error: unable to get active developer directory");
        var viewModel = Create(runner);

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(XcodeViewModel.MissingProblem, viewModel.Problem);
        Assert.Null(viewModel.Status);
    }

    [Fact]
    public async Task A_failing_simctl_is_named_on_the_page_only()
    {
        var runner = new FakeCommandRunner()
            .Answer(SelectCommand, XcodePath)
            .Answer(DevicesCommand, string.Empty, 72, "xcrun: error: unable to find utility \"simctl\", not a developer tool or in PATH")
            .Answer(RuntimesCommand, string.Empty, 72, "xcrun: error: unable to find utility \"simctl\", not a developer tool or in PATH");
        var viewModel = Create(runner);

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.StartsWith("xcrun simctl did not answer: ", viewModel.Problem, StringComparison.Ordinal);
        Assert.Contains("unable to find utility", viewModel.Problem, StringComparison.Ordinal);
        Assert.Null(viewModel.Status);
        Assert.Empty(viewModel.Alerts);
    }

    [Fact]
    public async Task Big_DerivedData_is_a_warning_with_a_way_to_empty_it()
    {
        _store.Save(XcodeWidget.WidgetId, new XcodeSettings { DerivedDataWarningGigabytes = 0.000001 });
        var viewModel = Create(WithDerivedData(Runner(), (Packbay, 5)));

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(new WidgetStatus("Xcode", "5.1 KB DerivedData", WidgetSeverity.Warning), viewModel.Status);
        var alert = Assert.Single(viewModel.Alerts);
        Assert.Equal(WidgetSeverity.Warning, alert.Severity);
        Assert.False(alert.Prominent);
        Assert.Equal("DerivedData takes 5.1 KB", alert.Title);
        Assert.Equal(new WidgetAlertAction("Empty", XcodeViewModel.EmptyDerivedDataActionId), alert.Action);
        Assert.True(viewModel.DerivedDataIsOver);
        Assert.Equal("5.1 KB", viewModel.DerivedDataText);
        Assert.Equal([new SizeRow("Packbay", string.Empty, "5.1 KB")], viewModel.Projects);
    }

    [Fact]
    public async Task The_warning_keeps_the_moment_it_was_first_seen()
    {
        _store.Save(XcodeWidget.WidgetId, new XcodeSettings { DerivedDataWarningGigabytes = 0.000001 });
        var viewModel = Create(WithDerivedData(Runner(), (Packbay, 5)));
        await viewModel.RefreshAsync(CancellationToken.None);
        var first = viewModel.Alerts[0].Since;

        _time.Now = _time.Now.AddMinutes(45);
        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(first, viewModel.Alerts[0].Since);
    }

    [Fact]
    public async Task A_new_limit_takes_effect_at_once()
    {
        var settings = new XcodeSettingsSource(_store);
        settings.Update(new XcodeSettings { DerivedDataWarningGigabytes = 0.000001 });
        var viewModel = Create(WithDerivedData(Runner(), (Packbay, 5)), settings);
        await viewModel.RefreshAsync(CancellationToken.None);
        Assert.Single(viewModel.Alerts);

        settings.Update(new XcodeSettings { DerivedDataWarningGigabytes = 30 });

        Assert.Empty(viewModel.Alerts);
        Assert.Equal(new WidgetStatus("Xcode", "1 booted", WidgetSeverity.Ok), viewModel.Status);
        Assert.StartsWith("Warns above 30 GB", viewModel.DerivedDataHint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DerivedData_is_measured_every_half_hour_not_every_poll()
    {
        var runner = Runner();
        var viewModel = Create(runner);
        await viewModel.RefreshAsync(CancellationToken.None);
        Assert.Equal("0 B", viewModel.DerivedDataText);

        WithDerivedData(runner, (Packbay, 5));
        _time.Now = _time.Now.AddMinutes(5);
        await viewModel.RefreshAsync(CancellationToken.None);
        Assert.Equal("0 B", viewModel.DerivedDataText);

        _time.Now = _time.Now.AddMinutes(30);
        await viewModel.RefreshAsync(CancellationToken.None);
        Assert.Equal("5.1 KB", viewModel.DerivedDataText);
    }

    [Fact]
    public async Task Shows_the_runtimes_with_their_size()
    {
        var viewModel = Create(Runner());

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(["iOS 27.2", "iOS 27.2", "iOS 27.0", "watchOS 11.4"], viewModel.Runtimes.Select(row => row.Name));
        Assert.Equal("24A434 · comes with Xcode · used 10 days ago", viewModel.Runtimes[2].Detail);
        Assert.Equal("22R5508b · unusable · never used", viewModel.Runtimes[3].Detail);
        Assert.Equal("8.1 GB", viewModel.Runtimes[2].Size);
        Assert.Equal("4 runtimes, 28.8 GB", viewModel.RuntimesText);
    }

    [Fact]
    public async Task Offers_only_what_can_be_done_now()
    {
        var viewModel = Create(Runner());
        await viewModel.RefreshAsync(CancellationToken.None);

        var actions = viewModel.Actions.ToDictionary(action => action.Id);

        Assert.Equal(
            [XcodeViewModel.BootActionId, XcodeViewModel.ShutdownActionId, XcodeViewModel.ShutdownAllActionId, XcodeViewModel.EraseActionId, XcodeViewModel.DeleteUnavailableActionId],
            actions.Keys);
        Assert.Equal("Boot simulator", actions[XcodeViewModel.BootActionId].Title);
        Assert.Equal("Shut down simulator", actions[XcodeViewModel.ShutdownActionId].Title);
        Assert.Equal("Shut down all simulators", actions[XcodeViewModel.ShutdownAllActionId].Title);
        Assert.Equal("Erase simulator", actions[XcodeViewModel.EraseActionId].Title);
        Assert.Equal("Delete unavailable simulators", actions[XcodeViewModel.DeleteUnavailableActionId].Title);
        Assert.Equal("1 simulator", actions[XcodeViewModel.DeleteUnavailableActionId].Hint);

        var boot = actions[XcodeViewModel.BootActionId].Targets!();
        Assert.Equal(["iOS 27.2", "iOS 27.0"], boot.Select(group => group.Title));
        Assert.Equal([Samples.ProMax, Samples.Duo], boot[0].Targets.Select(target => target.Id));
        Assert.Equal("3.8 GB · used 11 days ago", boot[0].Targets[0].Hint);

        var shutdown = Assert.Single(actions[XcodeViewModel.ShutdownActionId].Targets!());
        Assert.Equal([Samples.Booted], shutdown.Targets.Select(target => target.Id));
    }

    [Fact]
    public async Task Empty_DerivedData_is_offered_when_there_is_something_in_it()
    {
        var viewModel = Create(WithDerivedData(Runner(), ("ModuleCache.noindex", 2)));
        await viewModel.RefreshAsync(CancellationToken.None);

        var empty = viewModel.Actions.Single(action => action.Id == XcodeViewModel.EmptyDerivedDataActionId);

        Assert.Equal("Empty DerivedData", empty.Title);
        Assert.Equal("2.0 KB", empty.Hint);
        Assert.Equal(
            new WidgetActionConfirmation("Empty DerivedData?", "Xcode rebuilds every project from scratch next time.", "Empty"),
            empty.Confirm!(null));
    }

    [Fact]
    public async Task Booting_starts_the_simulator_and_opens_the_app()
    {
        var runner = Runner()
            .Answer($"xcrun simctl boot {Samples.ProMax}", () =>
            {
                _devices = BootedToo(Samples.ProMax);
                return new CommandResult(0, string.Empty, string.Empty);
            })
            .Answer("open -a Simulator", string.Empty);
        var viewModel = Create(runner);
        await viewModel.RefreshAsync(CancellationToken.None);

        var boot = viewModel.Actions.Single(action => action.Id == XcodeViewModel.BootActionId);
        var result = await boot.Run(new WidgetActionTarget(Samples.ProMax, "iPhone 18 Pro Max"), CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("iPhone 18 Pro Max booted", result.Message);
        Assert.True(runner.Calls.IndexOf($"xcrun simctl boot {Samples.ProMax}") < runner.Calls.IndexOf("open -a Simulator"));
        Assert.Equal(DevicesCommand, runner.Calls[^1]);
        Assert.Equal(new WidgetStatus("Xcode", "2 booted", WidgetSeverity.Ok), viewModel.Status);
        Assert.Equal(["iPhone 17", "iPhone 18 Pro Max"], viewModel.Groups[0].Rows.Select(row => row.Name));
    }

    [Fact]
    public async Task A_boot_that_fails_says_what_simctl_said()
    {
        var runner = Runner()
            .Answer(
                $"xcrun simctl boot {Samples.ProMax}",
                string.Empty,
                149,
                "An error was encountered processing the command (domain=com.apple.CoreSimulator.SimError, code=405):\nUnable to boot device in current state: Booted");
        var viewModel = Create(runner);
        await viewModel.RefreshAsync(CancellationToken.None);

        var result = await viewModel.BootAsync(Samples.ProMax, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal("iPhone 18 Pro Max could not be booted", result.Message);
        Assert.Contains("Unable to boot device in current state", result.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("open -a Simulator", runner.Calls);
    }

    [Fact]
    public async Task A_simulator_that_is_gone_cannot_be_booted()
    {
        var viewModel = Create(Runner());
        await viewModel.RefreshAsync(CancellationToken.None);

        var result = await viewModel.BootAsync("00000000-0000-0000-0000-000000000000", CancellationToken.None);

        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Shutting_down_checks_that_it_stopped()
    {
        var runner = Runner().Answer($"xcrun simctl shutdown {Samples.Booted}", string.Empty);
        var viewModel = Create(runner);
        await viewModel.RefreshAsync(CancellationToken.None);

        var result = await viewModel.ShutdownAsync(Samples.Booted, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal("iPhone 17 is still running", result.Message);
    }

    [Fact]
    public async Task Shutting_down_all_reports_how_many()
    {
        var runner = Runner().Answer("xcrun simctl shutdown all", () =>
        {
            _devices = Samples.Devices.Replace("\"state\" : \"Booted\"", "\"state\" : \"Shutdown\"", StringComparison.Ordinal);
            return new CommandResult(0, string.Empty, string.Empty);
        });
        var viewModel = Create(runner);
        await viewModel.RefreshAsync(CancellationToken.None);

        var all = viewModel.Actions.Single(action => action.Id == XcodeViewModel.ShutdownAllActionId);
        var result = await all.Run(null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("1 simulator shut down", result.Message);
        Assert.Null(viewModel.Status);
    }

    [Fact]
    public async Task Erasing_asks_first_and_names_the_simulator()
    {
        var runner = Runner().Answer($"xcrun simctl erase {Samples.Older}", string.Empty);
        var viewModel = Create(runner);
        await viewModel.RefreshAsync(CancellationToken.None);
        var erase = viewModel.Actions.Single(action => action.Id == XcodeViewModel.EraseActionId);
        var target = erase.Targets!().SelectMany(group => group.Targets).Single(target => target.Id == Samples.Older);

        var confirmation = erase.Confirm!(target);
        var result = await erase.Run(target, CancellationToken.None);

        Assert.NotNull(confirmation);
        Assert.Equal("Erase iPhone 18 Pro?", confirmation.Question);
        Assert.Equal("Erase", confirmation.ConfirmText);
        Assert.True(result.Succeeded);
        Assert.Equal("iPhone 18 Pro erased", result.Message);
        Assert.Contains($"xcrun simctl erase {Samples.Older}", runner.Calls);
    }

    [Fact]
    public async Task A_booted_simulator_is_not_erased()
    {
        var viewModel = Create(Runner());
        await viewModel.RefreshAsync(CancellationToken.None);

        var result = await viewModel.EraseAsync(Samples.Booted, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal("Shut it down first.", result.Detail);
    }

    [Fact]
    public async Task Deleting_the_unavailable_simulators_asks_first_and_counts_them()
    {
        var runner = Runner().Answer("xcrun simctl delete unavailable", () =>
        {
            _devices = Samples.Devices.Replace("\"isAvailable\" : false", "\"isAvailable\" : true", StringComparison.Ordinal);
            return new CommandResult(0, string.Empty, string.Empty);
        });
        var viewModel = Create(runner);
        await viewModel.RefreshAsync(CancellationToken.None);
        var delete = viewModel.Actions.Single(action => action.Id == XcodeViewModel.DeleteUnavailableActionId);

        var confirmation = delete.Confirm!(null);
        var result = await delete.Run(null, CancellationToken.None);

        Assert.Equal("Delete 1 unavailable simulator?", confirmation!.Question);
        Assert.Equal("Delete", confirmation.ConfirmText);
        Assert.True(result.Succeeded);
        Assert.Equal("1 unavailable simulator deleted", result.Message);
        Assert.DoesNotContain(viewModel.Actions, action => action.Id == XcodeViewModel.DeleteUnavailableActionId);
    }

    [Fact]
    public async Task A_failed_delete_is_reported()
    {
        var runner = Runner().Answer("xcrun simctl delete unavailable", string.Empty, 1, "Unable to delete devices.");
        var viewModel = Create(runner);
        await viewModel.RefreshAsync(CancellationToken.None);

        var result = await viewModel.DeleteUnavailableAsync(CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal("Unable to delete devices.", result.Detail);
    }

    [UnixFact]
    public async Task Emptying_DerivedData_measures_again_and_clears_the_warning()
    {
        using var outside = new TempFolder();
        var kept = outside.File("project/main.swift", 300);
        var runner = WithDerivedData(Runner(), (Packbay, 5), ("ModuleCache.noindex", 2));
        Directory.CreateSymbolicLink(_derivedData.Combine(Packbay, "Source"), outside.Combine("project"));
        _store.Save(XcodeWidget.WidgetId, new XcodeSettings { DerivedDataWarningGigabytes = 0.000001 });
        var viewModel = Create(runner);
        await viewModel.RefreshAsync(CancellationToken.None);
        Assert.Single(viewModel.Alerts);

        var empty = viewModel.Actions.Single(action => action.Id == XcodeViewModel.EmptyDerivedDataActionId);
        var result = await empty.Run(null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("DerivedData emptied", result.Message);
        Assert.True(Directory.Exists(_derivedData.Path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_derivedData.Path));
        Assert.True(File.Exists(kept));
        Assert.Empty(viewModel.Alerts);
        Assert.Equal("0 B", viewModel.DerivedDataText);
        Assert.Empty(viewModel.Projects);
        Assert.DoesNotContain(viewModel.Actions, action => action.Id == XcodeViewModel.EmptyDerivedDataActionId);
    }

    [Fact]
    public async Task The_page_asks_before_it_empties()
    {
        var viewModel = Create(WithDerivedData(Runner(), ("ModuleCache.noindex", 2)));
        await viewModel.RefreshAsync(CancellationToken.None);
        Assert.True(viewModel.CanEmpty);

        viewModel.AskEmptyCommand.Execute(null);
        Assert.True(viewModel.IsConfirmingEmpty);
        Assert.False(viewModel.CanEmpty);
        Assert.True(File.Exists(_derivedData.Combine("ModuleCache.noindex", "content")));

        await viewModel.EmptyCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsConfirmingEmpty);
        Assert.Equal("DerivedData emptied", viewModel.Message);
        Assert.False(viewModel.MessageIsError);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_derivedData.Path));
    }

    [Fact]
    public void The_limit_is_stored_only_when_it_is_a_size()
    {
        var settings = new XcodeSettingsSource(_store);
        var option = Assert.IsType<WidgetTextOption>(Assert.Single(new XcodeWidgetSettings(settings).Options));
        Assert.Equal("30", option.Get());

        Assert.Equal("Enter a size in GB, for example 30.", option.Set("lots"));
        Assert.NotNull(option.Set("0"));
        Assert.Equal(0, _store.Saves);

        Assert.Null(option.Set("12.5"));
        Assert.Equal("12.5", option.Get());
        Assert.Equal(1, _store.Saves);
        Assert.Equal(12.5, new XcodeSettingsSource(_store).WarningGigabytes);
    }

    [Fact]
    public async Task A_limit_edited_by_hand_is_followed()
    {
        var viewModel = Create(WithDerivedData(Runner(), (Packbay, 5)));
        await viewModel.RefreshAsync(CancellationToken.None);
        Assert.Empty(viewModel.Alerts);

        _store.EditByHand(XcodeWidget.WidgetId, """{"DerivedDataWarningGigabytes":0.000001}""");

        Assert.Single(viewModel.Alerts);
    }

    [Fact]
    public async Task A_failed_measurement_is_named_on_the_page_only()
    {
        _derivedData.File($"{Packbay}/content", 100);
        var runner = Runner().Answer($"du -sk {_derivedData.Combine(Packbay)}", string.Empty, 1, "du: fts_open: Operation not permitted");
        var viewModel = Create(runner);

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal("DerivedData could not be measured: du: fts_open: Operation not permitted", viewModel.DiskProblem);
        Assert.Equal("Not measured yet", viewModel.DerivedDataText);
        Assert.Equal(new WidgetStatus("Xcode", "1 booted", WidgetSeverity.Ok), viewModel.Status);
        Assert.Empty(viewModel.Alerts);
    }

    private FakeCommandRunner WithDerivedData(FakeCommandRunner runner, params (string Name, int Kilobytes)[] entries)
    {
        foreach (var (name, kilobytes) in entries)
        {
            _derivedData.File($"{name}/content", kilobytes * 1024);
        }

        var paths = entries.Select(entry => _derivedData.Combine(entry.Name)).Order(StringComparer.Ordinal);
        return runner.Answer(
            $"du -sk {string.Join(' ', paths)}",
            string.Concat(entries.Select(entry => $"{entry.Kilobytes}\t{_derivedData.Combine(entry.Name)}\n")));
    }

    private FakeCommandRunner Runner() => new FakeCommandRunner()
        .Answer(SelectCommand, XcodePath)
        .Answer(DevicesCommand, () => new CommandResult(0, _devices, string.Empty))
        .Answer(RuntimesCommand, Samples.Runtimes);

    private XcodeViewModel Create(FakeCommandRunner runner, XcodeSettingsSource? settings = null) =>
        new(
            new SimctlClient(runner, "/usr/bin/xcrun", "/usr/bin/xcode-select"),
            settings ?? new XcodeSettingsSource(_store),
            new DerivedData(runner, _derivedData.Path),
            new FakeOverlayState(),
            _time);

    private static string BootedToo(string udid)
    {
        var start = Samples.Devices.IndexOf($"\"udid\" : \"{udid}\"", StringComparison.Ordinal);
        var state = Samples.Devices.IndexOf("\"state\" : \"Shutdown\"", start, StringComparison.Ordinal);
        return string.Concat(Samples.Devices.AsSpan(0, state), "\"state\" : \"Booted\"", Samples.Devices.AsSpan(state + "\"state\" : \"Shutdown\"".Length));
    }
}
