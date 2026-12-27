using System.ComponentModel;
using FluentAssertions;
using WinContainers.Runtime;

namespace WinContainers.Tests.Unit;

public class WslcDriverErrorHandlingTests
{
    [Fact]
    public void BuildStartInfo_ShouldUseArgumentListForEveryToken()
    {
        var executable = Path.Combine(Environment.SystemDirectory, "ping.exe");
        IReadOnlyList<string> arguments = ["container", "start", "id with spaces", "quote\"and\\backslash"];

        var startInfo = WslcDriver.BuildStartInfo(executable, arguments);

        startInfo.FileName.Should().Be(executable);
        startInfo.UseShellExecute.Should().BeFalse();
        startInfo.CreateNoWindow.Should().BeTrue();
        startInfo.RedirectStandardOutput.Should().BeTrue();
        startInfo.RedirectStandardError.Should().BeTrue();
        startInfo.Arguments.Should().BeEmpty();
        startInfo.ArgumentList.Should().Equal(arguments);
    }

    [Fact]
    public void BuildStartInfo_ShouldNeverBuildARawArgumentsString()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Runtime/WslcDriver.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("new ProcessStartInfo(executablePath)");
        source.Should().Contain("startInfo.ArgumentList.Add(argument);");
        source.Should().Contain("UseShellExecute = false");
        source.Should().NotContain("new ProcessStartInfo(wslcPath, arguments)");
        source.Should().NotContain("Arguments =");
        source.Should().NotContain("\"cmd.exe\"");
        source.Should().NotContain("/c ");
    }

    [Fact]
    public async Task StartContainerAsync_ShouldReturnValidationErrorForInvalidId()
    {
        var driver = new WslcDriver();

        var result = await driver.StartContainerAsync("bad id; cmd.exe", CancellationToken.None);

        result.Should().StartWith("Validation error:");
    }

    [Fact]
    public async Task BuildImageAsync_ShouldReturnValidationErrorForInvalidRequest()
    {
        var driver = new WslcDriver();

        var result = await driver.BuildImageAsync(new WinContainers.Core.ImageBuildRequest
        {
            Tag = "bad tag",
            ContextPath = @"C:\temp"
        }, CancellationToken.None);

        result.ExitCode.Should().Be(-1);
        result.Stderr.Should().StartWith("Validation error:");
    }

    [Fact]
    public async Task BuildImageAsync_ShouldReturnValidationErrorForNullBuildArgumentValue()
    {
        var driver = new WslcDriver();

        var result = await driver.BuildImageAsync(new WinContainers.Core.ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = @"C:\temp",
            BuildArgs = new Dictionary<string, string> { ["TOKEN"] = null! }
        }, CancellationToken.None);

        result.ExitCode.Should().Be(-1);
        result.Stderr.Should().Contain("Build Argument values cannot be null");
    }

    [Fact]
    public async Task LoadImageAsync_ShouldRejectInvalidBase64()
    {
        var driver = new WslcDriver();

        (await driver.LoadImageAsync(null, "not-base64", CancellationToken.None))
            .Should().Be("Validation error: tarData is not valid base64.");
    }

    [Fact]
    public void ExceedsEncodedBase64Limit_ShouldAccountForBase64ExpansionAndPadding()
    {
        WslcDriver.MaxImageBase64Chars.Should().Be(715827884);

        WslcDriver.ExceedsEncodedBase64Limit("AAAA", 3).Should().BeFalse();
        WslcDriver.ExceedsEncodedBase64Limit("AAAAA", 3).Should().BeTrue();
        WslcDriver.ExceedsEncodedBase64Limit("AAAAAAAAA", 4).Should().BeTrue();
    }

    [Fact]
    public void LoadImageAsync_ShouldCheckEncodedSizeBeforeDecoding()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Runtime/WslcDriver.cs"));
        var source = File.ReadAllText(path);

        var sizeCheckIndex = source.IndexOf("ExceedsEncodedBase64Limit(base64, MaxImageTarBytes)", StringComparison.Ordinal);
        var decodeIndex = source.IndexOf("Convert.FromBase64String(base64)", StringComparison.Ordinal);

        sizeCheckIndex.Should().BeGreaterThanOrEqualTo(0);
        decodeIndex.Should().BeGreaterThan(sizeCheckIndex);
        source.Should().Contain("Validation error: tarData exceeds 512 MB after decoding.");
        source.Should().Contain("decodedBytes.LongLength > MaxImageTarBytes");
    }

    [Fact]
    public void FormatStartFailure_ShouldFormatWin32Exception()
    {
        var exception = new Win32Exception(2, "The system cannot find the file specified.");

        WslcDriver.FormatStartFailure(exception)
            .Should().Be($"wslc error (-1): {exception.Message}");
    }

    [Fact]
    public void FormatStartFailure_ShouldFormatInvalidOperationException()
    {
        var exception = new InvalidOperationException("No process is associated with this object.");

        WslcDriver.FormatStartFailure(exception)
            .Should().Be("wslc error (-1): No process is associated with this object.");
    }

    [Fact]
    public void RunAndCaptureAsync_ShouldConvertProcessStartFailuresButNotSwallowCancellation()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Runtime/WslcDriver.cs"));
        var source = File.ReadAllText(path);

        var start = source.IndexOf("private static async Task<string> RunAndCaptureAsync", StringComparison.Ordinal);
        var end = source.IndexOf("private static async Task<RunResult> RunAsync", StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0);
        end.Should().BeGreaterThan(start);

        var methodSource = source[start..end];
        methodSource.Should().Contain("catch (Win32Exception ex)");
        methodSource.Should().Contain("catch (InvalidOperationException ex)");
        methodSource.Should().Contain("return FormatStartFailure(ex);");
        methodSource.Should().Contain("catch (FileNotFoundException ex) when");
        methodSource.Should().NotContain("OperationCanceledException");
    }

    [Fact]
    public void ServiceHost_ShouldBoundMaxRequestBodySize()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Service/Host/ServiceHost.cs"));
        var source = File.ReadAllText(path);

        source.Should().Contain("private const long MaxImageLoadRequestBodyBytes = 768L * 1024 * 1024;");
        source.Should().Contain("options.Limits.MaxRequestBodySize = MaxImageLoadRequestBodyBytes;");
        source.Should().NotContain("options.Limits.MaxRequestBodySize = null;");
    }
}
