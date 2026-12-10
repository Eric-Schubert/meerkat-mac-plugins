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
        Assert.Equal("1 more port above 49151", viewModel.HiddenText);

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
    public void The_settings_page_refuses_what_is_not_a_port()
    {
        var (_, settings, _) = Create(Runner());
        var page = new PortsSettingsViewModel(settings) { NewPort = "70000", NewName = "x" };

        page.AddCommand.Execute(null);

        Assert.NotNull(page.Error);
        Assert.Empty(settings.Current.Watched);

        page.NewPort = ":5432";
        page.AddCommand.Execute(null);

        Assert.Null(page.Error);
        Assert.Equal("x", Assert.Single(settings.Current.Watched).Name);
    }

    private static FakeCommandRunner Runner(Func<bool>? nodeGone = null)
    {
        var gone = nodeGone ?? (() => false);
        return new FakeCommandRunner()
            .Answer(ListenCommand, () => new CommandResult(0, gone() ? Lsof[(Lsof.IndexOf("p77", StringComparison.Ordinal))..] : Lsof, string.Empty))
            .Answer("lsof -a -d cwd -p 501,77,900,910 -Fpn", Folders)
            .Answer("lsof -a -d cwd -p 77,900,910 -Fpn", Folders);
    }

    private static (PortsViewModel ViewModel, PortsSettingsSource Settings, FakeCommands Commands) Create(FakeCommandRunner runner)
    {
        var settings = new PortsSettingsSource(new MemorySettingsStore());
        var commands = new FakeCommands();
        var viewModel = new PortsViewModel(new PortScanner(runner), settings, new FakeOverlayState(), commands, TimeProvider.System)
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
