using Avalonia.Controls;
using EsSoftware.MacDev;
using Meerkat.Abstractions;

namespace EsSoftware.Signing;

public sealed class SigningWidget : IOverlayWidget
{
    internal const string WidgetId = "es-signing";

    private readonly SigningViewModel _viewModel;
    private SigningView? _view;

    public SigningWidget(IOverlayState overlayState, IOverlayCommands commands, IWidgetSettingsStore settingsStore)
    {
        var settings = new SigningSettingsSource(settingsStore);
        _viewModel = new SigningViewModel(
            new KeychainClient(CommandRunner.Instance),
            ProvisioningProfiles.ForCurrentUser(),
            settings,
            commands,
            overlayState,
            TimeProvider.System);
        Settings = new SigningWidgetSettings(settings);
    }

    public event EventHandler? StatusChanged
    {
        add => _viewModel.StatusChanged += value;
        remove => _viewModel.StatusChanged -= value;
    }

    public string Id => WidgetId;

    public string Title => "Signing";

    public string Icon => "\uEA18";

    public Control View => _view ??= new SigningView { DataContext = _viewModel };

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
