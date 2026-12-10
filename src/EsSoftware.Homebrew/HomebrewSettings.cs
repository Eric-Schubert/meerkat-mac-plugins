using Avalonia.Threading;
using Meerkat.Abstractions;

namespace EsSoftware.Homebrew;

public sealed class HomebrewSettings
{
    public bool ShowOutdated { get; set; } = true;
}

internal sealed class HomebrewSettingsSource
{
    private readonly IWidgetSettingsStore _store;

    public HomebrewSettingsSource(IWidgetSettingsStore store)
    {
        _store = store;
        Current = store.Load<HomebrewSettings>(HomebrewWidget.WidgetId);
        store.Reloaded += (_, _) =>
        {
            Current = store.Load<HomebrewSettings>(HomebrewWidget.WidgetId);
            Changed?.Invoke(this, EventArgs.Empty);
        };
    }

    public event EventHandler? Changed;

    public HomebrewSettings Current { get; private set; }

    public void Update(HomebrewSettings settings)
    {
        Current = settings;
        _store.Save(HomebrewWidget.WidgetId, settings);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class HomebrewWidgetSettings : IWidgetSettings
{
    private readonly HomebrewSettingsSource _source;

    public HomebrewWidgetSettings(HomebrewSettingsSource source)
    {
        _source = source;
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

    public string Description => "The services Homebrew runs on this Mac, such as a local database. One that fails is an error with the end of its log.";

    public IReadOnlyList<WidgetOption> Options =>
    [
        new WidgetToggleOption
        {
            Title = "Count packages that can be upgraded",
            Hint = "Asks brew outdated every 6 hours and shows the number on the page. It only counts; upgrading stays with you and brew upgrade.",
            Default = true,
            Get = () => _source.Current.ShowOutdated,
            Set = value =>
            {
                if (value != _source.Current.ShowOutdated)
                {
                    _source.Update(new HomebrewSettings { ShowOutdated = value });
                }
            },
        },
    ];
}
