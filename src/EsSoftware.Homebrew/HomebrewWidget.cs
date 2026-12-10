using Avalonia.Controls;
using EsSoftware.MacDev;
using Meerkat.Abstractions;

namespace EsSoftware.Homebrew;

public sealed class HomebrewWidget : IOverlayWidget
{
    private readonly HomebrewViewModel _viewModel;
    private HomebrewView? _view;

    internal const string WidgetId = "es-homebrew";

    public HomebrewWidget(IOverlayState overlayState, IWidgetSettingsStore settingsStore, IOverlayCommands commands)
    {
        var settings = new HomebrewSettingsSource(settingsStore);
        _viewModel = new HomebrewViewModel(new BrewClient(CommandRunner.Instance, BrewClient.Find()), overlayState, TimeProvider.System, settings, commands);
        Settings = new HomebrewWidgetSettings(settings);
    }

    public event EventHandler? StatusChanged
    {
        add => _viewModel.StatusChanged += value;
        remove => _viewModel.StatusChanged -= value;
    }

    public string Id => WidgetId;

    public string Title => "Homebrew";

    public string Icon => "\uE7B8";

    public Control View => _view ??= new HomebrewView { DataContext = _viewModel };

    public IWidgetSettings? Settings { get; }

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
