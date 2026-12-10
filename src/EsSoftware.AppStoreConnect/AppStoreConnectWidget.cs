using Avalonia.Controls;
using Meerkat.Abstractions;

namespace EsSoftware.AppStoreConnect;

public sealed class AppStoreConnectWidget : IOverlayWidget
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(15) })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    private readonly AppStoreConnectViewModel _viewModel;
    private AppStoreConnectView? _view;

    public AppStoreConnectWidget(
        IOverlayState overlayState,
        IWidgetSettingsStore settingsStore,
        IWidgetSecretStore secretStore,
        IOverlayCommands overlayCommands,
        IMeerkatApp app)
    {
        var settings = new AscSettingsSource(settingsStore, secretStore, app.Accounts);
        settings.Start();
        var client = new AscClient(Http, TimeProvider.System);
        _viewModel = new AppStoreConnectViewModel(client, settings, overlayCommands, overlayState, TimeProvider.System);
        Settings = new AscWidgetSettings(settings, client, overlayCommands);
    }

    public event EventHandler? StatusChanged
    {
        add => _viewModel.StatusChanged += value;
        remove => _viewModel.StatusChanged -= value;
    }

    public string Id => AscSettingsSource.WidgetId;

    public string Title => "App Store Connect";

    public string Icon => "\uE774";

    public Control View => _view ??= new AppStoreConnectView { DataContext = _viewModel };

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
