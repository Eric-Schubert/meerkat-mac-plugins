using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meerkat.Abstractions;

namespace EsSoftware.Ports;

public sealed class PortsSettings
{
    public List<WatchedPort> Watched { get; set; } = [];

    public bool ShowAll { get; set; }
}

public sealed class WatchedPort
{
    public int Port { get; set; }

    public string Name { get; set; } = string.Empty;

    public string PortText => $":{Port.ToString(CultureInfo.InvariantCulture)}";
}

internal sealed class PortsSettingsSource
{
    private readonly IWidgetSettingsStore _store;

    public PortsSettingsSource(IWidgetSettingsStore store)
    {
        _store = store;
        Current = store.Load<PortsSettings>(PortsWidget.WidgetId);
        store.Reloaded += (_, _) =>
        {
            Current = store.Load<PortsSettings>(PortsWidget.WidgetId);
            Changed?.Invoke(this, EventArgs.Empty);
        };
    }

    public event EventHandler? Changed;

    public PortsSettings Current { get; private set; }

    public void Update(PortsSettings settings)
    {
        Current = settings;
        _store.Save(PortsWidget.WidgetId, settings);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class PortsWidgetSettings : IWidgetSettings
{
    private readonly PortsSettingsSource _source;

    private readonly PortRange _handedOut;

    public PortsWidgetSettings(PortsSettingsSource source, PortRange? handedOut = null)
    {
        _source = source;
        _handedOut = handedOut ?? PortScanner.IanaRange;
        source.Changed += (_, _) =>
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                Dispatcher.UIThread.Post(() => Changed?.Invoke(this, EventArgs.Empty));
            }
        };
    }

    public event EventHandler? Changed;

    public string Description => "Which of your programs listen on which port, and the ports that must never be silent.";

    public string OptionsTitle => "Show";

    public IReadOnlyList<WidgetOption> Options =>
    [
        new WidgetToggleOption
        {
            Title = "Ports the system hands out",
            Hint = string.Create(
                CultureInfo.InvariantCulture,
                $"Ports {_handedOut.First} to {_handedOut.Last}, which the system gives to a program that asks for any port. Apps mostly use them to talk to their own helpers. A port you watch is shown wherever it is."),
            Default = false,
            Get = () => _source.Current.ShowAll,
            Set = value =>
            {
                if (value != _source.Current.ShowAll)
                {
                    _source.Update(new PortsSettings { Watched = _source.Current.Watched, ShowAll = value });
                }
            },
        },
    ];

    public Control CreateSection() => new PortsSettingsView { DataContext = new PortsSettingsViewModel(_source) };
}

public sealed partial class PortsSettingsViewModel : ObservableObject
{
    private readonly PortsSettingsSource _source;

    [ObservableProperty]
    private string _newPort = string.Empty;

    [ObservableProperty]
    private string _newName = string.Empty;

    [ObservableProperty]
    private string? _error;

    internal PortsSettingsViewModel(PortsSettingsSource source)
    {
        _source = source;
        foreach (var watched in source.Current.Watched.OrderBy(watched => watched.Port))
        {
            Watched.Add(watched);
        }
    }

    public ObservableCollection<WatchedPort> Watched { get; } = [];

    [RelayCommand]
    private void Add()
    {
        if (!int.TryParse(NewPort.Trim().TrimStart(':'), NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            Error = "A port is a number from 1 to 65535.";
            return;
        }

        if (Watched.Any(watched => watched.Port == port))
        {
            Error = $"Port {port.ToString(CultureInfo.InvariantCulture)} is watched already.";
            return;
        }

        var name = NewName.Trim();
        var entry = new WatchedPort { Port = port, Name = name.Length == 0 ? $"Port {port.ToString(CultureInfo.InvariantCulture)}" : name };
        var index = Watched.TakeWhile(watched => watched.Port < port).Count();
        Watched.Insert(index, entry);
        Error = null;
        NewPort = string.Empty;
        NewName = string.Empty;
        Store();
    }

    [RelayCommand]
    private void Remove(WatchedPort watched)
    {
        Watched.Remove(watched);
        Store();
    }

    private void Store() =>
        _source.Update(new PortsSettings { Watched = [.. Watched], ShowAll = _source.Current.ShowAll });
}
