using FluentAssertions;

namespace WinContainers.Tests.Unit;

public sealed class EndpointSettingsTests
{
    private static string ReadAppSource(string relativePath)
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App",
            relativePath));
        return File.ReadAllText(path);
    }

    [Fact]
    public void WslcServiceClient_ShouldExposeTheBaseUrlCapturedAtConstruction()
    {
        var contract = ReadAppSource("Services/IWslcServiceClient.cs");
        var client = ReadAppSource("Services/WslcServiceClient.cs");

        contract.Should().Contain("string BaseUrl { get; }");
        client.Should().Contain("_baseUrl = baseUrl.TrimEnd('/');");
        client.Should().Contain("public string BaseUrl => _baseUrl;");
    }

    [Fact]
    public void SettingsViewModel_ShouldReportTheActiveClientEndpointOnLoad()
    {
        var source = ReadAppSource("ViewModels/SettingsViewModel.cs");

        source.Should().Contain("StatusText = $\"Current endpoint: {_serviceClient.BaseUrl}\";");
        source.Should().NotContain("StatusText = $\"Current endpoint: {ServiceEndpointResolver.Resolve()}\";");
    }

    [Fact]
    public void SettingsViewModel_ApplyPort_ShouldSayRestartIsRequiredAndReportTheActiveEndpoint()
    {
        var source = ReadAppSource("ViewModels/SettingsViewModel.cs");

        var methodStart = source.IndexOf("public void ApplyPort()", StringComparison.Ordinal);
        methodStart.Should().BeGreaterThanOrEqualTo(0);
        var methodEnd = source.IndexOf("\n    }", methodStart, StringComparison.Ordinal);
        methodEnd.Should().BeGreaterThan(methodStart);

        var methodSource = source.Substring(methodStart, methodEnd - methodStart);
        methodSource.Should().Contain("Environment.SetEnvironmentVariable(\"WINCONTAINERS_SERVICE_PORT\", port);");
        methodSource.Should().Contain("settings.ApiPort = port;");
        methodSource.Should().Contain("_settingsService.Save(settings);");
        methodSource.Should().Contain("Port saved. Restart WinContainers to apply endpoint {ServiceEndpointResolver.Resolve()}. Current endpoint: {_serviceClient.BaseUrl}");
        methodSource.Should().NotContain("Updated endpoint:");
    }

    [Fact]
    public void AppSettings_ShouldPersistApiPort()
    {
        var settings = ReadAppSource("Services/AppSettings.cs");

        settings.Should().Contain("public string? ApiPort { get; set; }");
    }

    [Fact]
    public void AppStartup_ShouldApplyPersistedApiPortBeforeConstructingTheService()
    {
        var source = ReadAppSource("App.xaml.cs");

        var applyIndex = source.IndexOf("Environment.SetEnvironmentVariable(\"WINCONTAINERS_SERVICE_PORT\", startupSettings.ApiPort);", StringComparison.Ordinal);
        applyIndex.Should().BeGreaterThanOrEqualTo(0);
        source.Should().Contain("if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(\"WINCONTAINERS_SERVICE_PORT\"))");
        source.IndexOf("ServiceHost.Build(", StringComparison.Ordinal).Should().BeGreaterThan(applyIndex);
        source.IndexOf("new MainWindow()", StringComparison.Ordinal).Should().BeGreaterThan(applyIndex);
    }

    [Fact]
    public void SettingsViewModel_ApplyToken_ShouldReportImmediateEffectAndTheActiveEndpoint()
    {
        var source = ReadAppSource("ViewModels/SettingsViewModel.cs");

        var methodStart = source.IndexOf("public void ApplyToken()", StringComparison.Ordinal);
        methodStart.Should().BeGreaterThanOrEqualTo(0);
        var methodEnd = source.IndexOf("\n    }", methodStart, StringComparison.Ordinal);
        methodEnd.Should().BeGreaterThan(methodStart);

        var methodSource = source.Substring(methodStart, methodEnd - methodStart);
        methodSource.Should().Contain("ServiceEndpointResolver.SetToken(token);");
        methodSource.Should().Contain("Token updated and takes effect immediately. Current endpoint: {_serviceClient.BaseUrl}");
        methodSource.Should().NotContain("Updated endpoint:");
        source.Should().NotContain("Updated endpoint:");
    }

    [Fact]
    public void SettingsPage_ShouldExplainRestartAndRefreshStatusFromTheViewModel()
    {
        var xaml = ReadAppSource("Pages/SettingsPage.xaml");
        var codeBehind = ReadAppSource("Pages/SettingsPage.xaml.cs");

        xaml.Should().Contain("API port changes take effect after restarting WinContainers.");

        var applyPortStart = codeBehind.IndexOf("private void ApplyPortButton_Click", StringComparison.Ordinal);
        applyPortStart.Should().BeGreaterThanOrEqualTo(0);
        var applyPortEnd = codeBehind.IndexOf("\n    }", applyPortStart, StringComparison.Ordinal);
        var applyPortSource = codeBehind.Substring(applyPortStart, applyPortEnd - applyPortStart);
        applyPortSource.Should().Contain("_viewModel.ApplyPort();");
        applyPortSource.Should().Contain("UpdateStatusDisplay();");

        var applyTokenStart = codeBehind.IndexOf("private void ApplyTokenButton_Click", StringComparison.Ordinal);
        applyTokenStart.Should().BeGreaterThanOrEqualTo(0);
        var applyTokenEnd = codeBehind.IndexOf("\n    }", applyTokenStart, StringComparison.Ordinal);
        var applyTokenSource = codeBehind.Substring(applyTokenStart, applyTokenEnd - applyTokenStart);
        applyTokenSource.Should().Contain("_viewModel.ApplyToken();");
        applyTokenSource.Should().Contain("UpdateStatusDisplay();");
    }
}
