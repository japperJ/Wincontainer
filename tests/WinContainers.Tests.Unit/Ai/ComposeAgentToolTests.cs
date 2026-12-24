using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.AI;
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
            new ComposeFileSaver(Path.Combine(Path.GetTempPath(), "compose-agent-" + Guid.NewGuid().ToString("N"))));

        registry.Find("deploy_compose_stack")!.Destructive.Should().BeTrue();
        AgentToolRegistry.RequiresConfirmation("deploy_compose_stack", new Dictionary<string, object?>()).Should().BeTrue();
        AgentToolRegistry.BuildPreview("deploy_compose_stack", new Dictionary<string, object?>
        {
            ["yaml"] = Secret
        }).Should().NotContain(Secret);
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

        harness.Compose.ImportCalls.Should().ContainSingle();
        harness.Compose.ApplyCalls.Should().ContainSingle(call =>
            call.Project == "demo" && call.Operation == ComposeOperation.Up && call.Token == "review-token");
        harness.Observer.ConfirmationRequests.Should().ContainSingle();
        harness.Observer.ConfirmationRequests[0].Preview.Should().NotContain(Secret);
        harness.Observer.ConfirmationRequests[0].Preview.Should().Contain("1 service");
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

        harness.Compose.ImportCalls.Should().ContainSingle();
        harness.Compose.ApplyCalls.Should().BeEmpty();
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

    private static Harness Create(bool confirmDestructiveActions, Func<AgentStep, bool> confirm)
    {
        var driver = new FakeDriver();
        var client = new FakeChatClient();
        var observer = new FakeObserver(confirm);
        var compose = new ScriptedComposeProjectService();
        var registry = new AgentToolRegistry(
            driver,
            new ComposeFileSaver(Path.Combine(Path.GetTempPath(), "compose-agent-" + Guid.NewGuid().ToString("N"))),
            compose);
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
        public List<(string Project, ComposeOperation Operation, string? Token)> ApplyCalls { get; } = [];
        public ComposeApplyOutcome Outcome { get; set; } = new()
        {
            ProjectName = "demo",
            Operation = ComposeOperation.Up,
            Success = true,
            Services = [new ComposeServiceOutcome("web", "created", "running")]
        };

        public Task<ComposeImportResult> ImportAsync(ComposeImportRequest request, CancellationToken ct = default)
        {
            ImportCalls.Add(request);
            var review = new ComposeReview(
                "demo",
                "config-hash",
                "review-token",
                DateTimeOffset.UtcNow.AddMinutes(10),
                [new ComposeReviewRow("web", "image", ComposeReviewOutcome.Supported, "supported")],
                [new ComposeServiceSummary("web", "nginx", null, [], ["API_TOKEN"], 0)]);
            return Task.FromResult(new ComposeImportResult(
                new ComposeProjectSummary("demo", null, "config-hash", ["web"]),
                review));
        }

        public Task<ComposeReview?> ReviewAsync(string projectName, CancellationToken ct = default) =>
            Task.FromResult<ComposeReview?>(null);

        public Task<ComposeReview?> ReviewAsync(string projectName, IReadOnlyList<string> profiles, CancellationToken ct = default) =>
            Task.FromResult<ComposeReview?>(null);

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
