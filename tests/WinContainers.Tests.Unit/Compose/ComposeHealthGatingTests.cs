using System.Text.Json;
using FluentAssertions;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime;
using WinContainers.Runtime.Compose;
using WinContainers.Runtime.Models;

namespace WinContainers.Tests.Unit.Compose;

public sealed class ComposeHealthGatingTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory,
        "compose-health-gating-tests",
        Guid.NewGuid().ToString("N"));

    public ComposeHealthGatingTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void Plan_OrdersServicesByDependenciesInsteadOfServiceName()
    {
        var cache = Service("cache");
        var db = Service("db", dependsOn: new Dictionary<string, string> { ["cache"] = "service_started" });
        var api = Service("api", dependsOn: new Dictionary<string, string> { ["db"] = "service_started" });
        var desired = Desired(api, db, cache);

        var plan = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Up,
            Desired = desired
        });

        plan.Entries.Select(entry => entry.Service).Should().Equal("cache", "db", "api");
    }

    [Fact]
    public async Task ApplyUp_ServiceHealthyWaitsBeforeCreatingDependent()
    {
        var harness = new Harness(_directory);
        harness.Driver.SetHealth("id-demo_db", "starting");
        harness.Scheduler.OnDelay = _ => harness.Driver.SetHealth("id-demo_db", "healthy");
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest("""
            name: demo
            services:
              db:
                image: postgres:16
                healthcheck:
                  test: [CMD-SHELL, "pg_isready"]
                  interval: 1s
                  retries: 2
              api:
                image: nginx:alpine
                depends_on:
                  db:
                    condition: service_healthy
            """));

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeTrue(outcome.Message);
        harness.Driver.RunNames.Should().Equal("demo_db", "demo_api");
        harness.Scheduler.DelayCount.Should().BeGreaterThan(0);
        harness.Events.Should().ContainInOrder("run:demo_db", "inspect:id-demo_db", "run:demo_api");
    }

    [Fact]
    public async Task ApplyUp_HealthTimeoutLeavesPriorResourcesAndDoesNotCreateDependent()
    {
        var harness = new Harness(_directory);
        harness.Driver.SetHealth("id-demo_db", "starting");
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest("""
            name: demo
            services:
              db:
                image: postgres:16
                healthcheck:
                  test: [CMD-SHELL, "pg_isready"]
                  interval: 1s
                  retries: 1
              api:
                image: nginx:alpine
                depends_on:
                  db:
                    condition: service_healthy
            """));

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("dependency_timeout");
        outcome.Services.Should().Contain(entry => entry.Service == "db" && entry.Status == "created");
        outcome.Services.Should().Contain(entry => entry.Service == "api" && entry.Action == "wait" && entry.Status == "failed");
        outcome.RetainedResources.Should().Contain("container:demo_db");
        harness.Driver.RunNames.Should().Equal("demo_db");
        harness.Driver.RemovedContainers.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyUp_RetryReconcilesRetainedDependencyWithoutRollback()
    {
        var harness = new Harness(_directory);
        harness.Driver.SetHealth("id-demo_db", "starting");
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest("""
            name: demo
            services:
              db:
                image: postgres:16
                healthcheck:
                  test: [CMD-SHELL, "pg_isready"]
                  interval: 1s
                  retries: 1
              api:
                image: nginx:alpine
                depends_on:
                  db:
                    condition: service_healthy
            """));

        var first = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        first.Success.Should().BeFalse();
        harness.Driver.SetHealth("id-demo_db", "healthy");

        var retryReview = await harness.Service.ReviewAsync("demo");
        var second = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, retryReview!.ReviewToken);

        second.Success.Should().BeTrue(second.Message);
        harness.Driver.RunNames.Should().Equal("demo_db", "demo_api");
        harness.Driver.RemovedContainers.Should().BeEmpty();
        second.Services.Should().Contain(entry => entry.Service == "db" && entry.Action == "kept");
        second.Services.Should().Contain(entry => entry.Service == "api" && entry.Action == "created");
    }

    [Fact]
    public async Task ApplyUp_ServiceCompletedSuccessfullyWaitsForZeroExit()
    {
        var harness = new Harness(_directory);
        harness.Driver.SetExit("id-demo_worker", null, "running");
        harness.Scheduler.OnDelay = _ => harness.Driver.SetExit("id-demo_worker", 0, "exited");
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest("""
            name: demo
            services:
              worker:
                image: alpine:latest
              api:
                image: nginx:alpine
                depends_on:
                  worker:
                    condition: service_completed_successfully
            """));

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeTrue(outcome.Message);
        harness.Driver.RunNames.Should().Equal("demo_worker", "demo_api");
        harness.Scheduler.DelayCount.Should().BeGreaterThan(0);
    }

    private static ComposeServiceConfig Service(
        string name,
        IReadOnlyDictionary<string, string>? dependsOn = null) => new()
    {
        Name = name,
        Image = "nginx:alpine",
        DependsOn = dependsOn ?? new Dictionary<string, string>(StringComparer.Ordinal)
    };

    private static ComposeDesiredConfiguration Desired(params ComposeServiceConfig[] services)
    {
        var desired = new ComposeDesiredConfiguration
        {
            ProjectName = "demo",
            Services = services.ToDictionary(service => service.Name, StringComparer.Ordinal)
        };
        return desired with { ConfigHash = ComposeConfigurationHasher.Compute(desired) };
    }

    private sealed class Harness
    {
        public Harness(string directory)
        {
            Clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));
            Driver = new RecordingDriver();
            Scheduler = new AdvancingScheduler(Clock);
            var protector = new TestProtector();
            Store = new ComposeProjectStore(directory, protector);
            Service = new ComposeProjectService(
                Store,
                new ComposeReviewStore(Clock),
                Driver,
                Clock,
                new ImageBuildService(Driver),
                Scheduler,
                new ComposeDependencyWaitOptions
                {
                    MaximumWait = TimeSpan.FromSeconds(4),
                    PollInterval = TimeSpan.FromSeconds(1),
                    FixedGrace = TimeSpan.FromSeconds(1)
                });
        }

        public ManualTimeProvider Clock { get; }
        public RecordingDriver Driver { get; }
        public AdvancingScheduler Scheduler { get; }
        public ComposeProjectStore Store { get; }
        public ComposeProjectService Service { get; }
        public List<string> Events => Driver.Events;
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan amount) => _now += amount;
    }

    private sealed class AdvancingScheduler(ManualTimeProvider clock) : IComposeWaitScheduler
    {
        public int DelayCount { get; private set; }
        public Action<TimeSpan>? OnDelay { get; set; }

        public Task DelayAsync(TimeSpan delay, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            DelayCount++;
            clock.Advance(delay);
            OnDelay?.Invoke(delay);
            return Task.CompletedTask;
        }
    }

    private sealed class TestProtector : IContainerConfigProtector
    {
        public string ProtectionScheme => "test";
        public string Protect(string plaintext) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plaintext));
        public string Unprotect(string protectedValue) => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue));
    }

    private sealed class RecordingDriver : IWslcDriver
    {
        public Task<WinContainers.Core.ImageBuildExecutionResult> BuildImageAsync(WinContainers.Core.ImageBuildRequest request, CancellationToken ct) =>
            Task.FromResult(new WinContainers.Core.ImageBuildExecutionResult(0, "build output", string.Empty, false));

        private readonly Dictionary<string, (string Health, int? ExitCode, string Status)> _states = new(StringComparer.Ordinal);
        private readonly List<(string Id, string Name, string Image, IReadOnlyDictionary<string, string> Labels)> _containers = [];

        public List<string> Events { get; } = [];
        public List<string> RunNames { get; } = [];
        public List<string> RemovedContainers { get; } = [];

        public void SetHealth(string id, string health) =>
            _states[id] = (health, null, "running");

        public void SetExit(string id, int? exitCode, string status) =>
            _states[id] = (string.Empty, exitCode, status);

        public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);
        public Task<string> GetVersionAsync(CancellationToken ct) => Task.FromResult("wslc 3.0.5.0");
        public Task<WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) => Task.FromResult(WslcCapabilities.AllSupported());

        public Task<string> GetContainersAsync(CancellationToken ct)
        {
            Events.Add("ps");
            return Task.FromResult(JsonSerializer.Serialize(_containers.Select(container => new
            {
                ID = container.Id,
                Names = container.Name,
                Image = container.Image,
                Status = _states.TryGetValue(container.Id, out var state) && state.Status == "exited"
                    ? "Exited (0)"
                    : "Up 1 minute",
                Labels = string.Join(",", container.Labels.Select(pair => $"{pair.Key}={pair.Value}"))
            })));
        }

        public Task<string> StartContainerAsync(string id, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> StopContainerAsync(string id, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RestartContainerAsync(string id, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RenameContainerAsync(string id, string name, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RemoveContainerAsync(string id, bool force = false, CancellationToken ct = default)
        {
            RemovedContainers.Add(id);
            _containers.RemoveAll(container => container.Id == id);
            return Task.FromResult("ok");
        }

        public Task<string> InspectContainerAsync(string id, CancellationToken ct)
        {
            Events.Add("inspect:" + id);
            var state = _states.GetValueOrDefault(id, ("", null, "running"));
            var health = string.IsNullOrWhiteSpace(state.Health) ? "" : $",\"Health\":{{\"Status\":\"{state.Health}\"}}";
            var exit = state.ExitCode.HasValue ? $",\"ExitCode\":{state.ExitCode.Value}" : "";
            return Task.FromResult($"{{\"State\":{{\"Status\":\"{state.Status}\"{health}{exit}}}}}");
        }

        public Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> GetImagesAsync(CancellationToken ct) => Task.FromResult("[]");
        public Task<string> PullImageAsync(string image, CancellationToken ct) => Task.FromResult("pulled");
        public Task<string> LoadImageAsync(string? tarPath, string? tarData, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RemoveImageAsync(string id, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> InspectImageAsync(string id, CancellationToken ct) => Task.FromResult("{}");
        public Task<ImageIdentityEvidence> GetImageIdentityAsync(string image, CancellationToken ct) =>
            Task.FromResult(new ImageIdentityEvidence(image, ImageId: "sha256:" + image));
        public Task<string> GetVolumesAsync(CancellationToken ct) => Task.FromResult("[]");
        public Task<string> CreateVolumeAsync(string name, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> CreateVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RemoveVolumeAsync(string name, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> InspectVolumeAsync(string name, CancellationToken ct) => Task.FromResult("{}");
        public Task<string> GetNetworksAsync(CancellationToken ct) => Task.FromResult("[]");
        public Task<string> InspectNetworkAsync(string name, CancellationToken ct) => Task.FromResult("[]");
        public Task<string> CreateNetworkAsync(string name, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> CreateNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RemoveNetworkAsync(string name, CancellationToken ct) => Task.FromResult("ok");

        public Task<string> StopContainerAsync(string id, string? signal, int? timeoutSeconds, CancellationToken ct) => StopContainerAsync(id, ct);


        public Task<string> ConnectNetworkAsync(string network, string container, IReadOnlyList<string>? aliases, CancellationToken ct) =>

            Task.FromResult(string.Empty);


        public Task<string> AddHostEntryAsync(string container, string hostname, string ip, CancellationToken ct) =>

            Task.FromResult(string.Empty);


        public Task<string> RunContainerAsync(string image, string? name = null, IEnumerable<string>? ports = null, IEnumerable<string>? volumes = null, IEnumerable<string>? env = null, CancellationToken ct = default, string? network = null, string? entrypoint = null, string? command = null) =>
            RunContainerAsync(new ContainerRunSpec { Image = image, Name = name }, ct);

        public Task<string> RunContainerAsync(ContainerRunSpec spec, CancellationToken ct)
        {
            var name = spec.Name ?? spec.Image;
            var id = "id-" + name;
            Events.Add("run:" + name);
            RunNames.Add(name);
            _containers.Add((id, name, spec.Image, spec.Labels));
            if (!_states.ContainsKey(id))
                _states[id] = (string.Empty, null, "running");
            return Task.FromResult(id);
        }

        public Task<string> ExecCommandAsync(string id, string command, CancellationToken ct = default) => Task.FromResult("ok");
        public Task<string> ExecShellAsync(string id, string shellCommand, string? shell = null, CancellationToken ct = default) => Task.FromResult("ok");
    }
}

