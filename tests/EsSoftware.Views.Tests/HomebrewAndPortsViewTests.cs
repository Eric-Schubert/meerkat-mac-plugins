using EsSoftware.Homebrew;
using EsSoftware.MacDev.Tests;
using EsSoftware.Ports;
using Meerkat.Abstractions;

namespace EsSoftware.Views.Tests;

public sealed class HomebrewAndPortsViewTests
{
    [Fact]
    public Task Homebrew_page_puts_the_failed_service_first() => Headless.Run(async () =>
    {
        var runner = new FakeCommandRunner()
            .Answer("brew services info --all --json", """
                [
                  {"name":"redis","status":"started","running":true,"pid":812,"user":"someone"},
                  {"name":"postgresql@16","status":"error","running":false,"exit_code":1,"user":"someone"},
                  {"name":"dbus","status":"none","running":false},
                  {"name":"unbound","status":"started","running":true,"pid":90,"user":"root"}
                ]
                """)
            .Answer("brew outdated --json=v2", """{"formulae":[{"name":"git"},{"name":"node"}],"casks":[]}""");
        var viewModel = new HomebrewViewModel(new BrewClient(runner, "/opt/homebrew/bin/brew"), new FakeOverlayState(), TimeProvider.System);
        await viewModel.RefreshAsync(CancellationToken.None);

        var window = Headless.Show(new HomebrewView { DataContext = viewModel });
        Headless.Capture(window, "homebrew");

        var texts = window.Texts();
        Assert.Contains("failed · exit code 1", texts);
        Assert.Contains("running · PID 90 · as root", texts);
        Assert.Contains("2 packages can be upgraded", texts);
        Assert.True(texts.ToList().IndexOf("postgresql@16") < texts.ToList().IndexOf("redis"));
        window.Close();
    });

    [Fact]
    public Task Homebrew_page_says_where_to_get_Homebrew_when_it_is_missing() => Headless.Run(async () =>
    {
        var commands = new NoCommands();
        var viewModel = new HomebrewViewModel(new BrewClient(new FakeCommandRunner(), null), new FakeOverlayState(), TimeProvider.System, commands: commands);
        await viewModel.RefreshAsync(CancellationToken.None);

        var window = Headless.Show(new HomebrewView { DataContext = viewModel }, height: 260);
        Headless.Capture(window, "homebrew-missing");

        Assert.Contains("Homebrew is not installed", window.Texts());
        Assert.DoesNotContain("No Homebrew services", window.Texts());
        viewModel.OpenHomebrewPageCommand.Execute(null);
        Assert.Equal(new Uri("https://brew.sh"), Assert.Single(commands.Opened));
        window.Close();
    });

    [Fact]
    public Task Ports_page_shows_what_is_missing_and_who_listens() => Headless.Run(async () =>
    {
        var runner = new FakeCommandRunner()
            .Answer("lsof +c 0 -nP -iTCP -sTCP:LISTEN -FpcLn", """
                p501
                cnode
                n127.0.0.1:5173
                p77
                cpostgres
                n*:5432
                p910
                crapportd
                n*:49161
                """)
            .Answer("lsof -a -d cwd -p 501,77,910 -Fpn", """
                p501
                n/Users/someone/Developer/shop/web
                """);
        var settings = new PortsSettingsSource(new MemorySettingsStore());
        settings.Update(new PortsSettings { Watched = [new() { Port = 5432, Name = "Postgres" }, new() { Port = 6379, Name = "Redis" }] });
        var viewModel = new PortsViewModel(new PortScanner(runner, PortSystem.MacOS, "/usr/sbin/lsof", "/bin/kill"), settings, new FakeOverlayState(), new NoCommands(), TimeProvider.System);
        await viewModel.RefreshAsync(CancellationToken.None);

        var window = Headless.Show(new PortsView { DataContext = viewModel });
        Headless.Capture(window, "ports");

        var texts = window.Texts();
        Assert.Contains("Redis", texts);
        Assert.Contains("is not listening", texts);
        Assert.Contains(":5173", texts);
        Assert.Contains("postgres · Postgres", texts);
        Assert.Contains("1 more port from 49152 to 65535", texts);
        Assert.DoesNotContain("Unsaved work is lost.", texts);

        viewModel.AskCommand.Execute(viewModel.Listeners.Single(row => row.Pid == 501));
        Headless.Capture(window, "ports-asking");

        Assert.Contains("Unsaved work is lost.", window.Texts());
        window.Close();
    });

    private sealed class MemorySettingsStore : IWidgetSettingsStore
    {
        private readonly Dictionary<string, object> _values = [];

        public T Load<T>(string widgetId)
            where T : class, new() => _values.TryGetValue(widgetId, out var value) ? (T)value : new T();

        public void Save<T>(string widgetId, T settings)
            where T : class => _values[widgetId] = settings;
    }

    private sealed class NoCommands : IOverlayCommands
    {
        public void OpenSettings()
        {
        }

        public List<Uri> Opened { get; } = [];

        public void OpenUrl(Uri url) => Opened.Add(url);
    }
}
