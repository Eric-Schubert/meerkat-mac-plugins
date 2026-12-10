namespace EsSoftware.Xcode.Tests;

public sealed class SimctlParserTests
{
    [Fact]
    public void Reads_every_simulator_with_its_runtime_and_size()
    {
        var simulators = SimctlParser.ParseDevices(Samples.Devices).ToDictionary(simulator => simulator.Udid);

        Assert.Equal(5, simulators.Count);
        var booted = simulators[Samples.Booted];
        Assert.Equal("iPhone 17", booted.Name);
        Assert.True(booted.IsBooted);
        Assert.Equal("iOS 27.2", booted.Runtime);
        Assert.Equal(5804896256, booted.DataSize);
        Assert.Equal(new DateTimeOffset(2026, 11, 28, 3, 25, 0, TimeSpan.Zero), booted.LastUsedAt);
        Assert.Equal("iOS 27.2", simulators[Samples.Duo].Runtime);
        Assert.Null(simulators[Samples.Duo].LastUsedAt);
        Assert.True(simulators[Samples.ProMax].CanBoot);
        Assert.False(simulators[Samples.Booted].CanBoot);
    }

    [Fact]
    public void An_unavailable_simulator_keeps_the_reason()
    {
        var simulator = SimctlParser.ParseDevices(Samples.Devices).Single(simulator => simulator.Udid == Samples.Unavailable);

        Assert.False(simulator.IsAvailable);
        Assert.False(simulator.CanBoot);
        Assert.False(simulator.CanErase);
        Assert.Equal("runtime profile not found using \"System\" match policy", simulator.AvailabilityError);
        Assert.Equal("iOS 17.5", simulator.Runtime);
    }

    [Fact]
    public void An_empty_list_has_no_simulators() =>
        Assert.Empty(SimctlParser.ParseDevices("""{"devices":{}}"""));

    [Theory]
    [InlineData("com.apple.CoreSimulator.SimRuntime.iOS-27-2", "iOS 27.2")]
    [InlineData("com.apple.CoreSimulator.SimRuntime.iOS-27-2-iPhone19-4", "iOS 27.2")]
    [InlineData("com.apple.CoreSimulator.SimRuntime.iOS-18-0", "iOS 18.0")]
    [InlineData("com.apple.CoreSimulator.SimRuntime.watchOS-11-4", "watchOS 11.4")]
    [InlineData("com.apple.CoreSimulator.SimRuntime.tvOS-18-2", "tvOS 18.2")]
    [InlineData("com.apple.CoreSimulator.SimRuntime.xrOS-2-1", "visionOS 2.1")]
    [InlineData("com.apple.CoreSimulator.SimRuntime.iOS-16-4-1", "iOS 16.4.1")]
    public void Names_a_runtime_as_Xcode_does(string identifier, string expected) =>
        Assert.Equal(expected, SimctlParser.RuntimeName(identifier));

    [Fact]
    public void Orders_runtime_versions_as_numbers() =>
        Assert.True(SimctlParser.RuntimeVersion("com.apple.CoreSimulator.SimRuntime.iOS-27-10") > SimctlParser.RuntimeVersion("com.apple.CoreSimulator.SimRuntime.iOS-27-2"));

    [Fact]
    public void Reads_the_installed_runtimes()
    {
        var runtimes = SimctlParser.ParseRuntimes(Samples.Runtimes);

        Assert.Equal(["iOS 27.2", "iOS 27.2", "iOS 27.0", "watchOS 11.4"], runtimes.Select(runtime => runtime.Name));
        var bundled = runtimes.Single(runtime => runtime.Build == "24A434");
        Assert.False(bundled.Deletable);
        Assert.Equal(8067000161, bundled.Size);
        Assert.Equal(new DateTimeOffset(2026, 11, 27, 6, 55, 6, TimeSpan.Zero), bundled.LastUsedAt);
        Assert.Equal("Unusable", runtimes[^1].State);
    }
}
