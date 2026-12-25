using FluentAssertions;
using Microsoft.Extensions.AI;
using WinContainers.AI;
using WinContainers.Runtime;

namespace WinContainers.Tests.Unit.Ai;

public class ContainerAgentTests
{
    private static (ContainerAgent Agent, FakeChatClient Client, FakeDriver Driver, FakeObserver Observer) Create(
        bool confirmDestructive = true,
        Func<AgentStep, bool>? confirm = null,
        string composeDir = "compose",
        int retryDelaySeconds = ContainerAgent.RetryDelaySecondsDefault)
    {
        var driver = new FakeDriver();
        var client = new FakeChatClient();
        var observer = new FakeObserver(confirm);
        var compose = new ComposeFileSaver(Path.Combine(Path.GetTempPath(), composeDir + Guid.NewGuid().ToString("N")));

        var registry = new AgentToolRegistry(driver, compose, null, new ImageBuildService(driver));
        var agent = new ContainerAgent(
            client,
            registry,
            observer,
            _ => Task.FromResult("snapshot"),
            confirmDestructive,
            retryDelaySeconds);

        return (agent, client, driver, observer);
    }

    [Fact]
    public async Task RunTurnAsync_ShouldReturnFinalText_WhenModelAnswersWithoutTools()
    {
        var (agent, client, _, _) = Create();
        client.EnqueueText("No containers need changes.");

        var history = new List<ChatMessage>();
        var result = await agent.RunTurnAsync(history, "Is everything healthy?", CancellationToken.None);

        result.Text.Should().Be("No containers need changes.");
        history.Should().NotContain(m => m.Role == ChatRole.System);
        history.Should().ContainSingle(m => m.Role == ChatRole.User);
        history.Should().ContainSingle(m => m.Role == ChatRole.Assistant && m.Text == result.Text);
    }

    [Fact]
    public async Task RunTurnAsync_ShouldRecoverDsmlToolCall_AndContinue()
    {
        var (agent, client, _, observer) = Create();

        client.EnqueueText("<｜DSML｜tool_call_start｜>{\"name\":\"list_containers\",\"arguments\":{}}<｜DSML｜tool_call_end｜>");
        client.EnqueueText("Found 2 containers.");

        var result = await agent.RunTurnAsync(new List<ChatMessage>(), "List my containers.", CancellationToken.None);

        result.Text.Should().Be("Found 2 containers.");
        observer.StartedSteps.Should().ContainSingle(s => s.Name == "list_containers");
        observer.StartedSteps[0].Preview.Should().Be("List all containers");
        observer.TextDeltas.Should().HaveCount(2); // raw DSML preamble, then the final answer
    }

    [Fact]
    public async Task RunTurnAsync_ShouldContinue_WhenReplyEndsWithUnclosedToolCallMarker()
    {
        var (agent, client, _, observer) = Create();

        // The model narrates, then starts a DSML tool call that is cut off.
        client.EnqueueText("Still empty. Let me check the latest execution error:<｜DSML｜tool_call_start｜>{\"name\":\"list_containers\",\"arguments\":{}}");
        // Nudged to continue, it emits the full tool call, then the answer.
        client.EnqueueText("<｜DSML｜tool_call_start｜>{\"name\":\"list_containers\",\"arguments\":{}}<｜DSML｜tool_call_end｜>");
        client.EnqueueText("Found 2 containers.");

        var history = new List<ChatMessage>();
        var result = await agent.RunTurnAsync(history, "List my containers.", CancellationToken.None);

        result.Text.Should().Be("Found 2 containers.");
        observer.StartedSteps.Should().ContainSingle(s => s.Name == "list_containers");
        // The partial narration is kept as context for the continuation.
        history.Should().Contain(m => m.Role == ChatRole.Assistant && m.Text!.Contains("Still empty"));
    }

    [Fact]
    public async Task RunTurnAsync_ShouldContinue_WhenStreamIsTruncated()
    {
        var (agent, client, _, _) = Create();

        client.Enqueue(new ChatResponseUpdate(ChatRole.Assistant, "Still empty. Let me check the latest execution error:")
        {
            FinishReason = ChatFinishReason.Length,
        });
        client.EnqueueText("Found the answer.");

        var result = await agent.RunTurnAsync(new List<ChatMessage>(), "Keep going.", CancellationToken.None);

        result.Text.Should().Be("Found the answer.");
    }

    [Fact]
    public async Task RunTurnAsync_ShouldContinue_WhenToolCallBlockIsMalformed()
    {
        var (agent, client, _, _) = Create();

        client.EnqueueText("Still empty.<｜DSML｜tool_call_start｜>not json<｜DSML｜tool_call_end｜>");
        client.EnqueueText("Done.");

        var result = await agent.RunTurnAsync(new List<ChatMessage>(), "Check status.", CancellationToken.None);

        result.Text.Should().Be("Done.");
    }

    [Fact]
    public async Task RunTurnAsync_ShouldContinue_WhenReplyNarratesActionWithoutToolCall()
    {
        var (agent, client, driver, observer) = Create();

        // The model announces a test but does not emit the tool call.
        client.EnqueueText("Let me test all the candidate addresses from inside the container to find which one actually works:");
        // Nudged to take the action, it runs the exec command, then answers.
        client.EnqueueToolCall("call-1", "exec_command", new Dictionary<string, object?> { ["id"] = "web", ["command"] = "echo test" });
        client.EnqueueText("The working address is 10.0.0.5.");

        var history = new List<ChatMessage>();
        var result = await agent.RunTurnAsync(history, "Find the working address.", CancellationToken.None);

        result.Text.Should().Be("The working address is 10.0.0.5.");
        observer.StartedSteps.Should().ContainSingle(s => s.Name == "exec_command");
        driver.ExecCommands.Should().ContainSingle(c => c.Id == "web" && c.Command == "echo test");
        // The narration is kept as context for the continuation.
        history.Should().Contain(m => m.Role == ChatRole.Assistant && m.Text!.Contains("Let me test"));
    }

    [Fact]
    public async Task RunTurnAsync_ShouldContinue_WhenReplyOnlyNarratesShortPromise()
    {
        var (agent, client, _, _) = Create();

        client.EnqueueText("I'll check the logs first.");
        client.EnqueueText("The logs show a restart loop.");

        var result = await agent.RunTurnAsync(new List<ChatMessage>(), "Check the logs.", CancellationToken.None);

        result.Text.Should().Be("The logs show a restart loop.");
    }

    [Fact]
    public async Task RunTurnAsync_ShouldReturnCompleteAnswer_WithoutNudging()
    {
        var (agent, client, _, _) = Create();

        client.EnqueueText("You can find the address by running curl inside the container.");

        var result = await agent.RunTurnAsync(new List<ChatMessage>(), "How do I find the address?", CancellationToken.None);

        result.Text.Should().Be("You can find the address by running curl inside the container.");
        client.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task RunTurnAsync_ShouldAnswerInPlainText_WhenReplyIsOnlyUnsupportedMarkers()
    {
        var (agent, client, _, observer) = Create();

        client.EnqueueText("<｜DSML｜ etc");
        client.EnqueueText("I cannot use tools right now.");

        var result = await agent.RunTurnAsync(new List<ChatMessage>(), "Check status.", CancellationToken.None);

        result.Text.Should().Be("I cannot use tools right now.");
        observer.StartedSteps.Should().BeEmpty();
    }

    [Fact]
    public async Task RunTurnAsync_ShouldReturnUsableReplyFallback_WhenFinalNoToolCallAlsoFails()
    {
        var (agent, client, _, _) = Create();

        client.EnqueueText("<｜DSML｜tool_call_start｜>{\"name\":\"not_a_real_tool\"}<｜DSML｜tool_call_end｜>");

        var result = await agent.RunTurnAsync(new List<ChatMessage>(), "Do something.", CancellationToken.None);

        result.Text.Should().Contain("usable reply");
    }

    [Fact]
    public async Task RunTurnAsync_ShouldDispatchTool_AndReturnFollowingText()
    {
        var (agent, client, driver, observer) = Create();

        client.EnqueueToolCall("call-1", "list_containers");
        client.EnqueueText("You have one container.");

        var history = new List<ChatMessage>();
        var result = await agent.RunTurnAsync(history, "List my containers.", CancellationToken.None);

        result.Text.Should().Be("You have one container.");
        observer.StartedSteps.Should().ContainSingle(s => s.Name == "list_containers");
        observer.StartedSteps[0].Preview.Should().Be("List all containers");
        observer.FinishedSteps.Should().ContainSingle(s => s.Name == "list_containers" && s.Success);

        // The assistant tool call and the tool result are recorded in history.
        history.Should().Contain(m => m.Contents.OfType<FunctionCallContent>().Any(c => c.Name == "list_containers"));
        history.Should().Contain(m => m.Role == ChatRole.Tool);
    }

    [Fact]
    public async Task RunTurnAsync_ShouldConfirmAndExecuteDestructiveAction_WhenAllowed()
    {
        var (agent, client, driver, observer) = Create(confirmDestructive: true, confirm: _ => true);

        client.EnqueueToolCall("call-1", "remove_container", new Dictionary<string, object?> { ["id"] = "web" });
        client.EnqueueText("Removed web.");

        await agent.RunTurnAsync(new List<ChatMessage>(), "Remove container web.", CancellationToken.None);

        observer.ConfirmationRequests.Should().ContainSingle(s => s.Name == "remove_container");
        driver.RemovedContainers.Should().Equal("web");
    }

    [Fact]
    public async Task RunTurnAsync_ShouldNotExecuteDestructiveAction_WhenDeclined()
    {
        var (agent, client, driver, observer) = Create(confirmDestructive: true, confirm: _ => false);

        client.EnqueueToolCall("call-1", "remove_container", new Dictionary<string, object?> { ["id"] = "web" });
        client.EnqueueText("I will not remove web.");

        await agent.RunTurnAsync(new List<ChatMessage>(), "Remove container web.", CancellationToken.None);

        driver.RemovedContainers.Should().BeEmpty();
        observer.FinishedSteps.Should().ContainSingle(s => s.Name == "remove_container" && s.Declined);
    }

    [Fact]
    public async Task RunTurnAsync_ShouldSkipConfirmation_WhenDisabled()
    {
        var (agent, client, driver, observer) = Create(confirmDestructive: false);

        client.EnqueueToolCall("call-1", "remove_container", new Dictionary<string, object?> { ["id"] = "web" });
        client.EnqueueText("Removed web.");

        await agent.RunTurnAsync(new List<ChatMessage>(), "Remove container web.", CancellationToken.None);

        observer.ConfirmationRequests.Should().BeEmpty();
        driver.RemovedContainers.Should().Equal("web");
    }

    [Fact]
    public async Task RunTurnAsync_ShouldCreateVolume_WithoutConfirmation()
    {
        var (agent, client, driver, observer) = Create(confirmDestructive: true);

        client.EnqueueToolCall("call-1", "create_volume", new Dictionary<string, object?> { ["name"] = "data" });
        client.EnqueueText("Created volume data.");

        await agent.RunTurnAsync(new List<ChatMessage>(), "Create a volume called data.", CancellationToken.None);

        observer.ConfirmationRequests.Should().BeEmpty();
        driver.CreatedVolumes.Should().Equal("data");
    }

    [Fact]
    public async Task RunTurnAsync_ShouldGenerateComposeFile()
    {
        var (agent, client, _, observer) = Create(composeDir: "compose");

        client.EnqueueToolCall(
            "call-1",
            "save_compose_file",
            new Dictionary<string, object?>
            {
                ["filename"] = "my-stack",
                ["yaml"] = "services:\n  web:\n    image: nginx:latest",
            });
        client.EnqueueText("Saved the compose file.");

        await agent.RunTurnAsync(new List<ChatMessage>(), "Write a compose file for nginx.", CancellationToken.None);

        observer.FinishedSteps.Should().ContainSingle(s => s.Name == "save_compose_file" && s.Success);
        observer.FinishedSteps[0].Output.Should().Contain("my-stack.yaml");
    }

    [Fact]
    public async Task RunTurnAsync_ShouldPropagateOperationCanceled()
    {
        var (agent, client, _, _) = Create();
        var cts = new CancellationTokenSource();
        cts.Cancel();

        client.EnqueueToolCall("call-1", "list_containers");

        var act = async () => await agent.RunTurnAsync(new List<ChatMessage>(), "List containers.", cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task RunTurnAsync_ShouldStopAfterMaxIterations()
    {
        var (agent, client, _, _) = Create();

        // Every iteration ends in a tool call, forcing the iteration cap. The
        // final retry call also receives a tool call, so it produces no text
        // and the fallback hint is returned.
        for (var i = 0; i < 20; i++)
        {
            client.EnqueueToolCall($"call-{i}", "list_containers");
        }

        var history = new List<ChatMessage>();
        var result = await agent.RunTurnAsync(history, "Do it forever.", CancellationToken.None);

        result.Text.Should().Contain("maximum number of steps");
        client.CallCount.Should().BeLessThanOrEqualTo(12);
        history.Should().ContainSingle(m => m.Role == ChatRole.Assistant && m.Text == result.Text);
    }

    [Fact]
    public async Task RunTurnAsync_ShouldUseFinalAnswer_WhenRetryAfterMaxIterationsProducesText()
    {
        var (agent, client, _, _) = Create();

        // The loop consumes exactly one response per iteration. Ten tool calls
        // exhaust the cap; the next response is the final retry answer.
        for (var i = 0; i < 10; i++)
        {
            client.EnqueueToolCall($"call-{i}", "list_containers");
        }
        client.EnqueueText("I collected the information you asked for.");

        var history = new List<ChatMessage>();
        var result = await agent.RunTurnAsync(history, "Do it forever.", CancellationToken.None);

        result.Text.Should().Be("I collected the information you asked for.");
        client.CallCount.Should().Be(11);
        history.Should().ContainSingle(m => m.Role == ChatRole.Assistant && m.Text == result.Text);
    }

    [Fact]
    public async Task RunTurnAsync_ShouldRetry_WhenFirstCallReturnsTransientError()
    {
        var (agent, client, _, observer) = Create(retryDelaySeconds: 0);
        client.EnqueueError(new InvalidOperationException("HTTP 503 (server_error: chat_admission_busy)"));
        client.EnqueueText("All good now.");

        var history = new List<ChatMessage>();
        var result = await agent.RunTurnAsync(history, "Check health.", CancellationToken.None);

        result.Text.Should().Be("All good now.");
        client.CallCount.Should().Be(2);
        observer.RetryWaits.Should().ContainSingle(w => w.Seconds == 0 && w.Attempt == 2 && w.MaxAttempts == 3);
        history.Should().ContainSingle(m => m.Role == ChatRole.User);
    }

    [Fact]
    public async Task RunTurnAsync_ShouldNotRetry_WhenErrorIsNotTransient()
    {
        var (agent, client, _, observer) = Create(retryDelaySeconds: 0);
        client.EnqueueError(new InvalidOperationException("HTTP 400 (invalid_api_key)"));

        var act = async () => await agent.RunTurnAsync(new List<ChatMessage>(), "Hi.", CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        client.CallCount.Should().Be(1);
        observer.RetryWaits.Should().BeEmpty();
    }

    [Fact]
    public async Task RunTurnAsync_ShouldStopRetrying_AfterMaxAttempts()
    {
        var (agent, client, _, observer) = Create(retryDelaySeconds: 0);
        for (var i = 0; i < ContainerAgent.MaxAttemptsDefault; i++)
        {
            client.EnqueueError(new InvalidOperationException("HTTP 503 (server_error: chat_admission_busy)"));
        }

        var act = async () => await agent.RunTurnAsync(new List<ChatMessage>(), "Hi.", CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        client.CallCount.Should().Be(ContainerAgent.MaxAttemptsDefault);
        observer.RetryWaits.Should().HaveCount(ContainerAgent.MaxAttemptsDefault - 1);
    }

    [Fact]
    public void Registry_ShouldNotExposeRenameContainer()
    {
        var driver = new FakeDriver();
        var compose = new ComposeFileSaver(Path.Combine(Path.GetTempPath(), "compose" + Guid.NewGuid().ToString("N")));
        var registry = new AgentToolRegistry(driver, compose, null, new ImageBuildService(driver));

        registry.Find("rename_container").Should().BeNull();
        registry.Tools.Select(t => t.Name).Should().NotContain("rename_container");
    }

    [Fact]
    public async Task RunTurnAsync_ShouldForceRemoveRunningContainer_WhenForceRequested()
    {
        var (agent, client, driver, _) = Create(confirmDestructive: false);

        client.EnqueueToolCall("call-1", "remove_container", new Dictionary<string, object?> { ["id"] = "web", ["force"] = true });
        client.EnqueueText("Removed web.");

        await agent.RunTurnAsync(new List<ChatMessage>(), "Force remove container web.", CancellationToken.None);

        driver.RemovedContainerCalls.Should().ContainSingle(c => c.Id == "web" && c.Force);
    }

    [Fact]
    public void DestructiveToolNames_ShouldContainRemoveOperationsOnly()
    {
        AgentToolRegistry.DestructiveToolNames.Should().BeEquivalentTo(
            "remove_container",
            "remove_image",
            "remove_volume",
            "remove_network");
    }

    [Fact]
    public void BuildPreview_ShouldDescribeActions()
    {
        AgentToolRegistry.BuildPreview("start_container", new Dictionary<string, object?> { ["id"] = "web" })
            .Should().Be("Start container 'web'");
        AgentToolRegistry.BuildPreview("run_container", new Dictionary<string, object?> { ["image"] = "nginx" })
            .Should().Be("Run container from image 'nginx'");
    }

    [Fact]
    public async Task RunTurnAsync_ShouldConfirmExecCommand_WhenEnabled()
    {
        var (agent, client, driver, observer) = Create(confirmDestructive: true, confirm: _ => true);
        client.EnqueueToolCall("call-1", "exec_command", new Dictionary<string, object?>
        {
            ["id"] = "web",
            ["command"] = "ls -la",
        });
        client.EnqueueText("Command completed.");

        await agent.RunTurnAsync(new List<ChatMessage>(), "List the files.", CancellationToken.None);

        observer.ConfirmationRequests.Should().ContainSingle(s => s.Name == "exec_command");
        driver.ExecCommands.Should().ContainSingle(c => c.Id == "web" && c.Command == "ls -la");
    }

    [Fact]
    public async Task RunTurnAsync_ShouldNotConfirmExecCommand_WhenDisabled()
    {
        var (agent, client, driver, observer) = Create(confirmDestructive: false);
        client.EnqueueToolCall("call-1", "exec_command", new Dictionary<string, object?>
        {
            ["id"] = "web",
            ["command"] = "ls -la",
        });
        client.EnqueueText("Command completed.");

        await agent.RunTurnAsync(new List<ChatMessage>(), "List the files.", CancellationToken.None);

        observer.ConfirmationRequests.Should().BeEmpty();
        driver.ExecCommands.Should().ContainSingle(c => c.Id == "web" && c.Command == "ls -la");
    }

    [Fact]
    public async Task RunTurnAsync_ShouldConfirmRunContainerWithVolumes_AndShowPreview()
    {
        var (agent, client, driver, observer) = Create(confirmDestructive: true, confirm: _ => true);
        client.EnqueueToolCall("call-1", "run_container", new Dictionary<string, object?>
        {
            ["image"] = "nginx",
            ["volumes"] = "/host:/data",
            ["command"] = "sleep 30",
        });
        client.EnqueueText("Container started.");

        await agent.RunTurnAsync(new List<ChatMessage>(), "Start nginx with the data mount.", CancellationToken.None);

        observer.ConfirmationRequests.Should().ContainSingle(s => s.Name == "run_container");
        observer.ConfirmationRequests[0].Preview.Should()
            .Be("Run container from image 'nginx' with mounts: /host:/data with command: sleep 30");
        driver.RanContainers.Should().ContainSingle(c => c.Volumes == "/host:/data" && c.Command == "sleep 30");
    }

    [Fact]
    public async Task RunTurnAsync_ShouldNotConfirmRunContainerWithoutVolumes()
    {
        var (agent, client, driver, observer) = Create(confirmDestructive: true);
        client.EnqueueToolCall("call-1", "run_container", new Dictionary<string, object?>
        {
            ["image"] = "nginx",
        });
        client.EnqueueText("Container started.");

        await agent.RunTurnAsync(new List<ChatMessage>(), "Start nginx.", CancellationToken.None);

        observer.ConfirmationRequests.Should().BeEmpty();
        driver.RanContainers.Should().ContainSingle(c => c.Image == "nginx");
    }

    [Fact]
    public async Task RunTurnAsync_ShouldDeclineRunContainerWithVolumes()
    {
        var (agent, client, driver, observer) = Create(confirmDestructive: true, confirm: _ => false);
        client.EnqueueToolCall("call-1", "run_container", new Dictionary<string, object?>
        {
            ["image"] = "nginx",
            ["volumes"] = "/host:/data",
        });
        client.EnqueueText("I will not start it.");

        await agent.RunTurnAsync(new List<ChatMessage>(), "Start nginx with the data mount.", CancellationToken.None);

        driver.RanContainers.Should().BeEmpty();
        observer.FinishedSteps.Should().ContainSingle(s => s.Name == "run_container" && s.Declined);
    }

    [Fact]
    public async Task RunTurnAsync_ShouldHandleToolFailure_Gracefully()
    {
        var driver = new ThrowingDriver();
        var client = new FakeChatClient();
        var observer = new FakeObserver();
        var compose = new ComposeFileSaver(Path.Combine(Path.GetTempPath(), "compose" + Guid.NewGuid().ToString("N")));

        var agent = new ContainerAgent(
            client,
            new AgentToolRegistry(driver, compose, null, new ImageBuildService(driver)),
            observer,
            _ => Task.FromResult("snapshot"),
            true);

        client.EnqueueToolCall("call-1", "list_containers");
        client.EnqueueText("I could not list containers.");

        var result = await agent.RunTurnAsync(new List<ChatMessage>(), "List containers.", CancellationToken.None);

        result.Text.Should().Be("I could not list containers.");
        observer.FinishedSteps.Should().ContainSingle(s => s.Name == "list_containers" && !s.Success);
        observer.FinishedSteps[0].Output.Should().NotBeNullOrEmpty();
    }

    private sealed class ThrowingDriver : FakeDriver
    {
        public override Task<string> GetContainersAsync(CancellationToken ct)
            => throw new InvalidOperationException("wslc exploded");
    }
}
