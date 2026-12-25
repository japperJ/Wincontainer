using System.Text.Json;
using FluentAssertions;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime;
using WinContainers.Runtime.Compose;

namespace WinContainers.Tests.Unit.Compose;

/// <summary>
/// Ownership, external-resource, collision-preflight, and safe-cleanup semantics for Compose
/// Projects, exercised through the Runtime review/apply façade with a recording driver.
/// </summary>
public sealed class ComposeOwnershipRemovalTests : IDisposable
{
    private const string SecretValue = "ownership-unit-secret-do-not-leak";

    private const string ExternalResourcesYaml = """
        name: demo
        services:
          web:
            image: nginx:alpine
            container_name: demo-web
            volumes:
              - shared:/data
              - local:/var/lib/web
            networks:
              - shared_net
            environment:
              API_TOKEN: ownership-unit-secret-do-not-leak
        networks:
          shared_net:
            external: true
        volumes:
          shared:
            external: true
          local: {}
        """;

    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory,
        "compose-ownership-tests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task ApplyUp_ExternalNetworkAndVolume_AreReferencedByDeclaredNameAndNeverCreatedOrPrefixed()
    {
        var harness = new Harness(_directory);
        harness.Driver.SeedNetwork("shared_net");
        harness.Driver.SeedVolume("shared");
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(ExternalResourcesYaml));

        imported.Review.Rows.Should().NotContain(row => row.Outcome == ComposeReviewOutcome.Blocked);

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeTrue(outcome.Message);
        harness.Driver.NetworkCreates.Should().BeEmpty();
        harness.Driver.VolumeCreates.Should().ContainSingle().Subject.Name.Should().Be("demo_local");
        harness.Driver.VolumeCreates.Should().NotContain(call => call.Name == "shared" || call.Name == "demo_shared");

        var run = harness.Driver.RunSpecs.Should().ContainSingle().Subject;
        run.Network.Should().Be("shared_net");
        run.Volumes.Should().Contain("shared:/data");
        run.Volumes.Should().Contain("demo_local:/var/lib/web");
        run.Volumes.Should().NotContain(entry => entry.StartsWith("demo_shared:", StringComparison.Ordinal));

        var stored = harness.Store.Get("demo")!;
        stored.Desired.Networks["shared_net"].External.Should().BeTrue();
        stored.Desired.Volumes["shared"].External.Should().BeTrue();
        stored.Applied!.CreatedNetworks.Should().BeEmpty();
        stored.Applied.CreatedVolumes.Should().Equal("demo_local");

        var outcomeJson = JsonSerializer.Serialize(outcome);
        outcomeJson.Should().NotContain(SecretValue);

        var downReview = await harness.Service.ReviewAsync("demo", ComposeOperation.Down, Array.Empty<string>());
        var down = await harness.Service.ApplyAsync("demo", ComposeOperation.Down, downReview!.ReviewToken);
        down.Success.Should().BeTrue(down.Message);
        harness.Driver.RemovedNetworks.Should().BeEmpty();
        harness.Driver.RemovedVolumes.Should().BeEmpty();
        harness.Driver.RemainingNetworks.Should().Contain("shared_net");
        harness.Driver.RemainingVolumes.Should().Contain(["shared", "demo_local"]);
    }

    [Fact]
    public async Task ApplyUpAndRemove_ExternalResourcesWithNameOverride_UseRuntimeNamesAndStayProtected()
    {
        const string yaml = """
            name: override
            services:
              web:
                image: nginx:alpine
                container_name: override-web
                volumes:
                  - data:/data
                  - shared:/shared
                networks:
                  - backend
            networks:
              backend:
                external: true
                name: shared-backend
            volumes:
              data: {}
              shared:
                external: true
                name: shared-data
            """;
        var harness = new Harness(_directory);
        harness.Driver.SeedNetwork("shared-backend");
        harness.Driver.SeedVolume("shared-data");

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        imported.Review.Rows.Should().NotContain(row => row.Outcome == ComposeReviewOutcome.Blocked);
        var up = await harness.Service.ApplyAsync("override", ComposeOperation.Up, imported.Review.ReviewToken);

        up.Success.Should().BeTrue(up.Message);
        harness.Driver.NetworkCreates.Should().BeEmpty();
        harness.Driver.VolumeCreates.Select(call => call.Name).Should().Equal("override_data");
        var run = harness.Driver.RunSpecs.Should().ContainSingle().Subject;
        run.Network.Should().Be("shared-backend");
        run.Volumes.Should().Contain("override_data:/data");
        run.Volumes.Should().Contain("shared-data:/shared");

        var downReview = await harness.Service.ReviewAsync("override", ComposeOperation.Down, Array.Empty<string>());
        var down = await harness.Service.ApplyAsync("override", ComposeOperation.Down, downReview!.ReviewToken);
        down.Success.Should().BeTrue(down.Message);
        harness.Driver.RemovedNetworks.Should().BeEmpty();
        harness.Driver.RemainingNetworks.Should().Contain("shared-backend");
        harness.Driver.RemainingVolumes.Should().Contain(["shared-data", "override_data"]);

        var remove = await harness.Service.RemoveAsync("override");
        remove.Success.Should().BeTrue(remove.Message);
        harness.Driver.RemovedVolumes.Should().Equal("override_data");
        harness.Driver.RemainingNetworks.Should().Contain("shared-backend");
        harness.Driver.RemainingVolumes.Should().Contain("shared-data");
    }

    [Fact]
    public async Task ReviewAndApplyUp_ContainerNameCollisionWithUnownedOrOtherProjectContainer_IsBlockedWithoutMutation()
    {
        var harness = new Harness(_directory);
        harness.Driver.SeedContainer("id-unowned", "web-fixed");
        harness.Driver.SeedContainer("id-other", "api-fixed", project: "other", service: "api");
        const string yaml = """
            name: demo
            services:
              web:
                image: nginx:alpine
                container_name: web-fixed
                environment:
                  API_TOKEN: ownership-unit-secret-do-not-leak
              api:
                image: nginx:alpine
                container_name: api-fixed
            """;

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));

        imported.Review.HasBlockers.Should().BeTrue();
        imported.Review.Rows.Where(row => row.Setting == "container_name" && row.Outcome == ComposeReviewOutcome.Blocked)
            .Select(row => row.Service)
            .Should().BeEquivalentTo(["web", "api"]);
        JsonSerializer.Serialize(imported.Review).Should().NotContain(SecretValue);
        harness.Driver.MutatingCalls.Should().BeEmpty();

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("container_name_conflict");
        outcome.Message.Should().NotContain(SecretValue);
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Driver.NetworkCreates.Should().BeEmpty();
        harness.Driver.VolumeCreates.Should().BeEmpty();
        harness.Driver.RunSpecs.Should().BeEmpty();
        JsonSerializer.Serialize(outcome).Should().NotContain(SecretValue);
    }

    [Fact]
    public async Task DownAsync_NeverDeletesVolumesOrNetworksOwnedByAnotherProjectUnownedOrExternal()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(AlphaYaml));
        var up = await harness.Service.ApplyAsync("alpha", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);

        await SeedForeignResourcesAsync(harness);

        var downReview = await harness.Service.ReviewAsync("alpha", ComposeOperation.Down, Array.Empty<string>());
        var down = await harness.Service.ApplyAsync("alpha", ComposeOperation.Down, downReview!.ReviewToken);

        down.Success.Should().BeTrue(down.Message);
        harness.Driver.RemovedContainers.Should().BeEquivalentTo(["id-alpha-web", "id-alpha-proxy"]);
        harness.Driver.RemovedNetworks.Should().Equal("alpha_default");
        harness.Driver.RemovedVolumes.Should().BeEmpty();
        harness.Driver.RemainingNetworks.Should().Contain(["shared_net", "beta_default", "unowned_network"]);
        harness.Driver.RemainingVolumes.Should().Contain(["alpha_data", "shared", "beta_data", "unowned_volume"]);
        harness.Store.Get("alpha").Should().NotBeNull();
        harness.Store.Get("alpha")!.Applied!.CreatedVolumes.Should().Contain("alpha_data");

        var remove = await harness.Service.RemoveAsync("alpha");

        remove.Success.Should().BeTrue(remove.Message);
        remove.Operation.Should().Be(ComposeOperation.Remove);
        harness.Driver.RemovedVolumes.Should().Equal("alpha_data");
        harness.Driver.RemainingNetworks.Should().Contain(["shared_net", "beta_default", "unowned_network"]);
        harness.Driver.RemainingVolumes.Should().Contain(["shared", "beta_data", "unowned_volume"]);
        harness.Store.Get("alpha").Should().BeNull();
        JsonSerializer.Serialize(remove).Should().NotContain(SecretValue);
    }

    [Fact]
    public async Task RemoveAsync_FromRunningProject_RemovesProjectContainersNetworksAndVolumesOnly()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(AlphaYaml));
        var up = await harness.Service.ApplyAsync("alpha", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        await SeedForeignResourcesAsync(harness);

        var remove = await harness.Service.RemoveAsync("alpha");

        remove.Success.Should().BeTrue(remove.Message);
        harness.Driver.RemovedContainers.Should().BeEquivalentTo(["id-alpha-web", "id-alpha-proxy"]);
        harness.Driver.RemovedNetworks.Should().Equal("alpha_default");
        harness.Driver.RemovedVolumes.Should().Equal("alpha_data");
        harness.Driver.RemainingNetworks.Should().Contain(["shared_net", "beta_default", "unowned_network"]);
        harness.Driver.RemainingVolumes.Should().Contain(["shared", "beta_data", "unowned_volume"]);
        harness.Store.Get("alpha").Should().BeNull();
    }

    [Fact]
    public async Task StopDownAndRemove_WhenDesiredConfigurationIsBlocked_SucceedFromOwnershipLabels()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(AlphaYaml));
        var up = await harness.Service.ApplyAsync("alpha", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        await SeedForeignResourcesAsync(harness);

        var blocked = await harness.Service.ImportAsync(new ComposeImportRequest(AlphaBlockedYaml));
        blocked.Review.HasBlockers.Should().BeTrue();

        var stop = await harness.Service.StopAsync("alpha");
        stop.Success.Should().BeTrue(stop.Message);
        stop.Operation.Should().Be(ComposeOperation.Stop);
        harness.Driver.StoppedContainers.Should().BeEquivalentTo(["id-alpha-web", "id-alpha-proxy"]);

        // A blocked configuration must remain cleanable even with a stale/invalid token.
        var down = await harness.Service.ApplyAsync("alpha", ComposeOperation.Down, "stale-token");
        down.Success.Should().BeTrue(down.Message);
        harness.Driver.RemovedContainers.Should().Contain(["id-alpha-web", "id-alpha-proxy"]);
        harness.Driver.RemovedNetworks.Should().Equal("alpha_default");
        harness.Driver.RemovedVolumes.Should().BeEmpty();
        harness.Driver.RemainingVolumes.Should().Contain("alpha_data");

        var remove = await harness.Service.RemoveAsync("alpha");
        remove.Success.Should().BeTrue(remove.Message);
        harness.Driver.RemovedVolumes.Should().Equal("alpha_data");
        harness.Driver.RemainingNetworks.Should().Contain(["shared_net", "beta_default", "unowned_network"]);
        harness.Driver.RemainingVolumes.Should().Contain(["shared", "beta_data", "unowned_volume"]);
        harness.Store.Get("alpha").Should().BeNull();
    }

    [Fact]
    public async Task DownAndRemove_WhenReparseFails_SucceedFromOwnershipLabels()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(AlphaYaml));
        var up = await harness.Service.ApplyAsync("alpha", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);

        var reparse = () => harness.Service.ImportAsync(new ComposeImportRequest("services:\n  web:\n    image: [unterminated"));
        await reparse.Should().ThrowAsync<ComposeParseException>();
        harness.Store.Get("alpha")!.Applied.Should().NotBeNull();

        var downReview = await harness.Service.ReviewAsync("alpha", ComposeOperation.Down, Array.Empty<string>());
        var down = await harness.Service.ApplyAsync("alpha", ComposeOperation.Down, downReview!.ReviewToken);
        down.Success.Should().BeTrue(down.Message);
        harness.Driver.RemovedContainers.Should().BeEquivalentTo(["id-alpha-web", "id-alpha-proxy"]);
        harness.Driver.RemovedNetworks.Should().Equal("alpha_default");
        harness.Driver.RemainingVolumes.Should().Contain("alpha_data");

        var remove = await harness.Service.RemoveAsync("alpha");
        remove.Success.Should().BeTrue(remove.Message);
        harness.Driver.RemovedVolumes.Should().Equal("alpha_data");
        harness.Store.Get("alpha").Should().BeNull();
    }

    [Fact]
    public async Task DownAndRemove_WithoutSavedProject_UseOwnershipLabelsAndIgnoreUnownedResources()
    {
        var harness = new Harness(_directory);
        harness.Driver.SeedContainer("id-orphan", "orphan-web", project: "orphan", service: "web");
        harness.Driver.SeedNetwork("orphan_default", project: "orphan", resource: "network");
        harness.Driver.SeedVolume("orphan_data", project: "orphan", resource: "volume");
        harness.Driver.SeedNetwork("unowned_network");
        harness.Driver.SeedVolume("unowned_volume");

        var down = await harness.Service.ApplyAsync("orphan", ComposeOperation.Down, null);

        down.Success.Should().BeTrue(down.Message);
        harness.Driver.RemovedContainers.Should().Equal("id-orphan");
        harness.Driver.RemovedNetworks.Should().Equal("orphan_default");
        harness.Driver.RemovedVolumes.Should().BeEmpty();
        harness.Driver.RemainingVolumes.Should().Contain(["orphan_data", "unowned_volume"]);
        harness.Driver.RemainingNetworks.Should().Contain("unowned_network");

        var remove = await harness.Service.RemoveAsync("orphan");
        remove.Success.Should().BeTrue(remove.Message);
        harness.Driver.RemovedVolumes.Should().Equal("orphan_data");
        harness.Driver.RemainingVolumes.Should().Contain("unowned_volume");
        harness.Driver.RemainingNetworks.Should().Contain("unowned_network");
    }

    [Fact]
    public async Task RemoveAndDown_NeverDeleteUnlabeledResourcesMerelyMatchingDesiredNames()
    {
        const string yaml = """
            name: demo
            services:
              web:
                image: nginx:alpine
                container_name: demo-web
                volumes:
                  - data:/data
            volumes:
              data: {}
            """;
        var harness = new Harness(_directory);
        harness.Driver.SeedNetwork("demo_default");
        harness.Driver.SeedVolume("demo_data");
        await harness.Service.ImportAsync(new ComposeImportRequest(yaml));

        var removeBeforeUp = await harness.Service.RemoveAsync("demo");
        removeBeforeUp.Success.Should().BeTrue(removeBeforeUp.Message);
        harness.Driver.RemovedNetworks.Should().BeEmpty();
        harness.Driver.RemovedVolumes.Should().BeEmpty();
        harness.Driver.RemainingNetworks.Should().Contain("demo_default");
        harness.Driver.RemainingVolumes.Should().Contain("demo_data");

        var reimported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, reimported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        harness.Driver.NetworkCreates.Should().BeEmpty();
        harness.Driver.VolumeCreates.Should().BeEmpty();
        var applied = harness.Store.Get("demo")!.Applied!;
        applied.CreatedNetworks.Should().BeEmpty();
        applied.CreatedVolumes.Should().BeEmpty();

        var downReview = await harness.Service.ReviewAsync("demo", ComposeOperation.Down, Array.Empty<string>());
        var down = await harness.Service.ApplyAsync("demo", ComposeOperation.Down, downReview!.ReviewToken);
        down.Success.Should().BeTrue(down.Message);
        harness.Driver.RemovedNetworks.Should().BeEmpty();
        harness.Driver.RemovedVolumes.Should().BeEmpty();
        harness.Driver.RemainingNetworks.Should().Contain("demo_default");
        harness.Driver.RemainingVolumes.Should().Contain("demo_data");
    }

    [Fact]
    public async Task GetStatus_DoesNotClaimUnownedContainerByExpectedName()
    {
        var harness = new Harness(_directory);
        await harness.Service.ImportAsync(new ComposeImportRequest(AlphaYaml));
        harness.Driver.SeedContainer("unowned-id", "alpha-web");

        var status = await harness.Service.GetStatusAsync("alpha");

        status.Should().NotBeNull();
        status!.Services.Single(service => service.Service == "web").State.Should().Be("missing");
    }

    [Fact]
    public async Task DownAndRemove_WhenContainerRemovalFails_ReportRetainedResourcesHonestly()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(AlphaYaml));
        var up = await harness.Service.ApplyAsync("alpha", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        await SeedForeignResourcesAsync(harness);

        var review = await harness.Service.ReviewAsync("alpha", ComposeOperation.Down, Array.Empty<string>());
        harness.Driver.RemoveContainerError = "wslc error (1): removal denied";
        var down = await harness.Service.ApplyAsync("alpha", ComposeOperation.Down, review!.ReviewToken);

        down.Success.Should().BeFalse();
        down.RetainedResources.Should().Contain("container:alpha-web");
        down.RetainedResources.Should().Contain("container:alpha-proxy");
        down.RetainedResources.Should().Contain("network:alpha_default");
        down.RetainedResources.Should().Contain("volume:alpha_data");
        down.RetainedResources.Should().NotContain(entry => entry.Contains("shared", StringComparison.Ordinal));
        down.RetainedResources.Should().NotContain(entry => entry.Contains("beta", StringComparison.Ordinal));
        harness.Driver.RemovedNetworks.Should().BeEmpty();

        var remove = await harness.Service.RemoveAsync("alpha");
        remove.Success.Should().BeFalse();
        remove.RetainedResources.Should().Contain("container:alpha-web");
        remove.RetainedResources.Should().Contain("container:alpha-proxy");
        remove.RetainedResources.Should().Contain("network:alpha_default");
        remove.RetainedResources.Should().Contain("volume:alpha_data");
        harness.Driver.RemovedVolumes.Should().BeEmpty();
    }

    [Fact]
    public async Task Remove_WhenNetworkRemovalFails_ReportsRemainingNetworkAndVolumes()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(AlphaYaml));
        var up = await harness.Service.ApplyAsync("alpha", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        await SeedForeignResourcesAsync(harness);
        harness.Driver.RemoveNetworkError = "wslc error (1): network busy";

        var remove = await harness.Service.RemoveAsync("alpha");

        remove.Success.Should().BeFalse();
        remove.RetainedResources.Should().Contain("network:alpha_default");
        remove.RetainedResources.Should().Contain("volume:alpha_data");
        remove.RetainedResources.Should().NotContain(entry => entry.Contains("shared", StringComparison.Ordinal));
        remove.RetainedResources.Should().NotContain(entry => entry.Contains("beta", StringComparison.Ordinal));
        harness.Driver.RemovedVolumes.Should().BeEmpty();
        harness.Store.Get("alpha").Should().NotBeNull();
    }

    [Fact]
    public async Task StopAsync_WhenRuntimeFails_RedactsSecretsFromOutcome()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(AlphaYaml));
        var up = await harness.Service.ApplyAsync("alpha", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        harness.Driver.StopContainerError = $"wslc error (1): failed with {SecretValue}";

        var stop = await harness.Service.StopAsync("alpha");

        stop.Success.Should().BeFalse();
        stop.FailureReason.Should().Be("runtime_error");
        stop.Message.Should().NotContain(SecretValue);
        JsonSerializer.Serialize(stop).Should().NotContain(SecretValue);
    }

    private static async Task SeedForeignResourcesAsync(Harness harness)
    {
        // Even if external resources somehow carry matching labels, external declarations
        // must win and protect them from deletion.
        harness.Driver.SeedNetwork("shared_net", project: "alpha", resource: "network");
        harness.Driver.SeedVolume("shared", project: "alpha", resource: "volume");
        harness.Driver.SeedNetwork("unowned_network");
        harness.Driver.SeedVolume("unowned_volume");

        var beta = await harness.Service.ImportAsync(new ComposeImportRequest(BetaYaml));
        var betaUp = await harness.Service.ApplyAsync("beta", ComposeOperation.Up, beta.Review.ReviewToken);
        betaUp.Success.Should().BeTrue(betaUp.Message);
    }

    private const string BetaYaml = """
        name: beta
        services:
          web:
            image: nginx:alpine
            container_name: beta-web
            volumes:
              - data:/data
        """;

    private const string AlphaYaml = """
        name: alpha
        services:
          web:
            image: nginx:alpine
            container_name: alpha-web
            volumes:
              - data:/data
              - shared:/shared
            environment:
              API_TOKEN: ownership-unit-secret-do-not-leak
          proxy:
            image: nginx:alpine
            container_name: alpha-proxy
            networks:
              - shared_net
        networks:
          shared_net:
            external: true
        volumes:
          data: {}
          shared:
            external: true
        """;

    private const string AlphaBlockedYaml = """
        name: alpha
        services:
          web:
            image: nginx:alpine
            container_name: alpha-web
            privileged: true
            volumes:
              - data:/data
              - shared:/shared
            environment:
              API_TOKEN: ownership-unit-secret-do-not-leak
          proxy:
            image: nginx:alpine
            container_name: alpha-proxy
            privileged: true
            networks:
              - shared_net
        networks:
          shared_net:
            external: true
        volumes:
          data: {}
          shared:
            external: true
        """;

    private sealed class Harness
    {
        public Harness(string directory)
        {
            Protector = new RecordingProtector();
            Store = new ComposeProjectStore(directory, Protector);
            Clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));
            Driver = new RecordingDriver();
            var reviewStore = new ComposeReviewStore(Clock);
            Service = new ComposeProjectService(Store, reviewStore, Driver, Clock, new ImageBuildService(Driver));
        }

        public RecordingProtector Protector { get; }
        public ComposeProjectStore Store { get; }
        public ManualTimeProvider Clock { get; }
        public RecordingDriver Driver { get; }
        public ComposeProjectService Service { get; }
    }

    private sealed class RecordingProtector : IContainerConfigProtector
    {
        public string ProtectionScheme => "test-protector";
        public string Protect(string plaintext) =>
            "protected:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plaintext));
        public string Unprotect(string protectedValue) =>
            System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue["protected:".Length..]));
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed record ResourceCreateCall(string Name, IReadOnlyDictionary<string, string> Labels);

    private sealed class FakeContainer
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
        public string Status { get; set; } = "Up 1 minute";
        public IReadOnlyDictionary<string, string> Labels { get; init; } = new Dictionary<string, string>();
    }

    private sealed class RecordingDriver : IWslcDriver
    {
        public Task<WinContainers.Core.ImageBuildExecutionResult> BuildImageAsync(WinContainers.Core.ImageBuildRequest request, CancellationToken ct) =>
            Task.FromResult(new WinContainers.Core.ImageBuildExecutionResult(0, "build output", string.Empty, false));

        private readonly List<FakeContainer> _containers = [];
        private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _networks = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _volumes = new(StringComparer.Ordinal);

        public List<string> AllCalls { get; } = [];
        public List<string> MutatingCalls { get; } = [];
        public List<ResourceCreateCall> NetworkCreates { get; } = [];
        public List<ResourceCreateCall> VolumeCreates { get; } = [];
        public List<ContainerRunSpec> RunSpecs { get; } = [];
        public List<string> PulledImages { get; } = [];
        public List<string> StoppedContainers { get; } = [];
        public List<string> RemovedContainers { get; } = [];
        public List<string> RemovedNetworks { get; } = [];
        public List<string> RemovedVolumes { get; } = [];
        public string? RunContainerError { get; set; }
        public string? GetNetworksError { get; set; }
        public string? GetVolumesError { get; set; }
        public string? StopContainerError { get; set; }
        public string? RemoveContainerError { get; set; }
        public string? RemoveNetworkError { get; set; }
        public string? RemoveVolumeError { get; set; }
        public string ImagesJson { get; set; } = "[]";
        public IReadOnlyCollection<string> RemainingNetworks => _networks.Keys;
        public IReadOnlyCollection<string> RemainingVolumes => _volumes.Keys;

        public void SeedContainer(
            string id,
            string name,
            string? project = null,
            string? service = null,
            bool managed = true,
            string status = "Up 1 minute")
        {
            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            if (project is not null)
            {
                labels[ComposeLabels.Project] = project;
                labels[ComposeLabels.Managed] = managed ? "true" : "false";
                labels[ComposeLabels.Service] = service ?? name;
            }

            _containers.Add(new FakeContainer
            {
                Id = id,
                Name = name,
                Status = status,
                Labels = labels
            });
        }

        public void SeedNetwork(string name, string? project = null, string? resource = "network") =>
            _networks[name] = BuildLabels(project, resource);

        public void SeedVolume(string name, string? project = null, string? resource = "volume") =>
            _volumes[name] = BuildLabels(project, resource);

        private static IReadOnlyDictionary<string, string> BuildLabels(string? project, string? resource)
        {
            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            if (project is not null)
            {
                labels[ComposeLabels.Project] = project;
                labels[ComposeLabels.Managed] = "true";
                if (resource is not null)
                    labels[ComposeLabels.Resource] = resource;
            }

            return labels;
        }

        public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);
        public Task<string> GetVersionAsync(CancellationToken ct) => Task.FromResult("wslc 3.0.5.0");
        public Task<WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) => Task.FromResult(WslcCapabilities.AllSupported());

        public Task<string> GetContainersAsync(CancellationToken ct)
        {
            AllCalls.Add("ps");
            var json = JsonSerializer.Serialize(_containers.Select(container => new
            {
                ID = container.Id,
                Names = container.Name,
                Status = container.Status,
                Labels = string.Join(",", container.Labels.Select(pair => $"{pair.Key}={pair.Value}"))
            }));
            return Task.FromResult(json);
        }

        public Task<string> StartContainerAsync(string id, CancellationToken ct)
        {
            MutatingCalls.Add($"start {id}");
            var container = _containers.FirstOrDefault(item => item.Id == id);
            if (container is not null)
                container.Status = "Up 1 minute";
            return Task.FromResult("ok");
        }

        public Task<string> StopContainerAsync(string id, CancellationToken ct)
        {
            MutatingCalls.Add($"stop {id}");
            StoppedContainers.Add(id);
            if (StopContainerError is not null)
                return Task.FromResult(StopContainerError);
            var container = _containers.FirstOrDefault(item => item.Id == id || item.Name == id);
            if (container is not null)
                container.Status = "Exited (0) 1 second ago";
            return Task.FromResult("ok");
        }

        public Task<string> RestartContainerAsync(string id, CancellationToken ct)
        {
            MutatingCalls.Add($"restart {id}");
            var container = _containers.FirstOrDefault(item => item.Id == id || item.Name == id);
            if (container is not null)
                container.Status = "Up 1 minute";
            return Task.FromResult("ok");
        }

        public Task<string> RenameContainerAsync(string id, string name, CancellationToken ct) => Task.FromResult("ok");

        public Task<string> RemoveContainerAsync(string id, bool force = false, CancellationToken ct = default)
        {
            MutatingCalls.Add($"rm {id}");
            RemovedContainers.Add(id);
            if (RemoveContainerError is not null)
                return Task.FromResult(RemoveContainerError);
            _containers.RemoveAll(container =>
                string.Equals(container.Id, id, StringComparison.Ordinal)
                || string.Equals(container.Name, id, StringComparison.Ordinal));
            return Task.FromResult("ok");
        }

        public Task<string> InspectContainerAsync(string id, CancellationToken ct) => Task.FromResult("{}");
        public Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct) => Task.FromResult("");
        public Task<string> GetImagesAsync(CancellationToken ct) { AllCalls.Add("images"); return Task.FromResult(ImagesJson); }

        public Task<string> PullImageAsync(string image, CancellationToken ct)
        {
            MutatingCalls.Add($"pull {image}");
            PulledImages.Add(image);
            return Task.FromResult($"pulled {image}");
        }

        public Task<string> LoadImageAsync(string? tarPath, string? tarData, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RemoveImageAsync(string id, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> InspectImageAsync(string id, CancellationToken ct) => Task.FromResult("{}");
        public Task<ImageIdentityEvidence> GetImageIdentityAsync(string image, CancellationToken ct) =>
            Task.FromResult(new ImageIdentityEvidence(image, ImageId: image));

        public Task<string> GetVolumesAsync(CancellationToken ct)
        {
            AllCalls.Add("volumes");
            if (GetVolumesError is not null)
                return Task.FromResult(GetVolumesError);
            var json = JsonSerializer.Serialize(_volumes.Select(pair => new
            {
                Name = pair.Key,
                Labels = string.Join(",", pair.Value.Select(label => $"{label.Key}={label.Value}"))
            }));
            return Task.FromResult(json);
        }

        public Task<string> CreateVolumeAsync(string name, CancellationToken ct) =>
            CreateVolumeAsync(name, new Dictionary<string, string>(), ct);

        public Task<string> CreateVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct)
        {
            MutatingCalls.Add($"volume {name}");
            VolumeCreates.Add(new ResourceCreateCall(name, labels));
            _volumes[name] = labels;
            return Task.FromResult($"created {name}");
        }

        public Task<string> RemoveVolumeAsync(string name, CancellationToken ct)
        {
            MutatingCalls.Add($"rm-volume {name}");
            RemovedVolumes.Add(name);
            if (RemoveVolumeError is not null)
                return Task.FromResult(RemoveVolumeError);
            _volumes.Remove(name);
            return Task.FromResult("ok");
        }

        public Task<string> InspectVolumeAsync(string name, CancellationToken ct) => Task.FromResult("{}");

        public Task<string> GetNetworksAsync(CancellationToken ct)
        {
            AllCalls.Add("networks");
            if (GetNetworksError is not null)
                return Task.FromResult(GetNetworksError);
            var json = JsonSerializer.Serialize(_networks.Select(pair => new
            {
                Name = pair.Key,
                Labels = string.Join(",", pair.Value.Select(label => $"{label.Key}={label.Value}"))
            }));
            return Task.FromResult(json);
        }

        public Task<string> InspectNetworkAsync(string name, CancellationToken ct) => Task.FromResult("[]");

        public Task<string> CreateNetworkAsync(string name, CancellationToken ct) =>
            CreateNetworkAsync(name, new Dictionary<string, string>(), ct);

        public Task<string> CreateNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct)
        {
            MutatingCalls.Add($"network {name}");
            NetworkCreates.Add(new ResourceCreateCall(name, labels));
            _networks[name] = labels;
            return Task.FromResult($"created {name}");
        }

        public Task<string> RemoveNetworkAsync(string name, CancellationToken ct)
        {
            MutatingCalls.Add($"rm-network {name}");
            RemovedNetworks.Add(name);
            if (RemoveNetworkError is not null)
                return Task.FromResult(RemoveNetworkError);
            _networks.Remove(name);
            return Task.FromResult("ok");
        }

        public Task<string> StopContainerAsync(string id, string? signal, int? timeoutSeconds, CancellationToken ct) => StopContainerAsync(id, ct);


        public Task<string> ConnectNetworkAsync(string network, string container, IReadOnlyList<string>? aliases, CancellationToken ct) =>

            Task.FromResult(string.Empty);


        public Task<string> AddHostEntryAsync(string container, string hostname, string ip, CancellationToken ct) =>

            Task.FromResult(string.Empty);


        public Task<string> RunContainerAsync(string image, string? name = null, IEnumerable<string>? ports = null, IEnumerable<string>? volumes = null, IEnumerable<string>? env = null, CancellationToken ct = default, string? network = null, string? entrypoint = null, string? command = null) =>
            RunContainerAsync(new ContainerRunSpec
            {
                Image = image,
                Name = name,
                Ports = ports?.ToList() ?? [],
                Volumes = volumes?.ToList() ?? [],
                Environment = env?.ToList() ?? [],
                Network = network,
                Entrypoint = entrypoint,
                Command = command
            }, ct);

        public Task<string> RunContainerAsync(ContainerRunSpec spec, CancellationToken ct)
        {
            MutatingCalls.Add($"run {spec.Image}");
            RunSpecs.Add(spec);
            if (RunContainerError is not null)
                return Task.FromResult(RunContainerError);

            var id = $"id-{spec.Name ?? spec.Image}".Replace(':', '-');
            _containers.Add(new FakeContainer
            {
                Id = id,
                Name = spec.Name ?? id,
                Labels = spec.Labels
            });
            return Task.FromResult(id);
        }

        public Task<string> ExecCommandAsync(string id, string command, CancellationToken ct = default) => Task.FromResult("ok");
        public Task<string> ExecShellAsync(string id, string shellCommand, string? shell = null, CancellationToken ct = default) => Task.FromResult("ok");
    }
}

