using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.AI;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.AI;
using WinContainers.Runtime.Compose;
using WinContainers.Runtime;

namespace WinContainers.Tests.Unit.Ai;

public sealed class ComposeAgentToolTests
{
    private const string Secret = "compose-agent-secret-240";

    [Fact]
    public void DeployComposeStack_IsRegisteredAsDestructiveAndRequiresConfirmation()
    {
        var driver = new FakeDriver();
        var registry = new AgentToolRegistry(
            driver,
            new ComposeFileSaver(Path.Combine(Path.GetTempPath(), "compose-agent-" + Guid.NewGuid().ToString("N"))),
            new ScriptedComposeProjectService(),
            new ImageBuildService(driver));

        registry.Find("deploy_compose_stack")!.Destructive.Should().BeTrue();
        AgentToolRegistry.RequiresConfirmation("deploy_compose_stack", new Dictionary<string, object?>()).Should().BeTrue();
        AgentToolRegistry.BuildPreview("deploy_compose_stack", new Dictionary<string, object?>
        {
            ["yaml"] = Secret
        }).Should().NotContain(Secret);

        var unavailable = new AgentToolRegistry(
            driver,
            new ComposeFileSaver(Path.Combine(Path.GetTempPath(), "compose-agent-" + Guid.NewGuid().ToString("N"))),
            null,
            new ImageBuildService(driver));
        unavailable.Find("deploy_compose_stack").Should().BeNull();
        unavailable.Tools.Should().NotContain(tool => tool.Name == "deploy_compose_stack");
    }

    [Fact]
    public async Task DeployComposeStack_ApprovesRedactedReview_ThenAppliesThroughFacade()
    {
        var harness = Create(confirmDestructiveActions: true, confirm: _ => true);
        harness.Client.EnqueueToolCall("call-1", "deploy_compose_stack", new Dictionary<string, object?>
        {
            ["yaml"] = $"name: demo\nservices:\n  web:\n    image: nginx\n    environment:\n      API_TOKEN: {Secret}"
        });
        harness.Client.EnqueueText("The Compose Project is running.");

        await harness.Agent.RunTurnAsync([], "Deploy the Compose project.", CancellationToken.None);

        harness.Compose.ReviewImportCalls.Should().ContainSingle();
        harness.Compose.ImportCalls.Should().BeEmpty();
        harness.Compose.ApplyCalls.Should().ContainSingle(call =>
            call.Project == "demo" && call.Operation == ComposeOperation.Up && call.Token == "review-token");
        harness.Observer.ConfirmationRequests.Should().ContainSingle();
        harness.Observer.ConfirmationRequests[0].Preview.Should().NotContain(Secret);
        harness.Observer.ConfirmationRequests[0].Preview.Should().Contain("1 service");
        harness.Observer.ConfirmationRequests[0].Preview.Should().Contain("API_TOKEN");
        harness.Observer.ConfirmationRequests[0].Preview.Should().Contain("ports require --publish");
    }

    [Fact]
    public async Task DeployComposeStack_PreviewIncludesSupportedBuildRowAndHidesOtherSupportedRows()
    {
        var harness = Create(confirmDestructiveActions: true, confirm: _ => true);
        harness.Compose.Rows =
        [
            new ComposeReviewRow(
                "web",
                "build",
                ComposeReviewOutcome.Supported,
                "Image Build will produce image 'demo-web'. Build Arguments configured: TOKEN. Engine Image Build capability is available."),
            new ComposeReviewRow("web", "image", ComposeReviewOutcome.Supported, "Image 'nginx' is available locally."),
            new ComposeReviewRow("web", "ports", ComposeReviewOutcome.Blocked, "ports require --publish")
        ];
        harness.Client.EnqueueToolCall("call-1", "deploy_compose_stack", new Dictionary<string, object?>
        {
            ["yaml"] = "name: demo\nservices:\n  web:\n    image: nginx"
        });
        harness.Client.EnqueueText("The Compose Project is running.");

        await harness.Agent.RunTurnAsync([], "Deploy the Compose project.", CancellationToken.None);

        var preview = harness.Observer.ConfirmationRequests.Should().ContainSingle().Subject.Preview;
        preview.Should().Contain("web build: supported");
        preview.Should().Contain("Build Arguments configured: TOKEN.");
        preview.Should().Contain("Engine Image Build capability is available.");
        preview.Should().Contain("web ports: blocked");
        preview.Should().NotContain("Image 'nginx' is available locally.");
    }

    [Fact]
    public async Task DeployComposeStack_DenialDoesNotApply()
    {
        var harness = Create(confirmDestructiveActions: true, confirm: _ => false);
        harness.Client.EnqueueToolCall("call-1", "deploy_compose_stack", new Dictionary<string, object?>
        {
            ["yaml"] = $"services:\n  web:\n    image: nginx\n    environment:\n      API_TOKEN: {Secret}"
        });
        harness.Client.EnqueueText("I did not deploy it.");

        await harness.Agent.RunTurnAsync([], "Deploy it.", CancellationToken.None);

        harness.Compose.ReviewImportCalls.Should().ContainSingle();
        harness.Compose.ImportCalls.Should().BeEmpty();
        harness.Compose.ApplyCalls.Should().BeEmpty();
        harness.Compose.DiscardCalls.Should().Contain("review-token");
        harness.Driver.RanContainers.Should().BeEmpty();
        harness.Observer.FinishedSteps.Should().ContainSingle(step => step.Name == "deploy_compose_stack" && step.Declined);
    }

    [Fact]
    public async Task DeployComposeStack_StillRequiresApprovalWhenDestructiveConfirmationIsDisabled()
    {
        var harness = Create(confirmDestructiveActions: false, confirm: _ => false);
        harness.Client.EnqueueToolCall("call-1", "deploy_compose_stack", new Dictionary<string, object?>
        {
            ["yaml"] = "name: demo\nservices:\n  web:\n    image: nginx"
        });
        harness.Client.EnqueueText("I did not deploy it.");

        await harness.Agent.RunTurnAsync([], "Deploy it without prompting.", CancellationToken.None);

        harness.Observer.ConfirmationRequests.Should().ContainSingle();
        harness.Compose.ApplyCalls.Should().BeEmpty();
        harness.Driver.RanContainers.Should().BeEmpty();
    }

    [Fact]
    public async Task DeployComposeStack_ReturnsOnlyRedactedOutcomeFields()
    {
        var harness = Create(confirmDestructiveActions: true, confirm: _ => true);
        harness.Compose.Outcome = new ComposeApplyOutcome
        {
            ProjectName = "demo",
            Operation = ComposeOperation.Up,
            Success = false,
            FailureReason = "runtime_error",
            Message = $"runtime leaked {Secret}",
            Services = [new ComposeServiceOutcome("web", "create", "failed", "container-id", Secret)],
            CreatedResources = [$"container:{Secret}"],
            RetainedResources = [$"volume:{Secret}"]
        };
        harness.Client.EnqueueToolCall("call-1", "deploy_compose_stack", new Dictionary<string, object?>
        {
            ["yaml"] = "name: demo\nservices:\n  web:\n    image: nginx"
        });
        harness.Client.EnqueueText("The deployment failed safely.");

        await harness.Agent.RunTurnAsync([], "Deploy it.", CancellationToken.None);

        var stepOutput = harness.Observer.FinishedSteps.Single().Output!;
        stepOutput.Should().NotContain(Secret);
        stepOutput.Should().NotContain("container-id");
        stepOutput.Should().Contain("web");
        JsonDocument.Parse(stepOutput).RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task DeployComposeStack_IncludesRedactedCreatedAndRetainedResourceNames()
    {
        var harness = Create(confirmDestructiveActions: true, confirm: _ => true);
        harness.Compose.Outcome = new ComposeApplyOutcome
        {
            ProjectName = "demo",
            Operation = ComposeOperation.Up,
            Success = false,
            FailureReason = "runtime_error",
            Services = [new ComposeServiceOutcome("web", "create", "created", "id-demo-web")],
            CreatedResources = ["network:demo_default", "container:demo-web", $"volume:{Secret}"],
            RetainedResources = ["container:demo-web"]
        };
        harness.Client.EnqueueToolCall("call-1", "deploy_compose_stack", new Dictionary<string, object?>
        {
            ["yaml"] = "name: demo\nservices:\n  web:\n    image: nginx"
        });
        harness.Client.EnqueueText("The deployment failed safely.");

        await harness.Agent.RunTurnAsync([], "Deploy it.", CancellationToken.None);

        var output = harness.Observer.FinishedSteps.Single().Output!;
        output.Should().NotContain(Secret);
        var root = JsonDocument.Parse(output).RootElement;
        root.GetProperty("createdResources").EnumerateArray().Select(item => item.GetString())
            .Should().Contain(["network:demo_default", "container:demo-web"]);
        root.GetProperty("retainedResources").EnumerateArray().Select(item => item.GetString())
            .Should().Contain("container:demo-web");
    }

    [Fact]
    public async Task DeployComposeStack_NormalizesFailureKindsUsingSharedContract()
    {
        var harness = Create(confirmDestructiveActions: true, confirm: _ => true);
        harness.Compose.Outcome = new ComposeApplyOutcome
        {
            ProjectName = "demo",
            Operation = ComposeOperation.Up,
            Success = false,
            FailureReason = ImageBuildFailureKinds.Timeout,
            FailureKind = "unexpected_kind",
            Services =
            [
                new ComposeServiceOutcome("web", "build", "failed")
                {
                    FailureKind = ImageBuildFailureKinds.Timeout
                },
                new ComposeServiceOutcome("api", "create", "failed")
                {
                    FailureKind = "unexpected_kind"
                }
            ]
        };
        harness.Client.EnqueueToolCall("call-1", "deploy_compose_stack", new Dictionary<string, object?>
        {
            ["yaml"] = "name: demo\nservices:\n  web:\n    image: nginx"
        });
        harness.Client.EnqueueText("The deployment timed out.");

        await harness.Agent.RunTurnAsync([], "Deploy it.", CancellationToken.None);

        var root = JsonDocument.Parse(harness.Observer.FinishedSteps.Single().Output!).RootElement;
        root.GetProperty("failureReason").GetString().Should().Be(ImageBuildFailureKinds.Timeout);
        root.GetProperty("failureKind").GetString().Should().Be(ImageBuildFailureKinds.BuildFailed);
        var services = root.GetProperty("services").EnumerateArray().ToList();
        services[0].GetProperty("failureKind").GetString().Should().Be(ImageBuildFailureKinds.Timeout);
        services[1].GetProperty("failureKind").GetString().Should().Be(ImageBuildFailureKinds.BuildFailed);
    }

    [Fact]
    public async Task DeployComposeStack_DenialLeavesProjectStoreUnchanged()
    {
        var directory = Path.Combine(Path.GetTempPath(), "compose-agent-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            var driver = new FakeDriver();
            var client = new FakeChatClient();
            var observer = new FakeObserver(_ => false);
            var store = new ComposeProjectStore(directory, new TestProtector());
            var imageBuildService = new ImageBuildService(driver);
            var service = new ComposeProjectService(
                store,
                new ComposeReviewStore(TimeProvider.System),
                driver,
                TimeProvider.System,
                imageBuildService);
            var registry = new AgentToolRegistry(
                driver,
                new ComposeFileSaver(Path.Combine(directory, "compose")),
                service,
                imageBuildService);
            var agent = new ContainerAgent(
                client,
                registry,
                observer,
                _ => Task.FromResult("snapshot"),
                confirmDestructiveActions: true,
                retryDelaySeconds: 0);
            client.EnqueueToolCall("call-1", "deploy_compose_stack", new Dictionary<string, object?>
            {
                ["yaml"] = $"name: demo\nservices:\n  web:\n    image: nginx\n    environment:\n      API_TOKEN: {Secret}"
            });
            client.EnqueueText("I did not deploy it.");

            await agent.RunTurnAsync([], "Deploy it.", CancellationToken.None);

            store.List().Should().BeEmpty();
            File.Exists(store.GetFilePath()).Should().BeFalse();
            driver.RanContainers.Should().BeEmpty();
            driver.CreatedNetworks.Should().BeEmpty();
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class TestProtector : IContainerConfigProtector
    {
        public string ProtectionScheme => "test";
        public string Protect(string plaintext) => "protected:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plaintext));
        public string Unprotect(string protectedValue) =>
            System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue["protected:".Length..]));
    }

    private static Harness Create(bool confirmDestructiveActions, Func<AgentStep, bool> confirm)
    {
        var driver = new FakeDriver();
        var client = new FakeChatClient();
        var observer = new FakeObserver(confirm);
        var compose = new ScriptedComposeProjectService();
        var registry = new AgentToolRegistry(
            driver,
            new ComposeFileSaver(Path.Combine(Path.GetTempPath(), "compose-agent-" + Guid.NewGuid().ToString("N"))),
            compose,
            new ImageBuildService(driver));
        var agent = new ContainerAgent(
            client,
            registry,
            observer,
            _ => Task.FromResult("snapshot"),
            confirmDestructiveActions,
            retryDelaySeconds: 0);
        return new Harness(agent, client, observer, driver, compose);
    }

    private sealed record Harness(
        ContainerAgent Agent,
        FakeChatClient Client,
        FakeObserver Observer,
        FakeDriver Driver,
        ScriptedComposeProjectService Compose);

    private sealed class ScriptedComposeProjectService : IComposeProjectService
    {
        public List<ComposeImportRequest> ImportCalls { get; } = [];
        public List<ComposeImportRequest> ReviewImportCalls { get; } = [];
        public List<(string Project, ComposeOperation Operation, string? Token)> ApplyCalls { get; } = [];
        public List<string> DiscardCalls { get; } = [];
        public ComposeApplyOutcome Outcome { get; set; } = new()
        {
            ProjectName = "demo",
            Operation = ComposeOperation.Up,
            Success = true,
            Services = [new ComposeServiceOutcome("web", "created", "running")]
        };
        public IReadOnlyList<ComposeReviewRow> Rows { get; set; } =
        [
            new ComposeReviewRow("web", "image", ComposeReviewOutcome.Supported, "supported"),
            new ComposeReviewRow("web", "ports", ComposeReviewOutcome.Blocked, "ports require --publish")
        ];

        private ComposeReview BuildReview() => new(
            "demo",
            "config-hash",
            "review-token",
            DateTimeOffset.UtcNow.AddMinutes(10),
            Rows,
            [new ComposeServiceSummary("web", "nginx", null, [], ["API_TOKEN"], 0)]);

        public Task<ComposeImportResult> ImportAsync(ComposeImportRequest request, CancellationToken ct = default)
        {
            ImportCalls.Add(request);
            return Task.FromResult(new ComposeImportResult(
                new ComposeProjectSummary("demo", null, "config-hash", ["web"]),
                BuildReview()));
        }

        public Task<ComposeImportResult> ReviewImportAsync(
            ComposeImportRequest request,
            IReadOnlyList<string> profiles,
            CancellationToken ct = default)
        {
            ReviewImportCalls.Add(request);
            return Task.FromResult(new ComposeImportResult(
                new ComposeProjectSummary("demo", null, "config-hash", ["web"]),
                BuildReview()));
        }

        public Task<ComposeApplyOutcome> ApplyImportAsync(
            ComposeImportRequest request,
            string? reviewToken,
            IReadOnlyList<string> profiles,
            CancellationToken ct = default)
        {
            ApplyCalls.Add(("demo", ComposeOperation.Up, reviewToken));
            return Task.FromResult(Outcome);
        }

        public void DiscardReview(string reviewToken) => DiscardCalls.Add(reviewToken);

        public Task<ComposeReview?> ReviewAsync(string projectName, CancellationToken ct = default) =>
            Task.FromResult<ComposeReview?>(null);

        public Task<ComposeReview?> ReviewAsync(string projectName, IReadOnlyList<string> profiles, CancellationToken ct = default) =>
            Task.FromResult<ComposeReview?>(null);

        public Task<ComposeReview?> ReviewAsync(
            string projectName,
            ComposeOperation operation,
            IReadOnlyList<string> profiles,
            CancellationToken ct = default) =>
            Task.FromResult<ComposeReview?>(BuildReview());

        public Task<ComposeReconciliationPlan?> PlanAsync(string projectName, ComposeOperation operation, CancellationToken ct = default) =>
            Task.FromResult<ComposeReconciliationPlan?>(null);

        public Task<ComposeApplyOutcome> ApplyAsync(string projectName, ComposeOperation operation, string? reviewToken, CancellationToken ct = default)
        {
            ApplyCalls.Add((projectName, operation, reviewToken));
            return Task.FromResult(Outcome);
        }

        public Task<ComposeApplyOutcome> ApplyAsync(string projectName, ComposeOperation operation, string? reviewToken, IReadOnlyList<string> profiles, CancellationToken ct = default)
        {
            ApplyCalls.Add((projectName, operation, reviewToken));
            return Task.FromResult(Outcome);
        }

        public Task<ComposeApplyOutcome> StopAsync(string projectName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ComposeApplyOutcome> RemoveAsync(string projectName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ComposeProjectStatus?> GetStatusAsync(string projectName, CancellationToken ct = default) => Task.FromResult<ComposeProjectStatus?>(null);
        public Task<IReadOnlyList<ComposeProjectStatus>> ListStatusAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ComposeProjectStatus>>([]);
    }
}
