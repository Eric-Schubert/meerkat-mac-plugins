using System.Text.Json;
using Meerkat.Abstractions;

namespace EsSoftware.Xcode.Tests;

internal sealed class MemorySettingsStore : IWidgetSettingsStore
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public event EventHandler? Reloaded;

    public int Saves { get; private set; }

    public T Load<T>(string widgetId)
        where T : class, new() =>
        _values.TryGetValue(widgetId, out var json) ? JsonSerializer.Deserialize<T>(json) ?? new T() : new T();

    public void Save<T>(string widgetId, T settings)
        where T : class
    {
        _values[widgetId] = JsonSerializer.Serialize(settings);
        Saves++;
    }

    public void EditByHand(string widgetId, string json)
    {
        _values[widgetId] = json;
        Reloaded?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"es-xcode-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public string File(string relative, int bytes)
    {
        var path = Combine(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var content = new byte[bytes];
        Array.Fill(content, (byte)0x5A);
        System.IO.File.WriteAllBytes(path, content);
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}

internal sealed class UnixFactAttribute : Xunit.FactAttribute
{
    public UnixFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "Needs symbolic links and Unix file modes.";
        }
    }
}
