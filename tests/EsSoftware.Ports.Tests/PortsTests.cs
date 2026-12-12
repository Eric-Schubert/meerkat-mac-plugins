using EsSoftware.MacDev;
using EsSoftware.MacDev.Tests;
using Meerkat.Abstractions;

namespace EsSoftware.Ports.Tests;

public sealed class PortsTests
{
    private const string ListenCommand = "lsof +c 0 -nP -iTCP -sTCP:LISTEN -FpcLn";

    private const string Lsof = """
        p501
        cnode
        Lsomeone
        f23
        n127.0.0.1:5173
        f24
        n[::1]:5173
        p77
        cpostgres
        Lsomeone
        f7
        n*:5432
        f8
        n*:5432
        p900
        cControlCenter
        Lsomeone
        f10
        n*:7000
        p910
        crapportd
        Lsomeone
        f11
        n*:49161
        """;

    private const string Folders = """
        p501
        fcwd
        n/Users/someone/Developer/shop/web
        p77
        fcwd
        n/
        p900
        fcwd
        n/
        p910
        fcwd
        n/
        """;

    [Fact]
    public void Reads_one_listener_per_process_and_port()
    {
        var listeners = LsofParser.ParseListeners(Lsof);

        Assert.Equal([5173, 5432, 7000, 49161], listeners.Select(listener => listener.Port));
        var node = listeners[0];
        Assert.Equal("node", node.Command);
        Assert.Equal(501, node.Pid);
        Assert.Equal(["127.0.0.1", "[::1]"], node.Addresses);
        Assert.True(node.IsLocalOnly);
        Assert.False(listeners[1].IsLocalOnly);
    }

    [Theory]
    [InlineData("*:3000", "*", 3000)]
    [InlineData("[fe80::1%lo0]:631", "[fe80::1%lo0]", 631)]
    [InlineData("192.168.178.20:8080", "192.168.178.20", 8080)]
    public void Splits_address_and_port(string name, string address, int port) =>
        Assert.Equal((address, port), LsofParser.SplitAddress(name));

    [Fact]
    public void Reads_the_folder_each_process_runs_in()
    {
        var folders = LsofParser.ParseFolders(Folders);

        Assert.Equal("/Users/someone/Developer/shop/web", folders[501]);
        Assert.Equal("/", folders[77]);
    }

    [Fact]
    public async Task Ports_above_the_registered_range_are_hidden_until_asked_for()
    {
        var (viewModel, settings, _) = Create(Runner());

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal([5173, 5432, 7000], viewModel.Listeners.Select(row => row.Port));
        Assert.Equal("1 more port from 49152 to 65535", viewModel.HiddenText);

        viewModel.ShowAll = true;

        Assert.True(settings.Current.ShowAll);
        Assert.Equal(4, viewModel.Listeners.Count);
    }

    [Fact]
    public async Task A_process_with_many_ports_takes_one_row()
    {
        var runner = new FakeCommandRunner()
            .Answer(ListenCommand, "p300\ncsdk\nn127.0.0.1:41081\nn127.0.0.1:41082\nn127.0.0.1:41090\np501\ncnode\nn127.0.0.1:9010\n")
            .Answer("lsof -a -d cwd -p 501,300 -Fpn", string.Empty);
        var (viewModel, _, _) = Create(runner);

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal([9010, 41081], viewModel.Listeners.Select(row => row.Port));
        Assert.StartsWith("3 ports up to 41090", viewModel.Listeners[1].Detail, StringComparison.Ordinal);
        Assert.Equal(4, viewModel.Actions.Single(action => action.Id == PortsViewModel.FreeActionId).Targets!().Single().Targets.Count);
    }

    [Fact]
    public async Task Without_watched_ports_nothing_shows_in_the_status_bar()
    {
        var (viewModel, _, _) = Create(Runner());

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Null(viewModel.Status);
        Assert.Empty(viewModel.Alerts);
    }

    [Fact]
    public async Task A_watched_port_nobody_listens_on_is_an_error()
    {
        var (viewModel, settings, _) = Create(Runner());
        settings.Update(new PortsSettings { Watched = [new() { Port = 5432, Name = "Postgres" }, new() { Port = 6379, Name = "Redis" }] });

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Equal(new WidgetStatus("Ports", "1 down", WidgetSeverity.Error), viewModel.Status);
        var alert = Assert.Single(viewModel.Alerts);
        Assert.Equal("Redis is not listening", alert.Title);
        Assert.Equal([6379], viewModel.Missing.Select(port => port.Port));
    }

    [Fact]
    public async Task Freeing_a_port_asks_the_process_to_quit_and_checks_the_port()
    {
        var freed = false;
        var runner = Runner(() => freed)
            .Answer("kill -TERM 501", () =>
            {
                freed = true;
                return new CommandResult(0, string.Empty, string.Empty);
            })
            .Answer("kill -0 501", () => new CommandResult(freed ? 1 : 0, string.Empty, string.Empty));
        var (viewModel, _, _) = Create(runner);
        await viewModel.RefreshAsync(CancellationToken.None);

        var result = await viewModel.FreeAsync(5173, 501, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("Port 5173 is free", result.Message);
        Assert.DoesNotContain("kill -KILL 501", runner.Calls);
    }

    [Fact]
    public async Task A_process_that_does_not_quit_is_ended()
    {
        var killed = false;
        var runner = Runner(() => killed)
            .Answer("kill -TERM 501", string.Empty)
            .Answer("kill -0 501", () => new CommandResult(killed ? 1 : 0, string.Empty, string.Empty))
            .Answer("kill -KILL 501", () =>
            {
                killed = true;
                return new CommandResult(0, string.Empty, string.Empty);
            });
        var (viewModel, _, _) = Create(runner);
        await viewModel.RefreshAsync(CancellationToken.None);

        var result = await viewModel.FreeAsync(5173, 501, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Contains("kill -KILL 501", runner.Calls);
    }

    [Fact]
    public async Task The_confirmation_names_the_process_and_the_port()
    {
        var (viewModel, _, _) = Create(Runner());
        await viewModel.RefreshAsync(CancellationToken.None);
        var free = viewModel.Actions.Single(action => action.Id == PortsViewModel.FreeActionId);
        var target = free.Targets!().Single().Targets.Single(target => target.Id == "5173:501");

        var question = free.Confirm!(target);

        Assert.Equal("Stop node on port 5173?", question!.Question);
        Assert.Contains("Developer/shop/web", target.Hint ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void The_list_of_watched_ports_refuses_what_is_not_a_port()
    {
        var (_, settings, _) = Create(Runner());
        var list = new PortsWidgetSettings(settings).Options.OfType<WidgetListOption>().Single();

        Assert.Equal(["Port", "Name"], list.Columns.Select(column => column.Title));
        Assert.Equal("A port is a number from 1 to 65535.", list.Add(["70000", "x"]));
        Assert.Empty(settings.Current.Watched);

        Assert.Null(list.Add([":5432", "x"]));
        Assert.Equal("Port 5432 is watched already.", list.Add(["5432", "again"]));
        Assert.Null(list.Add(["6379", string.Empty]));

        Assert.Equal([["5432", "x"], ["6379", "Port 6379"]], list.Get());

        list.Remove(0);

        Assert.Equal(6379, Assert.Single(settings.Current.Watched).Port);
    }

    [Fact]
    public void Reads_what_ss_says_on_Linux()
    {
        const string Ss = """
            LISTEN 0      4096   127.0.0.53%lo:53         0.0.0.0:*
            LISTEN 0      511        127.0.0.1:5173       0.0.0.0:*    users:(("node",pid=501,fd=23))
            LISTEN 0      511            [::1]:5173          [::]:*    users:(("node",pid=501,fd=24))
            LISTEN 0      244          0.0.0.0:5432       0.0.0.0:*
            LISTEN 0      511                *:8080             *:*    users:(("nginx",pid=90,fd=6),("nginx",pid=91,fd=6))
            """;

        var listeners = SsParser.ParseListeners(Ss);

        Assert.Equal([(53, 0), (5173, 501), (5432, 0), (8080, 90), (8080, 91)], listeners.Select(listener => (listener.Port, listener.Pid)));
        Assert.True(listeners[0].IsLocalOnly);
        Assert.False(listeners[0].IsKnown);
        Assert.Equal(["127.0.0.1", "[::1]"], listeners[1].Addresses);
        Assert.Equal("node", listeners[1].Command);
        Assert.False(listeners[2].IsLocalOnly);
    }

    [Fact]
    public void Reads_what_netstat_says_on_Windows_in_any_language()
    {
        const string Netstat = """

            Aktive Verbindungen

              Proto  Lokale Adresse         Remoteadresse          Status           PID
              TCP    0.0.0.0:135            0.0.0.0:0              ABHÖREN         1044
              TCP    127.0.0.1:5173         0.0.0.0:0              ABHÖREN         8120
              TCP    192.168.1.20:52011     140.82.113.26:443      HERGESTELLT      8120
              TCP    [::]:135               [::]:0                 ABHÖREN         1044
              TCP    [::1]:5173             [::]:0                 ABHÖREN         8120
              UDP    0.0.0.0:5353           *:*                                    2200
            """;

        var listeners = NetstatParser.ParseListeners(Netstat, pid => pid == 8120 ? "node" : null);

        Assert.Equal([(135, 1044), (5173, 8120)], listeners.Select(listener => (listener.Port, listener.Pid)));
        Assert.Equal("PID 1044", listeners[0].Command);
        Assert.Equal("node", listeners[1].Command);
        Assert.True(listeners[1].IsLocalOnly);
        Assert.Equal(["0.0.0.0", "[::]"], listeners[0].Addresses);
    }

    [Fact]
    public async Task On_Linux_a_port_of_another_user_counts_as_listening_and_is_not_stopped()
    {
        var runner = new FakeCommandRunner().Answer("ss -H -ltnp", "LISTEN 0 244 0.0.0.0:5432 0.0.0.0:*\n");
        var scanner = new PortScanner(runner, PortSystem.Linux, "/usr/bin/ss", "/bin/kill", PortScanner.LinuxRange) { FolderOf = _ => null };
        var settings = new PortsSettingsSource(new MemorySettingsStore());
        settings.Update(new PortsSettings { Watched = [new() { Port = 5432, Name = "Postgres" }] });
        var viewModel = new PortsViewModel(scanner, settings, new FakeOverlayState(), new FakeCommands(), TimeProvider.System);

        await viewModel.RefreshAsync(CancellationToken.None);

        Assert.Empty(viewModel.Missing);
        Assert.Equal(WidgetSeverity.Ok, viewModel.Status!.Severity);
        var row = Assert.Single(viewModel.Listeners);
        Assert.True(row.IsOwn);
        Assert.Equal("reachable from the network", row.Detail);
        Assert.False((await viewModel.FreeAsync(5432, 0, CancellationToken.None)).Succeeded);
        Assert.Equal("Show ports 32768 to 60999", viewModel.ShowAllText);
    }

    [Fact]
    public async Task On_Windows_a_program_that_does_not_close_by_itself_is_ended()
    {
        var alive = true;
        var runner = new FakeCommandRunner()
            .Answer("netstat.exe -ano", () => new CommandResult(0, alive ? "  TCP    127.0.0.1:5173   0.0.0.0:0   LISTENING   8120\n" : string.Empty, string.Empty))
            .Answer("taskkill.exe /PID 8120", () => new CommandResult(1, string.Empty, "This process can only be terminated forcefully."))
            .Answer("taskkill.exe /F /PID 8120", () =>
            {
                alive = false;
                return new CommandResult(0, "SUCCESS", string.Empty);
            });
        var scanner = new PortScanner(runner, PortSystem.Windows, "netstat.exe", "taskkill.exe") { NameOf = _ => "node", IsRunning = _ => alive, IsSystem = _ => false };
        var viewModel = new PortsViewModel(scanner, new PortsSettingsSource(new MemorySettingsStore()), new FakeOverlayState(), new FakeCommands(), TimeProvider.System)
        {
            StopPollDelay = TimeSpan.Zero,
        };
        await viewModel.RefreshAsync(CancellationToken.None);

        var result = await viewModel.FreeAsync(5173, 8120, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("Port 5173 is free", result.Message);
    }

    [Fact]
    public async Task On_Windows_a_program_that_runs_for_the_system_is_shown_but_not_stopped()
    {
        var runner = new FakeCommandRunner()
            .Answer("netstat.exe -ano", "  TCP    0.0.0.0:445   0.0.0.0:0   LISTENING   4\n  TCP    127.0.0.1:5173   0.0.0.0:0   LISTENING   8120\n");
        var scanner = new PortScanner(runner, PortSystem.Windows, "netstat.exe", "taskkill.exe") { NameOf = pid => pid == 4 ? "System" : "node", IsSystem = pid => pid == 4 };
        var viewModel = new PortsViewModel(scanner, new PortsSettingsSource(new MemorySettingsStore()), new FakeOverlayState(), new FakeCommands(), TimeProvider.System);

        await viewModel.RefreshAsync(CancellationToken.None);
        var result = await viewModel.FreeAsync(445, 4, CancellationToken.None);

        Assert.Equal([true, false], viewModel.Listeners.Select(row => row.IsOwn));
        Assert.False(result.Succeeded);
        Assert.Equal("System is part of Windows or a service", result.Message);
        Assert.DoesNotContain(runner.Calls, call => call.StartsWith("taskkill.exe", StringComparison.Ordinal));
        var targets = viewModel.Actions.Single(action => action.Id == PortsViewModel.FreeActionId).Targets!().Single().Targets;
        Assert.Equal(["Part of Windows or a service", null], targets.Select(target => target.Unavailable));
    }

    [Fact]
    public async Task Stop_in_the_list_asks_first_and_its_message_goes_away_again()
    {
        var freed = false;
        var runner = Runner(() => freed)
            .Answer("kill -TERM 501", () =>
            {
                freed = true;
                return new CommandResult(0, string.Empty, string.Empty);
            })
            .Answer("kill -0 501", () => new CommandResult(freed ? 1 : 0, string.Empty, string.Empty));
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero));
        var (viewModel, _, _) = Create(runner, time);
        await viewModel.RefreshAsync(CancellationToken.None);
        var row = viewModel.Listeners.Single(found => found.Pid == 501);

        await viewModel.FreeCommand.ExecuteAsync(row);
        Assert.DoesNotContain("kill -TERM 501", runner.Calls);

        viewModel.AskCommand.Execute(row);
        Assert.True(row.IsAsking);
        viewModel.KeepCommand.Execute(row);
        Assert.False(row.IsAsking);
        Assert.DoesNotContain("kill -TERM 501", runner.Calls);

        viewModel.AskCommand.Execute(row);
        await viewModel.FreeCommand.ExecuteAsync(row);
        Assert.Contains("kill -TERM 501", runner.Calls);
        Assert.Equal("Port 5173 is free", viewModel.Message);

        time.Now += TimeSpan.FromSeconds(5);
        await viewModel.RefreshAsync(CancellationToken.None);
        Assert.Equal("Port 5173 is free", viewModel.Message);

        time.Now += TimeSpan.FromSeconds(20);
        await viewModel.RefreshAsync(CancellationToken.None);
        Assert.Null(viewModel.Message);
    }

    [Fact]
    public void A_watched_port_is_saved_with_its_number_and_name_only() =>
        Assert.Equal("""{"Port":5432,"Name":"Postgres"}""", System.Text.Json.JsonSerializer.Serialize(new WatchedPort { Port = 5432, Name = "Postgres" }));

    [Theory]
    [InlineData("32768\t60999\n", 32768, 60999)]
    [InlineData("1024 65535", 1024, 65535)]
    public void Reads_the_range_Linux_hands_out(string text, int first, int last) =>
        Assert.Equal(new PortRange(first, last), PortScanner.ParseLinuxRange(text));

    private static FakeCommandRunner Runner(Func<bool>? nodeGone = null)
    {
        var gone = nodeGone ?? (() => false);
        return new FakeCommandRunner()
            .Answer(ListenCommand, () => new CommandResult(0, gone() ? Lsof[(Lsof.IndexOf("p77", StringComparison.Ordinal))..] : Lsof, string.Empty))
            .Answer("lsof -a -d cwd -p 501,77,900,910 -Fpn", Folders)
            .Answer("lsof -a -d cwd -p 77,900,910 -Fpn", Folders);
    }

    private static (PortsViewModel ViewModel, PortsSettingsSource Settings, FakeCommands Commands) Create(FakeCommandRunner runner, TimeProvider? timeProvider = null)
    {
        var settings = new PortsSettingsSource(new MemorySettingsStore());
        var commands = new FakeCommands();
        var viewModel = new PortsViewModel(new PortScanner(runner, PortSystem.MacOS, "/usr/sbin/lsof", "/bin/kill"), settings, new FakeOverlayState(), commands, timeProvider ?? TimeProvider.System)
        {
            StopPollDelay = TimeSpan.Zero,
        };
        return (viewModel, settings, commands);
    }

    private sealed class MemorySettingsStore : IWidgetSettingsStore
    {
        private readonly Dictionary<string, object> _values = [];

        public T Load<T>(string widgetId)
            where T : class, new() => _values.TryGetValue(widgetId, out var value) ? (T)value : new T();

        public void Save<T>(string widgetId, T settings)
            where T : class => _values[widgetId] = settings;
    }

    private sealed class FakeCommands : IOverlayCommands
    {
        public List<Uri> Opened { get; } = [];

        public void OpenSettings()
        {
        }

        public void OpenUrl(Uri url) => Opened.Add(url);
    }
}
