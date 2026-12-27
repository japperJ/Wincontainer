using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using WinContainers.Core;
using WinContainers.Core.Models;
using WinContainers.Runtime;
using WinContainers.Runtime.Models;
using WinContainers.Service.Mcp;
using WinContainers.Tests.Unit.Ai;

namespace WinContainers.Tests.Unit;

public class RuntimeContractTests
{
    [Fact]
    public void TemplateCatalog_ShouldUseCategoryDropdown()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/TemplateCatalogControl.xaml"));
        var source = File.ReadAllText(path);

        source.Should().Contain("<ComboBox");
        source.Should().Contain("SelectedItem=\"{x:Bind _viewModel.SelectedCategory, Mode=TwoWay}\"");
        source.Should().NotContain("<RadioButtons");
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    public void EnvironmentBooleanParser_ShouldParseDocumentedValues(string value, bool expected)
    {
        EnvironmentBooleanParser.TryParse(value, out var result).Should().BeTrue();
        result.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("yes")]
    public void EnvironmentBooleanParser_ShouldRejectUndocumentedValues(string? value)
    {
        EnvironmentBooleanParser.TryParse(value, out _).Should().BeFalse();
    }

    [Fact]
    public void ViewModelBase_ShouldHandleDispatcherLifecycleSafely()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/ViewModelBase.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("DispatcherQueue.GetForCurrentThread()");
        source.Should().Contain("dispatcherQueue is null");
        source.Should().Contain("if (!dispatcherQueue.TryEnqueue");
        source.Should().NotContain("App.DispatcherQueue.HasThreadAccess");
    }

    [Fact]
    public void MainWindow_ShouldRenderOnlyBoundWindowTitleInTitleBar()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/MainWindow.xaml"));
        var source = File.ReadAllText(path);

        source.Should().Contain("Text=\"{x:Bind Title, Mode=OneWay}\"");
        source.Should().NotContain("<TextBlock Text=\"WinContainers\"");
    }

    [Fact]
    public void ContainerDetailPage_ShouldUnsubscribeInspectPropertyChangedHandler()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/ContainerDetailPage.xaml.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("PropertyChangedEventHandler? _inspectPropertyChangedHandler");
        source.Should().Contain("_viewModel.PropertyChanged -= _inspectPropertyChangedHandler");
        source.Should().Contain("_viewModel.PropertyChanged += _inspectPropertyChangedHandler");
        source.Should().Contain("_inspectPropertyChangedHandler = null");
        source.Should().NotContain("_viewModel.PropertyChanged += async (s, e) =>");
    }

    [Fact]
    public void ServiceInfo_ShouldRoundTripPortTokenAndScripts()
    {
        var info = new ServiceInfo("12345", "secret-token")
        {
            Scripts = ["Get-Container", "Pull-Image"]
        };

        info.Port.Should().Be("12345");
        info.Token.Should().Be("secret-token");
        info.Scripts.Should().Contain("Get-Container");
        info.Scripts.Should().Contain("Pull-Image");
    }

    [Fact]
    public void ServiceEndpointResolver_ShouldDefaultToLoopbackListenAndLoopbackClient()
    {
        ServiceEndpointResolver.ClearOverrides();

        var originalHost = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_HOST");
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_HOST", null);
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", null);
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", null);

        try
        {
            ServiceEndpointResolver.Resolve().Should().Be("http://127.0.0.1:5123");
            ServiceEndpointResolver.ResolveServiceHost().Should().Be("127.0.0.1");
            ServiceEndpointResolver.ResolveServicePort().Should().Be("5123");
            ServiceEndpointResolver.ResolveToken().Should().BeEmpty();
        }
        finally
        {
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_HOST", originalHost);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public void ServiceEndpointResolver_ShouldStayOnLoopbackWhenTokenConfigured()
    {
        ServiceEndpointResolver.ClearOverrides();

        var originalHost = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_HOST");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_HOST", null);
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", "test-token");

        try
        {
            ServiceEndpointResolver.ResolveServiceHost().Should().Be("127.0.0.1");
        }
        finally
        {
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_HOST", originalHost);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public void ServiceEndpointResolver_ShouldHonorHostEnvironmentVariableOverToken()
    {
        ServiceEndpointResolver.ClearOverrides();

        var originalHost = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_HOST");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_HOST", "192.168.1.5");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", "test-token");

        try
        {
            ServiceEndpointResolver.ResolveServiceHost().Should().Be("192.168.1.5");
        }
        finally
        {
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_HOST", originalHost);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    [Fact]
    public void ServiceEndpointResolver_ShouldUseHttpsWhenConfiguredForRemoteListenHost()
    {
        ServiceEndpointResolver.ClearOverrides();

        var originalHost = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_HOST");
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");

        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_HOST", "0.0.0.0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "5155");

        try
        {
            ServiceEndpointResolver.Resolve().Should().Be("https://127.0.0.1:5155");
        }
        finally
        {
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_HOST", originalHost);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
        }
    }

    [Theory]
    [InlineData("Bearer correct-token", true)]
    [InlineData("correct-token", true)]
    [InlineData("Bearer wrong-token", false)]
    [InlineData(null, false)]
    public void BearerTokenValidator_ShouldAuthorizeOnlyTheExactExpectedToken(string? header, bool expected)
    {
        BearerTokenValidator.IsAuthorized(header, "correct-token").Should().Be(expected);
    }

    [Fact]
    public void WslcDriver_ShouldExist()
    {
        typeof(WslcDriver).Should().NotBeNull();
    }

    [Fact]
    public void WslcDriver_ShouldExplainHcsServiceNotAvailableErrors()
    {
        var message = WslcDriver.FormatError(
            1,
            "The operation could not be started because a required feature is not installed.\nError code: HCS_E_SERVICE_NOT_AVAILABLE");

        message.Should().StartWith("wslc error (1):");
        message.Should().Contain("HCS_E_SERVICE_NOT_AVAILABLE");
        message.Should().Contain("Virtual Machine Platform");

        WslcDriver.FormatError(1, "manifest not found")
            .Should().NotContain("Virtual Machine Platform");
    }

    [Fact]
    public void WslcDriver_ShouldBoundOutputCleanupAfterTimeout()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Runtime/WslcDriver.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("await DrainOutputAsync(stdoutTask, stderrTask)");
        source.Should().Contain("Task.WhenAll(stdoutTask, stderrTask)");
        source.Should().Contain("WaitAsync(TimeSpan.FromMilliseconds(OutputCleanupTimeoutMs))");
        source.Should().Contain("task.Exception");
    }

    [Fact]
    public void WslcDriver_ShouldKillAndDrainOnAnyCancellation()
    {
        // ExecuteStartedProcessAsync drives Process directly, so this contract test
        // asserts the cancellation branch in source instead of spinning up wslc.exe.
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Runtime/WslcDriver.cs"));
        var source = File.ReadAllText(path);

        var start = source.IndexOf("internal static async Task<RunResult> ExecuteStartedProcessAsync", StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0);
        var end = source.IndexOf("private static async Task<string> TryGetOutputAsync", StringComparison.Ordinal);
        end.Should().BeGreaterThan(start);

        var methodSource = source[start..end];
        methodSource.Should().Contain("catch (OperationCanceledException)");
        methodSource.Should().NotContain("when (ct.IsCancellationRequested");
        methodSource.Should().NotContain("when (timeoutCts.IsCancellationRequested");
        methodSource.Should().NotContain("&& !timeoutCts.IsCancellationRequested");
        methodSource.Should().NotContain("&& !ct.IsCancellationRequested");

        var catchIndex = methodSource.IndexOf("catch (OperationCanceledException)", StringComparison.Ordinal);
        var killIndex = methodSource.IndexOf("TryKill(process);", catchIndex, StringComparison.Ordinal);
        var drainIndex = methodSource.IndexOf("await DrainOutputAsync(stdoutTask, stderrTask);", catchIndex, StringComparison.Ordinal);
        var callerCheckIndex = methodSource.IndexOf("if (ct.IsCancellationRequested)", catchIndex, StringComparison.Ordinal);
        var throwIndex = methodSource.IndexOf("throw;", catchIndex, StringComparison.Ordinal);

        killIndex.Should().BeGreaterThan(catchIndex);
        drainIndex.Should().BeGreaterThan(killIndex);
        callerCheckIndex.Should().BeGreaterThan(drainIndex);
        throwIndex.Should().BeGreaterThan(callerCheckIndex);
        methodSource.Should().Contain("return new RunResult(-1, string.Empty, $\"Command timed out after {timeoutMs}ms.\", TimedOut: true);");
    }

    [Fact]
    public void OnboardingViewModel_ShouldCleanupElevatedTempFilesOnEveryExitPath()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Services/ElevatedCommandRunner.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("var invocationDir = Path.Combine");
        source.Should().Contain("Directory.CreateDirectory(invocationDir)");
        source.Should().Contain("finally");
        source.Should().Contain("TryDeleteTempDirectory(invocationDir)");
    }

    [Fact]
    public void WslcUpdateService_ShouldResolveLatestWslcReleaseInsteadOfHardcodingAnMsi()
    {
        var onboardingPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/OnboardingViewModel.cs"));
        var updatePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Services/WslcUpdateService.cs"));
        var onboarding = File.ReadAllText(onboardingPath);
        var update = File.ReadAllText(updatePath);

        // wslc ships with WSL; onboarding installs WSL only, and the settings update resolves the
        // latest MSI from the GitHub API instead of hardcoding a pinned preview build.
        onboarding.Should().NotContain("InstallWslcAsync");
        onboarding.Should().NotContain("github.com/microsoft/WSL/releases/download/");
        update.Should().NotContain("github.com/microsoft/WSL/releases/download/");
        update.Should().NotMatch(@"wsl\.\d+\.\d+\.\d+\.x64\.msi");
        update.Should().Contain("GetLatestReleaseAsync");
        update.Should().Contain("update.DownloadUrl");
        update.Should().Contain("update.Sha256");
    }

    [Fact]
    public void OnboardingViewModel_ShouldGateContinueOnParsedWslVersion()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/OnboardingViewModel.cs"));
        var source = File.ReadAllText(path);

        source.Should().NotContain("Default Version: 2");
        source.Should().Contain("WslVersionParser");
        source.Should().Contain("WslVersionParser.MinimumVersion");
        source.Should().NotContain("2.9.3");
        source.Should().Contain("wsl --update");
        source.Should().Contain("WSL not installed");
        source.Should().Contain("Could not determine WSL version");
        source.Should().Contain("wsl --version");
        source.Should().Contain("wsl --status");
        source.Should().Contain("IsWslInstalledAsync");
    }

    [Fact]
    public void OnboardingViewModel_ShouldSwitchWslActionBetweenInstallAndUpdate()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/OnboardingViewModel.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("Wsl2UpdateRequired = false");
        source.Should().Contain("Wsl2UpdateRequired = true");
        source.Should().NotContain("OnPropertyChanged(nameof(Wsl2ActionLabel))");
        source.Should().Contain("public string Wsl2ActionLabel => Wsl2UpdateRequired || _wslcRequiresWslUpdate ? \"Update\" : \"Install\";");
    }

    [Fact]
    public void OnboardingViewModel_ShouldOfferWslUpdateWhenWslcIsMissing()
    {
        var viewModelPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/OnboardingViewModel.cs"));
        var pagePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/OnboardingPage.xaml.cs"));
        var viewModel = File.ReadAllText(viewModelPath);
        var page = File.ReadAllText(pagePath);

        viewModel.Should().Contain("_wslcRequiresWslUpdate = true");
        viewModel.Should().Contain("public bool Wsl2NeedsAction => !Wsl2Available || _wslcRequiresWslUpdate;");
        viewModel.Should().Contain("Wsl2UpdateRequired || _wslcRequiresWslUpdate ? UpdateWslFlow : InstallWsl2Flow");
        page.Should().Contain("_viewModel.Wsl2NeedsAction");
    }

    [Fact]
    public void OnboardingPage_ShouldRenderWslActionLabelFromViewModel()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/OnboardingPage.xaml.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("InstallWsl2Button.Content = _viewModel.Wsl2ActionLabel;");
    }

    [Fact]
    public void OnboardingViewModel_ShouldRunElevatedWslUpdateAndRecheckAfterAction()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/OnboardingViewModel.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("\"wsl --update\"");
        source.Should().Contain("\"wsl --install --no-distribution\"");
        source.Should().Contain("await ElevatedCommandRunner.RunAsync(");
        source.Should().Contain("await CheckWsl2Async();");
        source.Should().Contain("await RecheckWsl2Async();");
        source.Should().Contain("await RecheckWslcAsync();");
        source.Should().Contain("$wslExitCode = $LASTEXITCODE");
        source.Should().Contain("exit $wslExitCode");
    }

    [Fact]
    public void WslcUpdateService_ShouldIgnorePrereleasesAndMatchAssetsExactly()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Services/WslcUpdateService.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("\"prerelease\"");
        // A prefix match would let version 3.0.1 pick up a 3.0.10 asset.
        source.Should().NotContain("StartsWith($\"wsl.{version}\"");
        source.Should().Contain("IsX64MsiAsset(name, version)");
        source.Should().Contain("public Task<WslcUpdateInfo?> GetLatestReleaseAsync(");
    }

    [Fact]
    public void WslcDriver_ShouldExposeExpectedMethods()
    {
        typeof(WslcDriver).GetInterfaces().Should().Contain(typeof(IWslcDriver));
        typeof(WslcDriver).GetInterfaces().Should().Contain(typeof(IContainerLogStreamer));

        var methods = typeof(WslcDriver).GetMethods()
            .Where(m => m.DeclaringType == typeof(WslcDriver))
            .Select(m => m.Name)
            .Distinct()
            .ToHashSet();

        methods.Should().Contain(nameof(IWslcDriver.GetVersionAsync));
        methods.Should().Contain(nameof(IWslcDriver.ProbeCapabilitiesAsync));
        methods.Should().Contain(nameof(IWslcDriver.GetContainersAsync));
        methods.Should().Contain(nameof(IWslcDriver.StartContainerAsync));
        methods.Should().Contain(nameof(IWslcDriver.StopContainerAsync));
        methods.Should().Contain(nameof(IWslcDriver.RestartContainerAsync));
        methods.Should().Contain(nameof(IWslcDriver.GetImageIdentityAsync));
        methods.Should().Contain(nameof(IWslcDriver.RemoveContainerAsync));
        methods.Should().Contain(nameof(IWslcDriver.GetImagesAsync));
        methods.Should().Contain(nameof(IWslcDriver.PullImageAsync));
        methods.Should().Contain(nameof(IWslcDriver.LoadImageAsync));
        methods.Should().Contain(nameof(IWslcDriver.RemoveImageAsync));
        methods.Should().Contain(nameof(IWslcDriver.BuildImageAsync));
        methods.Should().Contain(nameof(IWslcDriver.GetVolumesAsync));
        methods.Should().Contain(nameof(IWslcDriver.CreateVolumeAsync));
        methods.Should().Contain(nameof(IWslcDriver.RemoveVolumeAsync));
        methods.Should().Contain(nameof(IWslcDriver.GetNetworksAsync));
        methods.Should().Contain(nameof(IWslcDriver.CreateNetworkAsync));
        methods.Should().Contain(nameof(IWslcDriver.RemoveNetworkAsync));
        methods.Should().Contain(nameof(IWslcDriver.InspectNetworkAsync));
        methods.Should().Contain(nameof(IWslcDriver.RunContainerAsync));
        methods.Should().Contain(nameof(IContainerLogStreamer.StartLogStreamAsync));
    }

    [Fact]
    public void WslcDriver_ShouldExposeTypedComposeDriverMethods()
    {
        typeof(IWslcDriver).GetMethod(
                nameof(IWslcDriver.CreateVolumeAsync),
                [typeof(string), typeof(IReadOnlyDictionary<string, string>), typeof(CancellationToken)])
            .Should().NotBeNull();
        typeof(IWslcDriver).GetMethod(
                nameof(IWslcDriver.CreateNetworkAsync),
                [typeof(string), typeof(IReadOnlyDictionary<string, string>), typeof(CancellationToken)])
            .Should().NotBeNull();
        typeof(IWslcDriver).GetMethod(
                nameof(IWslcDriver.RunContainerAsync),
                [typeof(ContainerRunSpec), typeof(CancellationToken)])
            .Should().NotBeNull();

        typeof(WslcDriver).GetMethod(
                nameof(WslcDriver.CreateVolumeAsync),
                [typeof(string), typeof(IReadOnlyDictionary<string, string>), typeof(CancellationToken)])
            .Should().NotBeNull();
        typeof(WslcDriver).GetMethod(
                nameof(WslcDriver.CreateNetworkAsync),
                [typeof(string), typeof(IReadOnlyDictionary<string, string>), typeof(CancellationToken)])
            .Should().NotBeNull();
        typeof(WslcDriver).GetMethod(
                nameof(WslcDriver.RunContainerAsync),
                [typeof(ContainerRunSpec), typeof(CancellationToken)])
            .Should().NotBeNull();
    }

    [Fact]
    public async Task WslcDriver_LoadImageAsync_ShouldRejectMissingOrDuplicateArguments()
    {
        var driver = new WslcDriver();

        (await driver.LoadImageAsync(null, null, CancellationToken.None))
            .Should().Be("Validation error: provide exactly one of tarPath or tarData.");

        (await driver.LoadImageAsync("image.tar", "dGFy", CancellationToken.None))
            .Should().Be("Validation error: provide exactly one of tarPath or tarData.");
    }

    [Fact]
    public async Task McpTools_LoadImage_ShouldRejectMissingOrDuplicateArguments()
    {
        var driver = new FakeDriver();

        (await WinContainers.Service.Mcp.WincontainerTools.LoadImage(null, null, driver, CancellationToken.None))
            .Should().Be("Validation error: provide exactly one of tarPath or tarData.");

#nullable disable
        driver.LastLoadImageTarPath.Should().BeNull();
        driver.LastLoadImageTarData.Should().BeNull();
#nullable restore
    }

    [Fact]
    public async Task McpTools_LoadImage_ShouldDelegateTarPath()
    {
        var driver = new FakeDriver();
        var path = "C:\\images\\app.tar";

        var result = await WinContainers.Service.Mcp.WincontainerTools.LoadImage(path, null, driver, CancellationToken.None);

        result.Should().Contain("\"tool\":\"load_image\"");
        result.Should().Contain("\"success\":true");
        result.Should().Contain("\"result\":\"\"");
        driver.LastLoadImageTarPath.Should().Be(path);
        driver.LastLoadImageTarData.Should().BeNull();
    }

    [Fact]
    public async Task McpTools_LoadImage_ShouldDelegateTarData()
    {
        var driver = new FakeDriver();
        var data = "dGFy";

        var result = await WinContainers.Service.Mcp.WincontainerTools.LoadImage(null, data, driver, CancellationToken.None);

        result.Should().Contain("\"tool\":\"load_image\"");
        result.Should().Contain("\"success\":true");
        result.Should().Contain("\"result\":\"\"");
        driver.LastLoadImageTarPath.Should().BeNull();
        driver.LastLoadImageTarData.Should().Be(data);
    }

    [Fact]
    public async Task WslcDriver_LoadImageAsync_ShouldRejectInvalidTarPath()
    {
        var driver = new WslcDriver();
        var tempDir = Path.GetTempPath();
        var wrongExtension = Path.Combine(tempDir, $"{Guid.NewGuid():N}.txt");
        var missingTar = Path.Combine(tempDir, $"{Guid.NewGuid():N}.tar");

        await File.WriteAllTextAsync(wrongExtension, "not a tar");

        try
        {
            (await driver.LoadImageAsync(wrongExtension, null, CancellationToken.None))
                .Should().Be("Validation error: tarPath must point to an existing .tar file.");

            (await driver.LoadImageAsync(missingTar, null, CancellationToken.None))
                .Should().Be("Validation error: tarPath must point to an existing .tar file.");
        }
        finally
        {
            if (File.Exists(wrongExtension))
            {
                File.Delete(wrongExtension);
            }
        }
    }

    [Fact]
    public async Task WslcDriver_LoadImageAsync_ShouldRejectInvalidBase64()
    {
        var driver = new WslcDriver();

        (await driver.LoadImageAsync(null, "not-base64", CancellationToken.None))
            .Should().Be("Validation error: tarData is not valid base64.");

        var tempDir = Path.GetTempPath();
        var tarPath = Path.Combine(tempDir, $"{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(tarPath, "not a tar");

        try
        {
            (await driver.LoadImageAsync(tarPath, null, CancellationToken.None))
                .Should().Be("Validation error: tarPath must point to an existing .tar file.");
        }
        finally
        {
            if (File.Exists(tarPath))
            {
                File.Delete(tarPath);
            }
        }
    }

    [Fact]
    public async Task WslcDriver_LoadImageAsync_ShouldAcceptValidTarPath()
    {
        var driver = new WslcDriver();
        var tempDir = Path.GetTempPath();
        var tarPath = Path.Combine(tempDir, $"{Guid.NewGuid():N}.tar");
        await File.WriteAllTextAsync(tarPath, "tar");

        try
        {
            try
            {
                var result = await driver.LoadImageAsync(tarPath, null, CancellationToken.None);
                result.Should().NotStartWith("Validation error:");
            }
            catch (FileNotFoundException)
            {
                // Acceptable in test environments without WSLC installed.
            }
        }
        finally
        {
            if (File.Exists(tarPath))
            {
                File.Delete(tarPath);
            }
        }
    }

    [Fact]
    public void WslcDriver_ShouldRejectOversizedBase64BeforeDecoding()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Runtime/WslcDriver.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("Convert.FromBase64String(base64)");
        source.Should().Contain("decodedBytes.LongLength > MaxImageTarBytes");
    }

    [Fact]
    public async Task WslcDriver_LoadImageAsync_ShouldDeleteTempArchiveOnExit()
    {
        var driver = new WslcDriver();
        var tempDir = Path.GetTempPath();
        var before = Directory.GetFiles(tempDir, "*.tar").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tarData = Convert.ToBase64String(Encoding.UTF8.GetBytes("tar"));

        try
        {
            await driver.LoadImageAsync(null, tarData, CancellationToken.None);
        }
        catch (FileNotFoundException)
        {
        }

        var after = Directory.GetFiles(tempDir, "*.tar").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var created = after.Except(before).ToArray();

        created.Should().BeEmpty();
    }

    [Fact]
    public async Task ImageUploadStore_ShouldAppendOrderedChunksAndReturnCompletedPath()
    {
        var store = new ImageUploadStore();
        var upload = store.Start();
        var archivePath = Path.Combine(Path.GetTempPath(), $"{upload.UploadId}.tar");
        var observedPath = string.Empty;

        (await store.AppendChunkAsync(upload.UploadId, 0, ToBase64("abc"), CancellationToken.None))
            .Should().Be("Upload chunk accepted.");

        File.Exists(archivePath).Should().BeTrue();

        var result = await store.CompleteAsync(
            upload.UploadId,
            (path, ct) =>
            {
                observedPath = path;
                File.ReadAllText(path).Should().Be("abc");
                return Task.FromResult(path);
            },
            CancellationToken.None);

        result.Should().Be(observedPath);
        observedPath.Should().Be(archivePath);
        File.Exists(archivePath).Should().BeFalse();
    }

    [Fact]
    public async Task ImageUploadStore_ShouldAssembleTarArchiveAcrossChunks()
    {
        var store = new ImageUploadStore();
        var upload = store.Start();
        var archive = CreateMinimalTarArchive();
        var firstChunk = archive[..512];
        var secondChunk = archive[512..1024];
        var thirdChunk = archive[1024..1536];
        var fourthChunk = archive[1536..];

        (await store.AppendChunkAsync(upload.UploadId, 0, ToBase64(firstChunk), CancellationToken.None))
            .Should().Be("Upload chunk accepted.");
        (await store.AppendChunkAsync(upload.UploadId, 1, ToBase64(secondChunk), CancellationToken.None))
            .Should().Be("Upload chunk accepted.");
        (await store.AppendChunkAsync(upload.UploadId, 2, ToBase64(thirdChunk), CancellationToken.None))
            .Should().Be("Upload chunk accepted.");
        (await store.AppendChunkAsync(upload.UploadId, 3, ToBase64(fourthChunk), CancellationToken.None))
            .Should().Be("Upload chunk accepted.");

        var result = await store.CompleteAsync(
            upload.UploadId,
            (path, ct) =>
            {
                File.ReadAllBytes(path).Should().Equal(archive);
                return Task.FromResult("tar loaded");
            },
            CancellationToken.None);

        result.Should().Be("tar loaded");
    }

    [Fact]
    public async Task ImageUploadStore_ShouldRejectEmptyUploadsBeforeLoading()
    {
        var store = new ImageUploadStore();
        var upload = store.Start();
        var callbackInvoked = false;

        var result = await store.CompleteAsync(
            upload.UploadId,
            (_, _) =>
            {
                callbackInvoked = true;
                return Task.FromResult("loaded");
            },
            CancellationToken.None);

        result.Should().Be("Validation error: upload is empty.");
        callbackInvoked.Should().BeFalse();
        File.Exists(Path.Combine(Path.GetTempPath(), $"{upload.UploadId}.tar")).Should().BeFalse();
    }

    [Fact]
    public async Task ImageUploadStore_ShouldLetAppendObserveRemovalWhileCompletionCallbackRuns()
    {
        var store = new ImageUploadStore();
        var upload = store.Start();
        var archivePath = Path.Combine(Path.GetTempPath(), $"{upload.UploadId}.tar");
        await store.AppendChunkAsync(upload.UploadId, 0, ToBase64("abc"), CancellationToken.None);

        var callbackEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var completeTask = store.CompleteAsync(
            upload.UploadId,
            async (path, ct) =>
            {
                callbackEntered.TrySetResult();
                await releaseCallback.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                File.ReadAllText(path).Should().Be("abc");
                return path;
            },
            CancellationToken.None);

        await callbackEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var appendTask = store.AppendChunkAsync(upload.UploadId, 1, ToBase64("def"), CancellationToken.None);
        var appendFinished = await Task.WhenAny(appendTask, Task.Delay(TimeSpan.FromSeconds(5)));

        appendFinished.Should().Be(appendTask);
        (await appendTask).Should().Be("Validation error: upload ID was not found.");

        releaseCallback.TrySetResult();
        (await completeTask).Should().Be(archivePath);
        File.Exists(archivePath).Should().BeFalse();
    }

    [Fact]
    public void ImageUploadStore_ShouldRetainUploadsInsideLookupBeforeReturning()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Runtime/ImageUploadStore.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("state.Lease.RetainOperation();");
        source.Should().Contain("activeUpload = new ActiveUploadHandle(state);");
        source.Should().NotContain("state!.Lease.RetainOperation();");
    }

    [Fact]
    public void ImageUploadStore_ShouldBoundChunkDecodingBeforeAllocating()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Runtime/ImageUploadStore.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("TryGetMaximumDecodedBytes(base64Chunk, out var maxDecodedBytes)");
        source.Should().Contain("Convert.TryFromBase64String(base64Chunk, decodedBytes, out var decodedBytesWritten)");
        source.Should().Contain("new byte[MaxChunkBytes]");
        source.Should().NotContain("Convert.FromBase64String(base64Chunk)");
    }

    [Fact]
    public void ImageUploadStore_ShouldAbortCanceledAppendsAndRethrow()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Runtime/ImageUploadStore.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("catch (OperationCanceledException) when (ct.IsCancellationRequested)");
        source.Should().Contain("_uploads.Remove(uploadId);");
        source.Should().Contain("state.Lease.MarkRemoved(expired: false);");
        source.Should().Contain("TryDeleteFile(state.FilePath);");
        source.Should().Contain("throw;");
    }

    [Fact]
    public void ImageUploadStore_ShouldLogTempFileDeletionFailuresWithPath()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Runtime/ImageUploadStore.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("Temp file cleanup failed for");
        source.Should().Contain("{path}");
        source.Should().Contain("{ex}");
    }

    [Fact]
    public async Task ImageUploadStore_ShouldReturnExactValidationErrorsForMissingAndExpiredUploads()
    {
        var timeProvider = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var store = new ImageUploadStore(timeProvider);
        var upload = store.Start();
        var expiredCallbackInvoked = false;

        (await store.AppendChunkAsync("missing", 0, ToBase64("x"), CancellationToken.None))
            .Should().Be("Validation error: upload ID was not found.");

        (await store.CompleteAsync("missing", (_, _) => Task.FromResult(string.Empty), CancellationToken.None))
            .Should().Be("Validation error: upload ID was not found.");

        timeProvider.Advance(TimeSpan.FromMinutes(16));

        (await store.AppendChunkAsync("cleanup-trigger", 0, ToBase64("x"), CancellationToken.None))
            .Should().Be("Validation error: upload ID was not found.");

        (await store.AppendChunkAsync(upload.UploadId, 0, ToBase64("x"), CancellationToken.None))
            .Should().Be("Validation error: upload has expired.");

        (await store.CompleteAsync(
            upload.UploadId,
            (_, _) =>
            {
                expiredCallbackInvoked = true;
                return Task.FromResult(string.Empty);
            },
            CancellationToken.None))
            .Should().Be("Validation error: upload has expired.");
        expiredCallbackInvoked.Should().BeFalse();
        File.Exists(Path.Combine(Path.GetTempPath(), $"{upload.UploadId}.tar")).Should().BeFalse();
    }

    [Fact]
    public async Task ImageUploadStore_ShouldPruneRecentlyExpiredIdsAfterLifetime()
    {
        var timeProvider = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var store = new ImageUploadStore(timeProvider);
        var upload = store.Start();

        timeProvider.Advance(TimeSpan.FromMinutes(16));

        (await store.AppendChunkAsync("cleanup-trigger", 0, ToBase64("x"), CancellationToken.None))
            .Should().Be("Validation error: upload ID was not found.");

        (await store.AppendChunkAsync(upload.UploadId, 0, ToBase64("x"), CancellationToken.None))
            .Should().Be("Validation error: upload has expired.");

        timeProvider.Advance(TimeSpan.FromMinutes(16));

        (await store.AppendChunkAsync("cleanup-trigger-2", 0, ToBase64("y"), CancellationToken.None))
            .Should().Be("Validation error: upload ID was not found.");

        (await store.AppendChunkAsync(upload.UploadId, 0, ToBase64("x"), CancellationToken.None))
            .Should().Be("Validation error: upload ID was not found.");
    }

    [Fact]
    public async Task ImageUploadStore_ShouldRejectChunksOverThreeKilobytesDecoded()
    {
        var store = new ImageUploadStore();
        var upload = store.Start();
        var oversizedChunk = new byte[ImageUploadStore.MaxChunkBytes + 1];
        var result = await store.AppendChunkAsync(upload.UploadId, 0, ToBase64(oversizedChunk), CancellationToken.None);

        result.Should().Be("Validation error: chunk exceeds 3 KB after decoding.");
    }

    [Fact]
    public async Task ImageUploadStore_ShouldRejectTotalsOver512MB()
    {
        var store = new ImageUploadStore();
        var upload = store.Start();

        (await store.AppendChunkAsync(upload.UploadId, 0, ToBase64("abc"), CancellationToken.None))
            .Should().Be("Upload chunk accepted.");

        store.TrySetBytesWrittenForTesting(upload.UploadId, ImageUploadStore.MaxUploadBytes - 2)
            .Should().BeTrue();

        var result = await store.AppendChunkAsync(upload.UploadId, 1, ToBase64("abc"), CancellationToken.None);

        result.Should().Be("Validation error: upload exceeds 512 MB after decoding.");
    }

    [Fact]
    public async Task ImageUploadStore_ShouldCleanupAfterLoadCallbackThrows()
    {
        var store = new ImageUploadStore();
        var upload = store.Start();
        var archivePath = Path.Combine(Path.GetTempPath(), $"{upload.UploadId}.tar");

        await store.AppendChunkAsync(upload.UploadId, 0, ToBase64("abc"), CancellationToken.None);

        var invocation = async () => await store.CompleteAsync(
            upload.UploadId,
            (_, _) => throw new InvalidOperationException("load failed"),
            CancellationToken.None);

        await invocation.Should().ThrowAsync<InvalidOperationException>();
        (await store.AppendChunkAsync(upload.UploadId, 1, ToBase64("def"), CancellationToken.None))
            .Should().Be("Validation error: upload ID was not found.");
        File.Exists(archivePath).Should().BeFalse();
    }

    [Fact]
    public void McpTools_StartImageUpload_ShouldReturnUploadMetadata()
    {
        var store = new ImageUploadStore();

        var json = WinContainers.Service.Mcp.WincontainerTools.StartImageUpload(store);

        using var doc = JsonDocument.Parse(json);
        doc.RootElement.TryGetProperty("uploadId", out var uploadIdProp).Should().BeTrue();
        var uploadId = uploadIdProp.GetString();
        uploadId.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task McpTools_UploadImageChunk_ShouldAppendDecodedChunk()
    {
        var store = new ImageUploadStore();
        var upload = store.Start();

        var result = await WinContainers.Service.Mcp.WincontainerTools.UploadImageChunk(
            upload.UploadId,
            0,
            ToBase64("abc"),
            store,
            CancellationToken.None);

        result.Should().Be("Upload chunk accepted.");
    }

    [Fact]
    public async Task McpTools_FinishImageUpload_ShouldDelegatePathToDriver()
    {
        var store = new ImageUploadStore();
        var upload = store.Start();
        await store.AppendChunkAsync(upload.UploadId, 0, ToBase64("abc"), CancellationToken.None);

        var driver = new FakeDriver();
        var archivePath = Path.Combine(Path.GetTempPath(), $"{upload.UploadId}.tar");

        var result = await WinContainers.Service.Mcp.WincontainerTools.FinishImageUpload(
            upload.UploadId,
            store,
            driver,
            CancellationToken.None);

        result.Should().BeEmpty();
        driver.LastLoadImageTarPath.Should().Be(archivePath);
        driver.LastLoadImageTarData.Should().BeNull();
        File.Exists(archivePath).Should().BeFalse();
    }

    [Fact]
    public async Task McpTools_FinishImageUpload_ShouldCleanUpAndRethrowCancellation()
    {
        var store = new ImageUploadStore();
        var upload = store.Start();
        await store.AppendChunkAsync(upload.UploadId, 0, ToBase64("abc"), CancellationToken.None);
        var archivePath = Path.Combine(Path.GetTempPath(), $"{upload.UploadId}.tar");
        var canceled = new OperationCanceledException(CancellationToken.None);
        var driver = new CancelingDriver(canceled);

        var exception = await Record.ExceptionAsync(() => WinContainers.Service.Mcp.WincontainerTools.FinishImageUpload(
            upload.UploadId,
            store,
            driver,
            CancellationToken.None));

        exception.Should().BeSameAs(canceled);
        File.Exists(archivePath).Should().BeFalse();
        (await store.AppendChunkAsync(upload.UploadId, 1, ToBase64("def"), CancellationToken.None))
            .Should().Be("Validation error: upload ID was not found.");
    }

    [Fact]
    public void WslcContainerParser_ShouldParseContainerJson()
    {
        var json = """
[
  {
    "ID": "abc123",
    "Names": "my-container",
    "Image": "nginx:alpine",
    "Status": "Running 2 hours",
    "Ports": "0.0.0.0:8080->80/tcp",
    "CreatedAt": "2025-01-01"
  },
  {
    "ID": "def456",
    "Names": "stopped-app",
    "Image": "alpine:latest",
    "Status": "Exited (0)",
    "Ports": "",
    "CreatedAt": "2025-01-02"
  }
]
""";

        var containers = WslcContainerParser.ParseContainers(json);

        containers.Should().HaveCount(2);
        containers[0].Id.Should().Be("abc123");
        containers[0].Name.Should().Be("my-container");
        containers[0].Image.Should().Be("nginx:alpine");
        containers[0].Status.Should().Be("Running 2 hours");
        containers[0].Ports.Should().Be("0.0.0.0:8080->80/tcp");
        containers[0].PortLinks.Should().ContainSingle(l => l.Url == "localhost:8080");

        containers[1].Id.Should().Be("def456");
        containers[1].Name.Should().Be("stopped-app");
        containers[1].Ports.Should().Be("No ports");
    }

    [Fact]
    public void WslcContainerParser_ShouldParseCaseInsensitiveContainerFields()
    {
        var json = "[{\"id\":\"abc123\",\"name\":\"clean-host\",\"image\":\"nginx:latest\",\"status\":\"Up\",\"ports\":\"\"}]";

        var containers = WslcContainerParser.ParseContainers(json);

        containers.Should().ContainSingle();
        containers[0].Id.Should().Be("abc123");
        containers[0].Name.Should().Be("clean-host");
        containers[0].Image.Should().Be("nginx:latest");
        containers[0].Status.Should().Be("Up");
    }

    [Fact]
    public void WslcContainerParser_ShouldParseStructuredPortsAndNumericState()
    {
        var json = "[{\"Id\":\"abc123\",\"Image\":\"nodered/node-red:latest\",\"Name\":\"nodered1\",\"Ports\":[{\"BindingAddress\":\"127.0.0.1\",\"ContainerPort\":1880,\"HostPort\":1880,\"Protocol\":6}],\"State\":2}]";

        var containers = WslcContainerParser.ParseContainers(json);

        containers.Should().ContainSingle();
        containers[0].Name.Should().Be("nodered1");
        containers[0].Status.Should().Be("Up");
        containers[0].Ports.Should().Be("127.0.0.1:1880->1880/tcp");
        containers[0].PortLinks.Should().ContainSingle(link => link.Url == "localhost:1880");
    }

    [Fact]
    public void WslcContainerParser_ShouldParseContainerMounts()
    {
        var json = """
[
  {
    "ID": "mnt123",
    "Names": "data-app",
    "Image": "busybox:latest",
    "Status": "Up",
    "Ports": "",
    "Mounts": [
      { "Source": "app-data", "Destination": "/data" },
      { "SourcePath": "/host/config", "Destination": "/config" }
    ]
  }
]
""";

        var containers = WslcContainerParser.ParseContainers(json);

        containers.Should().ContainSingle();
        containers[0].MountInfos.Should().Contain(m => m.Source == "app-data" && m.Target == "/data");
        containers[0].MountInfos.Should().Contain(m => m.Source == "/host/config" && m.Target == "/config");
    }

    [Fact]
    public void WslcContainerParser_ShouldParseImageJson()
    {
        var json = """
[
  {
    "ID": "sha256:abc123",
    "Repository": "nginx",
    "Tag": "alpine",
    "Size": "42MB",
    "CreatedSince": "2 weeks ago"
  }
]
""";

        var images = WslcContainerParser.ParseImages(json);

        images.Should().ContainSingle();
        images[0].Repository.Should().Be("nginx");
        images[0].Tag.Should().Be("alpine");
        images[0].ID.Should().Be("sha256:abc123");
        images[0].Size.Should().Be("42MB");
    }

    [Fact]
    public void WslcContainerParser_ShouldHandleEmptyJson()
    {
        WslcContainerParser.ParseContainers("[]").Should().BeEmpty();
        WslcContainerParser.ParseContainers("").Should().BeEmpty();
        WslcContainerParser.ParseContainers(null!).Should().BeEmpty();
        WslcContainerParser.ParseImages("[]").Should().BeEmpty();
        WslcContainerParser.ParseImages("").Should().BeEmpty();
    }

    [Fact]
    public void ImageListFormatter_ShouldRenderReadableImageSummary()
    {
        const string rawOutput = """
{"ID":"8b1e78743a03","Repository":"nginx","Tag":"alpine","Name":"docker.io/library/nginx:alpine"}
{"ID":"5b10f432ef3d","Repository":"alpine","Tag":"latest","Name":"docker.io/library/alpine:latest"}
""";

        var formatted = ImageListFormatter.Format(rawOutput);

        formatted.Should().Contain("Images: 2");
        formatted.Should().Contain("nginx:alpine");
        formatted.Should().Contain("alpine:latest");
        formatted.Should().NotContain("\"ID\":\"8b1e78743a03\"");
    }

    [Fact]
    public void WslcCommands_ShouldGenerateExpectedArgvTokens()
    {
        WslcCommands.Version().Should().Equal("--version");
        WslcCommands.ContainerPs().Should().Equal("container", "ps", "--all", "--format", "json");
        WslcCommands.ContainerStart("abc").Should().Equal("container", "start", "abc");
        WslcCommands.ContainerStop("abc").Should().Equal("container", "stop", "abc");
        WslcCommands.ContainerLogs("abc", 25).Should().Equal("logs", "--tail", "25", "abc");
        WslcCommands.ContainerLogsFollow("abc").Should().Equal("logs", "--follow", "abc");
        WslcCommands.ContainerLogsFollow("abc", DateTimeOffset.Parse("2026-12-20T18:08:27Z"))
            .Should().Equal("logs", "--follow", "--since", "2026-12-20T18:08:27Z", "abc");
        WslcCommands.ImageLs().Should().Equal("image", "ls", "--format", "json");
        WslcCommands.ImagePull("nginx").Should().Equal("image", "pull", "nginx");
        WslcCommands.ImageLoad(@"C:\images\app.tar").Should().Equal("image", "load", "--input", @"C:\images\app.tar");
        WslcCommands.ImageLoad(@"C:\Users\me\my image.tar").Should().Equal("image", "load", "--input", @"C:\Users\me\my image.tar");
        WslcCommands.VolumeLs().Should().Equal("volume", "ls", "--format", "json");
        WslcCommands.NetworkLs().Should().Equal("network", "ls", "--format", "json");
    }

    [Fact]
    public void WslcVersionFormatter_ShouldExtractWslcVersion()
    {
        WslcVersionFormatter.Format("wslc 2.9.4.0").Should().Be("2.9.4.0");
    }

    [Fact]
    public void WslVersionParser_ShouldExposeMinimumVersion()
    {
        WslVersionParser.MinimumVersion.Should().Be(new Version(2, 9, 3));
    }

    [Fact]
    public void WslVersionParser_ShouldAcceptSupportedVersions()
    {
        const string minimumOutput = """
            WSL version: 2.9.3
            Kernel version: 6.6.87.2-1
            """;
        const string newerOutput = """
            WSL version: 2.9.3.0
            Kernel version: 6.6.87.2-1
            """;

        WslVersionParser.Parse(minimumOutput).Should().Be(new Version(2, 9, 3));
        WslVersionParser.IsSupported(WslVersionParser.Parse(minimumOutput)).Should().BeTrue();
        WslVersionParser.Parse(newerOutput).Should().Be(new Version(2, 9, 3, 0));
        WslVersionParser.IsSupported(WslVersionParser.Parse(newerOutput)).Should().BeTrue();
    }

    [Fact]
    public void WslVersionParser_ShouldRejectTooOldVersion()
    {
        const string output = """
            WSL version: 2.1.5.0
            Kernel version: 5.15.153.1
            """;

        WslVersionParser.Parse(output).Should().Be(new Version(2, 1, 5, 0));
        WslVersionParser.IsSupported(WslVersionParser.Parse(output)).Should().BeFalse();
    }

    [Fact]
    public void WslVersionParser_ShouldParseFourPartVersion()
    {
        WslVersionParser.Parse("WSL version: 2.9.3.0").Should().Be(new Version(2, 9, 3, 0));
    }

    [Fact]
    public void WslVersionParser_ShouldParseLocalizedOutputWhoseLineBeginsWithWsl()
    {
        const string output = """
            WSL 版本: 2.9.3.0
            内核版本: 6.6.87.2-1
            """;

        WslVersionParser.Parse(output).Should().Be(new Version(2, 9, 3, 0));
        WslVersionParser.IsSupported(WslVersionParser.Parse(output)).Should().BeTrue();
    }

    [Fact]
    public void WslVersionParser_ShouldNotTreatWslgAsWslLabel()
    {
        const string output = """
            WSLg version: 1.0.66
            WSL version: 2.9.3.0
            """;

        WslVersionParser.Parse(output).Should().Be(new Version(2, 9, 3, 0));
    }

    [Fact]
    public void WslVersionParser_ShouldPreferWslLabeledVersionOverEarlierTokens()
    {
        const string output = """
            Kernel version: 6.6.87.2-1
            WSL version: 2.9.3.0
            Windows version: 10.0.26100.3916
            """;

        WslVersionParser.Parse(output).Should().Be(new Version(2, 9, 3, 0));
    }

    [Fact]
    public void WslVersionParser_ShouldFallBackToFirstSemanticVersionToken()
    {
        WslVersionParser.Parse("Installed runtime version: 2.9.4.0").Should().Be(new Version(2, 9, 4, 0));
    }

    [Fact]
    public void WslVersionParser_ShouldNotParseHelpOrUnparseableOutput()
    {
        WslVersionParser.Parse("Usage: wsl.exe [Argument] [Options...]").Should().BeNull();
        WslVersionParser.Parse("Invalid command line option: --version").Should().BeNull();
        WslVersionParser.IsSupported(WslVersionParser.Parse("Usage: wsl.exe [Argument] [Options...]")).Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void WslVersionParser_ShouldNotParseEmptyInput(string? output)
    {
        WslVersionParser.Parse(output).Should().BeNull();
        WslVersionParser.IsSupported(WslVersionParser.Parse(output)).Should().BeFalse();
    }

    [Fact]
    public void WslcRuntimeProbe_ShouldUseAContainerCommandInsteadOfVersionOnly()
    {
        WslcCommands.ContainerPs().Should().NotEqual(WslcCommands.Version());
        WslcCommands.ContainerPs().Should().Contain("container");
        WslcCommands.ContainerPs().Should().Contain("ps");
    }

    [Fact]
    public void WslcCommands_ShouldRejectInvalidIdentifiersAndKeepLegitimateValues()
    {
        WslcCommands.ContainerStart("demo-web_1.2").Should().Equal("container", "start", "demo-web_1.2");
        WslcCommands.ImagePull("registry.local:5000/ns/app:tag@sha256:abc123")
            .Should().Equal("image", "pull", "registry.local:5000/ns/app:tag@sha256:abc123");
        WslcCommands.ImageLoad(@"C:\Users\me\my image.tar")
            .Should().Equal("image", "load", "--input", @"C:\Users\me\my image.tar");

        var invalidContainer = () => WslcCommands.ContainerStart("my container");
        invalidContainer.Should().Throw<ArgumentException>();

        var optionLikeContainer = () => WslcCommands.ContainerStop("--help");
        optionLikeContainer.Should().Throw<ArgumentException>();

        var invalidImage = () => WslcCommands.ImagePull("my image:v2");
        invalidImage.Should().Throw<ArgumentException>();

        var invalidNetwork = () => WslcCommands.NetworkCreate("bad/name");
        invalidNetwork.Should().Throw<ArgumentException>();

        var tooLongContainer = () => WslcCommands.ContainerInspect(new string('a', 256));
        tooLongContainer.Should().Throw<ArgumentException>();

        var controlCommand = () => WslcCommands.ContainerExecShell("abc", "echo\0x");
        controlCommand.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void WslcCommands_ShouldRenderQuotedCommandLineForDisplay()
    {
        WslcCommands.FormatCommandLine(["image", "pull", "my image:v2"])
            .Should().Be("image pull \"my image:v2\"");
        WslcCommands.FormatCommandLine(["container", "start", "my container"])
            .Should().Be("container start \"my container\"");
    }

    [Fact]
    public void WslcCommands_ShouldRoundTripAwkwardArgumentsThroughWindowsCommandLineParsing()
    {
        // Every value a caller passes is one argv token. The display renderer must quote every
        // token so CommandLineToArgvW recovers exactly the value that went in.
        string[] awkwardArguments =
        [
            "plain",
            " ",
            "",
            "ab\"cd",
            "tab\there",
            "line1\r\nline2",
            @"C:\dir\",
            @"C:\dir with space\",
            @"C:\dir\""quoted""",
            @"two\\""quotes""",
            @"\\server\share\\",
        ];

        foreach (var argument in awkwardArguments)
        {
            var commandLine = WslcCommands.FormatCommandLine(["image", "pull", argument]);

            ParseWindowsCommandLine(commandLine).Should().Equal(
                ["image", "pull", argument],
                because: $"'{argument}' has to survive the command line unchanged");
        }
    }

    /// <summary>
    /// The documented CommandLineToArgvW rules: 2n backslashes before a quote become n
    /// backslashes and the quote delimits or escapes, 2n+1 become n backslashes and a literal
    /// quote, and backslashes anywhere else are literal.
    /// </summary>
    private static IReadOnlyList<string> ParseWindowsCommandLine(string commandLine)
    {
        var arguments = new List<string>();
        var index = 0;

        while (index < commandLine.Length)
        {
            while (index < commandLine.Length && (commandLine[index] == ' ' || commandLine[index] == '\t'))
            {
                index++;
            }

            if (index >= commandLine.Length)
            {
                break;
            }

            var argument = new StringBuilder();
            var inQuotes = false;

            while (index < commandLine.Length)
            {
                var current = commandLine[index];

                if (current == '\\')
                {
                    var backslashes = 0;
                    while (index < commandLine.Length && commandLine[index] == '\\')
                    {
                        backslashes++;
                        index++;
                    }

                    if (index < commandLine.Length && commandLine[index] == '"')
                    {
                        argument.Append('\\', backslashes / 2);
                        if (backslashes % 2 == 1)
                        {
                            argument.Append('"');
                            index++;
                        }
                    }
                    else
                    {
                        argument.Append('\\', backslashes);
                    }
                }
                else if (current == '"')
                {
                    if (inQuotes && index + 1 < commandLine.Length && commandLine[index + 1] == '"')
                    {
                        argument.Append('"');
                        index += 2;
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                        index++;
                    }
                }
                else if (!inQuotes && (current == ' ' || current == '\t'))
                {
                    break;
                }
                else
                {
                    argument.Append(current);
                    index++;
                }
            }

            arguments.Add(argument.ToString());
        }

        return arguments;
    }

    [Fact]
    public void WslcCommands_Run_ShouldNotEmitUnsupportedRestartOption()
    {
        var command = WslcCommands.Run("linuxserver/heimdall:latest", "heimdall97");

        command.Should().Equal("run", "--detach", "--name", "heimdall97", "linuxserver/heimdall:latest");
        command.Should().NotContain("--restart");
    }

    [Fact]
    public void WslcCommands_Run_ShouldAttachNamedNetworkWhenProvided()
    {
        var command = WslcCommands.Run("api:latest", "api", network: "famnet");

        command.Should().Equal("run", "--detach", "--name", "api", "--network", "famnet", "api:latest");
    }

    [Fact]
    public void WslcCommands_Run_ShouldOmitNetworkWhenBlank()
    {
        var command = WslcCommands.Run("api:latest", network: " ");

        command.Should().Equal("run", "--detach", "api:latest");
    }

    [Fact]
    public void WslcCommands_Run_ShouldSplitCommandIntoArgvTokens()
    {
        var command = WslcCommands.Run("alpine:latest", "probe", command: "sleep 300");

        command.Should().Equal("run", "--detach", "--name", "probe", "alpine:latest", "sleep", "300");
    }

    [Fact]
    public void WslcCommands_Run_ShouldSplitMultiArgumentCommand()
    {
        var command = WslcCommands.Run("alpine:latest", command: "sh -c \"echo hi\"");

        command.Should().Equal("run", "--detach", "alpine:latest", "sh", "-c", "\"echo", "hi\"");
    }

    [Fact]
    public void WslcCommands_ContainerRemove_ShouldAppendForceFlag()
    {
        WslcCommands.ContainerRemove("c1", force: true).Should().Equal("container", "rm", "--force", "c1");
        WslcCommands.ContainerRemove("c1").Should().Equal("container", "rm", "c1");
    }

    [Fact]
    public void QuickActions_ShouldNotExposeUnsupportedRestartPolicyConfiguration()
    {
        var xamlPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/QuickActionsControl.xaml"));
        var codeBehindPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/QuickActionsControl.xaml.cs"));
        var clientPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Services/WslcServiceClient.cs"));

        File.ReadAllText(xamlPath).Should().NotContain("RestartPolicyCombo");
        File.ReadAllText(codeBehindPath).Should().NotContain("RestartPolicy");
        var clientSource = File.ReadAllText(clientPath);
        clientSource.Should().NotContain("RunContainerAsync(string image, string? name = null, IEnumerable<string>? ports = null, IEnumerable<string>? volumes = null, IEnumerable<string>? env = null, string? restart");
        clientSource.Should().NotContain("JsonContent.Create(new { image, name, ports, volumes, env, restart })");
    }

    [Fact]
    public void OutputService_ShouldBoundInMemoryHistory()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Services/OutputService.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("MaxHistoryEntries = 1000");
        source.Should().Contain("in-memory diagnostic buffer");
        source.Should().Contain("_history.RemoveAt(0)");
        source.Should().Contain("_history.Count >= MaxHistoryEntries");
    }

    [Fact]
    public void Application_ShouldDeclareTheWindowIconAsItsExecutableIcon()
    {
        var projectPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/WinContainers.App.csproj"));
        var windowPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/MainWindow.xaml.cs"));

        File.ReadAllText(projectPath).Should().Contain("<ApplicationIcon>Assets\\AppIcon.ico</ApplicationIcon>");
        File.ReadAllText(windowPath).Should().Contain("AppWindow.SetIcon(\"Assets/AppIcon.ico\")");
    }

    [Fact]
    public void AiToggle_ShouldBeInTheLeftPanelInsteadOfPageContent()
    {
        var xamlPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/MainWindow.xaml"));
        var codeBehindPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/MainWindow.xaml.cs"));
        var xaml = File.ReadAllText(xamlPath);
        var codeBehind = File.ReadAllText(codeBehindPath);

        xaml.Should().Contain("x:Name=\"RootNavigation\"");
        xaml.Should().Contain("NavigationView.PaneFooter");
        var toggleButtonIndex = xaml.IndexOf("x:Name=\"ToggleAiPanelButton\"", StringComparison.Ordinal);
        var rootNavigationIndex = xaml.IndexOf("x:Name=\"RootNavigation\"", StringComparison.Ordinal);
        var paneFooterIndex = xaml.IndexOf("NavigationView.PaneFooter", StringComparison.Ordinal);
        toggleButtonIndex.Should().BeGreaterThanOrEqualTo(0);
        rootNavigationIndex.Should().BeGreaterThanOrEqualTo(0);
        paneFooterIndex.Should().BeGreaterThanOrEqualTo(0);
        // The AI toggle lives inside the left NavigationView panel's footer,
        // not in page content, so it appears after the NavigationView is declared.
        toggleButtonIndex.Should().BeGreaterThan(rootNavigationIndex);
        toggleButtonIndex.Should().BeGreaterThan(paneFooterIndex);
        codeBehind.Should().Contain("ExtendsContentIntoTitleBar = true");
        codeBehind.Should().Contain("SetTitleBar(TitleBar)");
    }

    [Fact]
    public void AppSettingsService_ShouldNotifyListenersAfterASuccessfulSave()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Services/AppSettingsService.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("public event EventHandler<SettingsSavedEventArgs>? SettingsSaved");
        source.Should().Contain("saved = true;");
        source.Should().Contain("if (saved)");
        source.Should().Contain("SettingsSaved?.Invoke(this, new SettingsSavedEventArgs(settings))");

        var writeIndex = source.IndexOf("File.WriteAllText(_settingsPath, json)", StringComparison.Ordinal);
        var invokeIndex = source.IndexOf(
            "SettingsSaved?.Invoke(this, new SettingsSavedEventArgs(settings))",
            StringComparison.Ordinal);
        writeIndex.Should().BeGreaterThanOrEqualTo(0);
        invokeIndex.Should().BeGreaterThan(writeIndex);
    }

    [Fact]
    public void MainWindow_ShouldRefreshShellSettingsWhenSettingsAreSaved()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/MainWindow.xaml.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("_settingsService.SettingsSaved += OnSettingsSaved");
        source.Should().Contain("private void OnSettingsSaved(object? sender, SettingsSavedEventArgs e)");
        source.Should().Contain("dispatcherQueue.HasThreadAccess");
        source.Should().Contain("ApplySavedSettings();");
        source.Should().Contain("TryEnqueue(ApplySavedSettings)");
        source.Should().Contain("_settings = _settingsService.Load();");

        var applyStart = source.IndexOf("private void ApplySavedSettings()", StringComparison.Ordinal);
        applyStart.Should().BeGreaterThanOrEqualTo(0);
        var applyEnd = source.IndexOf("\n    }", applyStart, StringComparison.Ordinal);
        applyEnd.Should().BeGreaterThan(applyStart);

        // Re-reading a saved snapshot must only apply shell state; saving again would loop.
        var applySource = source.Substring(applyStart, applyEnd - applyStart);
        applySource.Should().Contain("_settings = _settingsService.Load();");
        applySource.Should().Contain("ApplyAiAssistantGate();");
        applySource.Should().NotContain("_settingsService.Save(");
    }

    [Fact]
    public void MainWindow_ShouldOnlyWarnAboutStorageAfterWslcIsAvailable()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/MainWindow.xaml.cs"));
        var source = File.ReadAllText(path);

        var measureStart = source.IndexOf("private async Task MeasureStorageWarningAsync()", StringComparison.Ordinal);
        measureStart.Should().BeGreaterThanOrEqualTo(0);
        var measureEnd = source.IndexOf("\n    }", measureStart, StringComparison.Ordinal);
        measureEnd.Should().BeGreaterThan(measureStart);
        var measure = source.Substring(measureStart, measureEnd - measureStart);

        // The storage check must wait for the WSLC prerequisite and onboarding:
        // on a fresh install the store does not exist yet and a warning would
        // cover the onboarding screen.
        var reportIndex = measure.IndexOf("StorageWarningBar.IsOpen = report.HasWarning", StringComparison.Ordinal);
        reportIndex.Should().BeGreaterThanOrEqualTo(0);

        var availabilityIndex = measure.IndexOf("RuntimeTools.IsExecutableAvailable(\"wslc\")", StringComparison.Ordinal);
        availabilityIndex.Should().BeGreaterThanOrEqualTo(0);
        availabilityIndex.Should().BeLessThan(reportIndex);

        var onboardingIndex = measure.IndexOf("OnboardingViewModel.IsFirstRun()", StringComparison.Ordinal);
        onboardingIndex.Should().BeGreaterThanOrEqualTo(0);
        onboardingIndex.Should().BeLessThan(reportIndex);

        var navigateStart = source.IndexOf("public void NavigateToMainContent()", StringComparison.Ordinal);
        navigateStart.Should().BeGreaterThanOrEqualTo(0);
        var navigateEnd = source.IndexOf("\n    }", navigateStart, StringComparison.Ordinal);
        var navigate = source.Substring(navigateStart, navigateEnd - navigateStart);
        navigate.Should().Contain("_ = MeasureStorageWarningAsync();");
    }

    [Fact]
    public void MainWindow_ShouldGateEveryAiSurfaceFromThePolicyDecision()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/MainWindow.xaml.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("AiAssistantPolicy.Decide(_settings.AiEnabled, evidence)");
        source.Should().Contain("AiChatService.ToEvidence(_settings, _chatHistory)");
        source.Should().Contain("ToggleAiPanelButton.Visibility = decision.EntryPointAvailable");
        source.Should().Contain("ApplyAiPanelState(decision.ShouldRestorePanel, persist: false)");
        source.Should().Contain("if (!decision.Enabled)");
        source.Should().Contain("ApplyAiPanelState(false, persist: false)");
        source.Should().Contain("EnsureAiPanelLoaded()");

        // The panel must only load through ApplyAiPanelState when a decision opens it.
        var gateStart = source.IndexOf("private void ApplyAiAssistantGate()", StringComparison.Ordinal);
        var gateEnd = source.IndexOf("\n    }", gateStart, StringComparison.Ordinal);
        gateStart.Should().BeGreaterThanOrEqualTo(0);
        gateEnd.Should().BeGreaterThan(gateStart);
        source.Substring(gateStart, gateEnd - gateStart)
            .Should().NotContain("EnsureAiPanelLoaded()");
    }

    [Fact]
    public void MainWindow_ShouldClearTheSavedOpenStateAndCloseThePanelWhenDisabled()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/MainWindow.xaml.cs"));
        var source = File.ReadAllText(path);

        var gateStart = source.IndexOf("private void ApplyAiAssistantGate()", StringComparison.Ordinal);
        gateStart.Should().BeGreaterThanOrEqualTo(0);
        var gateEnd = source.IndexOf("\n    }", gateStart, StringComparison.Ordinal);
        gateEnd.Should().BeGreaterThan(gateStart);

        var gateSource = source.Substring(gateStart, gateEnd - gateStart);
        gateSource.Should().Contain("if (!decision.Enabled)");
        gateSource.Should().Contain("_settings.ShowAiPanel = false;");
        gateSource.Should().Contain("_settingsService.Save(_settings);");
        gateSource.Should().Contain("ApplyAiPanelState(false, persist: false);");
        // The loaded panel page is released so the next enable open runs a fresh
        // AiPage Loaded check instead of reusing a detached, stale page.
        gateSource.Should().Contain("AiPanelFrame.Content = null;");
        gateSource.Should().Contain("if (RootFrame.Content is AiPage)");
        gateSource.Should().Contain("RemoveAiPagesFromNavigationHistory();");
        gateSource.Should().Contain("SyncAiSettingsPage();");
        source.Should().Contain("if (RootFrame.Content is SettingsPage settingsPage)");
        source.Should().Contain("settingsPage.RefreshAiState();");
    }

    [Fact]
    public void MainWindow_ShouldRemoveAiPageEntriesFromBothNavigationStacksWhenDisabled()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/MainWindow.xaml.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("RemoveAiPages(RootFrame.BackStack);");
        source.Should().Contain("RemoveAiPages(RootFrame.ForwardStack);");

        var helperStart = source.IndexOf(
            "private void RemoveAiPagesFromNavigationHistory()",
            StringComparison.Ordinal);
        helperStart.Should().BeGreaterThanOrEqualTo(0);
        var helperEnd = source.IndexOf("\n    }", helperStart, StringComparison.Ordinal);
        helperEnd.Should().BeGreaterThan(helperStart);
        var helperSource = source.Substring(helperStart, helperEnd - helperStart);

        // GoBack/GoForward bypass the navigate methods, so AI entries must be
        // purged from both stacks after the current page is redirected.
        helperSource.Should().Contain("stack[i].SourcePageType == typeof(AiPage)");
        helperSource.Should().Contain("stack.RemoveAt(i);");
        helperSource.Should().Contain("for (var i = stack.Count - 1; i >= 0; i--)");
    }

    [Fact]
    public void AiViewModel_ShouldCancelTheActiveTurnWhenTheSavedAssistantIsDisabled()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/AiViewModel.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("AppSettingsService settings");
        source.Should().Contain("_settings.SettingsSaved += OnSettingsSaved;");
        source.Should().Contain(
            "private void OnSettingsSaved(object? sender, SettingsSavedEventArgs e)");

        var handlerStart = source.IndexOf(
            "private void OnSettingsSaved(object? sender, SettingsSavedEventArgs e)",
            StringComparison.Ordinal);
        handlerStart.Should().BeGreaterThanOrEqualTo(0);
        var handlerEnd = source.IndexOf("\n    }", handlerStart, StringComparison.Ordinal);
        handlerEnd.Should().BeGreaterThan(handlerStart);

        var handlerSource = source.Substring(handlerStart, handlerEnd - handlerStart);
        // The cancel call must sit behind the true-to-false transition guard: an
        // absent value (null) returns early and enabling (true) never cancels.
        handlerSource.Should().Contain("if (e.Settings.AiEnabled is not bool enabled)");
        handlerSource.Should().Contain("_aiEnabled = enabled;");
        Regex.IsMatch(handlerSource, @"if \(wasEnabled && !enabled\)\s*\{\s*CancelTurn\(\);")
            .Should().BeTrue();

        // The last known value starts from the persisted setting, so the first
        // disable after launch is still recognised as a transition.
        source.Should().Contain("_aiEnabled = settings.Load().AiEnabled ?? false;");

        // Disabling must reuse the Cancel button's cancellation path instead of
        // creating a second token source or reaching into the token directly.
        handlerSource.Should().NotContain("_cts");
        handlerSource.Should().NotContain("CancellationTokenSource");
        Regex.Matches(handlerSource, @"\bCancelTurn\(\)", RegexOptions.None).Count.Should().Be(1);
    }

    [Fact]
    public void AiViewModel_ShouldBeRegisteredAsASingleton()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/App.xaml.cs"));
        var source = File.ReadAllText(path);

        // The view model subscribes to the app-lifetime settings event, so one
        // instance must live for the app lifetime instead of leaking per resolve.
        source.Should().Contain("services.AddSingleton<AiViewModel>();");
        source.Should().NotContain("AddTransient<AiViewModel>");
    }

    [Fact]
    public void AiViewModel_ShouldCancelWithoutPromptingOrAbortingAnOllamaInstall()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/AiViewModel.cs"));
        var source = File.ReadAllText(path);

        var handlerStart = source.IndexOf(
            "private void OnSettingsSaved(object? sender, SettingsSavedEventArgs e)",
            StringComparison.Ordinal);
        handlerStart.Should().BeGreaterThanOrEqualTo(0);
        var handlerEnd = source.IndexOf("\n    }", handlerStart, StringComparison.Ordinal);
        handlerEnd.Should().BeGreaterThan(handlerStart);
        var handlerSource = source.Substring(handlerStart, handlerEnd - handlerStart);

        // Disabling is a toggle, not a confirmed operation: no dialog, no save
        // recursion, and nothing that touches the separate install flow.
        handlerSource.Should().NotContain("ShowConfirmAsync");
        handlerSource.Should().NotContain("ShowMessageAsync");
        handlerSource.Should().NotContain("ShowYesNoCancelAsync");
        handlerSource.Should().NotContain("ContentDialog");
        handlerSource.Should().NotContain("_settings.Save(");
        handlerSource.Should().NotContain("InstallOllama");

        var cancelStart = source.IndexOf("public void CancelTurn()", StringComparison.Ordinal);
        cancelStart.Should().BeGreaterThanOrEqualTo(0);
        var cancelEnd = source.IndexOf("\n", cancelStart, StringComparison.Ordinal);
        var cancelSource = source.Substring(cancelStart, cancelEnd - cancelStart);
        cancelSource.Should().Contain("_cts?.Cancel()");

        // The install keeps using its own caller token; the chat turn token is
        // not part of the install path.
        var installStart = source.IndexOf(
            "public Task<string> InstallOllamaAsync(CancellationToken ct)",
            StringComparison.Ordinal);
        installStart.Should().BeGreaterThanOrEqualTo(0);
        var installEnd = source.IndexOf("\n", installStart, StringComparison.Ordinal);
        var installSource = source.Substring(installStart, installEnd - installStart);
        installSource.Should().Contain("_ai.InstallOllamaAsync(ct)");
        installSource.Should().NotContain("_cts");
    }

    [Fact]
    public void AiViewModel_ShouldPersistThePartialTranscriptWhenATurnIsCancelled()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/AiViewModel.cs"));
        var source = File.ReadAllText(path);

        var sendStart = source.IndexOf("public async Task SendAsync()", StringComparison.Ordinal);
        sendStart.Should().BeGreaterThanOrEqualTo(0);
        var sendEnd = source.IndexOf("\n    }", sendStart, StringComparison.Ordinal);
        sendEnd.Should().BeGreaterThan(sendStart);
        var sendSource = source.Substring(sendStart, sendEnd - sendStart);

        // The success path persists the visible conversation after the final
        // assistant text has been placed in the message list. The pre-turn
        // agent history does not contain that reply, so saving it would lose it.
        sendSource.Should().Contain("FinishTurn(result);");
        sendSource.Should().Contain("SaveHistory(BuildHistory());");
        sendSource.Should().NotContain("SaveHistory(history);");

        var successEnd = sendSource.IndexOf("catch (OperationCanceledException)", StringComparison.Ordinal);
        successEnd.Should().BeGreaterThan(0);
        var successSource = sendSource[..successEnd];
        var successFinishIndex = successSource.IndexOf("FinishTurn(result);", StringComparison.Ordinal);
        var successSaveIndex = successSource.IndexOf("SaveHistory(BuildHistory());", StringComparison.Ordinal);
        successFinishIndex.Should().BeGreaterThanOrEqualTo(0);
        successSaveIndex.Should().BeGreaterThan(successFinishIndex);

        var cancelStart = sendSource.IndexOf("catch (OperationCanceledException)", StringComparison.Ordinal);
        cancelStart.Should().BeGreaterThanOrEqualTo(0);
        var cancelEnd = sendSource.IndexOf("catch (Exception ex)", cancelStart, StringComparison.Ordinal);
        cancelEnd.Should().BeGreaterThan(cancelStart);
        var cancelSource = sendSource.Substring(cancelStart, cancelEnd - cancelStart);

        // The agent's history does not contain streamed text from an unfinished
        // reply, so the partial transcript must come from the UI messages.
        cancelSource.Should().Contain("FinishTurn(new AgentTurnResult { Cancelled = true });");
        cancelSource.Should().Contain("SaveHistory(BuildHistory());");
        cancelSource.Should().NotContain("SaveHistory(history);");

        var finishIndex = cancelSource.IndexOf("FinishTurn(", StringComparison.Ordinal);
        var saveIndex = cancelSource.IndexOf("SaveHistory(BuildHistory());", StringComparison.Ordinal);
        finishIndex.Should().BeGreaterThanOrEqualTo(0);
        saveIndex.Should().BeGreaterThan(finishIndex);
    }

    [Fact]
    public void MainWindow_ShouldBlockNavigationToTheAiPageWhenDisabled()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/MainWindow.xaml.cs"));
        var source = File.ReadAllText(path);

        var guardIndex = source.IndexOf(
            "if (tag == \"AI\" && !ResolveAiAssistantDecision().EntryPointAvailable)",
            StringComparison.Ordinal);
        var switchIndex = source.IndexOf("Type pageType = tag switch", StringComparison.Ordinal);
        guardIndex.Should().BeGreaterThanOrEqualTo(0);
        switchIndex.Should().BeGreaterThan(guardIndex);
        source.Substring(guardIndex, switchIndex - guardIndex).Should().Contain("tag = \"Dashboard\";");

        var navigateToPageStart = source.IndexOf(
            "public void NavigateToPage(Type pageType, object? parameter = null)",
            StringComparison.Ordinal);
        navigateToPageStart.Should().BeGreaterThanOrEqualTo(0);
        var navigateToPageEnd = source.IndexOf("\n    }", navigateToPageStart, StringComparison.Ordinal);
        navigateToPageEnd.Should().BeGreaterThan(navigateToPageStart);

        var navigateToPageSource = source.Substring(
            navigateToPageStart,
            navigateToPageEnd - navigateToPageStart);
        navigateToPageSource.Should().Contain(
            "if (pageType == typeof(AiPage) && !ResolveAiAssistantDecision().EntryPointAvailable)");
        navigateToPageSource.Should().Contain("NavigateTo(\"Dashboard\");");
        navigateToPageSource.Should().Contain("RootFrame.Navigate(pageType, parameter);");
    }

    [Fact]
    public void StacksUi_ShouldReplaceComposeNavigationAndExposeReviewedLifecycleActions()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/WinContainers.App"));
        var navigation = File.ReadAllText(Path.Combine(root, "MainWindow.xaml"));
        var dashboard = File.ReadAllText(Path.Combine(root, "Pages/DashboardPage.xaml"));
        var stacks = File.ReadAllText(Path.Combine(root, "Pages/StacksControl.xaml"));
        var codeBehind = File.ReadAllText(Path.Combine(root, "Pages/StacksControl.xaml.cs"));
        var viewModel = File.ReadAllText(Path.Combine(root, "ViewModels/StacksViewModel.cs"));

        navigation.Should().Contain("Content=\"Stacks\" Tag=\"Stacks\"");
        navigation.Should().NotContain("Content=\"Compose\" Tag=\"Compose\"");
        dashboard.Should().Contain("<local:StacksControl");
        stacks.Should().Contain("Import YAML");
        stacks.Should().Contain("Header=\"Paste Compose YAML\"");
        stacks.Should().Contain("AcceptsReturn=\"True\"");
        stacks.Should().Contain("TextWrapping=\"Wrap\"");
        stacks.Should().Contain("Up").And.Contain("Restart").And.Contain("Stop").And.Contain("Down").And.Contain("Remove");
        stacks.Should().Contain("Profiles");
        stacks.Should().NotContain("{Binding");
        viewModel.Should().Contain("ReviewToken");
        viewModel.Should().Contain("CanApplyReview");
        codeBehind.Should().Contain("ReviewAndApplyAsync");
        codeBehind.Should().NotContain("review.HasBlockers");
        codeBehind.Should().NotContain("project.ReviewToken");
        File.Exists(Path.Combine(root, "Pages/ComposeControl.xaml")).Should().BeFalse();
        var clientSource = File.ReadAllText(Path.Combine(root, "Services/WslcServiceClient.cs"));
        clientSource.Should().Contain("reviewToken");
        clientSource.Should().NotContain("effectiveToken");
        var appSource = File.ReadAllText(Path.Combine(root, "App.xaml.cs"));
        appSource.Should().Contain("composeProjectService: Services.GetRequiredService<IComposeProjectService>()");
        appSource.Should().Contain("composeReviewStore: Services.GetRequiredService<IComposeReviewStore>()");
    }

    [Fact]
    public void ContainersUi_ShouldRecognizeWincontainerComposeOwnershipLabel()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Models/ContainerViewModel.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("wincontainer.compose.project");
    }

    [Fact]
    public void SettingsPage_ShouldShowTheAiEnableToggleAndCollapseProviderConfiguration()
    {
        var xamlPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/SettingsPage.xaml"));
        var codeBehindPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/SettingsPage.xaml.cs"));
        var xaml = File.ReadAllText(xamlPath);
        var codeBehind = File.ReadAllText(codeBehindPath);

        xaml.Should().Contain("x:Name=\"AiEnabledToggle\"");
        xaml.Should().Contain("Header=\"Enable AI assistant\"");
        xaml.Should().Contain("x:Name=\"AiConfigPanel\"");
        xaml.Should().Contain("Visibility=\"Collapsed\"");
        xaml.Should().Contain("appears in the sidebar");
        xaml.Should().Contain("stay on this machine");

        var toggleIndex = xaml.IndexOf("x:Name=\"AiEnabledToggle\"", StringComparison.Ordinal);
        var configPanelIndex = xaml.IndexOf("x:Name=\"AiConfigPanel\"", StringComparison.Ordinal);
        var providerIndex = xaml.IndexOf("x:Name=\"AiProviderBox\"", StringComparison.Ordinal);
        var saveIndex = xaml.IndexOf("Click=\"SaveAiSettingsButton_Click\"", StringComparison.Ordinal);
        toggleIndex.Should().BeGreaterThanOrEqualTo(0);
        configPanelIndex.Should().BeGreaterThan(toggleIndex);
        providerIndex.Should().BeGreaterThan(configPanelIndex);
        saveIndex.Should().BeGreaterThan(configPanelIndex);

        codeBehind.Should().Contain("private void AiEnabledToggle_Toggled");
        codeBehind.Should().Contain("_viewModel.AiEnabled = AiEnabledToggle.IsOn;");
        codeBehind.Should().Contain("_viewModel.SaveAiEnabled();");
        codeBehind.Should().Contain(
            "AiConfigPanel.Visibility = _viewModel.AiEnabled ? Visibility.Visible : Visibility.Collapsed;");

        // A disable from the destructive-confirmation dialog must update the
        // already-open Settings card, not leave a stale On toggle.
        codeBehind.Should().Contain("internal void RefreshAiState()");
        codeBehind.Should().Contain("_viewModel.ReloadAiEnabled();");
        codeBehind.Should().Contain("_isSyncingAiState = true;");
        codeBehind.Should().Contain("if (_isLoading || _isSyncingAiState) return;");
    }

    [Fact]
    public void SettingsViewModel_AiEnableToggleShouldSaveImmediatelyWithoutProviderFields()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/SettingsViewModel.cs"));
        var source = File.ReadAllText(path);

        var methodStart = source.IndexOf("public void SaveAiEnabled()", StringComparison.Ordinal);
        methodStart.Should().BeGreaterThanOrEqualTo(0);
        var methodEnd = source.IndexOf("\n    }", methodStart, StringComparison.Ordinal);
        methodEnd.Should().BeGreaterThan(methodStart);

        var methodSource = source.Substring(methodStart, methodEnd - methodStart);
        methodSource.Should().Contain("var settings = _settingsService.Load();");
        methodSource.Should().Contain("settings.AiEnabled = AiEnabled;");
        methodSource.Should().Contain("_settingsService.Save(settings);");
        methodSource.Should().NotContain("AiProviderKind");
        methodSource.Should().NotContain("AiEndpoint");
        methodSource.Should().NotContain("AiModel");
        methodSource.Should().NotContain("AiApiKey");

        source.Should().Contain("ChatHistoryStore chatHistory");
        source.Should().Contain("_chatHistory = chatHistory;");
        source.Should().Contain("AiAssistantPolicy.ResolveEnabled(");
        source.Should().Contain("AiChatService.ToEvidence(settings, _chatHistory)");
        source.Should().Contain("public void ReloadAiEnabled()");
        source.Should().NotContain("AiEnabled = settings.AiEnabled ?? false;");
    }

    [Fact]
    public void AiViewModel_ShouldUseTheAiAssistantPolicyForProviderStatus()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/AiViewModel.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("HasConfiguredProvider = AiAssistantPolicy.IsProviderConfigured(config);");
        source.Should().NotContain("AiChatService.IsConfigured");

        var statusStart = source.IndexOf("private static string BuildStatusText", StringComparison.Ordinal);
        statusStart.Should().BeGreaterThanOrEqualTo(0);
        var statusEnd = source.IndexOf("\n    }", statusStart, StringComparison.Ordinal);
        statusEnd.Should().BeGreaterThan(statusStart);

        var statusSource = source.Substring(statusStart, statusEnd - statusStart);
        statusSource.Should().Contain("if (!AiAssistantPolicy.IsProviderConfigured(config))");
        statusSource.Should().NotContain("AiChatService.IsConfigured");
    }

    [Fact]
    public void AiChatService_ShouldNotKeepASeparateProviderConfiguredCheck()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Services/AiChatService.cs"));
        var source = File.ReadAllText(path);

        source.Should().NotContain("IsConfigured");
    }

    [Fact]
    public void AiViewModel_ShouldDeriveProviderSetupRequiredFromThePolicy()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/AiViewModel.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("public bool ProviderSetupRequired");

        var refreshStart = source.IndexOf("public void RefreshStatus()", StringComparison.Ordinal);
        refreshStart.Should().BeGreaterThanOrEqualTo(0);
        var refreshEnd = source.IndexOf("\n    }", refreshStart, StringComparison.Ordinal);
        refreshEnd.Should().BeGreaterThan(refreshStart);
        var refreshSource = source.Substring(refreshStart, refreshEnd - refreshStart);

        refreshSource.Should().Contain("var settings = _settings.Load();");
        refreshSource.Should().Contain("var evidence = AiChatService.ToEvidence(settings, _history);");
        refreshSource.Should().Contain(
            "AiAssistantPolicy.Decide(settings.AiEnabled, evidence).ProviderSetupRequired");
        // The configured flag stays for the status text.
        refreshSource.Should().Contain("HasConfiguredProvider = AiAssistantPolicy.IsProviderConfigured(config);");
    }

    [Fact]
    public void AiPage_Loaded_ShouldOpenProviderSetupFromThePolicyDecision()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/AiPage.xaml.cs"));
        var codeBehind = File.ReadAllText(path);

        var loadedStart = codeBehind.IndexOf("private async void AiPage_Loaded", StringComparison.Ordinal);
        loadedStart.Should().BeGreaterThanOrEqualTo(0);
        var loadedEnd = codeBehind.IndexOf("\n    }", loadedStart, StringComparison.Ordinal);
        loadedEnd.Should().BeGreaterThan(loadedStart);

        var loadedSource = codeBehind.Substring(loadedStart, loadedEnd - loadedStart);
        loadedSource.Should().Contain("_viewModel.Initialize();");
        loadedSource.Should().Contain("_viewModel.RefreshStatus();");
        loadedSource.Should().Contain("if (_viewModel.ProviderSetupRequired)");
        loadedSource.Should().Contain("await ShowSetupDialogAsync();");
        loadedSource.Should().NotContain("!_viewModel.HasConfiguredProvider");

        // A released-and-recreated page must recompute the setup decision from
        // current settings, because Initialize no-ops after the first load.
        var initializeIndex = loadedSource.IndexOf("_viewModel.Initialize();", StringComparison.Ordinal);
        var refreshIndex = loadedSource.IndexOf("_viewModel.RefreshStatus();", StringComparison.Ordinal);
        var setupIndex = loadedSource.IndexOf("if (_viewModel.ProviderSetupRequired)", StringComparison.Ordinal);
        refreshIndex.Should().BeGreaterThan(initializeIndex);
        setupIndex.Should().BeGreaterThan(refreshIndex);
    }

    [Fact]
    public void AiPage_ShouldUnsubscribeFromTheSingletonViewModelOnUnload()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/AiPage.xaml.cs"));
        var codeBehind = File.ReadAllText(path);

        // Releasing the panel content must not leave the page rooted through the
        // singleton view model, and a fresh page must subscribe again.
        codeBehind.Should().Contain("Unloaded += AiPage_Unloaded;");
        codeBehind.Should().Contain("_viewModel.Messages.CollectionChanged += OnMessagesCollectionChanged;");
        codeBehind.Should().Contain("_viewModel.PropertyChanged += OnViewModelPropertyChanged;");

        var unloadStart = codeBehind.IndexOf("private void AiPage_Unloaded", StringComparison.Ordinal);
        unloadStart.Should().BeGreaterThanOrEqualTo(0);
        var unloadEnd = codeBehind.IndexOf("\n    }", unloadStart, StringComparison.Ordinal);
        unloadEnd.Should().BeGreaterThan(unloadStart);

        var unloadSource = codeBehind.Substring(unloadStart, unloadEnd - unloadStart);
        unloadSource.Should().Contain("_viewModel.Messages.CollectionChanged -= OnMessagesCollectionChanged;");
        unloadSource.Should().Contain("_viewModel.PropertyChanged -= OnViewModelPropertyChanged;");
    }

    [Fact]
    public void AiPage_ShouldProbeOllamaThroughTheSharedViewModel()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/AiPage.xaml.cs"));
        var codeBehind = File.ReadAllText(path);

        codeBehind.Should().Contain("private static async Task ProbeOllamaAsync(");
        codeBehind.Should().Contain("ViewModelLocator.AiViewModel.DetectOllamaAsync()");
        codeBehind.Should().NotContain("_viewModel.DetectOllamaAsync()");
    }

    [Fact]
    public void AiViewModel_ShouldHideTheDestructiveDialogWhenTheTurnIsCancelled()
    {
        var viewModelPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/AiViewModel.cs"));
        var interfacePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Services/IDialogService.cs"));
        var servicePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Services/DialogService.cs"));

        var viewModel = File.ReadAllText(viewModelPath);
        var dialogInterface = File.ReadAllText(interfacePath);
        var dialogService = File.ReadAllText(servicePath);

        dialogInterface.Should().Contain("string? secondaryButtonText = null");
        dialogInterface.Should().Contain("CancellationToken cancellationToken = default");
        dialogService.Should().Contain("if (cancellationToken.IsCancellationRequested)");
        dialogService.Should().Contain("using var registration = cancellationToken.Register");
        dialogService.Should().Contain("var dispatcherQueue = dialog.DispatcherQueue;");
        dialogService.Should().Contain("dispatcherQueue.TryEnqueue");
        dialogService.Should().Contain("dialog.Hide();");
        dialogService.Should().Contain("dialog.SecondaryButtonText = secondaryButtonText;");

        viewModel.Should().Contain(
            "internal async Task<bool> ConfirmDestructiveAsync(AgentStep step, CancellationToken ct)");
        viewModel.Should().Contain("cancellationToken: ct");
        viewModel.Should().Contain("secondaryButtonText: \"Disable AI assistant\"");
        viewModel.Should().Contain("if (result == ContentDialogResult.Secondary)");
        viewModel.Should().Contain("ConfirmAsync(step, tcs, ct)");
        viewModel.Should().Contain(
            "private async Task ConfirmAsync(AgentStep step, TaskCompletionSource<bool> tcs, CancellationToken ct)");
        viewModel.Should().Contain("await _vm.ConfirmDestructiveAsync(step, ct)");
        // The immediate tcs cancellation registration stays in place.
        viewModel.Should().Contain("ct.Register(() => tcs.TrySetResult(false))");

        // The confirmation dialog itself must offer the accessible opt-out, and
        // choosing it persists the disabled choice so the existing disable path runs.
        var disableStart = viewModel.IndexOf(
            "private void DisableAssistant()",
            StringComparison.Ordinal);
        disableStart.Should().BeGreaterThanOrEqualTo(0);
        var disableEnd = viewModel.IndexOf("\n    }", disableStart, StringComparison.Ordinal);
        disableEnd.Should().BeGreaterThan(disableStart);
        var disableSource = viewModel.Substring(disableStart, disableEnd - disableStart);
        disableSource.Should().Contain("settings.AiEnabled = false;");
        disableSource.Should().Contain("settings.ShowAiPanel = false;");
        disableSource.Should().Contain("_settings.Save(settings);");
    }

    [Fact]
    public void AiChatService_ShouldOnlyReadHistoryWhenTheEnabledValueIsAbsent()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Services/AiChatService.cs"));
        var source = File.ReadAllText(path);

        var start = source.IndexOf(
            "public static AiAssistantEvidence ToEvidence",
            StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0);
        var end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start);
        var evidenceSource = source.Substring(start, end - start);

        // Explicit true/false wins in the policy, so the conversation file must
        // not be deserialized for every shell save or navigation guard.
        evidenceSource.Should().Contain(
            "var hasChatHistory = settings.AiEnabled is null && chatHistory.Load().Count > 0;");
        evidenceSource.Should().Contain("hasChatHistory,");
    }

    [Fact]
    public void SettingsViewModel_CheckAppUpdate_ShouldReReadSettingsAfterTheAwait()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/SettingsViewModel.cs"));
        var source = File.ReadAllText(path);

        var start = source.IndexOf(
            "public async Task CheckAppUpdateAsync()",
            StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0);
        var end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start);
        var checkSource = source.Substring(start, end - start);

        var awaitIndex = checkSource.IndexOf(
            "await UpdateService.CheckForUpdatesAsync(UpdateChannel);",
            StringComparison.Ordinal);
        var reloadIndex = checkSource.IndexOf(
            "var latest = _settingsService.Load();",
            StringComparison.Ordinal);
        var saveIndex = checkSource.IndexOf(
            "_settingsService.Save(latest);",
            StringComparison.Ordinal);
        awaitIndex.Should().BeGreaterThanOrEqualTo(0);
        reloadIndex.Should().BeGreaterThan(awaitIndex);
        saveIndex.Should().BeGreaterThan(reloadIndex);
        checkSource.Should().Contain("latest.LastUpdateCheckUtc = DateTimeOffset.UtcNow;");
        checkSource.Should().Contain("latest.DeferredUpdateVersion");
        checkSource.Should().NotContain("_settingsService.Save(settings);");
    }

    [Fact]
    public void Startup_ShouldReReadSettingsBeforeRecordingTheUpdateCheck()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/App.xaml.cs"));
        var source = File.ReadAllText(path);

        var updateStart = source.IndexOf("_ = Task.Run(async () =>", StringComparison.Ordinal);
        updateStart.Should().BeGreaterThanOrEqualTo(0);
        var updateEnd = source.IndexOf(
            "Automatic update check failed",
            updateStart,
            StringComparison.Ordinal);
        updateEnd.Should().BeGreaterThan(updateStart);

        var updateSource = source.Substring(updateStart, updateEnd - updateStart);
        updateSource.Should().Contain("await UpdateService.CheckForUpdatesAsync(settings.UpdateChannel);");
        updateSource.Should().Contain("var latest = settingsService.Load();");
        updateSource.Should().Contain("latest.LastUpdateCheckUtc = DateTimeOffset.UtcNow;");
        updateSource.Should().Contain("settingsService.Save(latest);");
        updateSource.Should().NotContain("settingsService.Save(settings);");

        var awaitIndex = updateSource.IndexOf("await UpdateService.CheckForUpdatesAsync", StringComparison.Ordinal);
        var reloadIndex = updateSource.IndexOf("var latest = settingsService.Load();", StringComparison.Ordinal);
        var saveIndex = updateSource.IndexOf("settingsService.Save(latest);", StringComparison.Ordinal);
        reloadIndex.Should().BeGreaterThan(awaitIndex);
        saveIndex.Should().BeGreaterThan(reloadIndex);
    }

    [Fact]
    public void AiPage_ConfigureButton_ShouldAlwaysOpenProviderSetup()
    {
        var pagePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/AiPage.xaml"));
        var codeBehindPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/AiPage.xaml.cs"));
        var xaml = File.ReadAllText(pagePath);
        var codeBehind = File.ReadAllText(codeBehindPath);

        xaml.Should().Contain("x:Name=\"SettingsButton\" Content=\"Configure\" Click=\"SettingsButton_Click\"");
        codeBehind.Should().Contain(
            "private async void SettingsButton_Click(object sender, RoutedEventArgs e) => await ShowSetupDialogAsync();");
    }

    [Fact]
    public void Startup_ShouldMigrateAiEnabledOnlyWhenItIsAbsent()
    {
        var settingsPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Services/AppSettings.cs"));
        var appPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/App.xaml.cs"));
        var settingsSource = File.ReadAllText(settingsPath);
        var appSource = File.ReadAllText(appPath);

        settingsSource.Should().Contain("public bool? AiEnabled { get; set; }");

        var methodStart = appSource.IndexOf("private static void MigrateAiEnabledSetting", StringComparison.Ordinal);
        methodStart.Should().BeGreaterThanOrEqualTo(0);
        var methodEnd = appSource.IndexOf("\n    }", methodStart, StringComparison.Ordinal);
        methodEnd.Should().BeGreaterThan(methodStart);

        var migrationSource = appSource.Substring(methodStart, methodEnd - methodStart);
        migrationSource.Should().Contain("if (settings.AiEnabled is not null)");
        migrationSource.Should().Contain("return;");
        migrationSource.Should().Contain("AiChatService.ToEvidence(settings, chatHistory)");
        migrationSource.Should().Contain("AiAssistantPolicy.ResolveEnabled(null, evidence)");
        migrationSource.Should().Contain("settings.AiEnabled = enabled;");
        migrationSource.Should().Contain("settings.ShowAiPanel = false;");
        migrationSource.Should().Contain("settingsService.Save(settings);");

        var onLaunchStart = appSource.IndexOf("protected override void OnLaunched", StringComparison.Ordinal);
        onLaunchStart.Should().BeGreaterThanOrEqualTo(0);
        var onLaunchEnd = appSource.IndexOf("\n    }", onLaunchStart, StringComparison.Ordinal);
        onLaunchEnd.Should().BeGreaterThan(onLaunchStart);

        var onLaunchSource = appSource.Substring(onLaunchStart, onLaunchEnd - onLaunchStart);
        var migrationCall = onLaunchSource.IndexOf(
            "MigrateAiEnabledSetting(settingsService,", StringComparison.Ordinal);
        var windowIndex = onLaunchSource.IndexOf("_window = new MainWindow();", StringComparison.Ordinal);
        migrationCall.Should().BeGreaterThanOrEqualTo(0);
        windowIndex.Should().BeGreaterThan(migrationCall);
    }

    [Fact]
    public void TerminalNavigation_ShouldClearTheRootSelectionBeforeNavigating()
    {
        var codeBehindPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/MainWindow.xaml.cs"));
        var source = File.ReadAllText(codeBehindPath);
        var handlerStart = source.IndexOf("private void TerminalNavItem_Tapped", StringComparison.Ordinal);
        var handlerEnd = source.IndexOf("\n    }", handlerStart, StringComparison.Ordinal);

        handlerStart.Should().BeGreaterThanOrEqualTo(0);
        handlerEnd.Should().BeGreaterThan(handlerStart);

        var handlerSource = source.Substring(handlerStart, handlerEnd - handlerStart);
        handlerSource.Should().Contain("RootNavigation.SelectedItem = null;");
        handlerSource.IndexOf("RootNavigation.SelectedItem = null;", StringComparison.Ordinal)
            .Should().BeLessThan(handlerSource.IndexOf("NavigateTo(\"Terminal\");", StringComparison.Ordinal));
    }

    [Fact]
    public void DashboardSections_ShouldBeDirectRootNavigationItems()
    {
        var mainWindowPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/MainWindow.xaml"));
        var dashboardPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/DashboardPage.xaml"));
        var mainWindowCodePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/MainWindow.xaml.cs"));

        var mainWindow = File.ReadAllText(mainWindowPath);
        var dashboard = File.ReadAllText(dashboardPath);
        var mainWindowCode = File.ReadAllText(mainWindowCodePath);

        foreach (var tag in new[] { "Containers", "Images", "CreateContainer", "TemplateCatalog", "Stacks", "Volumes", "Networks" })
        {
            mainWindow.Should().Contain($"Tag=\"{tag}\"");
            mainWindowCode.Should().Contain($"\"{tag}\"");
        }

        mainWindow.Should().Contain("Content=\"Dashboard\" Tag=\"Dashboard\"");
        mainWindow.Should().NotContain("Content=\"Overview\" Tag=\"Overview\"");
        dashboard.Should().NotContain("SideNavList");
        mainWindowCode.Should().Contain("dashboard.ShowSection");
    }

    [Fact]
    public void DashboardNavigation_ShouldReuseTheCurrentPageAndNormalizeUnknownSections()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/MainWindow.xaml.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("if (RootFrame.Content is DashboardPage currentDashboard)");
        source.Should().Contain("currentDashboard.ShowSection(dashboardSection)");
        source.Should().Contain("_ => \"Overview\"");
    }

    [Fact]
    public void ContainerDetails_ShouldSwitchDashboardContentToDetailSection()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/DashboardPage.xaml.cs"));
        var source = File.ReadAllText(path);

        var detailStart = source.IndexOf("public void ShowContainerDetail", StringComparison.Ordinal);
        detailStart.Should().BeGreaterThanOrEqualTo(0);

        var detailEndMatch = Regex.Match(
            source[detailStart..],
            @"(?m)^\s*(?:[\w<>,\[\].?]+\s+)+RemoveContainerDetail\s*\(\s*\)\s*(?:\{|=>)",
            RegexOptions.None);
        var detailEnd = detailEndMatch.Success ? detailStart + detailEndMatch.Index : -1;
        detailEnd.Should().BeGreaterThan(detailStart);
        source.Substring(detailStart, detailEnd - detailStart)
            .Should().Contain("ShowSection(\"ContainerDetail\")");
    }

    [Fact]
    public void PortLinkClick_ShouldStopTheEventBeforeLaunchingTheBrowser()
    {
        var xamlPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/ContainersControl.xaml"));
        var codeBehindPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/ContainersControl.xaml.cs"));
        var xaml = File.ReadAllText(xamlPath);
        var source = File.ReadAllText(codeBehindPath);

        xaml.Should().Contain("Tapped=\"PortLink_Tapped\"");
        source.Should().Contain("private void PortLink_Tapped(object sender, TappedRoutedEventArgs e)");
        source.Should().Contain("e.Handled = true;");
    }

    [Fact]
    public void ContainerListActions_ShouldShowOutputPaneBeforeRunning()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/Pages/ContainersControl.xaml.cs"));
        var source = File.ReadAllText(path);

        foreach (var handler in new[]
        {
            "StartContainer_Click",
            "StopContainer_Click",
            "RemoveContainer_Click",
            "StartGroup_Click",
            "StopGroup_Click",
            "RemoveGroup_Click"
        })
        {
            var handlerStart = source.IndexOf(handler, StringComparison.Ordinal);
            handlerStart.Should().BeGreaterThanOrEqualTo(0, because: $"{handler} should exist");
            var nextHandler = source.IndexOf("private ", handlerStart + handler.Length, StringComparison.Ordinal);
            var handlerSource = source.Substring(handlerStart, nextHandler < 0 ? source.Length - handlerStart : nextHandler - handlerStart);
            handlerSource.Should().Contain("EnsureOutputPaneVisible()", because: $"{handler} should show action output");
        }
    }

    [Fact]
    public void WslcResourceParser_ShouldParseVolumeList()
    {
        const string output = "DRIVER VOLUME NAME\nlocal app-data\nlocal cache";

        var volumes = WslcResourceParser.ParseVolumes(output);

        volumes.Select(v => v.Name).Should().Equal("app-data", "cache");
    }

    [Fact]
    public void WslcResourceParser_ShouldParseJsonVolumeList()
    {
        const string output = "{\"Driver\":\"local\",\"Name\":\"app-data\",\"Mountpoint\":\"/var/lib/volumes/app-data/_data\",\"Scope\":\"local\"}\n" +
            "{\"Driver\":\"local\",\"Name\":\"cache\",\"Mountpoint\":\"/var/lib/volumes/cache/_data\",\"Scope\":\"local\"}";

        var volumes = WslcResourceParser.ParseVolumes(output);

        volumes.Select(v => v.Name).Should().Equal("app-data", "cache");
    }

    [Fact]
    public void WslcResourceParser_ShouldParseNetworkList()
    {
        const string output = "NETWORK ID NAME DRIVER SCOPE\nabc123 bridge bridge local\ndef456 app-net bridge local";

        var networks = WslcResourceParser.ParseNetworks(output);

        networks.Select(n => n.Name).Should().Equal("bridge", "app-net");
        networks[0].Details.Should().Contain("abc123");
    }

    [Fact]
    public void WslcResourceParser_ShouldProtectBuiltInNetworks()
    {
        const string output = "{\"ID\":\"\",\"Name\":\"bridge\",\"Labels\":\"\"}\n" +
            "{\"ID\":\"custom\",\"Name\":\"app-net\",\"Labels\":\"\"}";

        var networks = WslcResourceParser.ParseNetworks(output);

        networks.Single(n => n.Name == "bridge").CanDelete.Should().BeFalse();
        networks.Single(n => n.Name == "app-net").CanDelete.Should().BeTrue();
    }

    [Fact]
    public void WslcCommands_ShouldGenerateContainerExecCommands()
    {
        WslcCommands.ContainerExecCommand("abc", "ls -lap /")
            .Should().Equal("container", "exec", "abc", "ls", "-lap", "/");
        WslcCommands.ContainerExecShell("abc", "printf 'hello'")
            .Should().Equal("container", "exec", "abc", "sh", "-c", "printf 'hello'");
        WslcCommands.ContainerExecShell("abc", "echo ok", "bash")
            .Should().Equal("container", "exec", "abc", "bash", "-c", "echo ok");
    }

    [Fact]
    public void WslcCommands_ContainerExecCommand_ShouldTokenizeRawCommandWithWindowsRules()
    {
        WslcCommands.ContainerExecCommand("abc", "sh -c \"echo hi\"")
            .Should().Equal("container", "exec", "abc", "sh", "-c", "echo hi");
        WslcCommands.ContainerExecCommand("abc", "printf \\\"x\\\"")
            .Should().Equal("container", "exec", "abc", "printf", "\"x\"");
        WslcCommands.ContainerExecCommand("abc", "echo C:\\\\dir\\\\")
            .Should().Equal("container", "exec", "abc", "echo", @"C:\\dir\\");
        WslcCommands.ContainerExecCommand("abc", "echo \"a b\" c")
            .Should().Equal("container", "exec", "abc", "echo", "a b", "c");
        WslcCommands.ContainerExecCommand("abc", "echo \"\"")
            .Should().Equal("container", "exec", "abc", "echo", "");
        WslcCommands.ContainerExecCommand("abc", "  echo\t\thi  ")
            .Should().Equal("container", "exec", "abc", "echo", "hi");
        WslcCommands.ContainerExecCommand("abc", "echo \"unclosed")
            .Should().Equal("container", "exec", "abc", "echo", "unclosed");
    }

    [Fact]
    public void WslcCommands_ShouldRejectNullLabelAndBuildArgumentValues()
    {
        var labels = new Dictionary<string, string> { ["org.example"] = null! };
        FluentActions.Invoking(() => WslcCommands.VolumeCreate("data", labels))
            .Should().Throw<ArgumentException>()
            .WithMessage("*Label values cannot be null*");

        var buildArgs = new Dictionary<string, string> { ["TOKEN"] = null! };
        FluentActions.Invoking(() => WslcCommands.ImageBuild(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = @"C:\temp",
            BuildArgs = buildArgs
        }))
            .Should().Throw<ArgumentException>()
            .WithMessage("*Build Argument values cannot be null*");
    }

    [Fact]
    public void ContainerExecShell_ShouldPreserveShellCommandEndingInABackslashOrHoldingAQuoteAsOneToken()
    {
        // With ArgumentList the shell command is one literal argv token; no quote escaping can
        // truncate a command that ends in a backslash or contains a literal quote.
        WslcCommands.ContainerExecShell("abc", @"echo C:\")
            .Should().Equal("container", "exec", "abc", "sh", "-c", @"echo C:\");
        WslcCommands.ContainerExecShell("abc", "printf \"x\"")
            .Should().Equal("container", "exec", "abc", "sh", "-c", "printf \"x\"");
    }

    [Fact]
    public void ContainerFilePaths_ShouldUseCentralizedShellQuoting()
    {
        var commandsPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Core/WslcCommands.cs"));
        var viewModelPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/ContainerDetailViewModel.cs"));
        var commandsSource = File.ReadAllText(commandsPath);
        var viewModelSource = File.ReadAllText(viewModelPath);

        commandsSource.Should().Contain("public static string ShellQuote(string value)");
        commandsSource.Should().Contain("value.Replace(\"'\", \"'\\\\''\"");
        viewModelSource.Should().Contain("WslcCommands.ShellQuote(path)");
        viewModelSource.Should().Contain("WslcCommands.ShellQuote(filePath)");
        viewModelSource.Should().NotContain("private static string EscapePath");
        viewModelSource.Should().NotContain("private static string ShellQuote");

        WslcCommands.ShellQuote("/tmp/$(touch pwned)")
            .Should().Be("'/tmp/$(touch pwned)'");
        WslcCommands.ShellQuote("it's safe")
            .Should().Be("'it'\\''s safe'");
    }

    [Fact]
    public void WslcFileParser_ShouldExposeParseFileEntriesMethod()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Runtime/WslcFileParser.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("ParseFileEntries");
        source.Should().Contain("JsonDocument.Parse");
    }

    [Fact]
    public void WslcFileParser_ShouldPreserveNamesFromNulDelimitedRecords()
    {
        var output = "d\tname with spaces\0f\tline\tbreak\0f\tquote'file\0";

        var entries = WslcFileParser.Parse(output);

        entries.Select(entry => (entry.Name, entry.Type)).Should().Equal(
            ("name with spaces", "dir"),
            ("line\tbreak", "file"),
            ("quote'file", "file"));
    }

    [Fact]
    public void ContainerFileListing_ShouldUseDelimitedShellOutputAndServiceParser()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.App/ViewModels/ContainerDetailViewModel.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("WslcFileParser.ParseFileEntries(output)");
        source.Should().Contain("printf 'd\\\\t%s\\\\0'");
        source.Should().Contain("printf 'f\\\\t%s\\\\0'");
        source.Should().NotContain("ls -lap");
        source.Should().NotContain("line.Split(' ', StringSplitOptions.RemoveEmptyEntries)");
    }

    [Fact]
    public void RuntimeTools_ShouldCheckExecutableOnPath()
    {
        RuntimeTools.IsExecutableAvailable("wslc");
    }

    [Fact]
    public void ServiceEndpointResolver_ShouldHonorEnvironmentPortOverride()
    {
        ServiceEndpointResolver.ClearOverrides();
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "5155");

        try
        {
            var endpoint = ServiceEndpointResolver.Resolve();

            endpoint.Should().Be("http://127.0.0.1:5155");
        }
        finally
        {
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", null);
        }
    }

    [Fact]
    public void ServiceEndpointResolver_ShouldResolveBearerToken()
    {
        ServiceEndpointResolver.ClearOverrides();
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", "test-token");

        try
        {
            ServiceEndpointResolver.ResolveToken().Should().Be("test-token");
        }
        finally
        {
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", null);
        }
    }

    [Fact]
    public void BearerTokenValidator_ShouldAuthorizeBearerTokenRequests()
    {
        BearerTokenValidator.IsAuthorized(string.Concat("Bearer", " ", "abc123"), "abc123").Should().BeTrue();
    }

    [Fact]
    public void BearerTokenValidator_ShouldRejectInvalidBearerTokens()
    {
        BearerTokenValidator.IsAuthorized(string.Concat("Bearer", " ", "wrong-token"), "abc123").Should().BeFalse();
    }

    [Fact]
    public void BearerTokenValidator_ShouldRejectRequestsWhenExpectedTokenIsEmpty()
    {
        BearerTokenValidator.IsAuthorized("Bearer abc123", string.Empty).Should().BeFalse();
        BearerTokenValidator.IsAuthorized(string.Empty, string.Empty).Should().BeFalse();
    }

    [Fact]
    public void BearerTokenValidator_ShouldRequireAuthorizationForAnyIpListenHostWithoutToken()
    {
        BearerTokenValidator.RequiresAuthorization("0.0.0.0", string.Empty).Should().BeTrue();
        BearerTokenValidator.RequiresAuthorization("::", string.Empty).Should().BeTrue();
    }

    [Fact]
    public void BearerTokenValidator_ShouldSkipAuthForLoopbackBindingWithoutConfiguredToken()
    {
        BearerTokenValidator.RequiresAuthorization("127.0.0.1", string.Empty).Should().BeFalse();
        BearerTokenValidator.RequiresAuthorization("localhost", string.Empty).Should().BeFalse();
    }

    [Fact]
    public void BearerTokenValidator_ShouldRequireAuthForLoopbackBindingWithConfiguredToken()
    {
        BearerTokenValidator.RequiresAuthorization("127.0.0.1", "secret-token").Should().BeTrue();
    }

    [Fact]
    public void BearerTokenValidator_ShouldRequireAuthForNonLoopbackBindingWithoutConfiguredToken()
    {
        BearerTokenValidator.RequiresAuthorization("0.0.0.0", string.Empty).Should().BeTrue();
        BearerTokenValidator.RequiresAuthorization("192.168.1.10", string.Empty).Should().BeTrue();
    }

    [Theory]
    [InlineData("O'Brien")]
    [InlineData("\\\"; alert('x')")]
    [InlineData("</script><script>alert('x')</script>")]
    public void WebViewScriptEncoder_ShouldKeepJsonPayloadInsideOneJavaScriptArgument(string json)
    {
        var script = WebViewScriptEncoder.BuildSetJsonScript(json);

        script.Should().StartWith("setJson(");
        script.Should().EndWith(")");
        script.Should().Be($"setJson({JsonSerializer.Serialize(json)})");
    }

    [Fact]
    public void HttpClientTimeouts_ShouldCreateFiniteClientsForServiceAndUpdates()
    {
        using var serviceClient = HttpClientTimeouts.Create(HttpClientTimeouts.ServiceTimeout);
        using var updateClient = HttpClientTimeouts.Create(HttpClientTimeouts.UpdateTimeout);

        HttpClientTimeouts.ServiceTimeout.Should().BePositive();
        HttpClientTimeouts.UpdateTimeout.Should().BePositive();
        serviceClient.Timeout.Should().Be(HttpClientTimeouts.ServiceTimeout);
        updateClient.Timeout.Should().Be(HttpClientTimeouts.UpdateTimeout);
        serviceClient.Timeout.Should().NotBe(Timeout.InfiniteTimeSpan);
        updateClient.Timeout.Should().NotBe(Timeout.InfiniteTimeSpan);
    }

    private static string ToBase64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    private static string ToBase64(byte[] value) => Convert.ToBase64String(value);

    private static byte[] CreateMinimalTarArchive()
    {
        var archive = new byte[2048];
        var content = Encoding.ASCII.GetBytes("hello");

        WriteAscii(archive, 0, 100, "file.txt");
        WriteAscii(archive, 100, 8, "0000644\0");
        WriteAscii(archive, 108, 8, "0000000\0");
        WriteAscii(archive, 116, 8, "0000000\0");
        WriteAscii(archive, 124, 12, "00000000005\0");
        WriteAscii(archive, 136, 12, "00000000000\0");
        WriteAscii(archive, 148, 8, "        ");
        WriteAscii(archive, 156, 1, "0");
        WriteAscii(archive, 257, 6, "ustar\0");
        WriteAscii(archive, 263, 2, "00");

        var checksum = archive.Sum(value => (int)value);
        WriteAscii(archive, 148, 8, Convert.ToString(checksum, 8)!.PadLeft(6, '0') + "\0 ");
        Buffer.BlockCopy(content, 0, archive, 512, content.Length);
        return archive;

        static void WriteAscii(byte[] target, int offset, int fieldLength, string value)
        {
            var bytes = Encoding.ASCII.GetBytes(value);
            bytes.Length.Should().BeLessThanOrEqualTo(fieldLength);
            Buffer.BlockCopy(bytes, 0, target, offset, bytes.Length);
        }
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public MutableTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => new NoopTimer();

        private sealed class NoopTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class CancelingDriver : IWslcDriver
    {
        public Task<WinContainers.Core.ImageBuildExecutionResult> BuildImageAsync(WinContainers.Core.ImageBuildRequest request, CancellationToken ct) =>
            Task.FromResult(new WinContainers.Core.ImageBuildExecutionResult(0, "build output", string.Empty, false));

        private readonly OperationCanceledException _cancellation;

        public CancelingDriver(OperationCanceledException cancellation) => _cancellation = cancellation;

        public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);
        public Task<string> GetVersionAsync(CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<WinContainers.Core.WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) => Task.FromResult(WinContainers.Core.WslcCapabilities.AllSupported());
        public Task<string> GetContainersAsync(CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> StartContainerAsync(string id, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> StopContainerAsync(string id, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> RestartContainerAsync(string id, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> RenameContainerAsync(string id, string name, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> RemoveContainerAsync(string id, bool force = false, CancellationToken ct = default) => Task.FromResult(string.Empty);
        public Task<string> InspectContainerAsync(string id, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> GetImagesAsync(CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> PullImageAsync(string image, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> LoadImageAsync(string? tarPath, string? tarData, CancellationToken ct) => throw _cancellation;
        public Task<string> RemoveImageAsync(string id, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> InspectImageAsync(string id, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<ImageIdentityEvidence> GetImageIdentityAsync(string image, CancellationToken ct) =>
            Task.FromResult(new ImageIdentityEvidence(image));
        public Task<string> GetVolumesAsync(CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> CreateVolumeAsync(string name, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> CreateVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> RemoveVolumeAsync(string name, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> InspectVolumeAsync(string name, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> GetNetworksAsync(CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> CreateNetworkAsync(string name, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> CreateNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> InspectNetworkAsync(string name, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> RemoveNetworkAsync(string name, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> StopContainerAsync(string id, string? signal, int? timeoutSeconds, CancellationToken ct) => StopContainerAsync(id, ct);

        public Task<string> ConnectNetworkAsync(string network, string container, IReadOnlyList<string>? aliases, CancellationToken ct) =>
            Task.FromResult(string.Empty);

        public Task<string> AddHostEntryAsync(string container, string hostname, string ip, CancellationToken ct) =>
            Task.FromResult(string.Empty);

        public Task<string> RunContainerAsync(string image, string? name = null, IEnumerable<string>? ports = null, IEnumerable<string>? volumes = null, IEnumerable<string>? env = null, CancellationToken ct = default, string? network = null, string? entrypoint = null, string? command = null) => Task.FromResult(string.Empty);
        public Task<string> RunContainerAsync(WinContainers.Core.ContainerRunSpec spec, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> ExecCommandAsync(string id, string command, CancellationToken ct = default) => Task.FromResult(string.Empty);
        public Task<string> ExecShellAsync(string id, string shellCommand, string? shell = null, CancellationToken ct = default) => Task.FromResult(string.Empty);
    }
}
