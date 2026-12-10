using Avalonia.Threading;
using EsSoftware.Homebrew;
using EsSoftware.MacDev.Tests;
using EsSoftware.Ports;
using EsSoftware.Signing;
using EsSoftware.Xcode;
using Meerkat.Abstractions;

namespace EsSoftware.Views.Tests;

public sealed class LiveTests
{
    [Fact]
    public Task Widgets_read_this_Mac() => Headless.Run(async () =>
    {
        if (Environment.GetEnvironmentVariable("MACDEV_LIVE") != "1")
        {
            return;
        }

        var state = new FakeOverlayState();
        var store = new Xcode.Tests.MemorySettingsStore();
        var commands = new Signing.Tests.FakeOverlayCommands();
        IOverlayWidget[] widgets =
        [
            new HomebrewWidget(state, store, commands),
            new PortsWidget(state, store, commands),
            new XcodeWidget(state, store),
            new SigningWidget(state, commands, store),
        ];
        var lines = new List<string>();
        foreach (var widget in widgets)
        {
            await widget.StartAsync(CancellationToken.None);
        }

        for (var waited = 0; waited < 60 && widgets.Any(widget => widget.Status is null && widget.Id != "es-ports"); waited++)
        {
            await Task.Delay(500);
            Dispatcher.UIThread.RunJobs();
        }

        await Task.Delay(3000);
        foreach (var widget in widgets)
        {
            lines.Add($"{widget.Id}: {widget.Status?.ToString() ?? "no status"}; alerts: {string.Join(" | ", widget.Alerts.Select(alert => alert.Title))}; actions: {string.Join(", ", widget.Actions.Select(action => action.Id))}");
            var window = Headless.Show(widget.View, height: 700);
            Headless.Capture(window, $"live-{widget.Id}");
            window.Close();
            await widget.StopAsync(CancellationToken.None);
        }

        await File.WriteAllLinesAsync(Path.Combine(Path.GetDirectoryName(typeof(LiveTests).Assembly.Location)!, "live.txt"), lines);
    });
}
