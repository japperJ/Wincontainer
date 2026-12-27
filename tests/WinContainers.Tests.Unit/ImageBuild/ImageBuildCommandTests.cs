using FluentAssertions;
using WinContainers.Core;
using WinContainers.Runtime;

namespace WinContainers.Tests.Unit.ImageBuild;

public sealed class ImageBuildCommandTests
{
    [Fact]
    public void ImageBuild_ShouldEmitMinimalCommandWithFixedPlainProgress()
    {
        var command = WslcCommands.ImageBuild(new ImageBuildRequest
        {
            Tag = "myapp:latest",
            ContextPath = @"C:\src\myapp"
        });

        command.Should().Equal(
            "image", "build", "--progress", "plain", "--tag", "myapp:latest", @"C:\src\myapp");
    }

    [Fact]
    public void ImageBuild_ShouldEmitAllSupportedOptions()
    {
        var command = WslcCommands.ImageBuild(new ImageBuildRequest
        {
            Tag = "registry.local/app:1.2",
            ContextPath = @"C:\src\context with spaces",
            Dockerfile = @"C:\src\context with spaces\docker\Dockerfile.dev",
            BuildArgs = new Dictionary<string, string>
            {
                ["Z_KEY"] = "z value",
                ["A_KEY"] = "a=value"
            },
            Target = "runtime",
            Labels = new Dictionary<string, string>
            {
                ["org.example.z"] = "last",
                ["org.example.a"] = "first value"
            },
            NoCache = true,
            Pull = true
        });

        command.Should().Equal(
            "image", "build", "--progress", "plain",
            "--tag", "registry.local/app:1.2",
            "--file", @"C:\src\context with spaces\docker\Dockerfile.dev",
            "--build-arg", "A_KEY=a=value",
            "--build-arg", "Z_KEY=z value",
            "--target", "runtime",
            "--label", "org.example.a=first value",
            "--label", "org.example.z=last",
            "--no-cache", "--pull",
            @"C:\src\context with spaces");
    }

    [Fact]
    public void ImageBuild_ShouldNeverExposeForbiddenFlags()
    {
        var command = WslcCommands.ImageBuild(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = @"C:\context",
            BuildArgs = new Dictionary<string, string> { ["TOKEN"] = "secret-value" }
        });

        command.Should().NotContain("--secret");
        command.Should().NotContain("--output");
        command.Should().NotContain("--verbose");
        command.Should().NotContain("--iidfile");
        WslcCommands.FormatCommandLine(command).Should().Contain("--progress plain");
    }

    [Fact]
    public void DriverSurface_ShouldExposeTypedBuildMethod()
    {
        typeof(IWslcDriver).GetMethod(
                nameof(IWslcDriver.BuildImageAsync),
                [typeof(ImageBuildRequest), typeof(CancellationToken)])
            .Should().NotBeNull();
        typeof(WslcDriver).GetMethod(
                nameof(WslcDriver.BuildImageAsync),
                [typeof(ImageBuildRequest), typeof(CancellationToken)])
            .Should().NotBeNull();

        var driverPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Runtime/WslcDriver.cs"));
        var driverSource = File.ReadAllText(driverPath);
        driverSource.Should().Contain(
            "ImageBuildTimeoutMs = ImageBuildFailureGuidance.TimeoutMinutes * 60 * 1000");
        driverSource.Should().NotContain("ImageBuildTimeoutMs = 1800000");
        WslcDriver.ImageBuildTimeoutMs.Should().Be(1_800_000);
        driverSource.Should().Contain("RunRawAsync");
        driverSource.Should().Contain("entireProcessTree: true");
    }

    [Fact]
    public void ImageBuild_ShouldDescribeMissingBuildContextWithGlossaryTerm()
    {
        var act = () => WslcCommands.ImageBuild(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = " "
        });

        act.Should().Throw<ArgumentException>()
            .Which.Message.Should().Contain("Build Context");
    }

    [Fact]
    public void ImageBuild_ShouldNotEmitOptionalFlagsWhenUnset()
    {
        var command = WslcCommands.ImageBuild(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = @"C:\context"
        });

        command.Should().NotContain("--file");
        command.Should().NotContain("--build-arg");
        command.Should().NotContain("--target");
        command.Should().NotContain("--label");
        command.Should().NotContain("--no-cache");
        command.Should().NotContain("--pull");
    }
}
