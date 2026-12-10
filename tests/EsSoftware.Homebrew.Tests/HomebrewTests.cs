using EsSoftware.Homebrew;
using EsSoftware.MacDev.Tests;
using Meerkat.Abstractions;

namespace EsSoftware.Homebrew.Tests;

public sealed class HomebrewTests
{
    private const string ServicesCommand = "brew services info --all --json";
    private const string OutdatedCommand = "brew outdated --json=v2";

    private const string Services = """
        [
          {"name":"redis","status":"started","running":true,"pid":812,"exit_code":null,"user":"eric","file":"/x/homebrew.mxcl.redis.plist"},
          {"name":"postgresql@16","status":"error","running":false,"pid":null,"exit_code":1,"user":"eric","file":"/nowhere.plist"},
          {"name":"dbus","status":"none","running":false,"pid":null,"exit_code":null,"user":null,"file":"/x/dbus.plist"},
          {"name":"unbound","status":"started","running":true,"pid":90,"exit_code":null,"user":"root","file":"/x/unbound.plist"}
        ]
        """;

    private const string Outdated = """{"formulae":[{"name":"git"},{"name":"node"}],"casks":[{"name":"iterm2"}]}""";

    [Fact]
    public void Reads_the_state_of_each_service()
    {
        var services = BrewParser.ParseServices(Services).ToDictionary(service => service.Name);

        Assert.Equal(BrewServiceState.Running, services["redis"].State);
        Assert.Equal(812, services["redis"].Pid);
        Assert.Equal(BrewServiceState.Failed, services["postgresql@16"].State);
        Assert.Equal(1, services["postgresql@16"].ExitCode);
        Assert.Equal(BrewServiceState.NotStarted, services["dbus"].State);
        Assert.True(services["unbound"].RunsAsRoot);
    }

    [Theory]
    [InlineData("started", false, 0, BrewServiceState.Running)]
    [InlineData("started", false, 78, BrewServiceState.Failed)]
    [InlineData("scheduled", false, null, BrewServiceState.Scheduled)]
    [InlineData("stopped", false, null, BrewServiceState.Stopped)]
    [InlineData("other", false, null, BrewServiceState.Unknown)]
    public void Maps_what_brew_says_to_a_state(string status, bool running, int? exitCode, BrewServiceState expected) =>
        Assert.Equal(expected, new BrewService("x", status, running, null, exitCode, null, null).State);

    [Fact]
    public void Counts_what_can_be_upgraded()
    {
        var outdated = BrewParser.ParseOutdated(Outdated);

        Assert.Equal(["git", "node"], outdated.Formulae);
        Assert.Equal(3, outdated.Count);
    }

    [Fact]
    public async Task A_failed_service_is_an_error_with_a_restart()
    {
        var viewModel = Create(new FakeCommandRunner().Answer(ServicesCommand, Services).Answer(OutdatedCommand, Outdated));

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(new WidgetStatus("Brew", "1 failed", WidgetSeverity.Error), viewModel.Status);
        var alert = Assert.Single(viewModel.Alerts);
        Assert.Equal("postgresql@16 has failed", alert.Title);
        Assert.Equal(new WidgetAlertAction("Restart", HomebrewViewModel.RestartActionId, "postgresql@16"), alert.Action);
        Assert.Equal("postgresql@16", viewModel.Services[0].Name);
        Assert.Equal("3 packages can be upgraded", viewModel.OutdatedText);
    }

    [Fact]
    public async Task The_alert_keeps_the_moment_it_was_first_seen()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero));
        var viewModel = Create(new FakeCommandRunner().Answer(ServicesCommand, Services).Answer(OutdatedCommand, Outdated), time);
        await viewModel.RefreshAsync(CancellationToken.None);
        var first = viewModel.Alerts[0].Since;

        time.Now = time.Now.AddMinutes(5);
        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(first, viewModel.Alerts[0].Since);
    }

    [Fact]
    public async Task Nothing_shows_in_the_status_bar_while_nothing_runs()
    {
        var viewModel = Create(new FakeCommandRunner()
            .Answer(ServicesCommand, """[{"name":"dbus","status":"none","running":false}]""")
            .Answer(OutdatedCommand, Outdated));

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Null(viewModel.Status);
        Assert.Empty(viewModel.Alerts);
    }

    [Fact]
    public async Task Root_services_are_listed_but_cannot_be_chosen()
    {
        var viewModel = Create(new FakeCommandRunner().Answer(ServicesCommand, Services).Answer(OutdatedCommand, Outdated));
        await viewModel.RefreshAsync(CancellationToken.None);

        var stop = viewModel.Actions.Single(action => action.Id == HomebrewViewModel.StopActionId);
        var targets = stop.Targets!().Single().Targets;

        Assert.NotNull(targets.Single(target => target.Id == "unbound").Unavailable);
        Assert.Null(targets.Single(target => target.Id == "redis").Unavailable);
    }

    [Fact]
    public async Task A_restart_reports_how_it_ended()
    {
        var healthy = Services.Replace("\"status\":\"error\",\"running\":false,\"pid\":null,\"exit_code\":1", "\"status\":\"started\",\"running\":true,\"pid\":4,\"exit_code\":null", StringComparison.Ordinal);
        var answers = new Queue<string>([Services, healthy]);
        var runner = new FakeCommandRunner()
            .Answer(ServicesCommand, () => new MacDev.CommandResult(0, answers.Count > 1 ? answers.Dequeue() : answers.Peek(), string.Empty))
            .Answer(OutdatedCommand, Outdated)
            .Answer("brew services restart postgresql@16", string.Empty);
        var viewModel = Create(runner);
        await viewModel.RefreshAsync(CancellationToken.None);

        var result = await viewModel.RunServiceAsync("restart", "postgresql@16", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("postgresql@16 restarted", result.Message);
        Assert.Empty(viewModel.Alerts);
    }

    [Fact]
    public async Task A_failed_command_says_what_brew_said()
    {
        var viewModel = Create(new FakeCommandRunner()
            .Answer(ServicesCommand, Services)
            .Answer(OutdatedCommand, Outdated)
            .Answer("brew services start dbus", string.Empty, 1, "Error: Failure while executing; `launchctl bootstrap` exited 5."));
        await viewModel.RefreshAsync(CancellationToken.None);

        var result = await viewModel.RunServiceAsync("start", "dbus", CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("launchctl bootstrap", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Finds_the_log_a_service_writes_to()
    {
        var plist = Path.GetTempFileName();
        var log = Path.GetTempFileName();
        try
        {
            File.WriteAllText(plist, $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <plist version="1.0"><dict>
                  <key>Label</key><string>homebrew.mxcl.postgresql@16</string>
                  <key>StandardErrorPath</key><string>{log}</string>
                </dict></plist>
                """);
            File.WriteAllLines(log, Enumerable.Range(1, 30).Select(line => $"line {line}"));

            var tail = BrewLogs.Tail(BrewLogs.LogPath(plist), 3);

            Assert.Equal(string.Join(Environment.NewLine, "line 28", "line 29", "line 30"), tail);
        }
        finally
        {
            File.Delete(plist);
            File.Delete(log);
        }
    }

    private static HomebrewViewModel Create(FakeCommandRunner runner, TimeProvider? time = null) =>
        new(new BrewClient(runner, "/opt/homebrew/bin/brew"), new FakeOverlayState(), time ?? TimeProvider.System) { SettleDelay = TimeSpan.Zero };
}
