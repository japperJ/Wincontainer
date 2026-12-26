using System.Text;
using System.Text.Json;
using FluentAssertions;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using WinContainers.Core;
using WinContainers.Runtime;
using WinContainers.Service.Mcp;
using WinContainers.Tests.Unit.Ai;

namespace WinContainers.Tests.Unit.ImageBuild;

public sealed class McpBuildImageToolTests : IDisposable
{
    private const string SecretValue = "mcp-build-secret-do-not-leak";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "wincontainer-mcp-build-tests",
        Guid.NewGuid().ToString("N"));

    public McpBuildImageToolTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task BuildImage_ShouldReturnStructuredJsonWithRedactedOutput()
    {
        var context = Path.Combine(_root, "context");
        Directory.CreateDirectory(context);
        File.WriteAllText(Path.Combine(context, "Dockerfile"), "FROM scratch");
        var driver = new FakeDriver
        {
            OnBuildImage = (_, _) => Task.FromResult(new ImageBuildExecutionResult(
                0,
                $"built {SecretValue}",
                $"warning {SecretValue}",
                TimedOut: false))
        };
        var buildService = new ImageBuildService(driver);

        var json = await WincontainerTools.BuildImage(
            "app:latest",
            context,
            "Dockerfile",
            new Dictionary<string, string> { ["TOKEN"] = SecretValue },
            "runtime",
            new Dictionary<string, string> { ["org.example.build"] = "yes" },
            noCache: true,
            pull: true,
            buildService: buildService,
            ct: CancellationToken.None);

        json.Should().NotContain(SecretValue);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        root.GetProperty("success").GetBoolean().Should().BeTrue();
        root.GetProperty("tag").GetString().Should().Be("app:latest");
        root.GetProperty("output").GetString().Should().Contain("***");
        root.GetProperty("output").GetString().Should().NotContain(SecretValue);
        root.GetProperty("truncated").GetBoolean().Should().BeFalse();
        root.GetProperty("exitCode").GetInt32().Should().Be(0);
        root.TryGetProperty("failureKind", out _).Should().BeFalse();

        var sent = driver.ImageBuildRequests.Should().ContainSingle().Subject;
        sent.ContextPath.Should().Be(Path.GetFullPath(context));
        sent.Dockerfile.Should().Be(Path.GetFullPath(Path.Combine(context, "Dockerfile")));
        sent.BuildArgs!["TOKEN"].Should().Be(SecretValue);
        sent.Target.Should().Be("runtime");
        sent.Labels!["org.example.build"].Should().Be("yes");
        sent.NoCache.Should().BeTrue();
        sent.Pull.Should().BeTrue();
    }

    [Theory]
    [InlineData("", "context")]
    [InlineData("app:latest", "-")]
    public async Task BuildImage_ShouldSurfaceSharedValidationAsMcpErrorWithoutCallingDriver(
        string tag,
        string contextPath)
    {
        var context = Path.Combine(_root, "validation-context");
        Directory.CreateDirectory(context);
        var driver = new FakeDriver();
        var buildService = new ImageBuildService(driver);
        var resolvedContext = contextPath == "context" ? context : contextPath;

        var act = () => WincontainerTools.BuildImage(
            tag,
            resolvedContext,
            buildArgs: new Dictionary<string, string> { ["TOKEN"] = SecretValue },
            buildService: buildService,
            ct: CancellationToken.None);

        var exception = await act.Should().ThrowAsync<McpException>();
        exception.Which.Message.Should().Contain(tag.Length == 0 ? "tag" : "Build Context");
        exception.Which.Message.Should().NotContain(SecretValue);
        driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task BuildImage_ShouldReturnRedactedExecutedFailureJson()
    {
        var context = Path.Combine(_root, "failure-context");
        Directory.CreateDirectory(context);
        var driver = new FakeDriver
        {
            OnBuildImage = (_, _) => Task.FromResult(new ImageBuildExecutionResult(
                1,
                $"RUN echo {SecretValue}",
                $"ERROR build failed for {SecretValue}",
                TimedOut: false))
        };
        var buildService = new ImageBuildService(driver);

        var json = await WincontainerTools.BuildImage(
            "app:latest",
            context,
            buildArgs: new Dictionary<string, string> { ["TOKEN"] = SecretValue },
            buildService: buildService,
            ct: CancellationToken.None);

        json.Should().NotContain(SecretValue);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        root.GetProperty("success").GetBoolean().Should().BeFalse();
        root.GetProperty("tag").GetString().Should().Be("app:latest");
        root.GetProperty("failureKind").GetString().Should().Be(ImageBuildFailureKinds.BuildFailed);
        root.GetProperty("output").GetString().Should().Contain("***");
        root.GetProperty("output").GetString().Should().NotContain(SecretValue);
        root.GetProperty("truncated").GetBoolean().Should().BeFalse();
        root.GetProperty("exitCode").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task BuildImage_ShouldClassifyPolicyDenialAndAppendGuidance()
    {
        var context = Path.Combine(_root, "policy-context");
        Directory.CreateDirectory(context);
        var driver = new FakeDriver
        {
            OnBuildImage = (_, _) => Task.FromResult(new ImageBuildExecutionResult(
                1,
                string.Empty,
                $"WSLC_E_REGISTRY_BLOCKED_BY_POLICY registry denied {SecretValue}",
                TimedOut: false))
        };
        var buildService = new ImageBuildService(driver);

        var json = await WincontainerTools.BuildImage(
            "app:latest",
            context,
            buildArgs: new Dictionary<string, string> { ["TOKEN"] = SecretValue },
            buildService: buildService,
            ct: CancellationToken.None);

        json.Should().NotContain(SecretValue);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        root.GetProperty("success").GetBoolean().Should().BeFalse();
        root.GetProperty("failureKind").GetString().Should().Be(ImageBuildFailureKinds.PolicyBlocked);
        var output = root.GetProperty("output").GetString()!;
        output.Should().Contain("***");
        output.Should().Contain("WSLContainerRegistryAllowlist");
        output.Should().Contain("allowlisted base image");
        output.Should().NotContain(SecretValue);
    }

    [Fact]
    public async Task BuildImage_ShouldReturnBoundedTruncatedRedactedTail()
    {
        var context = Path.Combine(_root, "truncated-context");
        Directory.CreateDirectory(context);
        var largeOutput = new string('a', ImageBuildService.MaxOutputBytes + 1024) + SecretValue;
        var driver = new FakeDriver
        {
            OnBuildImage = (_, _) => Task.FromResult(new ImageBuildExecutionResult(
                0,
                largeOutput,
                string.Empty,
                TimedOut: false))
        };
        var buildService = new ImageBuildService(driver);

        var json = await WincontainerTools.BuildImage(
            "app:latest",
            context,
            buildArgs: new Dictionary<string, string> { ["TOKEN"] = SecretValue },
            buildService: buildService,
            ct: CancellationToken.None);

        json.Should().NotContain(SecretValue);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        root.GetProperty("success").GetBoolean().Should().BeTrue();
        root.GetProperty("truncated").GetBoolean().Should().BeTrue();
        var output = root.GetProperty("output").GetString()!;
        output.Should().Contain("***");
        Encoding.UTF8.GetByteCount(output).Should().BeLessThanOrEqualTo(ImageBuildService.MaxOutputBytes);
    }

    [Fact]
    public void BuildImageTool_ShouldNotRequireElicitationAndShouldExposeCanonicalParameters()
    {
        var method = typeof(WincontainerTools).GetMethod(nameof(WincontainerTools.BuildImage));
        method.Should().NotBeNull();
        method!.GetCustomAttributes(typeof(McpServerToolAttribute), inherit: false).Should().ContainSingle();
        method.GetParameters().Select(parameter => parameter.Name).Should().BeEquivalentTo(
        [
            "tag", "contextPath", "dockerfile", "buildArgs", "target", "labels",
            "noCache", "pull", "buildService", "ct"
        ]);
        method.GetParameters().Select(parameter => parameter.ParameterType)
            .Should().NotContain(typeof(McpServer));
    }

    [Fact]
    public void BuildImageTool_ShouldUseGlossaryTermsInDescriptions()
    {
        var method = typeof(WincontainerTools).GetMethod(nameof(WincontainerTools.BuildImage));
        method.Should().NotBeNull();

        var toolDescription = method!
            .GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
            .Cast<System.ComponentModel.DescriptionAttribute>()
            .Single()
            .Description;
        toolDescription.Should().Contain("Build Context").And.Contain("Build Arguments");
        toolDescription.Should().NotContain("build context");
        toolDescription.Should().NotContain("build argument");
        toolDescription.Should().NotContain("build-argument");

        string ParameterDescription(string name) => method.GetParameters()
            .Single(parameter => parameter.Name == name)
            .GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
            .Cast<System.ComponentModel.DescriptionAttribute>()
            .Single()
            .Description;

        ParameterDescription("contextPath").Should().Contain("Build Context");
        ParameterDescription("contextPath").Should().NotContain("build context directory");
        ParameterDescription("dockerfile").Should().Contain("Build Context");
        ParameterDescription("buildArgs").Should().Contain("Build Arguments");
        ParameterDescription("buildArgs").Should().NotContain("build argument");
    }
}
