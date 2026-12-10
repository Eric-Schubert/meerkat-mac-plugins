using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Logging;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace EsSoftware.Views.Tests;

internal static class Headless
{
    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(Headless)));

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TestApp>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    public static Task Run(Func<Task> test) => Session.Value.Dispatch(
        async () =>
        {
            var log = new Complaints();
            var previous = Logger.Sink;
            Logger.Sink = log;
            try
            {
                await test();
            }
            finally
            {
                Logger.Sink = previous;
            }

            Assert.Empty(log.Messages);
            return true;
        },
        CancellationToken.None);

    public static Window Show(Control content, double width = 600, double height = 520)
    {
        var window = new Window { Content = content, Width = width, Height = height, Background = Avalonia.Media.Brush.Parse("#FF16181D") };
        window.Show();
        Settle();
        return window;
    }

    public static void Settle()
    {
        for (var pass = 0; pass < 3; pass++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        Dispatcher.UIThread.RunJobs();
    }

    public static void Capture(Window window, string name)
    {
        var folder = Path.Combine(RepositoryRoot(), "artifacts", "screens");
        Directory.CreateDirectory(folder);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(folder, $"{name}.png"), new PngBitmapEncoderOptions());
    }

    public static IEnumerable<T> All<T>(this Visual root) => root.GetVisualDescendants().OfType<T>();

    public static IReadOnlyList<string> Texts(this Visual root) =>
        root.All<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text).OfType<string>().ToList();

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "src")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? AppContext.BaseDirectory;
    }

    private sealed class Complaints : ILogSink
    {
        public List<string> Messages { get; } = [];

        public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Warning;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) => Log(level, area, source, messageTemplate, []);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (IsEnabled(level, area))
            {
                Messages.Add($"{area}: {messageTemplate} [{string.Join(", ", propertyValues)}]");
            }
        }
    }
}
