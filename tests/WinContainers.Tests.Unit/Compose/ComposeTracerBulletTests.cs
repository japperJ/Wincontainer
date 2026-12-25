using FluentAssertions;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime;
using WinContainers.Runtime.Compose;

namespace WinContainers.Tests.Unit.Compose;

/// <summary>
/// Drives the first vertical Compose slice through the Runtime review/apply facade with a
/// temporary project store, a recording fake driver, and a controllable clock.
/// </summary>
public sealed class ComposeTracerBulletTests : IDisposable
{
    private const string SecretValue = "compose-unit-secret-do-not-leak";
    private const string MinimalYaml = """
        name: demo
        services:
          web:
            image: nginx:alpine
            container_name: demo-web
            ports:
              - "8080:80"
            volumes:
              - data:/usr/share/nginx/html
            environment:
              GREETING: hello
              API_TOKEN: compose-unit-secret-do-not-leak
        """;

    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory,
        "compose-tests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (!Directory.Exists(_directory))
            return;
        foreach (var file in Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories))
        {
            var attributes = File.GetAttributes(file);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        }
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task ImportAsync_MinimalComposeFile_SavesProjectAndReturnsValueFreeReview()
    {
        var harness = new Harness(_directory);

        var result = await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml));

        result.Project.ProjectName.Should().Be("demo");
        result.Project.ConfigHash.Should().NotBeNullOrWhiteSpace();
        result.Project.Services.Should().Equal("web");
        result.Review.ProjectName.Should().Be("demo");
        result.Review.ReviewToken.Should().NotBeNullOrWhiteSpace();
        result.Review.Rows.Should().NotBeEmpty();

        var project = harness.Store.Get("demo");
        project.Should().NotBeNull();
        project!.Desired.Services.Should().ContainKey("web");
        var service = project.Desired.Services["web"];
        service.Image.Should().Be("nginx:alpine");
        service.ContainerName.Should().Be("demo-web");
        service.Ports.Should().Equal("8080:80");
        service.Volumes.Should().ContainSingle();
        service.Volumes[0].Source.Should().Be("data");
        service.Volumes[0].Target.Should().Be("/usr/share/nginx/html");
        service.Volumes[0].IsNamedVolume.Should().BeTrue();
        service.Environment["GREETING"].Should().Be("hello");
        service.Environment["API_TOKEN"].Should().Be(SecretValue);

        var reviewJson = System.Text.Json.JsonSerializer.Serialize(result.Review);
        reviewJson.Should().NotContain(SecretValue);
        reviewJson.Should().NotContain("hello");
        reviewJson.Should().NotContain("/usr/share/nginx/html");
        reviewJson.Should().Contain("API_TOKEN");

        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ImportAsync_ProtectsEnvironmentValuesOnDisk()
    {
        var harness = new Harness(_directory);

        await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml));

        var storedText = File.ReadAllText(harness.Store.GetFilePath());
        storedText.Should().NotContain(SecretValue);
        storedText.Should().NotContain("hello");
        storedText.Should().Contain("wincontainers.compose-projects");
        harness.Protector.ProtectCalls.Should().NotBeEmpty();

        var loaded = harness.Store.Get("demo");
        loaded!.Desired.Services["web"].Environment["API_TOKEN"].Should().Be(SecretValue);
    }

    [Fact]
    public async Task ImportAsync_WithInvalidYaml_FailsBeforeStoreOrRuntimeMutation()
    {
        var harness = new Harness(_directory);

        var act = () => harness.Service.ImportAsync(new ComposeImportRequest("services:\n  web:\n    image: [unterminated"));

        await act.Should().ThrowAsync<ComposeParseException>();
        harness.Store.List().Should().BeEmpty();
        File.Exists(harness.Store.GetFilePath()).Should().BeFalse();
        harness.Driver.AllCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ImportAsync_WithExplicitEnvironment_ResolvesInterpolationAndRequiredVariables()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: envimport
            services:
              web:
                image: nginx:${TAG:?tag is required}
                environment:
                  API_TOKEN: ${API_TOKEN}
            """;

        var result = await harness.Service.ImportAsync(new ComposeImportRequest(yaml)
        {
            Environment = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["TAG"] = "1.27",
                ["API_TOKEN"] = SecretValue
            }
        });

        result.Review.Services.Should().ContainSingle(service => service.Service == "web");
        var stored = harness.Store.Get("envimport")!;
        stored.Desired.Services["web"].Image.Should().Be("nginx:1.27");
        stored.Desired.Services["web"].Environment["API_TOKEN"].Should().Be(SecretValue);
        System.Text.Json.JsonSerializer.Serialize(result.Review).Should().NotContain(SecretValue);
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ImportAsync_WithUnresolvedRequiredVariable_FailsClosedBeforeStoreOrRuntimeMutation()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: missingrequired
            services:
              web:
                image: nginx
                environment:
                  SECRET: compose-unit-secret-do-not-leak
                  REQUIRED: "${MISSING_TOKEN:?must be provided}"
            """;

        var act = () => harness.Service.ImportAsync(new ComposeImportRequest(yaml)
        {
            Environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        });

        var exception = (await act.Should().ThrowAsync<ComposeParseException>()).Which;
        exception.Message.Should().Contain("MISSING_TOKEN");
        exception.Message.Should().NotContain(SecretValue);
        exception.Message.Should().NotContain("must be provided");
        harness.Store.List().Should().BeEmpty();
        File.Exists(harness.Store.GetFilePath()).Should().BeFalse();
        harness.Driver.AllCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ImportAsync_WithIncludeOrExtends_FailsClosedBeforeStoreOrRuntimeMutation()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: graphrejected
            include:
              - other.yml
            services:
              web:
                image: nginx
                environment:
                  SECRET: compose-unit-secret-do-not-leak
            """;

        Func<Task> act = () => harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        var exception = (await act.Should().ThrowAsync<ComposeParseException>()).Which;

        exception.Message.Should().Contain("include");
        exception.Message.Should().NotContain(SecretValue);
        exception.Message.Should().NotContain("other.yml");
        harness.Store.List().Should().BeEmpty();
        harness.Driver.AllCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ImportAsync_WithMissingServices_FailsBeforeStoreMutation()
    {
        var harness = new Harness(_directory);

        var act = () => harness.Service.ImportAsync(new ComposeImportRequest("name: demo\nversion: '3'\n"));

        await act.Should().ThrowAsync<ComposeParseException>();
        harness.Store.List().Should().BeEmpty();
        harness.Driver.AllCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyUp_WithValidToken_CreatesNamespacedResourcesAndLabeledContainer()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml));

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeTrue(outcome.Message);
        outcome.Operation.Should().Be(ComposeOperation.Up);
        outcome.Services.Should().ContainSingle();
        outcome.Services[0].Service.Should().Be("web");
        outcome.Services[0].Action.Should().Be("created");
        outcome.CreatedResources.Should().Contain("network:demo_default");
        outcome.CreatedResources.Should().Contain("volume:demo_data");
        outcome.CreatedResources.Should().Contain("container:demo-web");

        var network = harness.Driver.NetworkCreates.Should().ContainSingle().Subject;
        network.Name.Should().Be("demo_default");
        network.Labels[ComposeLabels.Project].Should().Be("demo");
        network.Labels[ComposeLabels.Managed].Should().Be("true");
        network.Labels[ComposeLabels.Resource].Should().Be("network");

        var volume = harness.Driver.VolumeCreates.Should().ContainSingle().Subject;
        volume.Name.Should().Be("demo_data");
        volume.Labels[ComposeLabels.Project].Should().Be("demo");
        volume.Labels[ComposeLabels.Managed].Should().Be("true");
        volume.Labels[ComposeLabels.Resource].Should().Be("volume");

        var run = harness.Driver.RunSpecs.Should().ContainSingle().Subject;
        run.Image.Should().Be("nginx:alpine");
        run.Name.Should().Be("demo-web");
        run.Ports.Should().Equal("8080:80");
        run.Volumes.Should().Equal("demo_data:/usr/share/nginx/html");
        run.Environment.Should().Contain("GREETING=hello");
        run.Environment.Should().Contain($"API_TOKEN={SecretValue}");
        run.Network.Should().Be("demo_default");
        run.Labels[ComposeLabels.Project].Should().Be("demo");
        run.Labels[ComposeLabels.Service].Should().Be("web");
        run.Labels[ComposeLabels.ConfigHash].Should().Be(imported.Review.ConfigHash);
        run.Labels[ComposeLabels.Managed].Should().Be("true");
        run.Labels.Should().HaveCount(4);

        var outcomeJson = System.Text.Json.JsonSerializer.Serialize(outcome);
        outcomeJson.Should().NotContain(SecretValue);
        outcomeJson.Should().NotContain("hello");

        var stored = harness.Store.Get("demo")!;
        stored.Applied.Should().NotBeNull();
        stored.Applied!.CreatedNetworks.Should().Equal("demo_default");
        stored.Applied.CreatedVolumes.Should().Equal("demo_data");
        stored.Applied.Services.Should().ContainKey("web");
    }

    [Fact]
    public async Task ApplyUp_WithInvalidToken_TouchesNothingInRuntime()
    {
        var harness = new Harness(_directory);
        await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml));

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, "not-a-token");

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("invalid_token");
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Driver.RunSpecs.Should().BeEmpty();
        harness.Store.Get("demo")!.Applied.Should().BeNull();
    }

    [Fact]
    public async Task ApplyUp_WithReplayedToken_TouchesNothingInRuntime()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml));
        var first = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        first.Success.Should().BeTrue(first.Message);
        var mutationsBeforeReplay = harness.Driver.MutatingCalls.Count;

        var replay = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        replay.Success.Should().BeFalse();
        replay.FailureReason.Should().Be("invalid_token");
        harness.Driver.MutatingCalls.Should().HaveCount(mutationsBeforeReplay);
        harness.Driver.NetworkCreates.Should().HaveCount(1);
        harness.Driver.VolumeCreates.Should().HaveCount(1);
        harness.Driver.RunSpecs.Should().HaveCount(1);
    }

    [Fact]
    public async Task ApplyUp_WithExpiredToken_TouchesNothingInRuntime()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml));
        harness.Clock.Advance(TimeSpan.FromMinutes(10));

        var expired = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        var retry = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        expired.Success.Should().BeFalse();
        expired.FailureReason.Should().Be("token_expired");
        retry.Success.Should().BeFalse();
        retry.FailureReason.Should().Be("invalid_token");
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Driver.RunSpecs.Should().BeEmpty();
        harness.Store.Get("demo")!.Applied.Should().BeNull();
    }

    [Fact]
    public async Task ApplyUp_WithTokenForAnotherProject_TouchesNothingInRuntime()
    {
        var harness = new Harness(_directory);
        var demo = await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml));
        await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml.Replace("name: demo", "name: other", StringComparison.Ordinal)));

        var mismatch = await harness.Service.ApplyAsync("other", ComposeOperation.Up, demo.Review.ReviewToken);

        mismatch.Success.Should().BeFalse();
        mismatch.FailureReason.Should().Be("token_project_mismatch");
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Store.Get("other")!.Applied.Should().BeNull();
    }

    [Fact]
    public async Task ApplyUp_WhenConfigurationChangedAfterReview_RefusesWithoutTouchingRuntime()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml));
        await harness.Service.ImportAsync(new ComposeImportRequest(
            MinimalYaml.Replace("nginx:alpine", "nginx:1.27", StringComparison.Ordinal)));

        var drifted = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        drifted.Success.Should().BeFalse();
        drifted.FailureReason.Should().Be("config_drift");
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyUp_WhenRuntimeFails_ReportsHonestRetainedResourcesAndRedactsSecrets()
    {
        var harness = new Harness(_directory);
        harness.Driver.RunContainerError = $"wslc error (1): failed with {SecretValue}";
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml));

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("runtime_error");
        outcome.Message.Should().NotContain(SecretValue);
        System.Text.Json.JsonSerializer.Serialize(outcome).Should().NotContain(SecretValue);
        outcome.RetainedResources.Should().Contain("network:demo_default");
        outcome.RetainedResources.Should().Contain("volume:demo_data");
        harness.Driver.RemovedNetworks.Should().BeEmpty();
        harness.Driver.RemovedVolumes.Should().BeEmpty();
        harness.Driver.RemovedContainers.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyDown_WithValidToken_RemovesContainerAndNetworkAndPreservesVolume()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        var downReview = await harness.Service.ReviewAsync("demo", ComposeOperation.Down, Array.Empty<string>());
        downReview.Should().NotBeNull();

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Down, downReview!.ReviewToken);

        outcome.Success.Should().BeTrue(outcome.Message);
        outcome.Operation.Should().Be(ComposeOperation.Down);
        harness.Driver.RemovedContainers.Should().Contain("id-demo-web");
        harness.Driver.RemovedNetworks.Should().Equal("demo_default");
        harness.Driver.RemovedVolumes.Should().BeEmpty();
        harness.Driver.RemainingNetworks.Should().BeEmpty();
        harness.Driver.RemainingVolumes.Should().Contain("demo_data");

        var outcomeJson = System.Text.Json.JsonSerializer.Serialize(outcome);
        outcomeJson.Should().NotContain(SecretValue);
        outcomeJson.Should().NotContain("hello");
        outcomeJson.Should().NotContain("/usr/share/nginx/html");

        var stored = harness.Store.Get("demo")!;
        stored.Applied.Should().NotBeNull();
        stored.Applied!.CreatedNetworks.Should().BeEmpty();
        stored.Applied.CreatedVolumes.Should().Contain("demo_data");
    }

    [Fact]
    public async Task ApplyDown_WithInvalidToken_TouchesNothingInRuntime()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        var mutationsBefore = harness.Driver.MutatingCalls.Count;

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Down, "not-a-token");

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("invalid_token");
        harness.Driver.MutatingCalls.Should().HaveCount(mutationsBefore);
        harness.Driver.RemovedContainers.Should().BeEmpty();
        harness.Driver.RemovedNetworks.Should().BeEmpty();
        harness.Driver.RemainingNetworks.Should().Contain("demo_default");
    }

    [Fact]
    public async Task ApplyDown_WithExpiredToken_TouchesNothingInRuntime()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        var downReview = await harness.Service.ReviewAsync("demo", ComposeOperation.Down, Array.Empty<string>());
        var mutationsBefore = harness.Driver.MutatingCalls.Count;
        harness.Clock.Advance(TimeSpan.FromMinutes(10));

        var expired = await harness.Service.ApplyAsync("demo", ComposeOperation.Down, downReview!.ReviewToken);

        expired.Success.Should().BeFalse();
        expired.FailureReason.Should().Be("token_expired");
        harness.Driver.MutatingCalls.Should().HaveCount(mutationsBefore);
        harness.Driver.RemovedContainers.Should().BeEmpty();
        harness.Driver.RemovedNetworks.Should().BeEmpty();
    }

    [Fact]
    public async Task GetStatusAsync_AfterUp_ReportsPerServiceStateWithoutSecretOrVolumeValues()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);

        var status = await harness.Service.GetStatusAsync("demo");

        status.Should().NotBeNull();
        status!.ProjectName.Should().Be("demo");
        status.ConfigHash.Should().Be(imported.Review.ConfigHash);
        status.Services.Should().ContainSingle();
        status.Services[0].Service.Should().Be("web");
        status.Services[0].State.Should().Be("running");

        var json = System.Text.Json.JsonSerializer.Serialize(status);
        json.Should().NotContain(SecretValue);
        json.Should().NotContain("hello");
        json.Should().NotContain("/usr/share/nginx/html");
        json.Should().NotContain("demo_data");
    }

    [Fact]
    public async Task ListStatusAsync_ReportsSavedProjectsAndMissingServicesWithoutValues()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml));
        await harness.Service.ImportAsync(new ComposeImportRequest(
            MinimalYaml.Replace("name: demo", "name: idle", StringComparison.Ordinal)));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);

        var statuses = await harness.Service.ListStatusAsync();

        statuses.Should().HaveCount(2);
        statuses.Single(status => status.ProjectName == "demo").Services.Single().State.Should().Be("running");
        statuses.Single(status => status.ProjectName == "idle").Services.Single().State.Should().Be("missing");

        var json = System.Text.Json.JsonSerializer.Serialize(statuses);
        json.Should().NotContain(SecretValue);
        json.Should().NotContain("hello");
        json.Should().NotContain("/usr/share/nginx/html");
        json.Should().NotContain("demo_data");
    }

    [Fact]
    public async Task GetStatusAsync_AfterDown_ReportsMissingService()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(MinimalYaml));
        await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        var downReview = await harness.Service.ReviewAsync("demo", ComposeOperation.Down, Array.Empty<string>());
        var down = await harness.Service.ApplyAsync("demo", ComposeOperation.Down, downReview!.ReviewToken);
        down.Success.Should().BeTrue(down.Message);

        var status = await harness.Service.GetStatusAsync("demo");

        status.Should().NotBeNull();
        status!.Services.Single().State.Should().Be("missing");
    }

    [Fact]
    public async Task Profiles_DefaultActivationUsesOnlyUnprofiledServicesAndSelectedProfilesActivateOthers()
    {
        const string yaml = """
            name: profiled
            services:
              web:
                image: nginx:alpine
              debug:
                image: busybox
                profiles: [debug]
              metrics:
                image: prom/prometheus
                profiles: [debug, monitoring]
              builder:
                image: builder:latest
                profiles: [dev]
                privileged: true
            """;
        var harness = new Harness(_directory);

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));

        imported.Review.Services.Select(service => service.Service).Should().Equal("web");
        imported.Review.CanApply.Should().BeTrue();
        imported.Review.Rows.Should().Contain(row =>
            row.Service == "debug"
            && row.Setting == "profiles"
            && row.Outcome == ComposeReviewOutcome.Ignored);
        imported.Review.Rows.Should().NotContain(row =>
            row.Service == "builder" && row.Setting == "privileged" && row.Outcome == ComposeReviewOutcome.Blocked);
        harness.Store.Get("profiled")!.Desired.Services.Should().ContainKeys("web", "debug", "metrics", "builder");

        var up = await harness.Service.ApplyAsync("profiled", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        harness.Driver.RunSpecs.Select(spec => spec.Name).Should().Equal("profiled_web");
        harness.Driver.VolumeCreates.Should().BeEmpty();

        var debugReview = await harness.Service.ReviewAsync("profiled", new[] { "debug" });
        debugReview.Should().NotBeNull();
        debugReview!.Services.Select(service => service.Service).Should().Equal("debug", "metrics", "web");
        debugReview.Profiles.Should().Equal("debug");
        debugReview.ReviewToken.Should().NotBeNullOrWhiteSpace();

        var monitoringReview = await harness.Service.ReviewAsync("profiled", new[] { "monitoring" });
        monitoringReview!.Services.Select(service => service.Service).Should().Equal("metrics", "web");

        var profileUp = await harness.Service.ApplyAsync(
            "profiled",
            ComposeOperation.Up,
            debugReview.ReviewToken,
            new[] { "debug" });

        profileUp.Success.Should().BeTrue(profileUp.Message);
        harness.Driver.RunSpecs.Select(spec => spec.Name).Should().Equal("profiled_web", "profiled_debug", "profiled_metrics");
        harness.Driver.MutatingCalls.Should().NotContain(call => call.Contains("builder", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Profiles_ReviewTokenForDifferentSelection_IsRefusedWithoutRuntimeMutation()
    {
        const string yaml = """
            name: profilemismatch
            services:
              web:
                image: nginx:alpine
              debug:
                image: busybox
                profiles: [debug]
            """;
        var harness = new Harness(_directory);
        await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        var debugReview = await harness.Service.ReviewAsync("profilemismatch", new[] { "debug" });

        var mismatch = await harness.Service.ApplyAsync(
            "profilemismatch",
            ComposeOperation.Up,
            debugReview!.ReviewToken,
            Array.Empty<string>());

        mismatch.Success.Should().BeFalse();
        mismatch.FailureReason.Should().Be("config_drift");
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Store.Get("profilemismatch")!.Applied.Should().BeNull();
    }

    [Fact]
    public async Task Profiles_BlockedInactiveService_DoesNotBlockDefaultUpButBlocksWhenSelected()
    {
        const string yaml = """
            name: inactiveblock
            services:
              web:
                image: nginx:alpine
              builder:
                image: builder:latest
                profiles: [dev]
                privileged: true
            """;
        var defaultHarness = new Harness(_directory);
        var imported = await defaultHarness.Service.ImportAsync(new ComposeImportRequest(yaml));
        imported.Review.CanApply.Should().BeTrue();
        var up = await defaultHarness.Service.ApplyAsync("inactiveblock", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);

        var devHarness = new Harness(Path.Combine(_directory, "dev"));
        var devImport = await devHarness.Service.ImportAsync(new ComposeImportRequest(yaml));
        var devReview = await devHarness.Service.ReviewAsync("inactiveblock", new[] { "dev" });
        devReview!.HasBlockers.Should().BeTrue();
        var blocked = await devHarness.Service.ApplyAsync(
            "inactiveblock",
            ComposeOperation.Up,
            devReview.ReviewToken,
            new[] { "dev" });
        blocked.Success.Should().BeFalse();
        blocked.FailureReason.Should().Be("blocked_configuration");
        devHarness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ImportAsync_FromSourcePathMergesSiblingOverrideAndExplicitFileGraphs()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, ".env"), "TAG=1.27\n");
        var basePath = Path.Combine(_directory, "docker-compose.yml");
        File.WriteAllText(basePath, """
            name: graphservice
            services:
              web:
                image: nginx:${TAG}
                environment:
                  BASE: base
            """);
        File.WriteAllText(Path.Combine(_directory, "docker-compose.override.yml"), """
            services:
              web:
                environment:
                  OVERRIDE: sibling
            """);
        var extraPath = Path.Combine(_directory, "extra.yml");
        File.WriteAllText(extraPath, """
            services:
              web:
                environment:
                  EXTRA: file
            """);
        var harness = new Harness(Path.Combine(_directory, "store"));

        var fromPath = await harness.Service.ImportAsync(new ComposeImportRequest("", SourcePath: basePath));

        fromPath.Project.ProjectName.Should().Be("graphservice");
        var baseService = harness.Store.Get("graphservice")!.Desired.Services["web"];
        baseService.Image.Should().Be("nginx:1.27");
        baseService.Environment["BASE"].Should().Be("base");
        baseService.Environment["OVERRIDE"].Should().Be("sibling");

        var explicitGraph = await harness.Service.ImportAsync(new ComposeImportRequest(File.ReadAllText(basePath), SourcePath: basePath)
        {
            MergeFiles = [extraPath]
        });
        var explicitService = harness.Store.Get("graphservice")!.Desired.Services["web"];
        explicitService.Environment["EXTRA"].Should().Be("file");
        explicitService.Environment.Should().NotContainKey("OVERRIDE");
        explicitGraph.Project.ConfigHash.Should().NotBe(fromPath.Project.ConfigHash);

        var missingHarness = new Harness(Path.Combine(_directory, "missing-store"));
        var act = () => missingHarness.Service.ImportAsync(new ComposeImportRequest("", SourcePath: basePath)
        {
            MergeFiles = [Path.Combine(_directory, "missing.yml")]
        });
        await act.Should().ThrowAsync<ComposeParseException>();
        missingHarness.Store.List().Should().BeEmpty();
        missingHarness.Driver.AllCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task StoreRoundTrip_ShouldPreserveGraphAndHealthcheckFieldsAndHashDeterministically()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "service.env"), $"""
            FROM_FILE=file-{SecretValue}
            """);
        const string yaml = """
            name: roundtrip
            services:
              web:
                image: nginx:alpine
                profiles: [debug]
                env_file: service.env
                depends_on:
                  db:
                    condition: service_healthy
                networks:
                  backend:
                    aliases: [web-alias]
                healthcheck:
                  test: [CMD-SHELL, "curl -f http://localhost || exit 1"]
                  interval: 10s
                  timeout: 5s
                  retries: 3
                  start_period: 2s
                environment:
                  SECRET: compose-unit-secret-do-not-leak
              db:
                image: postgres:16
            """;
        var harness = new Harness(_directory);

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(
            yaml,
            SourcePath: Path.Combine(_directory, "docker-compose.yml")));

        var storedText = File.ReadAllText(harness.Store.GetFilePath());
        storedText.Should().NotContain(SecretValue);
        storedText.Should().NotContain("file-compose-unit-secret-do-not-leak");

        var reloadedStore = new ComposeProjectStore(Path.Combine(_directory, "store-reload"), harness.Protector);
        var project = harness.Store.Get("roundtrip");
        project.Should().NotBeNull();
        reloadedStore.Save(project!);
        var roundTripped = reloadedStore.Get("roundtrip")!;
        var web = roundTripped.Desired.Services["web"];
        web.Profiles.Should().Equal("debug");
        web.EnvFiles.Should().Equal("service.env");
        web.Environment["FROM_FILE"].Should().Be($"file-{SecretValue}");
        web.DependsOn["db"].Should().Be("service_healthy");
        web.Networks["backend"].Aliases.Should().Equal("web-alias");
        web.Healthcheck!.Test.Should().Equal("CMD-SHELL", "curl -f http://localhost || exit 1");
        web.Healthcheck.Interval.Should().Be("10s");
        web.Healthcheck.Timeout.Should().Be("5s");
        web.Healthcheck.Retries.Should().Be(3);
        web.Healthcheck.StartPeriod.Should().Be("2s");
        roundTripped.Desired.ConfigHash.Should().Be(imported.Project.ConfigHash);
        roundTripped.Desired.ReviewRows.Should().NotBeEmpty();

        var hashOptions = new ComposeParseOptions { ProjectDirectory = _directory };
        var first = ComposeFileParser.Parse(yaml.Replace("name: roundtrip", "name: hashdemo", StringComparison.Ordinal), hashOptions);
        var second = ComposeFileParser.Parse(yaml.Replace("name: roundtrip", "name: hashdemo", StringComparison.Ordinal), hashOptions);
        first.ConfigHash.Should().Be(second.ConfigHash);
        var changed = ComposeFileParser.Parse(
            yaml.Replace("name: roundtrip", "name: hashdemo", StringComparison.Ordinal)
                .Replace("profiles: [debug]", "profiles: [other]", StringComparison.Ordinal),
            hashOptions);
        changed.ConfigHash.Should().NotBe(first.ConfigHash);
    }

    [Fact]
    public async Task TopLevelSecretsAndConfigs_StageVerifiedReadOnlyFilesMountThemAndRedactValues()
    {
        const string fileSecretSentinel = "file-secret-sentinel-237-distinctive";
        const string envSecretSentinel = "env-secret-sentinel-237-distinctive";
        const string inlineConfigSentinel = "inline-config-sentinel-237-distinctive";
        const string fileConfigSentinel = "file-config-sentinel-237-distinctive";
        const string secretTargetSentinel = "/run/secrets/target-sentinel-237";
        const string configTargetSentinel = "/etc/target-sentinel-237";

        Directory.CreateDirectory(_directory);
        var secretPath = Path.Combine(_directory, "db-password.txt");
        File.WriteAllText(secretPath, fileSecretSentinel);
        var fileConfigPath = Path.Combine(_directory, "app-file.conf");
        File.WriteAllText(fileConfigPath, fileConfigSentinel);
        var sourcePath = Path.Combine(_directory, "docker-compose.yml");
        const string yaml = """
            name: secretdemo
            secrets:
              db_password:
                file: ./db-password.txt
            configs:
              app_config:
                content: |
                  inline-config-sentinel-237-distinctive
                  second-config-line
              file_config:
                file: ./app-file.conf
            services:
              web:
                image: nginx:alpine
                environment:
                  API_TOKEN: env-secret-sentinel-237-distinctive
                secrets:
                  - source: db_password
                    target: /run/secrets/target-sentinel-237
                configs:
                  - source: app_config
                    target: /etc/target-sentinel-237
                  - source: file_config
                    target: /etc/file-config.conf
              worker:
                image: busybox:latest
                secrets:
                  - db_password
                configs:
                  - file_config
            """;
        var harness = new Harness(_directory);

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml, SourcePath: sourcePath));

        imported.Review.CanApply.Should().BeTrue();
        imported.Review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "secrets" && row.Outcome == ComposeReviewOutcome.Supported);
        imported.Review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "configs" && row.Outcome == ComposeReviewOutcome.Supported);
        var storedProject = harness.Store.Get("secretdemo")!;
        storedProject.Desired.Secrets["db_password"].Value.Should().Be(fileSecretSentinel);
        storedProject.Desired.Configs["app_config"].Content.Should().Contain(inlineConfigSentinel);
        storedProject.Desired.Configs["file_config"].Content.Should().Be(fileConfigSentinel);

        var storedText = File.ReadAllText(harness.Store.GetFilePath());
        var reviewJson = System.Text.Json.JsonSerializer.Serialize(imported.Review);
        foreach (var sentinel in new[]
                 {
                     fileSecretSentinel,
                     envSecretSentinel,
                     inlineConfigSentinel,
                     fileConfigSentinel,
                     secretTargetSentinel,
                     configTargetSentinel
                 })
        {
            storedText.Should().NotContain(sentinel);
            reviewJson.Should().NotContain(sentinel);
        }
        harness.Protector.ProtectCalls.Should().Contain(fileSecretSentinel);
        harness.Protector.ProtectCalls.Should().Contain(call => call.Contains(inlineConfigSentinel, StringComparison.Ordinal));

        var up = await harness.Service.ApplyAsync("secretdemo", ComposeOperation.Up, imported.Review.ReviewToken);

        up.Success.Should().BeTrue(up.Message);
        up.CreatedResources.Should().NotContain(resource => resource.StartsWith("staging:", StringComparison.Ordinal));
        var webRun = harness.Driver.RunSpecs.Single(spec => spec.Name == "secretdemo_web");
        var workerRun = harness.Driver.RunSpecs.Single(spec => spec.Name == "secretdemo_worker");
        var secretMount = webRun.Volumes.Single(volume => volume.EndsWith($"{secretTargetSentinel}:ro", StringComparison.Ordinal));
        var inlineMount = webRun.Volumes.Single(volume => volume.EndsWith($"{configTargetSentinel}:ro", StringComparison.Ordinal));
        var fileConfigMount = webRun.Volumes.Single(volume => volume.EndsWith("/etc/file-config.conf:ro", StringComparison.Ordinal));
        var defaultSecretMount = workerRun.Volumes.Single(volume => volume.EndsWith("/run/secrets/db_password:ro", StringComparison.Ordinal));
        var defaultConfigMount = workerRun.Volumes.Single(volume => volume.EndsWith("/file_config:ro", StringComparison.Ordinal));

        var secretSource = StagedSource(secretMount, secretTargetSentinel);
        var inlineSource = StagedSource(inlineMount, configTargetSentinel);
        var fileConfigSource = StagedSource(fileConfigMount, "/etc/file-config.conf");
        secretSource.Should().StartWith(Path.Combine(_directory, "compose-staging", "secretdemo"));
        File.ReadAllText(secretSource).Should().Be(fileSecretSentinel);
        File.ReadAllText(inlineSource).Should().Contain(inlineConfigSentinel);
        File.ReadAllText(fileConfigSource).Should().Be(fileConfigSentinel);
        (File.GetAttributes(secretSource) & FileAttributes.ReadOnly).Should().NotBe(0);
        (File.GetAttributes(inlineSource) & FileAttributes.ReadOnly).Should().NotBe(0);
        StagedSource(defaultSecretMount, "/run/secrets/db_password").Should().Be(secretSource);
        StagedSource(defaultConfigMount, "/file_config").Should().Be(fileConfigSource);

        var outcomeJson = System.Text.Json.JsonSerializer.Serialize(up);
        foreach (var sentinel in new[]
                 {
                     fileSecretSentinel,
                     envSecretSentinel,
                     inlineConfigSentinel,
                     fileConfigSentinel,
                     secretTargetSentinel,
                     configTargetSentinel
                 })
        {
            outcomeJson.Should().NotContain(sentinel);
        }

        // Re-applying the same read-only staging directory must remain idempotent.
        var secondReview = await harness.Service.ReviewAsync("secretdemo");
        var secondUp = await harness.Service.ApplyAsync("secretdemo", ComposeOperation.Up, secondReview!.ReviewToken);
        secondUp.Success.Should().BeTrue(secondUp.Message);
        harness.Driver.RunSpecs.Should().HaveCount(2);
        File.ReadAllText(secretSource).Should().Be(fileSecretSentinel);

        var downReview = await harness.Service.ReviewAsync("secretdemo", ComposeOperation.Down, Array.Empty<string>());
        var down = await harness.Service.ApplyAsync("secretdemo", ComposeOperation.Down, downReview!.ReviewToken);

        down.Success.Should().BeTrue(down.Message);
        Directory.Exists(Path.Combine(_directory, "compose-staging", "secretdemo")).Should().BeFalse();
        File.Exists(secretSource).Should().BeFalse();
    }

    [Fact]
    public async Task ApplyUp_WhenStagingFails_RefusesBeforeRuntimeMutationWithSafeMessage()
    {
        const string secretSentinel = "staging-failure-secret-sentinel-237";
        var harness = new Harness(_directory);
        const string yaml = """
            name: stagefail
            configs:
              inline_cfg:
                content: staging-failure-secret-sentinel-237
            services:
              web:
                image: nginx:alpine
                configs:
                  - inline_cfg
            """;
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        Directory.CreateDirectory(_directory);
        var blockingFile = Path.Combine(_directory, "compose-staging");
        File.WriteAllText(blockingFile, "not a directory");

        var outcome = await harness.Service.ApplyAsync("stagefail", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("staging_failed");
        outcome.Message.Should().NotContain(secretSentinel);
        System.Text.Json.JsonSerializer.Serialize(outcome).Should().NotContain(secretSentinel);
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Driver.RunSpecs.Should().BeEmpty();
        harness.Store.Get("stagefail")!.Applied.Should().BeNull();
        outcome.RetainedResources.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyUp_WhenRuntimeFailsAfterStaging_ReportsRetainedStagingCandidateHonestly()
    {
        const string secretSentinel = "runtime-staging-secret-237";
        const string targetSentinel = "/etc/runtime-target-237";
        var harness = new Harness(_directory);
        const string yaml = """
            name: stageretain
            configs:
              inline_cfg:
                content: runtime-staging-secret-237
            services:
              web:
                image: nginx:alpine
                configs:
                  - source: inline_cfg
                    target: /etc/runtime-target-237
            """;
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        harness.Driver.RunContainerError =
            $"wslc error (1): failed with {secretSentinel} at {targetSentinel}";

        var outcome = await harness.Service.ApplyAsync("stageretain", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("runtime_error");
        outcome.RetainedResources.Should().Contain("staging:stageretain");
        outcome.Message.Should().NotContain(secretSentinel);
        outcome.Message.Should().NotContain(targetSentinel);
        System.Text.Json.JsonSerializer.Serialize(outcome).Should().NotContain(secretSentinel);
        outcome.Services.Should().Contain(service => service.Error != null && !service.Error.Contains(secretSentinel));
        Directory.Exists(Path.Combine(_directory, "compose-staging", "stageretain")).Should().BeTrue();
        var stagedFile = Directory.GetFiles(
            Path.Combine(_directory, "compose-staging", "stageretain"),
            "*",
            SearchOption.AllDirectories).Single();
        File.ReadAllText(stagedFile).Should().Be(secretSentinel);
        File.SetAttributes(stagedFile, File.GetAttributes(stagedFile) & ~FileAttributes.ReadOnly);
    }

    [Fact]
    public async Task ApplyDown_WhenStagingCleanupFails_ReportsRetainedCandidateAndAllowsRetry()
    {
        const string secretSentinel = "cleanup-secret-sentinel-237";
        var harness = new Harness(_directory);
        const string yaml = """
            name: cleanupfail
            configs:
              inline_cfg:
                content: cleanup-secret-sentinel-237
            services:
              web:
                image: nginx:alpine
                configs:
                  - source: inline_cfg
                    target: /etc/cleanup-237
            """;
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        var up = await harness.Service.ApplyAsync("cleanupfail", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        var stagedFile = Directory.GetFiles(
            Path.Combine(_directory, "compose-staging", "cleanupfail"),
            "*",
            SearchOption.AllDirectories).Single();

        using (var hold = new FileStream(stagedFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var downReview = await harness.Service.ReviewAsync("cleanupfail", ComposeOperation.Down, Array.Empty<string>());
            var down = await harness.Service.ApplyAsync("cleanupfail", ComposeOperation.Down, downReview!.ReviewToken);

            down.Success.Should().BeFalse();
            down.FailureReason.Should().Be("staging_cleanup_failed");
            down.RetainedResources.Should().Contain("staging:cleanupfail");
            down.Message.Should().Contain("retained");
            System.Text.Json.JsonSerializer.Serialize(down).Should().NotContain(secretSentinel);
            Directory.Exists(Path.Combine(_directory, "compose-staging", "cleanupfail")).Should().BeTrue();
        }

        var retryReview = await harness.Service.ReviewAsync("cleanupfail", ComposeOperation.Down, Array.Empty<string>());
        var retry = await harness.Service.ApplyAsync("cleanupfail", ComposeOperation.Down, retryReview!.ReviewToken);

        retry.Success.Should().BeTrue(retry.Message);
        Directory.Exists(Path.Combine(_directory, "compose-staging", "cleanupfail")).Should().BeFalse();
    }

    [Fact]
    public async Task RemoveAsync_WhenContainerRemovalFails_ReportsRetainedStagingCandidateAndRetryCleansIt()
    {
        const string secretSentinel = "remove-failure-secret-237";
        var harness = new Harness(_directory);
        const string yaml = """
            name: removefail
            configs:
              inline_cfg:
                content: remove-failure-secret-237
            services:
              web:
                image: nginx:alpine
                configs:
                  - source: inline_cfg
                    target: /etc/remove-237
            """;
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));
        var up = await harness.Service.ApplyAsync("removefail", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        harness.Driver.RemoveContainerError = $"wslc error (1): failed with {secretSentinel}";

        var outcome = await harness.Service.RemoveAsync("removefail");

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("runtime_error");
        outcome.RetainedResources.Should().Contain("staging:removefail");
        outcome.Message.Should().NotContain(secretSentinel);
        System.Text.Json.JsonSerializer.Serialize(outcome).Should().NotContain(secretSentinel);
        Directory.Exists(Path.Combine(_directory, "compose-staging", "removefail")).Should().BeTrue();
        harness.Store.Get("removefail").Should().NotBeNull();

        harness.Driver.RemoveContainerError = null;
        var retry = await harness.Service.RemoveAsync("removefail");

        retry.Success.Should().BeTrue(retry.Message);
        Directory.Exists(Path.Combine(_directory, "compose-staging", "removefail")).Should().BeFalse();
        harness.Store.Get("removefail").Should().BeNull();
    }

    [Fact]
    public async Task ApplyUp_WhenTopLevelSecretValueChanges_RecreatesMountingServiceAndStagesNewValue()
    {
        const string firstValue = "rotation-secret-first-237";
        const string secondValue = "rotation-secret-second-237";
        Directory.CreateDirectory(_directory);
        var secretPath = Path.Combine(_directory, "rotating-secret.txt");
        File.WriteAllText(secretPath, firstValue);
        var sourcePath = Path.Combine(_directory, "docker-compose.yml");
        const string yaml = """
            name: rotation
            secrets:
              api_key:
                file: ./rotating-secret.txt
            services:
              web:
                image: nginx:alpine
                secrets:
                  - api_key
            """;
        var harness = new Harness(_directory);
        var firstImport = await harness.Service.ImportAsync(new ComposeImportRequest(yaml, SourcePath: sourcePath));
        var firstUp = await harness.Service.ApplyAsync("rotation", ComposeOperation.Up, firstImport.Review.ReviewToken);
        firstUp.Success.Should().BeTrue(firstUp.Message);
        var firstRun = harness.Driver.RunSpecs.Should().ContainSingle().Subject;
        var firstMount = firstRun.Volumes.Single();
        var firstStaged = StagedSource(firstMount, "/run/secrets/api_key");
        File.ReadAllText(firstStaged).Should().Be(firstValue);

        File.WriteAllText(secretPath, secondValue);
        var secondImport = await harness.Service.ImportAsync(new ComposeImportRequest(yaml, SourcePath: sourcePath));
        secondImport.Project.ConfigHash.Should().NotBe(firstImport.Project.ConfigHash);
        var secondUp = await harness.Service.ApplyAsync("rotation", ComposeOperation.Up, secondImport.Review.ReviewToken);

        secondUp.Success.Should().BeTrue(secondUp.Message);
        harness.Driver.RemovedContainers.Should().Contain("id-rotation_web");
        harness.Driver.RunSpecs.Should().HaveCount(2);
        var secondStaged = StagedSource(harness.Driver.RunSpecs[1].Volumes.Single(), "/run/secrets/api_key");
        secondStaged.Should().NotBe(firstStaged);
        File.ReadAllText(secondStaged).Should().Be(secondValue);
        File.Exists(firstStaged).Should().BeFalse();
        Directory.Exists(Path.GetDirectoryName(firstStaged)!).Should().BeFalse();

        var downReview = await harness.Service.ReviewAsync("rotation", ComposeOperation.Down, Array.Empty<string>());
        var down = await harness.Service.ApplyAsync("rotation", ComposeOperation.Down, downReview!.ReviewToken);
        down.Success.Should().BeTrue(down.Message);
        Directory.Exists(Path.Combine(_directory, "compose-staging", "rotation")).Should().BeFalse();
    }

    [Fact]
    public void ComposeRedaction_ScrubsSecretConfigValuesAndMountTargets()
    {
        const string secretSentinel = "redact-secret-237";
        const string configSentinel = "redact-config-237";
        const string targetSentinel = "/run/secrets/redact-target-237";
        var desired = new ComposeDesiredConfiguration
        {
            ProjectName = "redaction",
            Services = new Dictionary<string, ComposeServiceConfig>(StringComparer.Ordinal)
            {
                ["web"] = new()
                {
                    Name = "web",
                    Image = "nginx:alpine",
                    Secrets =
                    [
                        new ComposeSecretMount
                        {
                            Source = "db_password",
                            Target = targetSentinel
                        }
                    ]
                }
            },
            Secrets = new Dictionary<string, ComposeSecretConfig>(StringComparer.Ordinal)
            {
                ["db_password"] = new() { Name = "db_password", Value = secretSentinel }
            },
            Configs = new Dictionary<string, ComposeConfigConfig>(StringComparer.Ordinal)
            {
                ["app_config"] = new() { Name = "app_config", Content = configSentinel }
            }
        };

        var redacted = ComposeRedaction.Redact(
            $"failed db_password={secretSentinel} app_config={configSentinel} target={targetSentinel}",
            desired);

        redacted.Should().NotContain(secretSentinel);
        redacted.Should().NotContain(configSentinel);
        redacted.Should().NotContain(targetSentinel);
        redacted.Should().Contain("db_password");
        redacted.Should().Contain(ComposeRedaction.Placeholder);
    }

    private static string StagedSource(string volume, string target)
    {
        var suffix = $":{target}:ro";
        volume.Should().EndWith(suffix);
        return volume[..^suffix.Length];
    }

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
        public List<string> ProtectCalls { get; } = [];
        public string Protect(string plaintext)
        {
            ProtectCalls.Add(plaintext);
            return "protected:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plaintext));
        }
        public string Unprotect(string protectedValue)
        {
            var raw = protectedValue["protected:".Length..];
            return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(raw));
        }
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
        public string Status { get; init; } = "Up 1 minute";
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
        public List<string> RemovedContainers { get; } = [];
        public List<string> RemovedNetworks { get; } = [];
        public List<string> RemovedVolumes { get; } = [];
        public string? RunContainerError { get; set; }
        public string? RemoveContainerError { get; set; }
        public string ImagesJson { get; set; } = "[]";
        public IReadOnlyCollection<string> RemainingNetworks => _networks.Keys;
        public IReadOnlyCollection<string> RemainingVolumes => _volumes.Keys;

        public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);
        public Task<string> GetVersionAsync(CancellationToken ct) => Task.FromResult("wslc 3.0.5.0");
        public Task<WinContainers.Core.WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) => Task.FromResult(WinContainers.Core.WslcCapabilities.AllSupported());

        public Task<string> GetContainersAsync(CancellationToken ct)
        {
            AllCalls.Add("ps");
            var json = System.Text.Json.JsonSerializer.Serialize(_containers.Select(container => new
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
            return Task.FromResult("ok");
        }

        public Task<string> StopContainerAsync(string id, CancellationToken ct)
        {
            MutatingCalls.Add($"stop {id}");
            return Task.FromResult("ok");
        }

        public Task<string> RestartContainerAsync(string id, CancellationToken ct)
        {
            MutatingCalls.Add($"restart {id}");
            return Task.FromResult("ok");
        }

        public Task<string> RenameContainerAsync(string id, string name, CancellationToken ct) => Task.FromResult("ok");

        public Task<string> RemoveContainerAsync(string id, bool force = false, CancellationToken ct = default)
        {
            MutatingCalls.Add($"rm {id}");
            if (RemoveContainerError is not null)
                return Task.FromResult(RemoveContainerError);
            RemovedContainers.Add(id);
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
            Task.FromResult(new ImageIdentityEvidence(image, ImageId: $"sha256:{image}"));

        public Task<string> GetVolumesAsync(CancellationToken ct)
        {
            AllCalls.Add("volumes");
            var json = System.Text.Json.JsonSerializer.Serialize(_volumes.Select(pair => new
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
            _volumes.Remove(name);
            return Task.FromResult("ok");
        }

        public Task<string> InspectVolumeAsync(string name, CancellationToken ct) => Task.FromResult("{}");

        public Task<string> GetNetworksAsync(CancellationToken ct)
        {
            AllCalls.Add("networks");
            var json = System.Text.Json.JsonSerializer.Serialize(_networks.Select(pair => new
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

