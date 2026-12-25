using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.AI;
using WinContainers.AI;
using WinContainers.Core;
using WinContainers.Runtime;

namespace WinContainers.Tests.Unit.Ai;

public sealed class BuildImageAgentToolTests
{
    private const string SecretValue = "ai-build-secret-do-not-leak-248";

    [Fact]
    public void BuildImage_ShouldRegisterAndRequireConfirmationWithoutDestructiveClassification()
    {
        using var harness = new Harness();

        var tool = harness.Registry.Find("build_image");
        tool.Should().NotBeNull();
        tool!.Destructive.Should().BeFalse();
        AgentToolRegistry.DestructiveToolNames.Should().NotContain("build_image");
        AgentToolRegistry.RequiresConfirmation("build_image", new Dictionary<string, object?>())
            .Should().BeTrue();
    }

    [Fact]
    public void BuildPreview_ShouldShowTagContextTargetAndBuildArgumentNamesOnly()
    {
        using var harness = new Harness();

        var preview = AgentToolRegistry.BuildPreview("build_image", new Dictionary<string, object?>
        {
            ["tag"] = "app:latest",
            ["contextPath"] = harness.ContextPath,
            ["target"] = "runtime",
            ["buildArgs"] = new Dictionary<string, string>
            {
                ["TOKEN"] = SecretValue,
                ["VERSION"] = "secret-version-value"
            }
        });

        preview.Should().Contain("app:latest");
        preview.Should().Contain(harness.ContextPath);
        preview.Should().Contain("runtime");
        preview.Should().Contain("TOKEN");
        preview.Should().Contain("VERSION");
        preview.Should().NotContain(SecretValue);
        preview.Should().NotContain("secret-version-value");
    }

    [Fact]
    public void BuildImageTool_ShouldUseGlossaryTermsInDescriptionsAndPreview()
    {
        var method = typeof(ToolImplementations).GetMethod("build_image");
        method.Should().NotBeNull();

        var toolDescription = method!
            .GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
            .Cast<System.ComponentModel.DescriptionAttribute>()
            .Single()
            .Description;
        toolDescription.Should().Contain("Build Context").And.Contain("Build Arguments");
        toolDescription.Should().NotContain("build context");

        string ParameterDescription(string name) => method.GetParameters()
            .Single(parameter => parameter.Name == name)
            .GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
            .Cast<System.ComponentModel.DescriptionAttribute>()
            .Single()
            .Description;

        ParameterDescription("contextPath").Should().Contain("Build Context");
        ParameterDescription("dockerfile").Should().Contain("Build Context");
        ParameterDescription("buildArgs").Should().Contain("Build Arguments");

        var preview = AgentToolRegistry.BuildPreview("build_image", new Dictionary<string, object?>
        {
            ["tag"] = "app:latest",
            ["contextPath"] = "C:\\build-context",
            ["buildArgs"] = new Dictionary<string, string> { ["TOKEN"] = SecretValue }
        });
        preview.Should().Contain("Build Context");
        preview.Should().Contain("Build Arguments: TOKEN");
        preview.Should().NotContain("from context");
        preview.Should().NotContain(SecretValue);
    }

    [Fact]
    public void BuildPreview_ShouldOmitOptionalTargetWhenNotProvided()
    {
        var preview = AgentToolRegistry.BuildPreview("build_image", new Dictionary<string, object?>
        {
            ["tag"] = "app:latest",
            ["contextPath"] = "C:\\build-context"
        });

        preview.Should().Contain("app:latest");
        preview.Should().Contain("C:\\build-context");
        preview.Should().NotContain("target");
    }

    [Fact]
    public async Task BuildImage_ShouldNotInvokeBuildWhenConfirmationIsDenied()
    {
        using var harness = new Harness(confirm: _ => false);
        harness.Client.EnqueueToolCall("call-1", "build_image", BuildArguments(harness));
        harness.Client.EnqueueText("I did not build the image.");

        await harness.Agent.RunTurnAsync([], "Build the image.", CancellationToken.None);

        harness.Observer.ConfirmationRequests.Should().ContainSingle(step => step.Name == "build_image");
        harness.Observer.ConfirmationRequests[0].Preview.Should().Contain("app:latest");
        harness.Observer.ConfirmationRequests[0].Preview.Should().Contain("TOKEN");
        harness.Observer.ConfirmationRequests[0].Preview.Should().NotContain(SecretValue);
        harness.Observer.FinishedSteps.Should().ContainSingle(step => step.Name == "build_image" && step.Declined);
        harness.Driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task BuildImage_ShouldFollowExecCommandConfirmationGating_WhenConfirmDestructiveActionsDisabled()
    {
        using var harness = new Harness(confirmDestructiveActions: false, confirm: _ => false);
        harness.Client.EnqueueToolCall("call-1", "build_image", BuildArguments(harness));
        harness.Client.EnqueueText("Built the image.");

        await harness.Agent.RunTurnAsync([], "Build the image.", CancellationToken.None);

        harness.Observer.ConfirmationRequests.Should().BeEmpty();
        var step = harness.Observer.FinishedSteps.Should().ContainSingle(step => step.Name == "build_image").Subject;
        step.Success.Should().BeTrue();
        harness.Driver.ImageBuildRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task BuildImage_ShouldReturnRedactedStructuredSuccessResult()
    {
        using var harness = new Harness(
            confirm: _ => true,
            onBuild: (request, _) => Task.FromResult(new ImageBuildExecutionResult(
                0,
                $"built {request.Tag} TOKEN={SecretValue}",
                $"warning {SecretValue}",
                TimedOut: false)));
        harness.Client.EnqueueToolCall("call-1", "build_image", BuildArguments(harness));
        harness.Client.EnqueueText("Built the image.");

        await harness.Agent.RunTurnAsync([], "Build the image.", CancellationToken.None);

        harness.Observer.ConfirmationRequests.Should().ContainSingle(step => step.Name == "build_image");
        harness.Observer.ConfirmationRequests[0].Preview.Should().NotContain(SecretValue);

        var sent = harness.Driver.ImageBuildRequests.Should().ContainSingle().Subject;
        sent.Tag.Should().Be("app:latest");
        sent.ContextPath.Should().Be(Path.GetFullPath(harness.ContextPath));
        sent.Dockerfile.Should().Be(Path.GetFullPath(Path.Combine(harness.ContextPath, "Dockerfile")));
        sent.BuildArgs!["TOKEN"].Should().Be(SecretValue);
        sent.Target.Should().Be("runtime");
        sent.NoCache.Should().BeTrue();
        sent.Pull.Should().BeTrue();

        var step = harness.Observer.FinishedSteps.Single(step => step.Name == "build_image");
        step.Success.Should().BeTrue();
        step.Output.Should().NotContain(SecretValue);
        using var doc = JsonDocument.Parse(step.Output!);
        var root = doc.RootElement;
        root.GetProperty("success").GetBoolean().Should().BeTrue();
        root.GetProperty("tag").GetString().Should().Be("app:latest");
        root.GetProperty("output").GetString().Should().Contain("***");
        root.GetProperty("output").GetString().Should().NotContain(SecretValue);
        root.GetProperty("truncated").GetBoolean().Should().BeFalse();
        root.GetProperty("exitCode").GetInt32().Should().Be(0);
        root.TryGetProperty("failureKind", out _).Should().BeFalse();
    }

    [Fact]
    public async Task BuildImage_ShouldReturnRedactedStructuredBuildFailure()
    {
        using var harness = new Harness(
            confirm: _ => true,
            onBuild: (_, _) => Task.FromResult(new ImageBuildExecutionResult(
                1,
                $"Step 1/2 RUN echo {SecretValue}",
                "ERROR: dockerfile build failed",
                TimedOut: false)));
        harness.Client.EnqueueToolCall("call-1", "build_image", BuildArguments(harness));
        harness.Client.EnqueueText("The build failed.");

        await harness.Agent.RunTurnAsync([], "Build the image.", CancellationToken.None);

        var step = harness.Observer.FinishedSteps.Single(step => step.Name == "build_image");
        step.Output.Should().NotContain(SecretValue);
        using var doc = JsonDocument.Parse(step.Output!);
        var root = doc.RootElement;
        root.GetProperty("success").GetBoolean().Should().BeFalse();
        root.GetProperty("tag").GetString().Should().Be("app:latest");
        root.GetProperty("output").GetString().Should().Contain("ERROR: dockerfile build failed");
        root.GetProperty("output").GetString().Should().Contain("***");
        root.GetProperty("output").GetString().Should().NotContain(SecretValue);
        root.GetProperty("truncated").GetBoolean().Should().BeFalse();
        root.GetProperty("exitCode").GetInt32().Should().Be(1);
        root.GetProperty("failureKind").GetString().Should().Be(ImageBuildFailureKinds.BuildFailed);
    }

    [Fact]
    public async Task BuildImage_ShouldReturnRedactedStructuredPolicyDenial()
    {
        using var harness = new Harness(
            confirm: _ => true,
            onBuild: (_, _) => Task.FromResult(new ImageBuildExecutionResult(
                1,
                string.Empty,
                $"WSLC_E_REGISTRY_BLOCKED_BY_POLICY for {SecretValue}",
                TimedOut: false)));
        harness.Client.EnqueueToolCall("call-1", "build_image", BuildArguments(harness));
        harness.Client.EnqueueText("The registry policy blocked the build.");

        await harness.Agent.RunTurnAsync([], "Build the image.", CancellationToken.None);

        var step = harness.Observer.FinishedSteps.Single(step => step.Name == "build_image");
        step.Output.Should().NotContain(SecretValue);
        step.Output.Should().NotContain("secret");
        using var doc = JsonDocument.Parse(step.Output!);
        var root = doc.RootElement;
        root.GetProperty("success").GetBoolean().Should().BeFalse();
        root.GetProperty("failureKind").GetString().Should().Be(ImageBuildFailureKinds.PolicyBlocked);
        root.GetProperty("output").GetString().Should().Contain("WSLContainerRegistryAllowlist");
        root.GetProperty("output").GetString().Should().Contain("allowlisted base image");
        root.GetProperty("output").GetString().Should().Contain("***");
        root.GetProperty("output").GetString().Should().NotContain(SecretValue);
    }

    [Fact]
    public async Task BuildImage_ShouldNotInvokeDriverWhenContextValidationFails()
    {
        using var harness = new Harness(confirm: _ => true);
        harness.Client.EnqueueToolCall("call-1", "build_image", new Dictionary<string, object?>
        {
            ["tag"] = "app:latest",
            ["contextPath"] = "relative-context"
        });
        harness.Client.EnqueueText("The context path is invalid.");

        await harness.Agent.RunTurnAsync([], "Build the image.", CancellationToken.None);

        harness.Driver.ImageBuildRequests.Should().BeEmpty();
        var step = harness.Observer.FinishedSteps.Single(step => step.Name == "build_image");
        step.Success.Should().BeFalse();
        step.Output.Should().Contain("Build Context");
    }

    [Fact]
    public void AppWiring_ShouldProvideSharedImageBuildServiceToAssistant()
    {
        var app = AppSource.Read("App.xaml.cs");
        app.Should().Contain("services.AddSingleton<ImageBuildService>();");
        app.Should().Contain("services.AddSingleton<AiChatService>();");

        var chat = AppSource.Read("Services/AiChatService.cs");
        chat.Should().Contain("ImageBuildService imageBuildService");
        chat.Should().NotContain("ImageBuildService?");
        chat.Should().NotContain("new ImageBuildService");
        chat.Should().Contain("new AgentToolRegistry(_driver, compose, _composeProjectService, _imageBuildService)");
    }

    private static Dictionary<string, object?> BuildArguments(Harness harness) => new()
    {
        ["tag"] = "app:latest",
        ["contextPath"] = harness.ContextPath,
        ["dockerfile"] = "Dockerfile",
        ["buildArgs"] = new Dictionary<string, string> { ["TOKEN"] = SecretValue },
        ["target"] = "runtime",
        ["labels"] = new Dictionary<string, string> { ["org.example.build"] = "yes" },
        ["noCache"] = true,
        ["pull"] = true
    };

    private sealed class Harness : IDisposable
    {
        private readonly string _root;

        public Harness(
            Func<AgentStep, bool>? confirm = null,
            Func<ImageBuildRequest, CancellationToken, Task<ImageBuildExecutionResult>>? onBuild = null,
            bool confirmDestructiveActions = true)
        {
            _root = Path.Combine(Path.GetTempPath(), "wincontainer-ai-build-" + Guid.NewGuid().ToString("N"));
            ContextPath = Path.Combine(_root, "context");
            Directory.CreateDirectory(ContextPath);
            File.WriteAllText(Path.Combine(ContextPath, "Dockerfile"), "FROM scratch");

            Driver = new FakeDriver { OnBuildImage = onBuild };
            Client = new FakeChatClient();
            Observer = new FakeObserver(confirm);
            Registry = new AgentToolRegistry(
                Driver,
                new ComposeFileSaver(Path.Combine(_root, "compose")),
                null,
                new ImageBuildService(Driver));
            Agent = new ContainerAgent(
                Client,
                Registry,
                Observer,
                _ => Task.FromResult("snapshot"),
                confirmDestructiveActions,
                retryDelaySeconds: 0);
        }

        public string ContextPath { get; }
        public FakeDriver Driver { get; }
        public FakeChatClient Client { get; }
        public FakeObserver Observer { get; }
        public AgentToolRegistry Registry { get; }
        public ContainerAgent Agent { get; }

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
    }
}
