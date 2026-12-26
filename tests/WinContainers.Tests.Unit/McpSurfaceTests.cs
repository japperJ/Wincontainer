using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime;
using WinContainers.Runtime.Compose;
using WinContainers.Service.Mcp;
using WinContainers.Tests.Unit.Ai;

namespace WinContainers.Tests.Unit;

/// <summary>
/// Exercises the MCP resource, prompt, and skill surfaces with scripted data so
/// they can be verified without a running wslc process.
/// </summary>
public class McpSurfaceTests
{
    private sealed class ScriptedDriver : IWslcDriver
    {
        public Task<WinContainers.Core.ImageBuildExecutionResult> BuildImageAsync(WinContainers.Core.ImageBuildRequest request, CancellationToken ct) =>
            Task.FromResult(new WinContainers.Core.ImageBuildExecutionResult(0, "build output", string.Empty, false));

        private readonly FakeDriver _inner = new();
        public string ContainerInspect { get; set; } = "{}";
        public string ImageInspect { get; set; } = "{}";

        public string ContainersJson { get => _inner.ContainersJson; set => _inner.ContainersJson = value; }
        public string ImagesJson { get => _inner.ImagesJson; set => _inner.ImagesJson = value; }
        public string VolumesJson { get => _inner.VolumesJson; set => _inner.VolumesJson = value; }
        public string NetworksJson { get => _inner.NetworksJson; set => _inner.NetworksJson = value; }
        public Func<WslcCapabilities>? Capabilities { get; set; }
        public Func<string, CancellationToken, Task<string>>? OnRestart { get; set; }
        public List<string> RestartedContainers { get; } = [];

        public Task<bool> IsAvailableAsync(CancellationToken ct) => _inner.IsAvailableAsync(ct);
        public Task<string> GetVersionAsync(CancellationToken ct) => _inner.GetVersionAsync(ct);
        public Task<WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) =>
            Task.FromResult(Capabilities?.Invoke() ?? WslcCapabilities.AllSupported());
        public Task<string> GetContainersAsync(CancellationToken ct) => _inner.GetContainersAsync(ct);
        public Task<string> StartContainerAsync(string id, CancellationToken ct) => _inner.StartContainerAsync(id, ct);
        public Task<string> StopContainerAsync(string id, CancellationToken ct) => _inner.StopContainerAsync(id, ct);
        public Task<string> RestartContainerAsync(string id, CancellationToken ct)
        {
            RestartedContainers.Add(id);
            return OnRestart is not null ? OnRestart(id, ct) : _inner.RestartContainerAsync(id, ct);
        }
        public Task<string> RenameContainerAsync(string id, string name, CancellationToken ct) => _inner.RenameContainerAsync(id, name, ct);
        public Task<string> RemoveContainerAsync(string id, bool force = false, CancellationToken ct = default) => _inner.RemoveContainerAsync(id, force, ct);
        public Task<string> InspectContainerAsync(string id, CancellationToken ct) => Task.FromResult(ContainerInspect);
        public Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct) => _inner.GetContainerLogsAsync(id, tail, ct);
        public Task<string> GetImagesAsync(CancellationToken ct) => _inner.GetImagesAsync(ct);
        public Task<string> PullImageAsync(string image, CancellationToken ct) => _inner.PullImageAsync(image, ct);
        public Task<string> LoadImageAsync(string? tarPath, string? tarData, CancellationToken ct) => _inner.LoadImageAsync(tarPath, tarData, ct);
        public Task<string> RemoveImageAsync(string id, CancellationToken ct) => _inner.RemoveImageAsync(id, ct);
        public Task<string> InspectImageAsync(string id, CancellationToken ct) => Task.FromResult(ImageInspect);
        public Task<WinContainers.Core.ImageIdentityEvidence> GetImageIdentityAsync(string image, CancellationToken ct) =>
            _inner.GetImageIdentityAsync(image, ct);
        public Task<string> GetVolumesAsync(CancellationToken ct) => _inner.GetVolumesAsync(ct);
        public Task<string> CreateVolumeAsync(string name, CancellationToken ct) => _inner.CreateVolumeAsync(name, ct);
        public Task<string> CreateVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => _inner.CreateVolumeAsync(name, labels, ct);
        public Task<string> RemoveVolumeAsync(string name, CancellationToken ct) => _inner.RemoveVolumeAsync(name, ct);
        public Task<string> InspectVolumeAsync(string name, CancellationToken ct) => _inner.InspectVolumeAsync(name, ct);
        public Task<string> GetNetworksAsync(CancellationToken ct) => _inner.GetNetworksAsync(ct);
        public Task<string> CreateNetworkAsync(string name, CancellationToken ct) => _inner.CreateNetworkAsync(name, ct);
        public Task<string> CreateNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => _inner.CreateNetworkAsync(name, labels, ct);
        public Task<string> InspectNetworkAsync(string name, CancellationToken ct) => _inner.InspectNetworkAsync(name, ct);
        public Task<string> RemoveNetworkAsync(string name, CancellationToken ct) => _inner.RemoveNetworkAsync(name, ct);
        public Task<string> StopContainerAsync(string id, string? signal, int? timeoutSeconds, CancellationToken ct) => StopContainerAsync(id, ct);

        public Task<string> ConnectNetworkAsync(string network, string container, IReadOnlyList<string>? aliases, CancellationToken ct) =>
            Task.FromResult(string.Empty);

        public Task<string> AddHostEntryAsync(string container, string hostname, string ip, CancellationToken ct) =>
            Task.FromResult(string.Empty);

        public Task<string> RunContainerAsync(string image, string? name = null, IEnumerable<string>? ports = null, IEnumerable<string>? volumes = null, IEnumerable<string>? env = null, CancellationToken ct = default, string? network = null, string? entrypoint = null, string? command = null)
            => _inner.RunContainerAsync(image, name, ports, volumes, env, ct, network, entrypoint, command);
        public Task<string> RunContainerAsync(WinContainers.Core.ContainerRunSpec spec, CancellationToken ct) => _inner.RunContainerAsync(spec, ct);
        public Task<string> ExecCommandAsync(string id, string command, CancellationToken ct = default) => _inner.ExecCommandAsync(id, command, ct);
        public Task<string> ExecShellAsync(string id, string shellCommand, string? shell = null, CancellationToken ct = default) => _inner.ExecShellAsync(id, shellCommand, shell, ct);
    }

    private static FakeMcpServer CreateServer(IWslcDriver driver)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IWslcDriver>(driver);
        return new FakeMcpServer(services.BuildServiceProvider());
    }

    private static RequestContext<TParams> CreateContext<TParams>(McpServer server, TParams parameters)
        where TParams : class
    {
        var jsonRpcRequest = new JsonRpcRequest { Method = "test" };
        var ctors = typeof(RequestContext<TParams>).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        var ctor = ctors.FirstOrDefault(c => c.GetParameters().Length == 3)
            ?? ctors.First(c => c.GetParameters().Length == 2);
        var args = ctor.GetParameters().Length == 3
            ? new object[] { server, jsonRpcRequest, parameters }
            : new object[] { server, jsonRpcRequest };
        var context = (RequestContext<TParams>)ctor.Invoke(args);
        typeof(RequestContext<TParams>).GetProperty("Server")!.SetValue(context, server);
        typeof(RequestContext<TParams>).GetProperty("Params")!.SetValue(context, parameters);
        return context;
    }

    [Fact]
    public async Task ListResources_ReturnsOneEntryPerLiveObject()
    {
        var driver = new ScriptedDriver
        {
            ContainersJson = "[{\"Id\":\"abc123\",\"Names\":\"web\",\"Status\":\"Running\"}]",
            ImagesJson = "[{\"Repository\":\"nginx\",\"Tag\":\"latest\",\"ID\":\"img1\"}]",
            VolumesJson = "[{\"Name\":\"data\",\"Details\":\"local\"}]",
            NetworksJson = "[{\"Name\":\"bridge\",\"Details\":\"nat\"}]"
        };
        var server = CreateServer(driver);

        var result = await WinContainers.Service.Mcp.WincontainerResources.ListResourcesAsync(
            CreateContext(server, new ListResourcesRequestParams()), CancellationToken.None);

        result.Resources.Should().HaveCount(4);
        result.Resources.Should().Contain(r => r.Uri == "container://abc123");
        result.Resources.Should().Contain(r => r.Uri == "image://nginx:latest");
        result.Resources.Should().Contain(r => r.Uri == "volume://data");
        result.Resources.Should().Contain(r => r.Uri == "network://bridge");
    }

    [Fact]
    public async Task ReadResource_ContainerScheme_DispatchesToInspect()
    {
        var driver = new ScriptedDriver { ContainerInspect = "{\"Id\":\"abc123\"}" };
        var server = CreateServer(driver);

        var result = await WinContainers.Service.Mcp.WincontainerResources.ReadResourceAsync(
            CreateContext(server, new ReadResourceRequestParams { Uri = "container://abc123" }), CancellationToken.None);

        var text = Assert.Single(result.Contents) as TextResourceContents;
        text.Should().NotBeNull();
        text!.Uri.Should().Be("container://abc123");
        text.Text.Should().Be("{\"Id\":\"abc123\"}");
    }

    [Fact]
    public async Task ReadResource_NetworkScheme_ReturnsNetworksJson()
    {
        var driver = new FakeDriver { NetworksJson = "[{\"Name\":\"bridge\"}]" };
        var server = CreateServer(driver);

        var result = await WinContainers.Service.Mcp.WincontainerResources.ReadResourceAsync(
            CreateContext(server, new ReadResourceRequestParams { Uri = "network://bridge" }), CancellationToken.None);

        var text = Assert.Single(result.Contents) as TextResourceContents;
        text!.Text.Should().Contain("bridge");
    }

    [Fact]
    public async Task ReadResource_UnknownScheme_Throws()
    {
        var driver = new ScriptedDriver();
        var server = CreateServer(driver);

        var act = async () => await WinContainers.Service.Mcp.WincontainerResources.ReadResourceAsync(
            CreateContext(server, new ReadResourceRequestParams { Uri = "bogus://x" }), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task ListResourceTemplates_ReturnsFourFixedTemplates()
    {
        var driver = new ScriptedDriver();
        var server = CreateServer(driver);

        var result = await WinContainers.Service.Mcp.WincontainerResources.ListResourceTemplatesAsync(
            CreateContext(server, new ListResourceTemplatesRequestParams()), CancellationToken.None);

        result.ResourceTemplates.Should().HaveCount(4);
        result.ResourceTemplates.Should().Contain(t => t.UriTemplate == "container://{id}");
        result.ResourceTemplates.Should().Contain(t => t.UriTemplate == "image://{name}");
        result.ResourceTemplates.Should().Contain(t => t.UriTemplate == "volume://{name}");
        result.ResourceTemplates.Should().Contain(t => t.UriTemplate == "network://{name}");
    }

    [Fact]
    public async Task Prompts_ReturnNonEmptyBodiesReferencingLiveData()
    {
        var driver = new ScriptedDriver
        {
            ContainerInspect = "{\"Id\":\"abc123\"}",
            ImageInspect = "{\"Repo\":\"nginx\"}",
            ContainersJson = "[]",
            ImagesJson = "[]",
            VolumesJson = "[]",
            NetworksJson = "[]"
        };

        var summarize = await WinContainers.Service.Mcp.WincontainerPrompts.SummarizeContainer("abc123", driver, CancellationToken.None);
        summarize.Should().Contain("abc123");

        var diagnose = await WinContainers.Service.Mcp.WincontainerPrompts.DiagnoseContainer("abc123", driver, CancellationToken.None);
        diagnose.Should().Contain("abc123");

        var explain = await WinContainers.Service.Mcp.WincontainerPrompts.ExplainImage("nginx", driver, CancellationToken.None);
        explain.Should().Contain("nginx");

        var runtime = await WinContainers.Service.Mcp.WincontainerPrompts.SummarizeRuntime(driver, CancellationToken.None);
        runtime.Should().Contain("Wincontainer");
    }

    [Fact]
    public void SkillCatalog_RejectsMissingPackagedDirectory()
    {
        var baseDirectory = CreateTemporaryDirectory();

        try
        {
            var act = () => WinContainers.Service.Mcp.WincontainerSkillCatalog.ValidateAndResolve(baseDirectory);

            act.Should().Throw<DirectoryNotFoundException>()
                .WithMessage("*packaged MCP skill catalog*");
        }
        finally
        {
            Directory.Delete(baseDirectory, recursive: true);
        }
    }

    [Fact]
    public void SkillCatalog_RejectsSkillWithoutEntryPoint()
    {
        var baseDirectory = CreateTemporaryDirectory();
        Directory.CreateDirectory(Path.Combine(baseDirectory, "Skills", "broken"));

        try
        {
            var act = () => WinContainers.Service.Mcp.WincontainerSkillCatalog.ValidateAndResolve(baseDirectory);

            act.Should().Throw<InvalidDataException>()
                .WithMessage("*broken*SKILL.md*");
        }
        finally
        {
            Directory.Delete(baseDirectory, recursive: true);
        }
    }

    [Fact]
    public void SkillCatalog_RejectsPackageOverProtocolSizeLimit()
    {
        var baseDirectory = CreateTemporaryDirectory();
        var skillDirectory = Path.Combine(baseDirectory, "Skills", "oversized");
        Directory.CreateDirectory(skillDirectory);
        File.WriteAllText(Path.Combine(skillDirectory, "SKILL.md"), "valid entry point");
        using (var file = File.Create(Path.Combine(skillDirectory, "large.bin")))
        {
            file.SetLength((16L * 1024 * 1024) + 1);
        }

        try
        {
            var act = () => WinContainers.Service.Mcp.WincontainerSkillCatalog.ValidateAndResolve(baseDirectory);

            act.Should().Throw<InvalidDataException>()
                .WithMessage("*oversized*package limit*");
        }
        finally
        {
            Directory.Delete(baseDirectory, recursive: true);
        }
    }

    [Theory]
    [InlineData("", "container id")]
    [InlineData("   ", "container id")]
    public async Task StopContainer_RejectsBlankId(string id, string _)
    {
        var driver = new ScriptedDriver();
        var act = async () => await WinContainers.Service.Mcp.WincontainerTools.StopContainer(id, driver, CancellationToken.None);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RestartContainer_RejectsBlankId(string id)
    {
        var driver = new ScriptedDriver();
        var act = async () => await WincontainerTools.RestartContainer(id, driver, CancellationToken.None);
        await act.Should().ThrowAsync<ArgumentException>();
        driver.RestartedContainers.Should().BeEmpty();
    }

    [Fact]
    public async Task RestartContainer_DelegatesToTypedDriverAndReturnsResult()
    {
        var driver = new ScriptedDriver();

        var result = await WincontainerTools.RestartContainer("web", driver, CancellationToken.None);

        result.Should().Be("restarted web");
        driver.RestartedContainers.Should().ContainSingle().Which.Should().Be("web");
    }

    [Fact]
    public async Task RestartContainer_ReturnsStructuredFailureWhenEngineLacksRestartCapability()
    {
        var capabilities = new WslcCapabilities
        {
            ProbeSucceeded = true,
            MeetsMinimumVersion = true,
            SupportedCapabilities = WslcCapabilityNames.All
                .Where(name => name != WslcCapabilityNames.ContainerRestart)
                .ToList(),
            MissingCapabilities = [WslcCapabilityNames.ContainerRestart]
        };
        var driver = new ScriptedDriver { Capabilities = () => capabilities };

        var result = await WincontainerTools.RestartContainer("web", driver, CancellationToken.None);

        driver.RestartedContainers.Should().BeEmpty();
        using var doc = JsonDocument.Parse(result);
        var root = doc.RootElement;
        root.GetProperty("tool").GetString().Should().Be("restart_container");
        root.GetProperty("success").GetBoolean().Should().BeFalse();
        root.GetProperty("result").GetString().Should().Contain("not supported");
        root.GetProperty("failure").GetProperty("reason").GetString().Should().Be("unsupported_engine_capability");
        root.GetProperty("failure").GetProperty("container").GetString().Should().Be("web");
    }

    [Fact]
    public async Task RestartContainer_ReturnsStructuredFailureWhenEngineRejectsRestartCommand()
    {
        var driver = new ScriptedDriver
        {
            OnRestart = (_, _) => Task.FromResult("wslc error (1): unknown command \"restart\"")
        };

        var result = await WincontainerTools.RestartContainer("web", driver, CancellationToken.None);

        driver.RestartedContainers.Should().ContainSingle().Which.Should().Be("web");
        using var doc = JsonDocument.Parse(result);
        var root = doc.RootElement;
        root.GetProperty("success").GetBoolean().Should().BeFalse();
        root.GetProperty("result").GetString().Should().Contain("unknown command");
        root.GetProperty("failure").GetProperty("reason").GetString().Should().Be("unsupported_engine_capability");
    }

    [Fact]
    public async Task RestartContainer_ReturnsStructuredFailureWhenRestartFails()
    {
        var driver = new ScriptedDriver
        {
            OnRestart = (_, _) => Task.FromResult("wslc error (1): No such container: missing")
        };

        var result = await WincontainerTools.RestartContainer("missing", driver, CancellationToken.None);

        driver.RestartedContainers.Should().ContainSingle().Which.Should().Be("missing");
        using var doc = JsonDocument.Parse(result);
        var root = doc.RootElement;
        root.GetProperty("success").GetBoolean().Should().BeFalse();
        root.GetProperty("result").GetString().Should().Contain("No such container");
        root.GetProperty("guidance").GetString().Should().NotBeNullOrWhiteSpace();
        root.GetProperty("failure").GetProperty("reason").GetString().Should().Be("restart_failed");
    }

    [Fact]
    public void McpTools_ExposeRestartContainerAndOmitRenameContainer()
    {
        var toolMethods = typeof(WincontainerTools)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.GetCustomAttribute<McpServerToolAttribute>() is not null)
            .ToList();

        toolMethods.Select(method => method.Name).Should().Contain(
            nameof(WincontainerTools.StartContainer),
            nameof(WincontainerTools.StopContainer),
            nameof(WincontainerTools.RestartContainer));
        toolMethods.Select(method => method.Name).Should().NotContain("RenameContainer");

        var restart = toolMethods.Single(method => method.Name == nameof(WincontainerTools.RestartContainer));
        restart.GetCustomAttribute<DescriptionAttribute>()!.Description.Should().StartWith("Restart a container");
        restart.GetParameters().Select(parameter => parameter.ParameterType).Should().NotContain(typeof(McpServer));
    }

    [Fact]
    public async Task CreateVolume_RejectsBlankName()
    {
        var driver = new ScriptedDriver();
        var act = async () => await WinContainers.Service.Mcp.WincontainerTools.CreateVolume("", driver, CancellationToken.None);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task CreateNetwork_RejectsBlankName()
    {
        var driver = new ScriptedDriver();
        var act = async () => await WinContainers.Service.Mcp.WincontainerTools.CreateNetwork("", driver, CancellationToken.None);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task InspectNetwork_RejectsBlankName()
    {
        var driver = new ScriptedDriver();
        var act = async () => await WinContainers.Service.Mcp.WincontainerTools.InspectNetwork("", driver, CancellationToken.None);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task InspectNetwork_DelegatesToDriver()
    {
        var driver = new ScriptedDriver { NetworksJson = "[]" };
        // ScriptedDriver.InspectNetworkAsync returns FakeDriver default "[]".
        var result = await WinContainers.Service.Mcp.WincontainerTools.InspectNetwork("bridge", driver, CancellationToken.None);
        result.Should().Be("[]");
    }

    [Fact]
    public async Task ListStacks_IsReadOnlyAndReturnsRedactedStatus()
    {
        var service = new StubComposeProjectService
        {
            Statuses =
            [
                new ComposeProjectStatus(
                    "demo",
                    "hash",
                    [new ComposeServiceStatus("web", "running", "container-id", "demo-web")])
                {
                    SourcePath = "C:\\private\\compose.yml"
                }
            ]
        };

        var result = await WinContainers.Service.Mcp.WincontainerTools.ListStacks(service, CancellationToken.None);

        result.Should().Contain("demo");
        result.Should().Contain("web");
        result.Should().NotContain("compose.yml");
        service.ListStatusCalls.Should().Be(1);
        service.ApplyCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ComposeUp_RequiresReviewApprovalEvenWhenDestructivePolicyIsDisabled()
    {
        var originalPolicy = McpDestructiveConfirmationPolicy.Enabled;
        McpDestructiveConfirmationPolicy.SetEnabled(false);
        try
        {
            var service = new StubComposeProjectService
            {
                Review = new ComposeReview(
                    "demo",
                    "hash",
                    "review-token",
                    DateTimeOffset.UtcNow.AddMinutes(10),
                    [new ComposeReviewRow("web", "environment", ComposeReviewOutcome.Supported, "API_TOKEN is redacted")],
                    [new ComposeServiceSummary("web", "nginx:alpine", null, [], ["API_TOKEN"], 0)])
            };
            var server = CreateServer(new ScriptedDriver());

            var result = await WinContainers.Service.Mcp.WincontainerTools.ComposeUp(
                "demo",
                null,
                service,
                server,
                CancellationToken.None);

            result.Should().Contain("elicitation_unsupported");
            service.ReviewCalls.Should().Be(1);
            service.ApplyCalls.Should().BeEmpty();
            result.Should().NotContain("compose-secret");
        }
        finally
        {
            McpDestructiveConfirmationPolicy.SetEnabled(originalPolicy);
        }
    }

    [Fact]
    public async Task ComposePs_IsReadOnlyAndDoesNotAcceptInlineComposeInput()
    {
        var service = new StubComposeProjectService
        {
            Status = new ComposeProjectStatus(
                "demo",
                "hash",
                [new ComposeServiceStatus("web", "stopped")])
        };

        var result = await WinContainers.Service.Mcp.WincontainerTools.ComposePs(
            "demo",
            service,
            CancellationToken.None);

        result.Should().Contain("stopped");
        service.StatusCalls.Should().Be(1);
        service.ApplyCalls.Should().BeEmpty();
    }

    /// <summary>A minimal <see cref="McpServer"/> implementation that only needs to provide
    /// an <see cref="IServiceProvider"/> for the resource handlers.</summary>
    private sealed class FakeMcpServer : McpServer
    {
        public FakeMcpServer(IServiceProvider services)
        {
            Services = services;
        }

        public override ClientCapabilities? ClientCapabilities => null;
        public override Implementation ClientInfo => new() { Name = "fake", Version = "0" };
        public override McpServerOptions ServerOptions => new();
        public override IServiceProvider Services { get; }
        public override string? SessionId => null;
        public override string? NegotiatedProtocolVersion => "2025-06-18";
        [Obsolete]
        public override LoggingLevel? LoggingLevel => null;

        public override Task RunAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public override Task<JsonRpcResponse> SendRequestAsync(JsonRpcRequest request, CancellationToken cancellationToken = default) => Task.FromResult<JsonRpcResponse>(null!);
        public override Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public override IAsyncDisposable RegisterNotificationHandler(string method, Func<JsonRpcNotification, CancellationToken, ValueTask> handler) => null!;
        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubComposeProjectService : IComposeProjectService
    {
        public ComposeReview? Review { get; init; }
        public ComposeProjectStatus? Status { get; init; }
        public IReadOnlyList<ComposeProjectStatus> Statuses { get; init; } = [];
        public int ReviewCalls { get; private set; }
        public int StatusCalls { get; private set; }
        public int ListStatusCalls { get; private set; }
        public List<(string Project, ComposeOperation Operation, string? Token)> ApplyCalls { get; } = [];

        public Task<ComposeImportResult> ImportAsync(ComposeImportRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ComposeReview?> ReviewAsync(string projectName, CancellationToken ct = default)
        {
            ReviewCalls++;
            return Task.FromResult(Review);
        }

        public Task<ComposeReview?> ReviewAsync(string projectName, IReadOnlyList<string> profiles, CancellationToken ct = default)
        {
            ReviewCalls++;
            return Task.FromResult(Review);
        }

        public Task<ComposeReconciliationPlan?> PlanAsync(string projectName, ComposeOperation operation, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ComposeApplyOutcome> ApplyAsync(string projectName, ComposeOperation operation, string? reviewToken, CancellationToken ct = default)
        {
            ApplyCalls.Add((projectName, operation, reviewToken));
            return Task.FromResult(new ComposeApplyOutcome
            {
                ProjectName = projectName,
                Operation = operation,
                Success = true
            });
        }

        public Task<ComposeApplyOutcome> ApplyAsync(string projectName, ComposeOperation operation, string? reviewToken, IReadOnlyList<string> profiles, CancellationToken ct = default)
        {
            ApplyCalls.Add((projectName, operation, reviewToken));
            return Task.FromResult(new ComposeApplyOutcome
            {
                ProjectName = projectName,
                Operation = operation,
                Success = true
            });
        }

        public Task<ComposeApplyOutcome> StopAsync(string projectName, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ComposeApplyOutcome> RemoveAsync(string projectName, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ComposeProjectStatus?> GetStatusAsync(string projectName, CancellationToken ct = default)
        {
            StatusCalls++;
            return Task.FromResult(Status);
        }

        public Task<IReadOnlyList<ComposeProjectStatus>> ListStatusAsync(CancellationToken ct = default)
        {
            ListStatusCalls++;
            return Task.FromResult(Statuses);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"wincontainers-skills-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
