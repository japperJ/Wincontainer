using FluentAssertions;

namespace WinContainers.Tests.Unit.Logging;

/// <summary>
/// Source-contract guards for the Logs tab wiring. The WinUI App project cannot be referenced
/// from the unit tests, so its wiring is asserted by reading the source, following the
/// convention of <c>OutputServiceTests</c> and <c>WslcServiceClientStreamingTests</c>.
/// </summary>
public sealed class LogsTabSessionContractTests
{
    private static string ReadAppSource(string relativePath) =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, relativePath)));

    private static string DetailPageSource() =>
        ReadAppSource("../../../../../src/WinContainers.App/Pages/ContainerDetailPage.xaml.cs");

    private static string DetailPageXaml() =>
        ReadAppSource("../../../../../src/WinContainers.App/Pages/ContainerDetailPage.xaml");

    [Fact]
    public void LogsTab_ShouldNotOwnARefreshTimer()
    {
        var source = DetailPageSource();

        source.Should().NotContain("DispatcherTimer");
        source.Should().NotContain("_logsTimer");
        source.Should().NotContain("StartLogsTimer");
        source.Should().NotContain("StopLogsTimer");
    }

    [Fact]
    public void DetailViewModel_ShouldNotPollLogsItself()
    {
        var source = ReadAppSource("../../../../../src/WinContainers.App/ViewModels/ContainerDetailViewModel.cs");

        source.Should().NotContain("Auto-refreshing every 3s");
        source.Should().NotContain("public async Task LoadLogsAsync()");
    }

    [Fact]
    public void LogsTab_ShouldAttachOnLoadedAndDetachOnUnloaded()
    {
        var source = DetailPageSource();

        source.Should().Contain("Loaded +=");
        source.Should().Contain("Unloaded +=");
        source.Should().Contain("AttachLogs()");
        source.Should().Contain("DetachLogs()");
    }

    [Fact]
    public void LogsTab_ShouldBindTheSharedSessionViewWithStatusAndRetry()
    {
        var xaml = DetailPageXaml();

        xaml.Should().Contain("ViewModel.Logs.Text");
        xaml.Should().Contain("ViewModel.Logs.StatusText");
        xaml.Should().Contain("ViewModel.Logs.CanRetry");
        xaml.Should().Contain("RetryLogsButton_Click");
    }

    [Fact]
    public void LogSessionViewModel_ShouldSubscribeToARegistrySessionAndNeverOwnOne()
    {
        var source = ReadAppSource("../../../../../src/WinContainers.App/ViewModels/LogSessionViewModel.cs");

        source.Should().Contain("_registry.GetOrCreate(");
        source.Should().Contain(".Subscribe()");
        source.Should().Contain("_subscription?.Dispose()");
        source.Should().NotContain("new LogSession(");

        source.Should().Contain("Streaming");
        source.Should().Contain("Reconnecting");
        source.Should().Contain("Polling");
        source.Should().Contain("Stopped");
    }

    [Fact]
    public void ContainerLogStreamSource_ShouldStreamOverSseAndPollTheTailEndpoint()
    {
        var source = ReadAppSource("../../../../../src/WinContainers.App/Services/ContainerLogStreamSource.cs");

        source.Should().Contain("ILogStreamSource");
        source.Should().Contain("GetContainerLogStreamAsync");
        source.Should().Contain("GetContainerLogsAsync");
        source.Should().Contain("LogSourceUnavailableException");
    }

    [Fact]
    public void App_ShouldRegisterTheLogSessionRegistryAsASingleton()
    {
        var source = ReadAppSource("../../../../../src/WinContainers.App/App.xaml.cs");

        source.Should().Contain("AddSingleton<LogSessionRegistry>");
    }
}
