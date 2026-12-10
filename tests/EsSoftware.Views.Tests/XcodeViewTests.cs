using EsSoftware.MacDev.Tests;
using EsSoftware.Xcode;
using EsSoftware.Xcode.Tests;

namespace EsSoftware.Views.Tests;

public sealed class XcodeViewTests
{
    [Fact]
    public Task Xcode_page_lists_simulators_and_disk() => Headless.Run(async () =>
    {
        using var derivedData = new TempFolder();
        var runner = new FakeCommandRunner()
            .Answer("xcode-select -p", "/Applications/Xcode.app/Contents/Developer\n")
            .Answer("xcrun simctl list devices --json", Samples.Devices)
            .Answer("xcrun simctl runtime list --json", Samples.Runtimes);
        var settings = new XcodeSettingsSource(new MemorySettingsStore());
        var viewModel = new XcodeViewModel(
            new SimctlClient(runner, "/usr/bin/xcrun", "/usr/bin/xcode-select"),
            settings,
            new DerivedData(runner, derivedData.Path),
            new FakeOverlayState(),
            TimeProvider.System);
        await viewModel.RefreshAsync(CancellationToken.None);

        var window = Headless.Show(new XcodeView { DataContext = viewModel }, height: 760);
        Headless.Capture(window, "xcode");
        Assert.Contains("iPhone 17", window.Texts());
        window.Close();
    });
}
