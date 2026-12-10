using System.Globalization;
using Meerkat.Abstractions;

namespace EsSoftware.Signing;

public sealed class SigningSettings
{
    public int WarnDays { get; set; } = Expiry.DefaultWarnDays;
}

internal sealed class SigningSettingsSource
{
    private readonly IWidgetSettingsStore _store;

    public SigningSettingsSource(IWidgetSettingsStore store)
    {
        _store = store;
        WarnDays = Load();
        _store.Reloaded += OnReloaded;
    }

    public event EventHandler? Changed;

    public int WarnDays { get; private set; }

    public void SetWarnDays(int days)
    {
        if (days == WarnDays)
        {
            return;
        }

        WarnDays = days;
        _store.Save(SigningWidget.WidgetId, new SigningSettings { WarnDays = days });
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private int Load() => Expiry.ValidWarnDays(_store.Load<SigningSettings>(SigningWidget.WidgetId).WarnDays);

    private void OnReloaded(object? sender, EventArgs e)
    {
        var days = Load();
        if (days != WarnDays)
        {
            WarnDays = days;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

internal sealed class SigningWidgetSettings(SigningSettingsSource source) : IWidgetSettings
{
    public string Description => "When Meerkat tells you that a signing certificate or a provisioning profile runs out.";

    public string OptionsTitle => "Warn me";

    public IReadOnlyList<WidgetOption> Options =>
    [
        new WidgetTextOption
        {
            Title = "Days before expiry",
            Hint = $"A certificate or profile that expires within this many days gets a warning on the page. In its last {Expiry.UrgentDays} days it shows in the status bar too.",
            IsCode = true,
            Default = Days(Expiry.DefaultWarnDays),
            Placeholder = Days(Expiry.DefaultWarnDays),
            Get = () => Days(source.WarnDays),
            Set = text =>
            {
                if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var days) || days is < 1 or > Expiry.MaximumWarnDays)
                {
                    return $"Enter a number of days from 1 to {Days(Expiry.MaximumWarnDays)}.";
                }

                source.SetWarnDays(days);
                return null;
            },
        },
    ];

    private static string Days(int days) => days.ToString(CultureInfo.InvariantCulture);
}
