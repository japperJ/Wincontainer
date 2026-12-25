using System.Text;
using System.Text.Json;
using FluentAssertions;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime;
using WinContainers.Runtime.Compose;

namespace WinContainers.Tests.Unit.Compose;

/// <summary>
/// Drives reconciliation, lifecycle semantics, preflight, restart, persistence, and the plan
/// cap through the single Compose review/apply façade with a temp store, recording fake
/// driver, and controllable clock.
/// </summary>
public sealed class ComposeLifecycleTests : IDisposable
{
    private const string SecretValue = "lifecycle-secret-do-not-leak";
    private const string VolumeTarget = "/srv/private-volume-target";
    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory,
        "compose-lifecycle-tests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task ApplyUp_ReconcilesKeepStartRecreateAndCreate()
    {
        var harness = new Harness(_directory);
        var initialYaml = BuildYaml(
            ("web", "nginx:alpine", "demo-web", "old-web"),
            ("worker", "nginx:alpine", "demo-worker", "worker"),
            ("cache", "redis:7", "demo-cache", "old-cache"),
            ("db", "postgres:16", "demo-db", "db"));
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(initialYaml));
        var firstUp = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        firstUp.Success.Should().BeTrue(firstUp.Message);
        harness.Driver.NetworkCreates.Should().ContainSingle();
        harness.Driver.RunSpecs.Should().HaveCount(4);

        var oldSnapshots = harness.Store.Get("demo")!.Applied!.Services;
        var webFingerprint = oldSnapshots["web"].Fingerprint;
        webFingerprint.Should().NotBeNullOrWhiteSpace();

        harness.Driver.SetContainerStatus("demo-worker", "Exited (0) 2 minutes ago");
        harness.Driver.RemoveContainerDirectly("demo-db");
        harness.Driver.ClearCalls();

        var updatedYaml = BuildYaml(
            ("web", "nginx:alpine", "demo-web", "old-web"),
            ("worker", "nginx:alpine", "demo-worker", "worker"),
            ("cache", "redis:7", "demo-cache", "new-cache-secret"),
            ("db", "postgres:16", "demo-db", "db"));
        var reimported = await harness.Service.ImportAsync(new ComposeImportRequest(updatedYaml));

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, reimported.Review.ReviewToken);

        outcome.Success.Should().BeTrue(outcome.Message);
        ActionFor(outcome, "web").Should().Be("kept");
        ActionFor(outcome, "worker").Should().Be("started");
        ActionFor(outcome, "cache").Should().Be("recreated");
        ActionFor(outcome, "db").Should().Be("created");

        harness.Driver.StartedContainers.Should().Contain("id-demo-worker");
        harness.Driver.RemovedContainers.Should().Contain("id-demo-cache");
        harness.Driver.RemovedContainers.Should().NotContain("id-demo-web");
        harness.Driver.RemovedContainers.Should().NotContain("id-demo-worker");
        harness.Driver.RunSpecs.Select(spec => spec.Name).Should().BeEquivalentTo("demo-cache", "demo-db");
        harness.Driver.NetworkCreates.Should().BeEmpty();
        harness.Driver.VolumeCreates.Should().BeEmpty();
        harness.Driver.PulledImages.Should().BeEmpty();

        var updatedSnapshots = harness.Store.Get("demo")!.Applied!.Services;
        updatedSnapshots["web"].Fingerprint.Should().Be(webFingerprint);
        updatedSnapshots["cache"].Fingerprint.Should().NotBe(oldSnapshots["cache"].Fingerprint);
        updatedSnapshots["cache"].ImageIdentity.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task ApplyUp_ProjectsTypedServiceSettingsAndPostStartMemberships()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: demo
            services:
              api:
                image: nginx:alpine
                container_name: demo-api
                ports:
                  - target: 8080
                    published: 18080
                    host_ip: 127.0.0.1
                    protocol: udp
                volumes:
                  - data:/var/lib/data:ro
                tmpfs:
                  - /run:rw
                dns: [1.1.1.1]
                dns_search: [example.test]
                dns_opt: [ndots:2]
                extra_hosts:
                  gateway.local: 172.18.0.1
                labels:
                  com.example.role: api
                restart: always
                stop_grace_period: 1500ms
                stop_signal: SIGINT
                deploy:
                  resources:
                    limits:
                      cpus: "0.50"
                      memory: 256M
                      pids: 64
                healthcheck:
                  test: [CMD-SHELL, wget -qO- http://localhost:8080/health]
                  interval: 10s
                  timeout: 2s
                  retries: 3
                networks:
                  frontend:
                    aliases: [api, public-api]
                  backend:
                    aliases: [internal-api]
            networks:
              frontend: {}
              backend: {}
            volumes:
              data: {}
            """;

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        imported.Review.HasBlockers.Should().BeFalse();

        var reloaded = new ComposeProjectStore(_directory, harness.Protector).Get("demo")!;
        var reloadedService = reloaded.Desired.Services["api"];
        reloadedService.Networks.Keys.Should().BeEquivalentTo("frontend", "backend");
        reloadedService.ExtraHosts["gateway.local"].Should().Be("172.18.0.1");
        reloadedService.Labels["com.example.role"].Should().Be("api");
        reloadedService.DeployResources!.PidsLimit.Should().Be(64);
        reloadedService.Volumes.Should().ContainSingle(volume => volume.IsNamedVolume);

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeTrue(outcome.Message);
        var spec = harness.Driver.RunSpecs.Should().ContainSingle().Which;
        spec.Ports.Should().ContainSingle().Which.Should().Be("127.0.0.1:18080:8080/udp");
        spec.Volumes.Should().ContainSingle().Which.Should().Be("demo_data:/var/lib/data:ro");
        spec.Tmpfs.Should().ContainSingle().Which.Should().Be("/run:rw");
        spec.Dns.Should().Equal("1.1.1.1");
        spec.DnsSearch.Should().Equal("example.test");
        spec.DnsOptions.Should().Equal("ndots:2");
        spec.Labels.Should().Contain(new KeyValuePair<string, string>("com.example.role", "api"));
        spec.RestartPolicy.Should().Be("always");
        spec.StopSignal.Should().Be("SIGINT");
        spec.StopTimeoutSeconds.Should().Be(2);
        spec.CpuLimit.Should().Be("0.50");
        spec.MemoryLimit.Should().Be("256M");
        spec.PidsLimit.Should().Be(64);
        spec.Healthcheck.Should().NotBeNull();
        spec.Network.Should().Be("demo_backend");
        spec.NetworkAliases.Should().Equal("api", "internal-api");
        harness.Driver.NetworkConnections.Should().ContainSingle(call =>
            call.Network == "demo_frontend"
            && call.Container == "id-demo-api"
            && call.Aliases.SequenceEqual(new[] { "api", "public-api" }));
        harness.Driver.HostEntries.Should().ContainSingle(call =>
            call.Container == "id-demo-api"
            && call.Hostname == "gateway.local"
            && call.Ip == "172.18.0.1");
    }

    [Fact]
    public async Task AppliedSnapshotFingerprints_PersistAndDriveClassificationAfterReload()
    {
        var harness = new Harness(_directory);
        var initialYaml = BuildYaml(
            ("web", "nginx:alpine", "demo-web", "web"),
            ("cache", "redis:7", "demo-cache", "old-cache"));
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(initialYaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);

        File.ReadAllText(harness.Store.GetFilePath()).Should().Contain("fingerprint");
        File.ReadAllText(harness.Store.GetFilePath()).Should().Contain("imageIdentity");

        var reloadedStore = new ComposeProjectStore(_directory, harness.Protector);
        var reloadedService = new ComposeProjectService(
            reloadedStore,
            new ComposeReviewStore(harness.Clock),
            harness.Driver,
            harness.Clock,
            new ImageBuildService(harness.Driver));
        var reloaded = reloadedStore.Get("demo")!;
        reloaded.Applied!.Services["web"].Fingerprint.Should().NotBeNullOrWhiteSpace();
        reloaded.Applied.Services["web"].ImageIdentity.Should().NotBeNullOrWhiteSpace();

        harness.Driver.ClearCalls();
        var changedYaml = BuildYaml(
            ("web", "nginx:alpine", "demo-web", "web"),
            ("cache", "redis:7", "demo-cache", "new-cache"));
        var reimported = await reloadedService.ImportAsync(new ComposeImportRequest(changedYaml));
        var outcome = await reloadedService.ApplyAsync("demo", ComposeOperation.Up, reimported.Review.ReviewToken);

        outcome.Success.Should().BeTrue(outcome.Message);
        ActionFor(outcome, "web").Should().Be("kept");
        ActionFor(outcome, "cache").Should().Be("recreated");
        harness.Driver.RemovedContainers.Should().Contain("id-demo-cache");
        harness.Driver.RemovedContainers.Should().NotContain("id-demo-web");
    }

    [Fact]
    public async Task Restart_StopsAndStartsAppliedSnapshotIgnoringPendingEditsWithoutRebuild()
    {
        var harness = new Harness(_directory);
        var initialYaml = BuildYaml(("web", "nginx:alpine", "demo-web", "old-value"));
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(initialYaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        var appliedBefore = harness.Store.Get("demo")!.Applied!;

        harness.Driver.ClearCalls();
        var pendingYaml = BuildYaml(("web", "nginx:1.27", "demo-web", SecretValue));
        var reimported = await harness.Service.ImportAsync(new ComposeImportRequest(pendingYaml));
        var appliedAfterImport = harness.Store.Get("demo")!.Applied!;
        appliedAfterImport.Services["web"].Image.Should().Be("nginx:alpine");
        appliedAfterImport.Services["web"].Fingerprint.Should().Be(appliedBefore.Services["web"].Fingerprint);

        var plan = await harness.Service.PlanAsync("demo", ComposeOperation.Restart);
        plan.Should().NotBeNull();
        plan!.Entries.Should().ContainSingle(entry => entry.Action == ComposeServiceAction.Restart);
        JsonSerializer.Serialize(plan).Should().NotContain(SecretValue);

        var restartReview = await harness.Service.ReviewAsync("demo", ComposeOperation.Restart, Array.Empty<string>());
        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Restart, restartReview!.ReviewToken);

        outcome.Success.Should().BeTrue(outcome.Message);
        ActionFor(outcome, "web").Should().Be("restarted");
        harness.Driver.RestartedContainers.Should().Equal("id-demo-web");
        harness.Driver.StartedContainers.Should().BeEmpty();
        harness.Driver.StoppedContainers.Should().BeEmpty();
        harness.Driver.RemovedContainers.Should().BeEmpty();
        harness.Driver.RunSpecs.Should().BeEmpty();
        harness.Driver.PulledImages.Should().BeEmpty();
        harness.Driver.NetworkCreates.Should().BeEmpty();
        harness.Driver.VolumeCreates.Should().BeEmpty();

        var stored = harness.Store.Get("demo")!;
        stored.Desired.Services["web"].Image.Should().Be("nginx:1.27");
        stored.Desired.Services["web"].Environment["GREETING"].Should().Be(SecretValue);
        stored.Applied!.Services["web"].Image.Should().Be("nginx:alpine");
        stored.Applied.Services["web"].Fingerprint.Should().Be(appliedBefore.Services["web"].Fingerprint);
        stored.Applied.Services["web"].ImageIdentity.Should().Be(appliedBefore.Services["web"].ImageIdentity);
        JsonSerializer.Serialize(outcome).Should().NotContain(SecretValue);
    }

    [Fact]
    public async Task ApplyUp_ImageIdentityChangeRecreatesOnlyAffectedService()
    {
        var harness = new Harness(_directory);
        var yaml = BuildYaml(
            ("web", "nginx:alpine", "demo-web", "web"),
            ("cache", "redis:7", "demo-cache", "cache"));
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        var oldWebIdentity = harness.Store.Get("demo")!.Applied!.Services["web"].ImageIdentity;
        oldWebIdentity.Should().NotBeNullOrWhiteSpace();

        harness.Driver.ImageIdentities["nginx:alpine"] = "sha256:changed-digest";
        harness.Driver.ClearCalls();
        var review = await harness.Service.ReviewAsync("demo");
        review!.Plan.Should().NotBeNull();
        review.Plan!.Entries.Single(entry => entry.Service == "web").Action.Should().Be(ComposeServiceAction.Recreate);
        review.Plan.Entries.Single(entry => entry.Service == "cache").Action.Should().Be(ComposeServiceAction.Keep);

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, review.ReviewToken);

        outcome.Success.Should().BeTrue(outcome.Message);
        ActionFor(outcome, "web").Should().Be("recreated");
        ActionFor(outcome, "cache").Should().Be("kept");
        harness.Driver.RemovedContainers.Should().Contain("id-demo-web");
        harness.Driver.RemovedContainers.Should().NotContain("id-demo-cache");
        harness.Driver.RunSpecs.Select(spec => spec.Name).Should().Equal("demo-web");
        harness.Driver.PulledImages.Should().BeEmpty();
        harness.Store.Get("demo")!.Applied!.Services["web"].ImageIdentity.Should().Be("sha256:changed-digest");
    }

    [Fact]
    public async Task ApplyUp_BuildsBuildBackedServicesInDependencyOrderBeforeAnyRuntimeMutation()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: buildorder
            services:
              api:
                build:
                  context: .
                  dockerfile: Dockerfile
                  args:
                    API_TOKEN: order-sensitive-value
                container_name: buildorder-api
                depends_on:
                  - db
                volumes:
                  - data:/data
              db:
                build: .
                container_name: buildorder-db
            volumes:
              data: {}
            """;
        var composePath = CreateBuildProject(yaml);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml, SourcePath: composePath));
        imported.Review.CanApply.Should().BeTrue();

        harness.Driver.ClearCalls();
        var outcome = await harness.Service.ApplyAsync("buildorder", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeTrue(outcome.Message);
        harness.Driver.BuildRequests.Select(request => request.Tag).Should().Equal("buildorder-db", "buildorder-api");
        var apiRequest = harness.Driver.BuildRequests.Single(request => request.Tag == "buildorder-api");
        apiRequest.BuildArgs!["API_TOKEN"].Should().Be("order-sensitive-value");
        apiRequest.ContextPath.Should().Be(Path.GetFullPath(Path.GetDirectoryName(composePath)!));
        apiRequest.Dockerfile.Should().Be(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(composePath)!, "Dockerfile")));
        harness.Driver.PulledImages.Should().NotContain("buildorder-db").And.NotContain("buildorder-api");

        var calls = harness.Driver.AllCalls;
        var lastBuild = calls.FindLastIndex(call => call.StartsWith("build:", StringComparison.Ordinal));
        lastBuild.Should().BeGreaterThanOrEqualTo(0);
        var firstResourceMutation = calls.FindIndex(call =>
            call.StartsWith("network-create", StringComparison.Ordinal)
            || call.StartsWith("volume-create", StringComparison.Ordinal)
            || call.StartsWith("run", StringComparison.Ordinal)
            || call.StartsWith("rm", StringComparison.Ordinal)
            || call.StartsWith("start", StringComparison.Ordinal)
            || call.StartsWith("stop", StringComparison.Ordinal)
            || call.StartsWith("restart", StringComparison.Ordinal));
        firstResourceMutation.Should().BeGreaterThan(lastBuild);
        ActionFor(outcome, "db").Should().Be("created");
        ActionFor(outcome, "api").Should().Be("created");
        harness.Driver.RunSpecs.Select(spec => spec.Name).Should().Equal("buildorder-db", "buildorder-api");
    }

    [Fact]
    public async Task ApplyUp_BuildBackedService_RecreatesOnlyWhenBuiltImageIdentityOrDesiredConfigurationChanges()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: buildid
            services:
              web:
                build: .
                container_name: buildid-web
              cache:
                image: redis:7
                container_name: buildid-cache
            """;
        var composePath = CreateBuildProject(yaml);
        harness.Driver.ImageIdentities["buildid-web"] = "sha256:web-v1";
        harness.Driver.ImageIdentities["redis:7"] = "sha256:cache-v1";
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml, SourcePath: composePath));
        var firstUp = await harness.Service.ApplyAsync("buildid", ComposeOperation.Up, imported.Review.ReviewToken);

        firstUp.Success.Should().BeTrue(firstUp.Message);
        harness.Driver.BuildRequests.Should().ContainSingle(request => request.Tag == "buildid-web");
        harness.Store.Get("buildid")!.Applied!.Services["web"].ImageIdentity.Should().Be("sha256:web-v1");

        harness.Driver.ClearCalls();
        var secondReview = await harness.Service.ReviewAsync("buildid");
        var secondUp = await harness.Service.ApplyAsync("buildid", ComposeOperation.Up, secondReview!.ReviewToken);

        secondUp.Success.Should().BeTrue(secondUp.Message);
        ActionFor(secondUp, "web").Should().Be("kept");
        ActionFor(secondUp, "cache").Should().Be("kept");
        harness.Driver.BuildRequests.Should().ContainSingle(request => request.Tag == "buildid-web");
        harness.Driver.RemovedContainers.Should().BeEmpty();
        harness.Driver.RunSpecs.Should().BeEmpty();

        harness.Driver.ClearCalls();
        harness.Driver.BuildHandler = request =>
        {
            if (request.Tag == "buildid-web")
                harness.Driver.ImageIdentities["buildid-web"] = "sha256:web-v2";
            return Task.FromResult(new ImageBuildExecutionResult(0, "built v2", string.Empty, false));
        };
        var thirdReview = await harness.Service.ReviewAsync("buildid");
        var thirdUp = await harness.Service.ApplyAsync("buildid", ComposeOperation.Up, thirdReview!.ReviewToken);

        thirdUp.Success.Should().BeTrue(thirdUp.Message);
        ActionFor(thirdUp, "web").Should().Be("recreated");
        ActionFor(thirdUp, "cache").Should().Be("kept");
        harness.Driver.RemovedContainers.Should().Contain("id-buildid-web");
        harness.Driver.RemovedContainers.Should().NotContain("id-buildid-cache");
        harness.Driver.RunSpecs.Select(spec => spec.Name).Should().Equal("buildid-web");
        harness.Store.Get("buildid")!.Applied!.Services["web"].ImageIdentity.Should().Be("sha256:web-v2");

        harness.Driver.ClearCalls();
        harness.Driver.BuildHandler = null;
        const string changedYaml = """
            name: buildid
            services:
              web:
                build:
                  context: .
                  args:
                    MODE: changed
                container_name: buildid-web
              cache:
                image: redis:7
                container_name: buildid-cache
            """;
        var changedImport = await harness.Service.ImportAsync(new ComposeImportRequest(changedYaml, SourcePath: composePath));
        var fourthUp = await harness.Service.ApplyAsync("buildid", ComposeOperation.Up, changedImport.Review.ReviewToken);

        fourthUp.Success.Should().BeTrue(fourthUp.Message);
        ActionFor(fourthUp, "web").Should().Be("recreated");
        ActionFor(fourthUp, "cache").Should().Be("kept");
        harness.Driver.RemovedContainers.Should().Contain("id-buildid-web");
        harness.Driver.RunSpecs.Select(spec => spec.Name).Should().Equal("buildid-web");
    }

    [Fact]
    public async Task ApplyUp_BuildFailure_AbortsWithoutMutation_RedactsOutput_MarksRemainingNotCreated_AndRetryReconciles()
    {
        var harness = new Harness(_directory);
        const string buildSecret = "build-failure-secret-token";
        const string yaml = """
            name: buildfail
            services:
              db:
                build:
                  context: .
                  args:
                    DB_PASSWORD: "build-failure-secret-token"
                container_name: buildfail-db
              api:
                image: nginx:alpine
                container_name: buildfail-api
                depends_on:
                  - db
            """;
        var composePath = CreateBuildProject(yaml);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml, SourcePath: composePath));
        var firstUp = await harness.Service.ApplyAsync("buildfail", ComposeOperation.Up, imported.Review.ReviewToken);
        firstUp.Success.Should().BeTrue(firstUp.Message);
        var appliedBefore = harness.Store.Get("buildfail")!.Applied!;
        var dbFingerprint = appliedBefore.Services["db"].Fingerprint;
        var dbIdentity = appliedBefore.Services["db"].ImageIdentity;

        harness.Driver.ClearCalls();
        harness.Driver.BuildHandler = _ => Task.FromResult(new ImageBuildExecutionResult(
            1,
            "step 1 ok",
            $"RUN failed with DB_PASSWORD={buildSecret}",
            false));
        var review = await harness.Service.ReviewAsync("buildfail");
        var failed = await harness.Service.ApplyAsync("buildfail", ComposeOperation.Up, review!.ReviewToken);

        failed.Success.Should().BeFalse();
        failed.FailureReason.Should().Be(ImageBuildFailureKinds.BuildFailed);
        failed.FailureKind.Should().Be(ImageBuildFailureKinds.BuildFailed);
        failed.Message.Should().Contain("***").And.NotContain(buildSecret);
        var failedService = failed.Services.Should().ContainSingle(entry => entry.Service == "db").Subject;
        failedService.Action.Should().Be("build");
        failedService.Status.Should().Be("failed");
        failedService.FailureKind.Should().Be(ImageBuildFailureKinds.BuildFailed);
        failedService.Error.Should().Contain("***").And.NotContain(buildSecret);
        failed.Services.Should().ContainSingle(entry =>
            entry.Service == "api"
            && entry.Status == "not_created");
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Driver.RemovedContainers.Should().BeEmpty();
        harness.Driver.RunSpecs.Should().BeEmpty();
        harness.Driver.NetworkCreates.Should().BeEmpty();
        harness.Driver.VolumeCreates.Should().BeEmpty();
        harness.Driver.ContainerNames.Should().Contain("buildfail-db").And.Contain("buildfail-api");
        JsonSerializer.Serialize(failed).Should().NotContain(buildSecret);

        var appliedAfter = harness.Store.Get("buildfail")!.Applied!;
        appliedAfter.Services["db"].Fingerprint.Should().Be(dbFingerprint);
        appliedAfter.Services["db"].ImageIdentity.Should().Be(dbIdentity);

        harness.Driver.ClearCalls();
        harness.Driver.BuildHandler = null;
        var retryReview = await harness.Service.ReviewAsync("buildfail");
        var retried = await harness.Service.ApplyAsync("buildfail", ComposeOperation.Up, retryReview!.ReviewToken);

        retried.Success.Should().BeTrue(retried.Message);
        ActionFor(retried, "db").Should().Be("kept");
        ActionFor(retried, "api").Should().Be("kept");
        harness.Driver.BuildRequests.Should().ContainSingle(request => request.Tag == "buildfail-db");
        harness.Driver.RemovedContainers.Should().BeEmpty();
        harness.Driver.RunSpecs.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyUp_BuildFailureOnFreshProject_CreatesNothing_AndRetryReconcilesEverything()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: buildfresh
            services:
              db:
                build: .
                container_name: buildfresh-db
                volumes:
                  - data:/data
              api:
                image: nginx:alpine
                container_name: buildfresh-api
                depends_on:
                  - db
            volumes:
              data: {}
            """;
        var composePath = CreateBuildProject(yaml);
        harness.Driver.BuildHandler = _ => Task.FromResult(new ImageBuildExecutionResult(
            1,
            string.Empty,
            "build failed: Dockerfile syntax error",
            false));
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml, SourcePath: composePath));
        var failed = await harness.Service.ApplyAsync("buildfresh", ComposeOperation.Up, imported.Review.ReviewToken);

        failed.Success.Should().BeFalse();
        failed.FailureReason.Should().Be(ImageBuildFailureKinds.BuildFailed);
        failed.Services.Should().ContainSingle(entry =>
            entry.Service == "db" && entry.Action == "build" && entry.Status == "failed");
        failed.Services.Should().ContainSingle(entry =>
            entry.Service == "api" && entry.Status == "not_created");
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Driver.NetworkCreates.Should().BeEmpty();
        harness.Driver.VolumeCreates.Should().BeEmpty();
        harness.Driver.RunSpecs.Should().BeEmpty();
        harness.Driver.RemainingNetworks.Should().BeEmpty();
        harness.Driver.RemainingVolumes.Should().BeEmpty();
        harness.Driver.ContainerNames.Should().BeEmpty();
        harness.Store.Get("buildfresh")!.Applied.Should().BeNull();

        harness.Driver.ClearCalls();
        harness.Driver.BuildHandler = null;
        var retryReview = await harness.Service.ReviewAsync("buildfresh");
        var retried = await harness.Service.ApplyAsync("buildfresh", ComposeOperation.Up, retryReview!.ReviewToken);

        retried.Success.Should().BeTrue(retried.Message);
        harness.Driver.BuildRequests.Should().ContainSingle(request => request.Tag == "buildfresh-db");
        harness.Driver.NetworkCreates.Should().ContainSingle(call => call.Name == "buildfresh_default");
        harness.Driver.VolumeCreates.Should().ContainSingle(call => call.Name == "buildfresh_data");
        harness.Driver.RunSpecs.Select(spec => spec.Name).Should().Equal("buildfresh-db", "buildfresh-api");
        ActionFor(retried, "db").Should().Be("created");
        ActionFor(retried, "api").Should().Be("created");
        harness.Store.Get("buildfresh")!.Applied.Should().NotBeNull();
    }

    [Fact]
    public async Task ApplyUp_BuildPolicyDenial_ClassifiesPolicyBlockedWithGuidanceAndRedactsArguments()
    {
        var harness = new Harness(_directory);
        const string buildSecret = "policy-build-secret-token";
        const string yaml = """
            name: buildpolicy
            services:
              web:
                build:
                  context: .
                  args:
                    TOKEN: "policy-build-secret-token"
                container_name: buildpolicy-web
            """;
        var composePath = CreateBuildProject(yaml);
        harness.Driver.BuildHandler = _ => Task.FromResult(new ImageBuildExecutionResult(
            1,
            $"pulling base image with TOKEN={buildSecret}",
            "WSLC_E_REGISTRY_BLOCKED_BY_POLICY: base image registry denied by policy",
            false));
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml, SourcePath: composePath));
        var failed = await harness.Service.ApplyAsync("buildpolicy", ComposeOperation.Up, imported.Review.ReviewToken);

        failed.Success.Should().BeFalse();
        failed.FailureReason.Should().Be(ImageBuildFailureKinds.PolicyBlocked);
        failed.FailureKind.Should().Be(ImageBuildFailureKinds.PolicyBlocked);
        var failedService = failed.Services.Should().ContainSingle(entry => entry.Service == "web").Subject;
        failedService.Action.Should().Be("build");
        failedService.Status.Should().Be("failed");
        failedService.FailureKind.Should().Be(ImageBuildFailureKinds.PolicyBlocked);
        failedService.Error.Should().Contain("WSLContainerRegistryAllowlist");
        failedService.Error.Should().Contain("***");
        failedService.Error.Should().NotContain(buildSecret);
        failed.Message.Should().NotContain(buildSecret);
        JsonSerializer.Serialize(failed).Should().NotContain(buildSecret);
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Driver.ContainerNames.Should().BeEmpty();
        harness.Driver.RemainingNetworks.Should().BeEmpty();
        harness.Driver.RemainingVolumes.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyUp_BuiltImageIdentityLookupFailure_AbortsHonestlyWithoutMutationOrRecreate()
    {
        var harness = new Harness(_directory);
        const string buildSecret = "identity-secret-token";
        const string yaml = """
            name: buildidentityfail
            services:
              web:
                build:
                  context: .
                  args:
                    TOKEN: "identity-secret-token"
                container_name: buildidentityfail-web
            """;
        var composePath = CreateBuildProject(yaml);
        harness.Driver.ImageIdentities["buildidentityfail-web"] = "sha256:identity-v1";
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml, SourcePath: composePath));
        var firstUp = await harness.Service.ApplyAsync("buildidentityfail", ComposeOperation.Up, imported.Review.ReviewToken);
        firstUp.Success.Should().BeTrue(firstUp.Message);
        harness.Store.Get("buildidentityfail")!.Applied!.Services["web"].ImageIdentity.Should().Be("sha256:identity-v1");

        harness.Driver.ClearCalls();
        harness.Driver.BuildHandler = _ =>
        {
            harness.Driver.ImageIdentities["buildidentityfail-web"] = "sha256:identity-v2";
            harness.Driver.ImageIdentityErrors["buildidentityfail-web"] =
                $"wslc error (1): inspect failed with TOKEN={buildSecret}";
            return Task.FromResult(new ImageBuildExecutionResult(0, "built v2", string.Empty, false));
        };
        var review = await harness.Service.ReviewAsync("buildidentityfail");
        var failed = await harness.Service.ApplyAsync("buildidentityfail", ComposeOperation.Up, review!.ReviewToken);

        failed.Success.Should().BeFalse();
        failed.FailureReason.Should().Be("runtime_error");
        failed.Message.Should().Contain("identity").And.NotContain(buildSecret);
        var failedService = failed.Services.Should().ContainSingle(entry => entry.Service == "web").Subject;
        failedService.Action.Should().Be("build");
        failedService.Status.Should().Be("failed");
        failedService.Error.Should().Contain("identity").And.NotContain(buildSecret);
        JsonSerializer.Serialize(failed).Should().NotContain(buildSecret);
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Driver.RemovedContainers.Should().BeEmpty();
        harness.Driver.RunSpecs.Should().BeEmpty();
        harness.Store.Get("buildidentityfail")!.Applied!.Services["web"].ImageIdentity.Should().Be("sha256:identity-v1");
    }

    [Fact]
    public async Task PlanExceedingInstanceCapIsRejectedCleanly()
    {
        var harness = new Harness(_directory);
        var yaml = BuildYaml(Enumerable.Range(0, ComposeReconciliationPlanner.MaxPlanEntries + 1)
            .Select(index => ($"svc{index:D4}", "nginx:alpine", $"demo-svc{index:D4}", "value"))
            .ToArray());
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));

        imported.Review.HasBlockers.Should().BeTrue();
        imported.Review.Plan.Should().NotBeNull();
        imported.Review.Plan!.CanApply.Should().BeFalse();
        imported.Review.Plan.PreflightIssues.Should().Contain(issue =>
            issue.Code == ComposeReconciliationPlanner.InstanceLimitExceededCode);

        harness.Driver.ClearCalls();
        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be(ComposeReconciliationPlanner.InstanceLimitExceededCode);
        harness.Driver.AllCalls.Should().BeEmpty();
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyUp_PreflightFailureBlocksAllDestructiveSteps()
    {
        var harness = new Harness(_directory);
        var initialYaml = BuildYaml(
            ("web", "nginx:alpine", "demo-web", "web"),
            ("cache", "redis:7", "demo-cache", "old-cache"));
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(initialYaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);

        harness.Driver.AddUnownedContainer("foreign-db-id", "demo-db", "Up 10 minutes");
        harness.Driver.ClearCalls();
        var conflictingYaml = BuildYaml(
            ("web", "nginx:alpine", "demo-web", "web"),
            ("cache", "redis:7", "demo-cache", "changed-cache-would-recreate"),
            ("db", "postgres:16", "demo-db", "db"));
        var reimported = await harness.Service.ImportAsync(new ComposeImportRequest(conflictingYaml));

        var plan = await harness.Service.PlanAsync("demo", ComposeOperation.Up);
        plan.Should().NotBeNull();
        plan!.Entries.Single(entry => entry.Service == "cache").Action.Should().Be(ComposeServiceAction.Recreate);
        plan.Entries.Single(entry => entry.Service == "db").Action.Should().Be(ComposeServiceAction.Blocked);
        plan.PreflightIssues.Should().Contain(issue => issue.Code == ComposeReconciliationPlanner.ContainerNameConflictCode);

        harness.Driver.ClearCalls();
        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, reimported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("preflight_failed");
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Driver.RemovedContainers.Should().BeEmpty();
        harness.Driver.RunSpecs.Should().BeEmpty();
        harness.Driver.StartedContainers.Should().BeEmpty();
        harness.Driver.StoppedContainers.Should().BeEmpty();
        harness.Driver.NetworkCreates.Should().BeEmpty();
        harness.Driver.VolumeCreates.Should().BeEmpty();
        harness.Driver.ContainerNames.Should().Contain("demo-cache");
        harness.Driver.ContainerNames.Should().Contain("demo-web");
    }

    [Fact]
    public async Task BlockedService_RefusesUpButStopAndDownRemainAvailable()
    {
        var harness = new Harness(_directory);
        var goodYaml = BuildYaml(("web", "nginx:alpine", "demo-web", "old-value"));
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(goodYaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);

        var blockedYaml = goodYaml + "    privileged: true\n";
        var blockedImport = await harness.Service.ImportAsync(new ComposeImportRequest(blockedYaml));
        blockedImport.Review.HasBlockers.Should().BeTrue();
        blockedImport.Review.Plan!.Entries.Single().Action.Should().Be(ComposeServiceAction.Blocked);

        harness.Driver.ClearCalls();
        var refused = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, blockedImport.Review.ReviewToken);

        refused.Success.Should().BeFalse();
        refused.FailureReason.Should().Be("blocked_configuration");
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Driver.ContainerNames.Should().Contain("demo-web");

        var stopReview = await harness.Service.ReviewAsync("demo", ComposeOperation.Stop, Array.Empty<string>());
        stopReview.Should().NotBeNull();
        var stop = await harness.Service.ApplyAsync("demo", ComposeOperation.Stop, stopReview!.ReviewToken);
        stop.Success.Should().BeTrue(stop.Message);
        ActionFor(stop, "web").Should().Be("stopped");
        harness.Driver.StoppedContainers.Should().Contain("id-demo-web");

        var downReview = await harness.Service.ReviewAsync("demo", ComposeOperation.Down, Array.Empty<string>());
        var down = await harness.Service.ApplyAsync("demo", ComposeOperation.Down, downReview!.ReviewToken);
        down.Success.Should().BeTrue(down.Message);
        harness.Driver.RemovedContainers.Should().Contain("id-demo-web");
        harness.Driver.RemovedNetworks.Should().Contain("demo_default");
    }

    [Fact]
    public async Task ReviewPlanAndStatus_NeverContainEnvironmentOrVolumeValues()
    {
        var harness = new Harness(_directory);
        var yaml = BuildYamlWithVolume(("web", "nginx:alpine", "demo-web", SecretValue));
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);

        var plan = await harness.Service.PlanAsync("demo", ComposeOperation.Up);
        var review = await harness.Service.ReviewAsync("demo");
        var status = await harness.Service.GetStatusAsync("demo");
        var outcomes = new object?[] { imported.Review, plan, review, status, up };

        foreach (var payload in outcomes)
        {
            var json = JsonSerializer.Serialize(payload);
            json.Should().NotContain(SecretValue);
            json.Should().NotContain(VolumeTarget);
            json.Should().NotContain("old-value");
        }

        // The outcome intentionally lists created resource names (such as the project-scoped
        // named volume) like the tracer bullet contract; plan/review/status never carry them.
        foreach (var payload in new object?[] { imported.Review, plan, review, status })
            JsonSerializer.Serialize(payload).Should().NotContain("private-volume-source");
    }

    [Fact]
    public async Task ApplyUp_PostStartConfigurationFailure_RetainsContainerAndRetryReconfigures()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: demo
            services:
              web:
                image: nginx:alpine
                container_name: demo-web
                extra_hosts:
                  gateway.local: 172.18.0.1
            """;
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        harness.Driver.AddHostEntryError = "wslc error (1): hosts update failed";

        var failed = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        failed.Success.Should().BeFalse();
        failed.Services.Should().Contain(entry => entry.Service == "web" && entry.Action == "configure" && entry.Status == "failed");
        failed.RetainedResources.Should().Contain("container:demo-web");
        failed.RetainedResources.Should().Contain("network:demo_default");
        var partial = harness.Store.Get("demo")!.Applied;
        partial.Should().NotBeNull();
        partial!.Services["web"].ConfigurationPending.Should().BeTrue();

        harness.Driver.AddHostEntryError = null;
        harness.Driver.ClearCalls();
        var retryReview = await harness.Service.ReviewAsync("demo");
        retryReview!.Plan!.Entries.Should().ContainSingle(entry => entry.Action == ComposeServiceAction.Configure);
        var retried = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, retryReview.ReviewToken);

        retried.Success.Should().BeTrue(retried.Message);
        retried.Services.Should().ContainSingle(entry => entry.Action == "configured");
        harness.Driver.RunSpecs.Should().BeEmpty();
        harness.Driver.RemovedContainers.Should().BeEmpty();
        harness.Driver.HostEntries.Should().ContainSingle(call =>
            call.Container == "id-demo-web" && call.Hostname == "gateway.local");
        harness.Store.Get("demo")!.Applied!.Services["web"].ConfigurationPending.Should().BeFalse();
    }

    [Fact]
    public async Task ApplyRestart_WhenNeverApplied_RefusesInsteadOfReportingFalseSuccess()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(BuildYaml(("web", "nginx:alpine", "demo-web", "value"))));
        _ = imported;
        var review = await harness.Service.ReviewAsync("demo", ComposeOperation.Restart, Array.Empty<string>());
        review.Should().NotBeNull();
        review!.Plan!.Operation.Should().Be(ComposeOperation.Restart);

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Restart, review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("not_applied");
        harness.Driver.RestartedContainers.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyUp_DuplicateHostPortAcrossServices_FailsWholeGraphPreflightBeforeMutation()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: demo
            services:
              web:
                image: nginx:alpine
                ports: ["8080:80"]
              api:
                image: nginx:alpine
                ports: ["8080:8080"]
            """;
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));

        imported.Review.HasBlockers.Should().BeTrue();
        imported.Review.Plan!.CanApply.Should().BeFalse();
        imported.Review.Plan.PreflightIssues.Should().Contain(issue =>
            issue.Code == ComposeReconciliationPlanner.PortConflictCode);
        imported.Review.Rows.Should().Contain(row =>
            row.Setting == "ports" && row.Outcome == ComposeReviewOutcome.Blocked);

        harness.Driver.ClearCalls();
        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("preflight_failed");
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyDown_AfterMidApplyFailure_RemovesLabelOwnedImplicitNetwork()
    {
        var harness = new Harness(_directory);
        var yaml = BuildYaml(
            ("web", "nginx:alpine", "demo-web", "value"),
            ("api", "nginx:alpine", "demo-api", "value"));
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        harness.Driver.RunErrorForContainerName = "demo-web";

        var failed = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        failed.Success.Should().BeFalse();
        harness.Driver.RemainingNetworks.Should().Contain("demo_default");
        harness.Driver.ContainerNames.Should().Contain("demo-api");

        harness.Driver.RunErrorForContainerName = null;
        var review = await harness.Service.ReviewAsync("demo", ComposeOperation.Down, Array.Empty<string>());
        var down = await harness.Service.ApplyAsync("demo", ComposeOperation.Down, review!.ReviewToken);

        down.Success.Should().BeTrue(down.Message);
        harness.Driver.RemovedNetworks.Should().Contain("demo_default");
        harness.Driver.RemovedContainers.Should().Contain("id-demo-api");
    }

    [Fact]
    public async Task ApplyStop_WithReviewToken_UsesStopSignalAndGracePeriod()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: demo
            services:
              web:
                image: nginx:alpine
                container_name: demo-web
                stop_signal: SIGINT
                stop_grace_period: 1500ms
            """;
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        harness.Driver.ClearCalls();
        var review = await harness.Service.ReviewAsync("demo", ComposeOperation.Stop, Array.Empty<string>());
        review!.Plan!.Operation.Should().Be(ComposeOperation.Stop);

        var stop = await harness.Service.ApplyAsync("demo", ComposeOperation.Stop, review.ReviewToken);

        stop.Success.Should().BeTrue(stop.Message);
        harness.Driver.StopOptions.Should().ContainSingle(call =>
            call.Id == "id-demo-web" && call.Signal == "SIGINT" && call.Timeout == 2);
    }

    [Fact]
    public async Task ApplyUp_ConcurrentUpAndRemove_AreSerializedByProjectGate()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(
            new ComposeImportRequest(BuildYaml(("web", "nginx:alpine", "demo-web", "value"))));
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Driver.BeforeRun = async spec =>
        {
            if (string.Equals(spec.Name, "demo-web", StringComparison.Ordinal))
            {
                entered.TrySetResult(true);
                await release.Task;
            }
        };

        var upTask = harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var removeTask = harness.Service.RemoveAsync("demo");
        await Task.Delay(50);
        removeTask.IsCompleted.Should().BeFalse();

        release.TrySetResult(true);
        var up = await upTask;
        up.Success.Should().BeTrue(up.Message);
        var remove = await removeTask;
        remove.Success.Should().BeTrue(remove.Message);
        harness.Driver.RemovedContainers.Should().Contain("id-demo-web");
        harness.Store.Get("demo").Should().BeNull();
    }

    [Fact]
    public async Task ApplyUp_WithProfiles_PreservesInactiveProfiledContainersAndSnapshots()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: profiled
            services:
              web:
                image: nginx:alpine
              debug:
                image: busybox
                profiles: [debug]
            """;
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        var defaultUp = await harness.Service.ApplyAsync("profiled", ComposeOperation.Up, imported.Review.ReviewToken);
        defaultUp.Success.Should().BeTrue(defaultUp.Message);

        var debugReview = await harness.Service.ReviewAsync("profiled", new[] { "debug" });
        var debugUp = await harness.Service.ApplyAsync(
            "profiled",
            ComposeOperation.Up,
            debugReview!.ReviewToken,
            new[] { "debug" });
        debugUp.Success.Should().BeTrue(debugUp.Message);
        var debugSnapshot = harness.Store.Get("profiled")!.Applied!.Services["debug"];

        harness.Driver.ClearCalls();
        var nextReview = await harness.Service.ReviewAsync("profiled");
        nextReview!.Plan!.Entries.Should().NotContain(entry => entry.Service == "debug");
        var defaultAgain = await harness.Service.ApplyAsync("profiled", ComposeOperation.Up, nextReview.ReviewToken);
        defaultAgain.Success.Should().BeTrue(defaultAgain.Message);
        ActionFor(defaultAgain, "web").Should().Be("kept");
        harness.Driver.RemovedContainers.Should().BeEmpty();
        harness.Driver.ContainerNames.Should().Contain("profiled_debug");
        var stored = harness.Store.Get("profiled")!;
        stored.Applied!.Services.Should().ContainKey("debug");
        stored.Applied.Services["debug"].Fingerprint.Should().Be(debugSnapshot.Fingerprint);
        stored.Applied.Services["debug"].ContainerId.Should().Be(debugSnapshot.ContainerId);
    }

    [Fact]
    public async Task ApplyUp_PartialFailure_PersistsSuccessfulSnapshotsAndCreatedResources()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: demo
            services:
              a:
                image: nginx:alpine
                volumes:
                  - data:/data
              b:
                image: busybox
            volumes:
              data: {}
            """;
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        harness.Driver.RunErrorForContainerName = "demo_b";

        var failed = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        failed.Success.Should().BeFalse();
        failed.RetainedResources.Should().Contain("container:demo_a");
        var partial = harness.Store.Get("demo")!.Applied;
        partial.Should().NotBeNull();
        partial!.Services.Should().ContainKey("a");
        partial.Services.Should().NotContainKey("b");
        partial.CreatedNetworks.Should().Contain("demo_default");
        partial.CreatedVolumes.Should().Contain("demo_data");

        harness.Driver.RunErrorForContainerName = null;
        harness.Driver.ClearCalls();
        var retryReview = await harness.Service.ReviewAsync("demo");
        var retried = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, retryReview!.ReviewToken);
        retried.Success.Should().BeTrue(retried.Message);
        ActionFor(retried, "a").Should().Be("kept");
        ActionFor(retried, "b").Should().Be("created");
        harness.Driver.NetworkCreates.Should().BeEmpty();
        harness.Driver.VolumeCreates.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyUp_Cancellation_PersistsSuccessfulSnapshotsAndCreatedResources()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: demo
            services:
              a:
                image: nginx:alpine
                volumes:
                  - data:/data
              b:
                image: busybox
            volumes:
              data: {}
            """;
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        harness.Driver.BeforeRun = spec =>
            string.Equals(spec.Name, "demo_b", StringComparison.Ordinal)
                ? throw new OperationCanceledException()
                : Task.CompletedTask;

        var act = () => harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        await act.Should().ThrowAsync<OperationCanceledException>();

        var partial = harness.Store.Get("demo")!.Applied;
        partial.Should().NotBeNull();
        partial!.Services.Should().ContainKey("a");
        partial.CreatedNetworks.Should().Contain("demo_default");
        partial.CreatedVolumes.Should().Contain("demo_data");
    }

    [Fact]
    public async Task ApplyUp_UnrelatedServiceEdit_RetainsStagingReferencedByKeptService()
    {
        var harness = new Harness(_directory);
        const string configContent = "staging-retention-sentinel";
        string BuildYamlForWorker(string value) => $$"""
            name: stagingkeep
            configs:
              cfg:
                content: {{configContent}}
            services:
              web:
                image: nginx:alpine
                configs:
                  - cfg
              worker:
                image: busybox
                environment:
                  VALUE: {{value}}
            """;
        var firstImport = await harness.Service.ImportAsync(new ComposeImportRequest(BuildYamlForWorker("one")));
        var firstUp = await harness.Service.ApplyAsync("stagingkeep", ComposeOperation.Up, firstImport.Review.ReviewToken);
        firstUp.Success.Should().BeTrue(firstUp.Message);
        var webRun = harness.Driver.RunSpecs.Single(spec => spec.Name == "stagingkeep_web");
        var mount = webRun.Volumes.Single(volume => volume.EndsWith(":/cfg:ro", StringComparison.Ordinal));
        var firstStaged = mount[..^":/cfg:ro".Length];
        File.Exists(firstStaged).Should().BeTrue();
        File.ReadAllText(firstStaged).Should().Be(configContent);

        var secondImport = await harness.Service.ImportAsync(new ComposeImportRequest(BuildYamlForWorker("two")));
        secondImport.Project.ConfigHash.Should().NotBe(firstImport.Project.ConfigHash);
        var secondUp = await harness.Service.ApplyAsync("stagingkeep", ComposeOperation.Up, secondImport.Review.ReviewToken);

        secondUp.Success.Should().BeTrue(secondUp.Message);
        ActionFor(secondUp, "web").Should().Be("kept");
        File.Exists(firstStaged).Should().BeTrue();
        File.ReadAllText(firstStaged).Should().Be(configContent);
        Directory.Exists(Path.GetDirectoryName(firstStaged)!).Should().BeTrue();

        var downReview = await harness.Service.ReviewAsync("stagingkeep", ComposeOperation.Down, Array.Empty<string>());
        var down = await harness.Service.ApplyAsync("stagingkeep", ComposeOperation.Down, downReview!.ReviewToken);
        down.Success.Should().BeTrue(down.Message);
        Directory.Exists(Path.Combine(_directory, "compose-staging", "stagingkeep")).Should().BeFalse();
    }

    [Fact]
    public async Task ApplyUp_IncludesImplicitServiceNameAliasOnEveryNetwork()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: aliasdemo
            services:
              db:
                image: postgres:16
                container_name: aliasdemo-db
              api:
                image: nginx:alpine
                container_name: aliasdemo-api
                networks:
                  - frontend
                  - backend
            networks:
              frontend: {}
              backend: {}
            """;
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        var up = await harness.Service.ApplyAsync("aliasdemo", ComposeOperation.Up, imported.Review.ReviewToken);

        up.Success.Should().BeTrue(up.Message);
        var dbRun = harness.Driver.RunSpecs.Single(spec => spec.Name == "aliasdemo-db");
        var apiRun = harness.Driver.RunSpecs.Single(spec => spec.Name == "aliasdemo-api");
        dbRun.NetworkAliases.Should().Equal("db");
        apiRun.NetworkAliases.Should().Equal("api");
        apiRun.Network.Should().Be("aliasdemo_backend");
        harness.Driver.NetworkConnections.Should().ContainSingle(call =>
            call.Network == "aliasdemo_frontend"
            && call.Aliases.SequenceEqual(new[] { "api" }));
    }

    [Fact]
    public async Task ApplyStop_WithZeroGracePeriod_PropagatesZeroToRunAndStop()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: zero
            services:
              web:
                image: nginx:alpine
                container_name: zero-web
                stop_signal: SIGTERM
                stop_grace_period: 0s
            """;
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        var up = await harness.Service.ApplyAsync("zero", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        var spec = harness.Driver.RunSpecs.Should().ContainSingle().Subject;
        spec.StopSignal.Should().Be("SIGTERM");
        spec.StopTimeoutSeconds.Should().Be(0);

        harness.Driver.ClearCalls();
        var review = await harness.Service.ReviewAsync("zero", ComposeOperation.Stop, Array.Empty<string>());
        var stop = await harness.Service.ApplyAsync("zero", ComposeOperation.Stop, review!.ReviewToken);
        stop.Success.Should().BeTrue(stop.Message);
        harness.Driver.StopOptions.Should().ContainSingle(call =>
            call.Id == "id-zero-web" && call.Signal == "SIGTERM" && call.Timeout == 0);
    }

    [Fact]
    public async Task ApplyUp_TokenForDifferentOperation_IsRefusedWithoutMutation()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(
            new ComposeImportRequest(BuildYaml(("web", "nginx:alpine", "demo-web", "value"))));

        var down = await harness.Service.ApplyAsync("demo", ComposeOperation.Down, imported.Review.ReviewToken);

        down.Success.Should().BeFalse();
        down.FailureReason.Should().Be("token_operation_mismatch");
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Store.Get("demo")!.Applied.Should().BeNull();
    }

    private string CreateBuildProject(string composeYaml, string dockerfile = "FROM scratch\n")
    {
        var projectDirectory = Path.Combine(_directory, "build-project-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(projectDirectory);
        File.WriteAllText(Path.Combine(projectDirectory, "Dockerfile"), dockerfile);
        var composePath = Path.Combine(projectDirectory, "compose.yml");
        File.WriteAllText(composePath, composeYaml);
        return composePath;
    }

    private static string BuildYaml(params (string Service, string Image, string ContainerName, string EnvValue)[] services)
    {
        var builder = new StringBuilder("name: demo\nservices:\n");
        foreach (var service in services)
        {
            builder.Append($"  {service.Service}:\n");
            builder.Append($"    image: {service.Image}\n");
            builder.Append($"    container_name: {service.ContainerName}\n");
            builder.Append("    environment:\n");
            builder.Append($"      GREETING: {service.EnvValue}\n");
        }

        return builder.ToString();
    }

    private static string BuildYamlWithVolume((string Service, string Image, string ContainerName, string EnvValue) service)
    {
        var builder = new StringBuilder();
        builder.Append("name: demo\nservices:\n");
        builder.Append($"  {service.Service}:\n");
        builder.Append($"    image: {service.Image}\n");
        builder.Append($"    container_name: {service.ContainerName}\n");
        builder.Append("    volumes:\n");
        builder.Append("      - private-volume-source:/srv/private-volume-target\n");
        builder.Append("    environment:\n");
        builder.Append($"      API_TOKEN: {service.EnvValue}\n");
        return builder.ToString();
    }

    private static string ActionFor(ComposeApplyOutcome outcome, string service) =>
        outcome.Services.Single(entry => entry.Service == service).Action;

    private sealed class Harness
    {
        public Harness(string directory)
        {
            Protector = new RecordingProtector();
            Store = new ComposeProjectStore(directory, Protector);
            Clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));
            Driver = new RecordingDriver();
            Service = new ComposeProjectService(Store, new ComposeReviewStore(Clock), Driver, Clock, new ImageBuildService(Driver));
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
        public string Protect(string plaintext) => "protected:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));
        public string Unprotect(string protectedValue) =>
            Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue["protected:".Length..]));
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed record ResourceCreateCall(string Name, IReadOnlyDictionary<string, string> Labels);
    private sealed record NetworkConnectCall(string Network, string Container, IReadOnlyList<string> Aliases);
    private sealed record HostEntryCall(string Container, string Hostname, string Ip);

    private sealed class FakeContainer
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
        public string Status { get; set; } = "Up 1 minute";
        public string Image { get; init; } = string.Empty;
        public IReadOnlyDictionary<string, string> Labels { get; init; } = new Dictionary<string, string>();
    }

    private sealed class RecordingDriver : IWslcDriver
    {
        public Task<WinContainers.Core.ImageBuildExecutionResult> BuildImageAsync(WinContainers.Core.ImageBuildRequest request, CancellationToken ct)
        {
            AllCalls.Add($"build:{request.Tag}");
            BuildRequests.Add(request);
            if (BuildHandler is not null)
                return BuildHandler(request);
            return Task.FromResult(new WinContainers.Core.ImageBuildExecutionResult(0, "build output", string.Empty, false));
        }

        private readonly List<FakeContainer> _containers = [];
        private readonly HashSet<string> _networks = new(StringComparer.Ordinal);
        private readonly HashSet<string> _volumes = new(StringComparer.Ordinal);
        private readonly HashSet<string> _knownImages = new(StringComparer.Ordinal);

        public List<string> AllCalls { get; } = [];
        public List<string> MutatingCalls { get; } = [];
        public List<WinContainers.Core.ImageBuildRequest> BuildRequests { get; } = [];
        public Func<WinContainers.Core.ImageBuildRequest, Task<WinContainers.Core.ImageBuildExecutionResult>>? BuildHandler { get; set; }
        public List<ResourceCreateCall> NetworkCreates { get; } = [];
        public List<ResourceCreateCall> VolumeCreates { get; } = [];
        public List<NetworkConnectCall> NetworkConnections { get; } = [];
        public List<HostEntryCall> HostEntries { get; } = [];
        public List<ContainerRunSpec> RunSpecs { get; } = [];
        public List<string> PulledImages { get; } = [];
        public List<string> RemovedContainers { get; } = [];
        public List<string> RemovedNetworks { get; } = [];
        public List<string> RemovedVolumes { get; } = [];
        public List<string> StartedContainers { get; } = [];
        public List<string> StoppedContainers { get; } = [];
        public List<string> RestartedContainers { get; } = [];
        public Dictionary<string, string> ImageIdentities { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> ImageIdentityErrors { get; } = new(StringComparer.Ordinal);
        public string? RunError { get; set; }
        public string? RunErrorForContainerName { get; set; }
        public Func<ContainerRunSpec, Task>? BeforeRun { get; set; }
        public string? PullError { get; set; }
        public string? RestartError { get; set; }
        public string? AddHostEntryError { get; set; }
        public List<(string Id, string? Signal, int? Timeout)> StopOptions { get; } = [];
        public IReadOnlyCollection<string> ContainerNames => _containers.Select(container => container.Name).ToList();
        public IReadOnlyCollection<string> RemainingNetworks => _networks;
        public IReadOnlyCollection<string> RemainingVolumes => _volumes;

        public void ClearCalls()
        {
            AllCalls.Clear();
            MutatingCalls.Clear();
            BuildRequests.Clear();
            NetworkCreates.Clear();
            VolumeCreates.Clear();
            NetworkConnections.Clear();
            HostEntries.Clear();
            RunSpecs.Clear();
            PulledImages.Clear();
            RemovedContainers.Clear();
            RemovedNetworks.Clear();
            RemovedVolumes.Clear();
            StartedContainers.Clear();
            StoppedContainers.Clear();
            RestartedContainers.Clear();
            StopOptions.Clear();
        }

        public void SetContainerStatus(string name, string status)
        {
            var container = _containers.Single(candidate => candidate.Name == name);
            container.Status = status;
        }

        public void RemoveContainerDirectly(string name)
        {
            _containers.RemoveAll(candidate => candidate.Name == name);
        }

        public void AddUnownedContainer(string id, string name, string status)
        {
            _containers.Add(new FakeContainer
            {
                Id = id,
                Name = name,
                Status = status,
                Image = "foreign"
            });
        }

        public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);
        public Task<string> GetVersionAsync(CancellationToken ct) => Task.FromResult("wslc 3.0.5.0");
        public Task<WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) =>
            Task.FromResult(WslcCapabilities.AllSupported());

        public Task<string> GetContainersAsync(CancellationToken ct)
        {
            AllCalls.Add("ps");
            var json = JsonSerializer.Serialize(_containers.Select(container => new
            {
                ID = container.Id,
                Names = container.Name,
                Status = container.Status,
                Image = container.Image,
                Labels = string.Join(",", container.Labels.Select(pair => $"{pair.Key}={pair.Value}"))
            }));
            return Task.FromResult(json);
        }

        public Task<string> StartContainerAsync(string id, CancellationToken ct)
        {
            AllCalls.Add("start");
            MutatingCalls.Add($"start {id}");
            StartedContainers.Add(id);
            var container = _containers.FirstOrDefault(candidate => candidate.Id == id || candidate.Name == id);
            if (container is not null)
                container.Status = "Up 1 minute";
            return Task.FromResult("ok");
        }

        public Task<string> StopContainerAsync(string id, CancellationToken ct)
        {
            AllCalls.Add("stop");
            MutatingCalls.Add($"stop {id}");
            StoppedContainers.Add(id);
            var container = _containers.FirstOrDefault(candidate => candidate.Id == id || candidate.Name == id);
            if (container is not null)
                container.Status = "Exited (0) 1 second ago";
            return Task.FromResult("ok");
        }

        public Task<string> RestartContainerAsync(string id, CancellationToken ct)
        {
            AllCalls.Add("restart");
            MutatingCalls.Add($"restart {id}");
            RestartedContainers.Add(id);
            if (RestartError is not null)
                return Task.FromResult(RestartError);
            var container = _containers.FirstOrDefault(candidate => candidate.Id == id || candidate.Name == id);
            if (container is not null)
                container.Status = "Up 1 minute";
            return Task.FromResult("ok");
        }

        public Task<string> RenameContainerAsync(string id, string name, CancellationToken ct) => Task.FromResult("ok");

        public Task<string> RemoveContainerAsync(string id, bool force = false, CancellationToken ct = default)
        {
            AllCalls.Add("rm");
            MutatingCalls.Add($"rm {id}");
            RemovedContainers.Add(id);
            _containers.RemoveAll(container => string.Equals(container.Id, id, StringComparison.Ordinal));
            return Task.FromResult("ok");
        }

        public Task<string> InspectContainerAsync(string id, CancellationToken ct) => Task.FromResult("{}");
        public Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct) => Task.FromResult("");

        public Task<string> GetImagesAsync(CancellationToken ct)
        {
            AllCalls.Add("images");
            var entries = _knownImages.OrderBy(image => image, StringComparer.Ordinal).Select(image =>
            {
                var reference = image;
                var slash = reference.LastIndexOf('/');
                var colon = reference.LastIndexOf(':');
                var repository = colon > slash ? reference[..colon] : reference;
                var tag = colon > slash ? reference[(colon + 1)..] : "latest";
                return new { Repository = repository, Tag = tag, ID = $"id-{reference}" };
            });
            return Task.FromResult(JsonSerializer.Serialize(entries));
        }

        public Task<string> PullImageAsync(string image, CancellationToken ct)
        {
            AllCalls.Add("pull");
            MutatingCalls.Add($"pull {image}");
            PulledImages.Add(image);
            if (PullError is not null)
                return Task.FromResult(PullError);
            _knownImages.Add(image);
            return Task.FromResult($"pulled {image}");
        }

        public Task<string> LoadImageAsync(string? tarPath, string? tarData, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RemoveImageAsync(string id, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> InspectImageAsync(string id, CancellationToken ct) => Task.FromResult("{}");

        public Task<ImageIdentityEvidence> GetImageIdentityAsync(string image, CancellationToken ct)
        {
            AllCalls.Add("identity");
            if (ImageIdentityErrors.TryGetValue(image, out var error))
                return Task.FromResult(new ImageIdentityEvidence(image, Error: error));
            var identity = ImageIdentities.TryGetValue(image, out var configured)
                ? configured
                : $"sha256:{image}";
            return Task.FromResult(new ImageIdentityEvidence(image, ImageId: identity));
        }

        public Task<string> GetVolumesAsync(CancellationToken ct)
        {
            AllCalls.Add("volumes");
            return Task.FromResult(JsonSerializer.Serialize(_volumes.Select(name => new { Name = name })));
        }

        public Task<string> CreateVolumeAsync(string name, CancellationToken ct) =>
            CreateVolumeAsync(name, new Dictionary<string, string>(), ct);

        public Task<string> CreateVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct)
        {
            AllCalls.Add("volume-create");
            MutatingCalls.Add($"volume {name}");
            VolumeCreates.Add(new ResourceCreateCall(name, labels));
            _volumes.Add(name);
            return Task.FromResult($"created {name}");
        }

        public Task<string> RemoveVolumeAsync(string name, CancellationToken ct)
        {
            AllCalls.Add("volume-rm");
            MutatingCalls.Add($"rm-volume {name}");
            RemovedVolumes.Add(name);
            _volumes.Remove(name);
            return Task.FromResult("ok");
        }

        public Task<string> InspectVolumeAsync(string name, CancellationToken ct) => Task.FromResult("{}");

        public Task<string> GetNetworksAsync(CancellationToken ct)
        {
            AllCalls.Add("networks");
            return Task.FromResult(JsonSerializer.Serialize(_networks.Select(name => new { Name = name })));
        }

        public Task<string> InspectNetworkAsync(string name, CancellationToken ct) => Task.FromResult("[]");

        public Task<string> CreateNetworkAsync(string name, CancellationToken ct) =>
            CreateNetworkAsync(name, new Dictionary<string, string>(), ct);

        public Task<string> CreateNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct)
        {
            AllCalls.Add("network-create");
            MutatingCalls.Add($"network {name}");
            NetworkCreates.Add(new ResourceCreateCall(name, labels));
            _networks.Add(name);
            return Task.FromResult($"created {name}");
        }

        public Task<string> RemoveNetworkAsync(string name, CancellationToken ct)
        {
            AllCalls.Add("network-rm");
            MutatingCalls.Add($"rm-network {name}");
            RemovedNetworks.Add(name);
            _networks.Remove(name);
            return Task.FromResult("ok");
        }

        public Task<string> StopContainerAsync(string id, string? signal, int? timeoutSeconds, CancellationToken ct)
        {
            StopOptions.Add((id, signal, timeoutSeconds));
            return StopContainerAsync(id, ct);
        }


        public Task<string> ConnectNetworkAsync(string network, string container, IReadOnlyList<string>? aliases, CancellationToken ct)
        {
            NetworkConnections.Add(new NetworkConnectCall(network, container, aliases?.ToList() ?? []));
            return Task.FromResult("ok");
        }


        public Task<string> AddHostEntryAsync(string container, string hostname, string ip, CancellationToken ct)
        {
            if (AddHostEntryError is not null)
                return Task.FromResult(AddHostEntryError);
            HostEntries.Add(new HostEntryCall(container, hostname, ip));
            return Task.FromResult("ok");
        }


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

        public async Task<string> RunContainerAsync(ContainerRunSpec spec, CancellationToken ct)
        {
            AllCalls.Add("run");
            MutatingCalls.Add($"run {spec.Image}");
            if (BeforeRun is not null)
                await BeforeRun(spec);
            RunSpecs.Add(spec);
            if (RunError is not null)
                return RunError;
            if (RunErrorForContainerName is not null
                && string.Equals(spec.Name, RunErrorForContainerName, StringComparison.Ordinal))
            {
                return "wslc error (1): simulated run failure";
            }

            var id = $"id-{spec.Name ?? spec.Image}".Replace(':', '-');
            _containers.Add(new FakeContainer
            {
                Id = id,
                Name = spec.Name ?? id,
                Image = spec.Image,
                Labels = spec.Labels
            });
            return id;
        }

        public Task<string> ExecCommandAsync(string id, string command, CancellationToken ct = default) => Task.FromResult("ok");
        public Task<string> ExecShellAsync(string id, string shellCommand, string? shell = null, CancellationToken ct = default) => Task.FromResult("ok");
    }
}

