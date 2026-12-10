using Avalonia;
using Avalonia.Markup.Xaml;

namespace EsSoftware.Views.Tests;

public sealed class TestApp : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);
}
