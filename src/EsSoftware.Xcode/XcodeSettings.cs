using System.Globalization;
using Meerkat.Abstractions;

namespace EsSoftware.Xcode;

public sealed class XcodeSettings
{
    public const double DefaultWarningGigabytes = 30;

    public double DerivedDataWarningGigabytes { get; set; } = DefaultWarningGigabytes;

    internal static bool IsValid(double gigabytes) => double.IsFinite(gigabytes) && gigabytes > 0 && gigabytes <= 100_000;

    internal static string Text(double gigabytes) => gigabytes.ToString("0.##", CultureInfo.InvariantCulture);
}

internal sealed class XcodeSettingsSource
{
    private readonly IWidgetSettingsStore _store;

    public XcodeSettingsSource(IWidgetSettingsStore store)
    {
        _store = store;
        Current = store.Load<XcodeSettings>(XcodeWidget.WidgetId);
        store.Reloaded += (_, _) =>
        {
            Current = store.Load<XcodeSettings>(XcodeWidget.WidgetId);
            Changed?.Invoke(this, EventArgs.Empty);
        };
    }

    public event EventHandler? Changed;

    public XcodeSettings Current { get; private set; }

    public double WarningGigabytes =>
        XcodeSettings.IsValid(Current.DerivedDataWarningGigabytes) ? Current.DerivedDataWarningGigabytes : XcodeSettings.DefaultWarningGigabytes;

    public long WarningBytes => (long)(WarningGigabytes * 1_000_000_000);

    public void Update(XcodeSettings settings)
    {
        Current = settings;
        _store.Save(XcodeWidget.WidgetId, settings);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class XcodeWidgetSettings(XcodeSettingsSource source) : IWidgetSettings
{
    public string Description => "When Meerkat tells you that the build folder of Xcode has grown too large.";

    public string OptionsTitle => "Warn me";

    public IReadOnlyList<WidgetOption> Options =>
    [
        new WidgetTextOption
        {
            Title = "DerivedData limit in GB",
            Hint = "DerivedData holds the build products and indexes of Xcode, and Xcode never empties it. Above this size the page warns you and offers to empty it; Xcode builds anew what it needs.",
            IsCode = true,
            Default = XcodeSettings.Text(XcodeSettings.DefaultWarningGigabytes),
            Placeholder = XcodeSettings.Text(XcodeSettings.DefaultWarningGigabytes),
            Get = () => XcodeSettings.Text(source.WarningGigabytes),
            Set = text =>
            {
                if (!TryParse(text, out var gigabytes))
                {
                    return "Enter a size in GB, for example 30.";
                }

                if (gigabytes != source.Current.DerivedDataWarningGigabytes)
                {
                    source.Update(new XcodeSettings { DerivedDataWarningGigabytes = gigabytes });
                }

                return null;
            },
        },
    ];

    internal static bool TryParse(string? text, out double gigabytes)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        return (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out gigabytes)
                || double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out gigabytes))
            && XcodeSettings.IsValid(gigabytes);
    }
}
