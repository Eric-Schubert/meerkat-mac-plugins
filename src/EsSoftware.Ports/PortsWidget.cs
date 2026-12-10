using Avalonia.Controls;
using EsSoftware.MacDev;
using Meerkat.Abstractions;

namespace EsSoftware.Ports;

public sealed class PortsWidget : IOverlayWidget
{
    internal const string WidgetId = "es-ports";

    private readonly PortsViewModel _viewModel;
    private readonly PortsWidgetSettings _settings;
    private PortsView? _view;

    public PortsWidget(IOverlayState overlayState, IWidgetSettingsStore settingsStore, IOverlayCommands commands)
    {
        var settings = new PortsSettingsSource(settingsStore);
        var scanner = new PortScanner(CommandRunner.Instance);
        _viewModel = new PortsViewModel(scanner, settings, overlayState, commands, TimeProvider.System);
        _settings = new PortsWidgetSettings(settings, scanner.HandedOut);
    }

    public event EventHandler? StatusChanged
    {
        add => _viewModel.StatusChanged += value;
        remove => _viewModel.StatusChanged -= value;
    }

    public string Id => WidgetId;

    public string Title => "Ports";

    public string Icon => "\uE977";

    public Control View => _view ??= new PortsView { DataContext = _viewModel };

    public IWidgetSettings Settings => _settings;

    public WidgetStatus? Status => _viewModel.Status;

    public IReadOnlyList<WidgetAlert> Alerts => _viewModel.Alerts;

    public IReadOnlyList<WidgetAction> Actions => _viewModel.Actions;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _viewModel.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => _viewModel.StopAsync();
}
