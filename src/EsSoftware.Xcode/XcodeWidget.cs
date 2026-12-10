using Avalonia.Controls;
using EsSoftware.MacDev;
using Meerkat.Abstractions;

namespace EsSoftware.Xcode;

public sealed class XcodeWidget : IOverlayWidget
{
    internal const string WidgetId = "es-xcode";

    private readonly XcodeViewModel _viewModel;
    private readonly XcodeWidgetSettings _settings;
    private XcodeView? _view;

    public XcodeWidget(IOverlayState overlayState, IWidgetSettingsStore settingsStore)
    {
        var settings = new XcodeSettingsSource(settingsStore);
        _settings = new XcodeWidgetSettings(settings);
        _viewModel = new XcodeViewModel(
            SimctlClient.Create(CommandRunner.Instance),
            settings,
            new DerivedData(CommandRunner.Instance, DerivedData.DefaultPath),
            overlayState,
            TimeProvider.System);
    }

    public event EventHandler? StatusChanged
    {
        add => _viewModel.StatusChanged += value;
        remove => _viewModel.StatusChanged -= value;
    }

    public string Id => WidgetId;

    public string Title => "Xcode";

    public string Icon => "\uE943";

    public Control View => _view ??= new XcodeView { DataContext = _viewModel };

    public IWidgetSettings? Settings => _settings;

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
