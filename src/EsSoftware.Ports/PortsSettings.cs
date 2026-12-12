using System.Globalization;
using System.Text.Json.Serialization;
using Avalonia.Threading;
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

    [JsonIgnore]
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

    public IReadOnlyList<WidgetOption> Options =>
    [
        new WidgetListOption
        {
            Title = "Ports to watch",
            Hint = "The ports your work depends on, such as 5432 for a local Postgres. When nothing listens on one of them, Meerkat shows an error in the status bar until it is back.",
            Columns = [new WidgetListColumn("Port") { IsCode = true, IsShort = true }, new WidgetListColumn("Name")],
            Get = () => [.. _source.Current.Watched.Select(watched => (IReadOnlyList<string>)[Number(watched.Port), watched.Name])],
            Add = Watch,
            Remove = index =>
            {
                var watched = _source.Current.Watched.ToList();
                if (index >= 0 && index < watched.Count)
                {
                    watched.RemoveAt(index);
                    _source.Update(new PortsSettings { Watched = watched, ShowAll = _source.Current.ShowAll });
                }
            },
        },
        new WidgetToggleOption
        {
            Title = "Show ports the system hands out",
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

    private static string Number(int port) => port.ToString(CultureInfo.InvariantCulture);

    private string? Watch(IReadOnlyList<string> entry)
    {
        var text = entry.Count > 0 ? entry[0].Trim().TrimStart(':') : string.Empty;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            return "A port is a number from 1 to 65535.";
        }

        if (_source.Current.Watched.Any(watched => watched.Port == port))
        {
            return $"Port {Number(port)} is watched already.";
        }

        var name = entry.Count > 1 ? entry[1].Trim() : string.Empty;
        var added = new WatchedPort { Port = port, Name = name.Length == 0 ? $"Port {Number(port)}" : name };
        _source.Update(new PortsSettings { Watched = [.. _source.Current.Watched, added], ShowAll = _source.Current.ShowAll });
        return null;
    }
}
