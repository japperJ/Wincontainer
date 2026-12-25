using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime;
using WinContainers.Runtime.Compose;

namespace WinContainers.Tests.Unit.Compose;

/// <summary>
/// Exercises the full Compatibility Review contract through the Runtime façade with a temp project
/// store, a fake clock, and a recording fake driver whose capabilities and inventory are scripted.
/// </summary>
public sealed class ComposeReviewContractTests : IDisposable
{
    private const string EnvSecret = "env-secret-sentinel-234";
    private const string BuildArgSecret = "build-arg-sentinel-234";
    private const string ServiceSecretSentinel = "service-secret-content-sentinel-234";
    private const string ServiceConfigSentinel = "service-config-content-sentinel-234";
    private const string TopLevelSecretSentinel = "top-level-secret-file-sentinel-234";
    private const string TopLevelConfigSentinel = "top-level-config-content-sentinel-234";
    private const string IgnoredValueSentinel = "ignored-value-sentinel-234";

    private const string RichYaml = """
        name: demo
        foo: ignored-value-sentinel-234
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
              API_TOKEN: env-secret-sentinel-234
          worker:
            image: busybox:latest
            environment:
              WORKER_TOKEN: env-secret-sentinel-234
        """;

    private const string BlockedSensitiveYaml = """
        name: sensitive
        secrets:
          db_secret:
            file: ./top-level-secret-file-sentinel-234
        configs:
          app_cfg:
            content: top-level-config-content-sentinel-234
        services:
          web:
            image: nginx:alpine
            environment:
              API_TOKEN: env-secret-sentinel-234
            build:
              context: .
              args:
                BUILD_TOKEN: build-arg-sentinel-234
            secrets:
              - source: db_secret
                target: /run/service-secret-content-sentinel-234
            configs:
              - source: app_cfg
                target: /etc/service-config-content-sentinel-234
            unknown_setting: ignored-value-sentinel-234
        """;

    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory,
        "compose-review-tests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task Import_ProducesValueFreeReviewWithEngineAndInventoryEvidence()
    {
        var harness = new Harness(_directory);
        harness.Driver.AddImage("nginx", "alpine", "img-1");

        var result = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));

        result.Review.ProjectName.Should().Be("demo");
        result.Review.Engine.Should().NotBeNull();
        result.Review.Engine!.Probed.Should().BeTrue();
        result.Review.Engine.MeetsMinimumVersion.Should().BeTrue();
        result.Review.Engine.Version.Should().Be("3.0.5.0");
        result.Review.Engine.SupportedCapabilities.Should().Contain(WslcCapabilityNames.Labels);

        result.Review.Inventory.Should().NotBeNull();
        result.Review.Inventory!.Available.Should().BeTrue();
        result.Review.Inventory.Containers.Should().Be(0);
        result.Review.Inventory.Volumes.Should().Be(0);
        result.Review.Inventory.Networks.Should().Be(0);
        result.Review.Inventory.Images.Should().Be(1);

        var webRows = result.Review.Rows.Where(row => row.Service == "web").ToList();
        webRows.Should().Contain(row => row.Setting == "image" && row.Outcome == ComposeReviewOutcome.Supported);
        webRows.Should().Contain(row => row.Setting == "container_name" && row.Outcome == ComposeReviewOutcome.Supported);
        webRows.Should().Contain(row => row.Setting == "ports" && row.Outcome == ComposeReviewOutcome.Supported);
        webRows.Should().Contain(row => row.Setting == "volumes" && row.Outcome == ComposeReviewOutcome.Supported);
        webRows.Should().Contain(row => row.Setting == "environment" && row.Outcome == ComposeReviewOutcome.Supported);
        webRows.Should().Contain(row => row.Setting == "network" && row.Outcome == ComposeReviewOutcome.Supported);
        webRows.Single(row => row.Setting == "image").Message.Should().Contain("available locally");
        webRows.Single(row => row.Setting == "network").Message.Should().Contain("will be created");

        result.Review.Rows.Should().Contain(row =>
            row.Service == string.Empty
            && row.Setting == "engine"
            && row.Outcome == ComposeReviewOutcome.Supported);
        result.Review.Rows.Should().Contain(row =>
            row.Service == string.Empty
            && row.Setting == "inventory"
            && row.Outcome == ComposeReviewOutcome.Supported);
        result.Review.Rows.Should().Contain(row =>
            row.Setting == "foo" && row.Outcome == ComposeReviewOutcome.Ignored);

        var reviewJson = JsonSerializer.Serialize(result.Review, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        reviewJson.Should().NotContain(EnvSecret);
        reviewJson.Should().NotContain("hello");
        reviewJson.Should().NotContain("/usr/share/nginx/html");
        reviewJson.Should().NotContain(IgnoredValueSentinel);
        reviewJson.Should().Contain("API_TOKEN");
        reviewJson.Should().Contain("\"outcome\":\"supported\"");
        reviewJson.Should().Contain("\"outcome\":\"ignored-warning\"");

        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Import_BuildBackedService_ReviewsSupportedRowWithCapabilityEvidenceAndNamesOnly()
    {
        var harness = new Harness(_directory);
        var projectDirectory = Path.Combine(_directory, "build-project");
        Directory.CreateDirectory(projectDirectory);
        File.WriteAllText(Path.Combine(projectDirectory, "Dockerfile"), "FROM scratch\n");
        var yaml = $"""
            name: builddemo
            services:
              web:
                build:
                  context: .
                  dockerfile: Dockerfile
                  args:
                    TOKEN: "{BuildArgSecret}"
                    EXPLICIT: visible-value-is-not-a-secret
                  target: runtime
                  labels:
                    org.example.build: "yes"
                  pull: true
                  no_cache: true
            """;

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(
            yaml,
            SourcePath: Path.Combine(projectDirectory, "compose.yml")));

        imported.Review.HasBlockers.Should().BeFalse();
        imported.Review.CanApply.Should().BeTrue();
        imported.Review.Engine!.SupportedCapabilities.Should().Contain(WslcCapabilityNames.ImageBuild);
        var summary = imported.Review.Services.Should().ContainSingle(service => service.Service == "web").Subject;
        summary.Image.Should().Be("builddemo-web");
        summary.BuildArgumentNames.Should().Equal("EXPLICIT", "TOKEN");

        var buildRow = imported.Review.Rows.Should().ContainSingle(row =>
            row.Service == "web" && row.Setting == "build").Subject;
        buildRow.Outcome.Should().Be(ComposeReviewOutcome.Supported);
        buildRow.Message.Should().Contain("Image Build will produce image 'builddemo-web'");
        buildRow.Message.Should().Contain("Build Arguments configured: EXPLICIT, TOKEN");
        buildRow.Message.Should().Contain("TOKEN");
        buildRow.Message.Should().NotContain(BuildArgSecret);

        var imageRow = imported.Review.Rows.Should().ContainSingle(row =>
            row.Service == "web" && row.Setting == "image").Subject;
        imageRow.Outcome.Should().Be(ComposeReviewOutcome.Supported);
        imageRow.Message.Should().Contain("built");

        var reviewJson = JsonSerializer.Serialize(imported.Review);
        reviewJson.Should().NotContain(BuildArgSecret);
        reviewJson.Should().Contain("TOKEN");
        var storedText = File.ReadAllText(harness.Store.GetFilePath());
        storedText.Should().NotContain(BuildArgSecret);
        var stored = harness.Store.Get("builddemo")!.Desired.Services["web"];
        stored.Build!.BuildArgs!["TOKEN"].Should().Be(BuildArgSecret);
        stored.Build.ContextPath.Should().Be(Path.GetFullPath(projectDirectory));
    }

    [Fact]
    public async Task Import_BuildBackedService_DisplayRowsIncludeSupportedBuildRowAndHideRoutineSupportedRows()
    {
        var harness = new Harness(_directory);
        var projectDirectory = Path.Combine(_directory, "build-display-rows");
        Directory.CreateDirectory(projectDirectory);
        File.WriteAllText(Path.Combine(projectDirectory, "Dockerfile"), "FROM scratch\n");
        var yaml = $"""
            name: buildrows
            services:
              web:
                build:
                  context: .
                  dockerfile: Dockerfile
                  args:
                    TOKEN: "{BuildArgSecret}"
                  target: runtime
            """;

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(
            yaml,
            SourcePath: Path.Combine(projectDirectory, "compose.yml")));

        imported.Review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "image" && row.Outcome == ComposeReviewOutcome.Supported);
        var buildRow = imported.Review.GetDisplayRows().Should().ContainSingle(row =>
            row.Service == "web" && row.Setting == "build").Subject;
        buildRow.Outcome.Should().Be(ComposeReviewOutcome.Supported);
        buildRow.Message.Should().Contain("buildrows-web");
        buildRow.Message.Should().Contain("Target stage: 'runtime'");
        buildRow.Message.Should().Contain("TOKEN");
        buildRow.Message.Should().Contain("Engine Image Build capability is available.");
        buildRow.Message.Should().NotContain(BuildArgSecret);
        imported.Review.GetDisplayRows().Should().NotContain(row =>
            row.Outcome == ComposeReviewOutcome.Supported && row.Setting != "build");
    }

    [Fact]
    public async Task Import_BuildBackedService_BlocksReviewAndUpWhenImageBuildCapabilityIsMissing()
    {
        var harness = new Harness(_directory);
        harness.Driver.Capabilities = MissingCapability(WslcCapabilityNames.ImageBuild);
        var projectDirectory = Path.Combine(_directory, "build-capability");
        Directory.CreateDirectory(projectDirectory);
        File.WriteAllText(Path.Combine(projectDirectory, "Dockerfile"), "FROM scratch\n");
        var yaml = """
            name: buildcap
            services:
              web:
                build: .
            """;

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(
            yaml,
            SourcePath: Path.Combine(projectDirectory, "compose.yml")));

        imported.Review.Engine!.MissingCapabilities.Should().Contain(WslcCapabilityNames.ImageBuild);
        imported.Review.Engine.SupportedCapabilities.Should().NotContain(WslcCapabilityNames.ImageBuild);
        var buildRow = imported.Review.Rows.Should().ContainSingle(row =>
            row.Service == "web" && row.Setting == "build").Subject;
        buildRow.Outcome.Should().Be(ComposeReviewOutcome.Blocked);
        buildRow.Message.Should().Contain("Image Build requires engine support");
        imported.Review.GetDisplayRows().Should().Contain(row =>
            row.Service == "web" && row.Setting == "build" && row.Outcome == ComposeReviewOutcome.Blocked);
        imported.Review.HasBlockers.Should().BeTrue();
        imported.Review.CanApply.Should().BeFalse();

        var outcome = await harness.Service.ApplyAsync("buildcap", ComposeOperation.Up, imported.Review.ReviewToken);
        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("blocked_configuration");
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Import_PastedBuildWithRelativeContext_IsBlockedNotRejectedAndPreventsUp()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: pastedbuild
            services:
              web:
                build: .
            """;

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));

        imported.Review.HasBlockers.Should().BeTrue();
        imported.Review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build" && row.Outcome == ComposeReviewOutcome.Blocked);
        imported.Review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build.context" && row.Outcome == ComposeReviewOutcome.Blocked);
        var outcome = await harness.Service.ApplyAsync("pastedbuild", ComposeOperation.Up, imported.Review.ReviewToken);
        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("blocked_configuration");
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyUp_BuildBackedService_BuildFailureOutcomeRedactsBuildArgumentValues()
    {
        var harness = new Harness(_directory);
        var projectDirectory = Path.Combine(_directory, "build-failure-outcome");
        Directory.CreateDirectory(projectDirectory);
        File.WriteAllText(Path.Combine(projectDirectory, "Dockerfile"), "FROM scratch\n");
        var yaml = $"""
            name: buildfailure
            services:
              web:
                build:
                  context: .
                  dockerfile: Dockerfile
                  args:
                    TOKEN: "{BuildArgSecret}"
            """;
        harness.Driver.BuildHandler = _ => Task.FromResult(
            new ImageBuildExecutionResult(1, $"engine log TOKEN={BuildArgSecret}", string.Empty, false));
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(
            yaml,
            SourcePath: Path.Combine(projectDirectory, "compose.yml")));
        imported.Review.HasBlockers.Should().BeFalse();

        var outcome = await harness.Service.ApplyAsync("buildfailure", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be(ImageBuildFailureKinds.BuildFailed);
        var failedService = outcome.Services.Should().ContainSingle(entry => entry.Service == "web").Subject;
        failedService.Action.Should().Be("build");
        failedService.Status.Should().Be("failed");
        failedService.FailureKind.Should().Be(ImageBuildFailureKinds.BuildFailed);
        failedService.Error.Should().Contain("***").And.NotContain(BuildArgSecret);
        JsonSerializer.Serialize(imported.Review).Should().NotContain(BuildArgSecret);
        JsonSerializer.Serialize(outcome).Should().NotContain(BuildArgSecret);
        File.ReadAllText(harness.Store.GetFilePath()).Should().NotContain(BuildArgSecret);
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyUp_BuildBackedService_PolicyDenialRetainsPolicyBlockedAndRedactsBuildArguments()
    {
        var harness = new Harness(_directory);
        var projectDirectory = Path.Combine(_directory, "build-policy-outcome");
        Directory.CreateDirectory(projectDirectory);
        File.WriteAllText(Path.Combine(projectDirectory, "Dockerfile"), "FROM scratch\n");
        var yaml = $"""
            name: buildpolicy
            services:
              web:
                build:
                  context: .
                  args:
                    TOKEN: "{BuildArgSecret}"
            """;
        harness.Driver.BuildHandler = _ => Task.FromResult(new ImageBuildExecutionResult(
            1,
            $"echo {BuildArgSecret}",
            "WSLC_E_REGISTRY_BLOCKED_BY_POLICY: registry denied",
            false));
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(
            yaml,
            SourcePath: Path.Combine(projectDirectory, "compose.yml")));

        var outcome = await harness.Service.ApplyAsync("buildpolicy", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be(ImageBuildFailureKinds.PolicyBlocked);
        var failedService = outcome.Services.Should().ContainSingle(entry => entry.Service == "web").Subject;
        failedService.FailureKind.Should().Be(ImageBuildFailureKinds.PolicyBlocked);
        failedService.Error.Should().Contain("WSLContainerRegistryAllowlist");
        failedService.Error.Should().NotContain(BuildArgSecret);
        JsonSerializer.Serialize(outcome).Should().NotContain(BuildArgSecret);
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Review_RevalidatesStoredBuildPathsAndBlocksWhenDockerfileDisappears()
    {
        var harness = new Harness(_directory);
        var projectDirectory = Path.Combine(_directory, "build-revalidate");
        Directory.CreateDirectory(projectDirectory);
        var dockerfilePath = Path.Combine(projectDirectory, "Dockerfile");
        File.WriteAllText(dockerfilePath, "FROM scratch\n");
        const string yaml = """
            name: rebuildvalidated
            services:
              web:
                build:
                  context: .
                  dockerfile: Dockerfile
            """;
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(
            yaml,
            SourcePath: Path.Combine(projectDirectory, "compose.yml")));
        imported.Review.CanApply.Should().BeTrue();

        File.Delete(dockerfilePath);
        var review = await harness.Service.ReviewAsync("rebuildvalidated");

        review.Should().NotBeNull();
        review!.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build.dockerfile" && row.Outcome == ComposeReviewOutcome.Blocked);
        review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build" && row.Outcome == ComposeReviewOutcome.Blocked);
        review.CanApply.Should().BeFalse();
    }

    [Fact]
    public async Task Import_UnresolvedRelativeContext_DoesNotPersistDockerfileResolvedAgainstProcessCwd()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: unresolvedbuild
            services:
              web:
                build:
                  context: ./app
                  dockerfile: docker/Dockerfile
            """;

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));

        imported.Review.CanApply.Should().BeFalse();
        imported.Review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build.context" && row.Outcome == ComposeReviewOutcome.Blocked);
        imported.Review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build" && row.Outcome == ComposeReviewOutcome.Blocked);
        var storedBuild = harness.Store.Get("unresolvedbuild")!.Desired.Services["web"].Build!;
        storedBuild.ContextPath.Should().Be("./app");
        storedBuild.Dockerfile.Should().Be("docker/Dockerfile");
        Path.IsPathFullyQualified(storedBuild.Dockerfile!).Should().BeFalse();

        var review = await harness.Service.ReviewAsync("unresolvedbuild");

        review.Should().NotBeNull();
        review!.CanApply.Should().BeFalse();
        review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build.context" && row.Outcome == ComposeReviewOutcome.Blocked);
        harness.Driver.BuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task ImportAndReview_StdinDockerfile_RemainsBlockedAsStdinEvenWhenLiteralDashFileExists()
    {
        var harness = new Harness(_directory);
        var projectDirectory = Path.Combine(_directory, "stdin-dockerfile");
        Directory.CreateDirectory(projectDirectory);
        File.WriteAllText(Path.Combine(projectDirectory, "-"), "FROM scratch\n");
        File.WriteAllText(Path.Combine(projectDirectory, "Dockerfile"), "FROM scratch\n");
        var yaml = """
            name: stdindockerfile
            services:
              web:
                build:
                  context: .
                  dockerfile: "-"
            """;

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(
            yaml,
            SourcePath: Path.Combine(projectDirectory, "compose.yml")));

        imported.Review.CanApply.Should().BeFalse();
        imported.Review.Rows.Should().Contain(row =>
            row.Service == "web"
            && row.Setting == "build.dockerfile"
            && row.Outcome == ComposeReviewOutcome.Blocked
            && row.Message.Contains("stdin", StringComparison.OrdinalIgnoreCase));
        harness.Store.Get("stdindockerfile")!.Desired.Services["web"].Build!.Dockerfile.Should().Be("-");

        var review = await harness.Service.ReviewAsync("stdindockerfile");

        review.Should().NotBeNull();
        review!.CanApply.Should().BeFalse();
        review.Rows.Should().Contain(row =>
            row.Service == "web"
            && row.Setting == "build.dockerfile"
            && row.Outcome == ComposeReviewOutcome.Blocked
            && row.Message.Contains("stdin", StringComparison.OrdinalIgnoreCase));
        harness.Driver.BuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Review_UnblocksStoredBuildPathsWhenMissingContextAndDockerfileAppear()
    {
        var harness = new Harness(_directory);
        var projectDirectory = Path.Combine(_directory, "build-unblock");
        Directory.CreateDirectory(projectDirectory);
        const string yaml = """
            name: buildunblock
            services:
              web:
                build:
                  context: ./context
                  dockerfile: Dockerfile
            """;
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(
            yaml,
            SourcePath: Path.Combine(projectDirectory, "compose.yml")));

        imported.Review.HasBlockers.Should().BeTrue();
        imported.Review.CanApply.Should().BeFalse();
        imported.Review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build.context" && row.Outcome == ComposeReviewOutcome.Blocked);
        imported.Review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build" && row.Outcome == ComposeReviewOutcome.Blocked);

        var contextDirectory = Path.Combine(projectDirectory, "context");
        Directory.CreateDirectory(contextDirectory);
        File.WriteAllText(Path.Combine(contextDirectory, "Dockerfile"), "FROM scratch\n");

        var review = await harness.Service.ReviewAsync("buildunblock");

        review.Should().NotBeNull();
        review!.HasBlockers.Should().BeFalse();
        review.CanApply.Should().BeTrue();
        review.Rows.Should().NotContain(row =>
            row.Service == "web" && row.Setting == "build" && row.Outcome == ComposeReviewOutcome.Blocked);
        review.Rows.Should().ContainSingle(row =>
            row.Service == "web" && row.Setting == "build" && row.Outcome == ComposeReviewOutcome.Supported);

        var outcome = await harness.Service.ApplyAsync("buildunblock", ComposeOperation.Up, review.ReviewToken);
        outcome.Success.Should().BeTrue(outcome.Message);
        harness.Driver.BuildRequests.Should().ContainSingle(request =>
            request.ContextPath == Path.GetFullPath(contextDirectory)
            && request.Dockerfile == Path.GetFullPath(Path.Combine(contextDirectory, "Dockerfile")));
    }

    [Fact]
    public async Task Review_BlocksStoredBuildPathsWhenContextDisappearsAfterImport()
    {
        var harness = new Harness(_directory);
        var projectDirectory = Path.Combine(_directory, "build-context-disappears");
        var contextDirectory = Path.Combine(projectDirectory, "context");
        Directory.CreateDirectory(contextDirectory);
        File.WriteAllText(Path.Combine(contextDirectory, "Dockerfile"), "FROM scratch\n");
        const string yaml = """
            name: builddisappears
            services:
              web:
                build:
                  context: ./context
                  dockerfile: Dockerfile
            """;
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(
            yaml,
            SourcePath: Path.Combine(projectDirectory, "compose.yml")));
        imported.Review.CanApply.Should().BeTrue();

        Directory.Delete(contextDirectory, recursive: true);
        var review = await harness.Service.ReviewAsync("builddisappears");

        review.Should().NotBeNull();
        review!.CanApply.Should().BeFalse();
        review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build.context" && row.Outcome == ComposeReviewOutcome.Blocked);
        review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "build" && row.Outcome == ComposeReviewOutcome.Blocked);
    }

    [Fact]
    public async Task Import_UnsupportedRestartPolicy_IsBlockedBeforeApply()
    {
        var harness = new Harness(_directory);
        const string yaml = """
            name: restart-demo
            services:
              web:
                image: nginx:alpine
                container_name: restart-demo-web
                restart: unless-stopped
            """;

        var result = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));

        var row = result.Review.Rows.Should().ContainSingle(candidate =>
            candidate.Service == "web"
            && candidate.Setting == "restart"
            && candidate.Outcome == ComposeReviewOutcome.Blocked).Subject;
        row.Message.Should().Contain("unless-stopped");
        result.Review.CanApply.Should().BeFalse();

        var outcome = await harness.Service.ApplyAsync(
            "restart-demo",
            ComposeOperation.Up,
            result.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("blocked_configuration");
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Import_MissingRequiredEngineCapability_BlocksSettingWithoutRaisingWslFloor()
    {
        var harness = new Harness(_directory);
        harness.Driver.Capabilities = MissingCapability(WslcCapabilityNames.Ports);

        var result = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));

        result.Review.Engine!.Version.Should().Be("3.0.5.0");
        result.Review.Engine.MeetsMinimumVersion.Should().BeTrue();
        result.Review.Engine.MissingCapabilities.Should().Contain(WslcCapabilityNames.Ports);
        result.Review.Rows.Should().Contain(row =>
            row.Service == string.Empty
            && row.Setting == "engine"
            && row.Outcome == ComposeReviewOutcome.Supported);

        var portsRow = result.Review.Rows.Should().ContainSingle(row =>
            row.Service == "web"
            && row.Setting == "ports"
            && row.Outcome == ComposeReviewOutcome.Blocked).Subject;
        portsRow.Message.Should().Contain("publish");
        result.Review.HasBlockers.Should().BeTrue();
        result.Review.CanApply.Should().BeFalse();

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, result.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("blocked_configuration");
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Store.Get("demo")!.Applied.Should().BeNull();
    }

    [Fact]
    public async Task Import_OldEngineAtFloor_MissingOptionalCapabilityApproximatesInsteadOfBlocking()
    {
        var harness = new Harness(_directory);
        harness.Driver.Capabilities = new WslcCapabilities
        {
            Version = "2.9.3.0",
            ParsedVersion = new Version(2, 9, 3, 0),
            ProbeSucceeded = true,
            MeetsMinimumVersion = true,
            SupportedCapabilities = WslcCapabilityNames.All
                .Where(name => name is not WslcCapabilityNames.NetworkLabels and not WslcCapabilityNames.VolumeLabels)
                .ToList(),
            MissingCapabilities = [WslcCapabilityNames.NetworkLabels, WslcCapabilityNames.VolumeLabels]
        };

        var result = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));

        result.Review.Engine!.Version.Should().Be("2.9.3.0");
        result.Review.Engine.MeetsMinimumVersion.Should().BeTrue();
        result.Review.Engine.MissingCapabilities.Should().Contain(WslcCapabilityNames.NetworkLabels);
        result.Review.HasBlockers.Should().BeFalse();

        var networkRow = result.Review.Rows.Should().ContainSingle(row =>
            row.Service == "web"
            && row.Setting == "network"
            && row.Outcome == ComposeReviewOutcome.Approximated).Subject;
        networkRow.Message.Should().Contain("labels");

        var volumeRow = result.Review.Rows.Should().ContainSingle(row =>
            row.Service == "web"
            && row.Setting == "volumes"
            && row.Outcome == ComposeReviewOutcome.Approximated).Subject;
        volumeRow.Message.Should().Contain("labels");

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, result.Review.ReviewToken);
        outcome.Success.Should().BeTrue(outcome.Message);
    }

    [Fact]
    public async Task Apply_OldEngineWithoutResourceLabelSupport_CreatesResourcesWithoutLabels()
    {
        var harness = new Harness(_directory);
        harness.Driver.Capabilities = new WslcCapabilities
        {
            Version = "2.9.3.0",
            ParsedVersion = new Version(2, 9, 3, 0),
            ProbeSucceeded = true,
            MeetsMinimumVersion = true,
            SupportedCapabilities = WslcCapabilityNames.All
                .Where(name => name is not WslcCapabilityNames.NetworkLabels and not WslcCapabilityNames.VolumeLabels)
                .ToList(),
            MissingCapabilities = [WslcCapabilityNames.NetworkLabels, WslcCapabilityNames.VolumeLabels]
        };

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));
        imported.Review.Rows.Should().Contain(row =>
            row.Service == "web"
            && row.Setting == "network"
            && row.Outcome == ComposeReviewOutcome.Approximated);
        imported.Review.Rows.Should().Contain(row =>
            row.Service == "web"
            && row.Setting == "volumes"
            && row.Outcome == ComposeReviewOutcome.Approximated);

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeTrue(outcome.Message);
        harness.Driver.NetworkCreates.Should().ContainSingle().Which.Labels.Should().BeEmpty();
        harness.Driver.VolumeCreates.Should().ContainSingle().Which.Labels.Should().BeEmpty();
        var run = harness.Driver.RunSpecs.Should().NotBeEmpty().And.Subject.First();
        run.Labels.Should().ContainKey(ComposeLabels.Project);
    }

    [Fact]
    public async Task Import_EngineBelowFloor_BlocksWithExplicitUpgradeMessage()
    {
        var harness = new Harness(_directory);
        var belowFloor = WslcCapabilities.AllSupported("2.1.5.0", new Version(2, 1, 5, 0));
        harness.Driver.Capabilities = belowFloor with { MeetsMinimumVersion = false };

        var result = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));

        result.Review.Engine!.MeetsMinimumVersion.Should().BeFalse();
        var engineRow = result.Review.Rows.Should().ContainSingle(row =>
            row.Service == string.Empty
            && row.Setting == "engine"
            && row.Outcome == ComposeReviewOutcome.Blocked).Subject;
        engineRow.Message.Should().Contain("2.9.3");
        engineRow.Message.Should().Contain("wsl --update");
        result.Review.HasBlockers.Should().BeTrue();

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, result.Review.ReviewToken);
        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("blocked_configuration");
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Import_UnavailableEngineProbe_BlocksWithoutCrypticFailure()
    {
        var harness = new Harness(_directory);
        harness.Driver.Capabilities = WslcCapabilities.Unavailable();

        var result = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));

        result.Review.Engine!.Probed.Should().BeFalse();
        var engineRow = result.Review.Rows.Should().ContainSingle(row =>
            row.Service == string.Empty
            && row.Setting == "engine"
            && row.Outcome == ComposeReviewOutcome.Blocked).Subject;
        engineRow.Message.Should().Contain("could not be probed");
        engineRow.Message.Should().Contain("wsl --update");

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, result.Review.ReviewToken);
        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("blocked_configuration");
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Import_ContainerNameCollisionWithUnownedContainer_Blocks()
    {
        var harness = new Harness(_directory);
        harness.Driver.AddContainer("other-id", "demo-web", new Dictionary<string, string>
        {
            [ComposeLabels.Project] = "someone-else"
        });

        var result = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));

        var row = result.Review.Rows.Should().ContainSingle(candidate =>
            candidate.Service == "web"
            && candidate.Setting == "container_name"
            && candidate.Outcome == ComposeReviewOutcome.Blocked).Subject;
        row.Message.Should().Contain("demo-web");
        result.Review.HasBlockers.Should().BeTrue();

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, result.Review.ReviewToken);
        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("container_name_conflict");
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Import_ContainerNameOwnedBySameProjectService_IsNotBlocked()
    {
        var harness = new Harness(_directory);
        harness.Driver.AddContainer("owned-id", "demo-web", new Dictionary<string, string>
        {
            [ComposeLabels.Project] = "demo",
            [ComposeLabels.Service] = "web",
            [ComposeLabels.Managed] = "true"
        });

        var result = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));

        result.Review.Rows.Should().Contain(row =>
            row.Service == "web"
            && row.Setting == "container_name"
            && row.Outcome == ComposeReviewOutcome.Supported);
        result.Review.HasBlockers.Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Apply_WithMissingToken_MutatesNothing(string? token)
    {
        var harness = new Harness(_directory);
        await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, token);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("invalid_token");
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Store.Get("demo")!.Applied.Should().BeNull();
    }

    [Theory]
    [InlineData("container")]
    [InlineData("volume")]
    [InlineData("network")]
    public async Task Apply_WhenInventoryDriftsAfterReview_RejectsStaleAndConsumesToken(string driftKind)
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));

        switch (driftKind)
        {
            case "container":
                harness.Driver.AddContainer("external-id", "external-web");
                break;
            case "volume":
                harness.Driver.AddVolume("external-volume");
                break;
            case "network":
                harness.Driver.AddNetwork("external-network");
                break;
        }

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("inventory_drift");
        outcome.Message.Should().Contain("inventory");
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Store.Get("demo")!.Applied.Should().BeNull();

        var retry = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        retry.FailureReason.Should().Be("invalid_token");
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Apply_WhenImageInventoryDriftsAfterReview_RejectsStaleWithoutMutation()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));
        harness.Driver.AddImage("nginx", "alpine", "img-appeared");

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("image_drift");
        outcome.Message.Should().Contain("image");
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Store.Get("demo")!.Applied.Should().BeNull();
    }

    [Fact]
    public async Task ApplyDown_WhenInventoryDriftsAfterReview_RejectsStaleWithoutMutation()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        var downReview = await harness.Service.ReviewAsync("demo", ComposeOperation.Down, Array.Empty<string>());
        downReview.Should().NotBeNull();
        var mutationsBefore = harness.Driver.MutatingCalls.Count;
        harness.Driver.AddNetwork("external-network");

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Down, downReview!.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("inventory_drift");
        harness.Driver.MutatingCalls.Should().HaveCount(mutationsBefore);
        harness.Store.Get("demo")!.Applied!.CreatedNetworks.Should().Contain("demo_default");
    }

    [Fact]
    public async Task Apply_WhenFreshCapabilitiesNoLongerSupportReview_RejectsWithoutMutation()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));
        harness.Driver.Capabilities = MissingCapability(WslcCapabilityNames.Labels);

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("blocked_configuration");
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Store.Get("demo")!.Applied.Should().BeNull();
    }

    [Fact]
    public async Task Review_MissingNetworkAliasCapability_BlocksServiceEvenWithoutExplicitAliases()
    {
        var harness = new Harness(_directory);
        harness.Driver.Capabilities = MissingCapability(WslcCapabilityNames.NetworkAlias);
        const string yaml = """
            name: aliascap
            services:
              web:
                image: nginx:alpine
            """;

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));

        imported.Review.Rows.Should().Contain(row =>
            row.Service == "web"
            && row.Setting == "network_aliases"
            && row.Outcome == ComposeReviewOutcome.Blocked);
        imported.Review.HasBlockers.Should().BeTrue();
        var outcome = await harness.Service.ApplyAsync("aliascap", ComposeOperation.Up, imported.Review.ReviewToken);
        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("blocked_configuration");
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ReviewAndRefusedOutcome_NeverContainSensitivePropertyValues()
    {
        var harness = new Harness(_directory);

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(BlockedSensitiveYaml));
        var outcome = await harness.Service.ApplyAsync("sensitive", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("blocked_configuration");

        var reviewJson = JsonSerializer.Serialize(imported.Review);
        var outcomeJson = JsonSerializer.Serialize(outcome);
        var storedText = File.ReadAllText(harness.Store.GetFilePath());

        foreach (var sentinel in new[]
                 {
                     EnvSecret,
                     BuildArgSecret,
                     ServiceSecretSentinel,
                     ServiceConfigSentinel,
                     TopLevelSecretSentinel,
                     TopLevelConfigSentinel,
                     IgnoredValueSentinel
                 })
        {
            reviewJson.Should().NotContain(sentinel);
            outcomeJson.Should().NotContain(sentinel);
            storedText.Should().NotContain(sentinel);
        }

        reviewJson.Should().Contain("API_TOKEN");
        reviewJson.Should().Contain("BUILD_TOKEN");
        reviewJson.Should().Contain("build");
        reviewJson.Should().Contain("secrets");
        reviewJson.Should().Contain("configs");
        reviewJson.Should().Contain("unknown_setting");
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyOutcome_WhenRuntimeEchoesSecretValue_RedactsBeforeReturning()
    {
        var harness = new Harness(_directory);
        var yaml = """
            name: runtime
            services:
              web:
                image: nginx:alpine
                environment:
                  API_TOKEN: env-secret-sentinel-234
            """;
        harness.Driver.RunContainerError =
            $"wslc error (1): failed API_TOKEN={EnvSecret} with ./{ServiceSecretSentinel}";
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml));

        var outcome = await harness.Service.ApplyAsync("runtime", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        var message = outcome.Message ?? string.Empty;
        message.Should().NotContain(EnvSecret);
        message.Should().NotContain("API_TOKEN=" + EnvSecret);
        message.Should().Contain("***");
        var outcomeJson = JsonSerializer.Serialize(outcome);
        outcomeJson.Should().NotContain(EnvSecret);
        outcome.Services.Should().Contain(service => service.Error != null && !service.Error.Contains(EnvSecret));
    }

    [Fact]
    public async Task ApplyUp_AfterStop_AllowsRelativeStatusTextChangesButRejectsRealStateDrift()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);

        harness.Driver.SetContainerStatus("id-demo-web", "Exited (0) 5 seconds ago");
        var review = await harness.Service.ReviewAsync("demo", ComposeOperation.Up, Array.Empty<string>());
        review.Should().NotBeNull();
        review!.Plan!.Entries.Should().Contain(entry =>
            entry.Service == "web" && entry.Action == ComposeServiceAction.Start);

        harness.Driver.SetContainerStatus("id-demo-web", "Exited (0) 3 minutes ago");
        harness.Driver.MutatingCalls.Clear();
        var started = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, review.ReviewToken);

        started.Success.Should().BeTrue(started.Message);
        harness.Driver.MutatingCalls.Should().Contain("start id-demo-web");

        var stoppedReview = await harness.Service.ReviewAsync("demo", ComposeOperation.Stop, Array.Empty<string>());
        harness.Driver.SetContainerStatus("id-demo-web", "Up 2 seconds");
        var mutationsBefore = harness.Driver.MutatingCalls.Count;
        var drifted = await harness.Service.ApplyAsync("demo", ComposeOperation.Stop, stoppedReview!.ReviewToken);

        drifted.Success.Should().BeFalse();
        drifted.FailureReason.Should().Be("inventory_drift");
        harness.Driver.MutatingCalls.Should().HaveCount(mutationsBefore);
    }

    [Fact]
    public void ReviewStore_TokensAreProjectScopedSingleUseAndExpireAfterTenMinutes()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));
        var store = new ComposeReviewStore(clock);
        var request = new ComposeReviewCreateRequest(
            "demo",
            "hash-1",
            [new ComposeReviewRow("web", "image", ComposeReviewOutcome.Supported, "ok")],
            [new ComposeServiceSummary("web", "nginx:alpine", null, [], [], 0)],
            new ComposeEngineEvidence("3.0.5.0", true, true, WslcCapabilityNames.All, []),
            new ComposeInventoryEvidence(0, 0, 0, 0, true),
            "inventory-1",
            "images-1");

        var first = store.Create(request);
        first.ReviewToken.Should().MatchRegex("^[A-Za-z0-9_-]{43,}$");
        first.ExpiresAt.Should().Be(clock.GetUtcNow().AddMinutes(10));

        var wrongProject = store.Consume(first.ReviewToken, "other", "hash-1", "inventory-1", "images-1");
        wrongProject.Status.Should().Be(ComposeReviewConsumeStatus.ProjectMismatch);
        // A rejected token is burned; replay is not found.
        store.Consume(first.ReviewToken, "demo", "hash-1", "inventory-1", "images-1")
            .Status.Should().Be(ComposeReviewConsumeStatus.NotFound);

        var second = store.Create(request);
        clock.Advance(TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(59));
        store.Consume(second.ReviewToken, "demo", "hash-1", "inventory-1", "images-1")
            .Status.Should().Be(ComposeReviewConsumeStatus.Consumed);

        var third = store.Create(request);
        clock.Advance(TimeSpan.FromMinutes(10));
        store.Consume(third.ReviewToken, "demo", "hash-1", "inventory-1", "images-1")
            .Status.Should().Be(ComposeReviewConsumeStatus.Expired);

        var fourth = store.Create(request);
        store.Consume(fourth.ReviewToken, "demo", "hash-2", "inventory-1", "images-1")
            .Status.Should().Be(ComposeReviewConsumeStatus.ConfigDrift);

        var fifth = store.Create(request);
        store.Consume(fifth.ReviewToken, "demo", "hash-1", "inventory-2", "images-1")
            .Status.Should().Be(ComposeReviewConsumeStatus.InventoryDrift);

        var sixth = store.Create(request);
        store.Consume(sixth.ReviewToken, "demo", "hash-1", "inventory-1", "images-2")
            .Status.Should().Be(ComposeReviewConsumeStatus.ImageDrift);
    }

    [Fact]
    public async Task ReviewStore_ConcurrentConsume_OnlyOneApplyWins()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-24T12:00:00+00:00"));
        var store = new ComposeReviewStore(clock);
        var review = store.Create(new ComposeReviewCreateRequest(
            "demo",
            "hash-1",
            [new ComposeReviewRow("web", "image", ComposeReviewOutcome.Supported, "ok")],
            [new ComposeServiceSummary("web", "nginx:alpine", null, [], [], 0)],
            InventoryFingerprint: "inventory-1",
            ImageFingerprint: "images-1"));

        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
            store.Consume(review.ReviewToken, "demo", "hash-1", "inventory-1", "images-1"))));

        results.Count(result => result.IsConsumed).Should().Be(1);
        results.Count(result => result.Status == ComposeReviewConsumeStatus.NotFound).Should().Be(15);
    }

    [Fact]
    public async Task Import_WhenInventoryCannotBeRead_BlocksWithoutMutation()
    {
        var harness = new Harness(_directory);
        harness.Driver.NetworkListError = "wslc error (1): network daemon unavailable";
        harness.Driver.AddImage("nginx", "alpine", "img-1");

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));

        imported.Review.Inventory.Should().NotBeNull();
        imported.Review.Inventory!.Available.Should().BeFalse();
        imported.Review.Rows.Should().Contain(row =>
            row.Service == string.Empty
            && row.Setting == "inventory"
            && row.Outcome == ComposeReviewOutcome.Blocked);
        imported.Review.HasBlockers.Should().BeTrue();

        var outcome = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);

        outcome.Success.Should().BeFalse();
        outcome.FailureReason.Should().Be("blocked_configuration");
        harness.Driver.MutatingCalls.Should().BeEmpty();
        harness.Store.Get("demo")!.Applied.Should().BeNull();
    }

    [Fact]
    public async Task Apply_OldEngineWithoutResourceLabelSupport_RemoveDeletesSavedUnlabeledResources()
    {
        var harness = new Harness(_directory);
        harness.Driver.Capabilities = new WslcCapabilities
        {
            Version = "2.9.3.0",
            ParsedVersion = new Version(2, 9, 3, 0),
            ProbeSucceeded = true,
            MeetsMinimumVersion = true,
            SupportedCapabilities = WslcCapabilityNames.All
                .Where(name => name is not WslcCapabilityNames.NetworkLabels and not WslcCapabilityNames.VolumeLabels)
                .ToList(),
            MissingCapabilities = [WslcCapabilityNames.NetworkLabels, WslcCapabilityNames.VolumeLabels]
        };

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        harness.Driver.AddNetwork("unowned_network");
        harness.Driver.AddVolume("unowned_volume");

        var remove = await harness.Service.RemoveAsync("demo");

        remove.Success.Should().BeTrue(remove.Message);
        harness.Driver.MutatingCalls.Should().Contain("rm-network demo_default");
        harness.Driver.MutatingCalls.Should().Contain("rm-volume demo_data");
        harness.Driver.MutatingCalls.Should().NotContain("rm-network unowned_network");
        harness.Driver.MutatingCalls.Should().NotContain("rm-volume unowned_volume");
        harness.Store.Get("demo").Should().BeNull();
    }

    [Fact]
    public async Task Import_MissingDnsOptionOrHealthFlagCapability_BlocksAffectedRows()
    {
        var harness = new Harness(_directory);
        harness.Driver.Capabilities = MissingCapability(WslcCapabilityNames.DnsOptions);
        const string dnsYaml = """
            name: demo
            services:
              web:
                image: nginx:alpine
                dns_opt: [ndots:1]
            """;
        var dns = await harness.Service.ImportAsync(new ComposeImportRequest(dnsYaml));
        dns.Review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "dns" && row.Outcome == ComposeReviewOutcome.Blocked
            && row.Message.Contains("--dns-option", StringComparison.Ordinal));

        var healthHarness = new Harness(_directory);
        healthHarness.Driver.Capabilities = MissingCapability(WslcCapabilityNames.HealthcheckTimeout);
        const string healthYaml = """
            name: demo
            services:
              web:
                image: nginx:alpine
                healthcheck:
                  test: [CMD, "true"]
                  timeout: 2s
            """;
        var health = await healthHarness.Service.ImportAsync(new ComposeImportRequest(healthYaml));
        health.Review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "healthcheck.options" && row.Outcome == ComposeReviewOutcome.Blocked
            && row.Message.Contains("--health-timeout", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Import_MissingVolumeCapability_BlocksSecretAndConfigMounts()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "secret.txt"), "secret-sentinel");
        var harness = new Harness(_directory);
        harness.Driver.Capabilities = MissingCapability(WslcCapabilityNames.Volumes);
        const string yaml = """
            name: demo
            secrets:
              api_key:
                file: ./secret.txt
            configs:
              app_cfg:
                content: config-sentinel
            services:
              web:
                image: nginx:alpine
                secrets: [api_key]
                configs: [app_cfg]
            """;

        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(yaml)
        {
            SourcePath = Path.Combine(_directory, "docker-compose.yml")
        });

        imported.Review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "secrets" && row.Outcome == ComposeReviewOutcome.Blocked);
        imported.Review.Rows.Should().Contain(row =>
            row.Service == "web" && row.Setting == "configs" && row.Outcome == ComposeReviewOutcome.Blocked);
        JsonSerializer.Serialize(imported.Review).Should().NotContain("secret-sentinel");
        JsonSerializer.Serialize(imported.Review).Should().NotContain("config-sentinel");
    }

    [Fact]
    public async Task Review_ProducesOperationSpecificPlans()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);

        var restart = await harness.Service.ReviewAsync("demo", ComposeOperation.Restart, Array.Empty<string>());
        restart!.Plan!.Operation.Should().Be(ComposeOperation.Restart);
        restart.Plan.Entries.Should().Contain(entry => entry.Action == ComposeServiceAction.Restart);

        var stop = await harness.Service.ReviewAsync("demo", ComposeOperation.Stop, Array.Empty<string>());
        stop!.Plan!.Operation.Should().Be(ComposeOperation.Stop);
        stop.Plan.Entries.Should().Contain(entry => entry.Action == ComposeServiceAction.Stop);

        var down = await harness.Service.ReviewAsync("demo", ComposeOperation.Down, Array.Empty<string>());
        down!.Plan!.Operation.Should().Be(ComposeOperation.Down);
        down.Plan.Entries.Should().Contain(entry => entry.Action == ComposeServiceAction.Remove);
    }

    [Fact]
    public async Task ApplyStopAndRestart_WhenInventoryOrImageDriftsAfterReview_RejectsStaleWithoutMutation()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);

        var stopReview = await harness.Service.ReviewAsync("demo", ComposeOperation.Stop, Array.Empty<string>());
        harness.Driver.AddNetwork("external-network");
        var mutationsBefore = harness.Driver.MutatingCalls.Count;
        var stop = await harness.Service.ApplyAsync("demo", ComposeOperation.Stop, stopReview!.ReviewToken);
        stop.Success.Should().BeFalse();
        stop.FailureReason.Should().Be("inventory_drift");
        harness.Driver.MutatingCalls.Should().HaveCount(mutationsBefore);

        var restartReview = await harness.Service.ReviewAsync("demo", ComposeOperation.Restart, Array.Empty<string>());
        harness.Driver.AddImage("nginx", "alpine", "img-changed");
        var restart = await harness.Service.ApplyAsync("demo", ComposeOperation.Restart, restartReview!.ReviewToken);
        restart.Success.Should().BeFalse();
        restart.FailureReason.Should().Be("image_drift");
        harness.Driver.MutatingCalls.Should().HaveCount(mutationsBefore);
    }

    [Fact]
    public async Task ApplyDown_OnHealthyProject_RequiresTokenAndRejectsConfigDrift()
    {
        var harness = new Harness(_directory);
        var imported = await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml));
        var up = await harness.Service.ApplyAsync("demo", ComposeOperation.Up, imported.Review.ReviewToken);
        up.Success.Should().BeTrue(up.Message);
        harness.Driver.MutatingCalls.Clear();

        var noToken = await harness.Service.ApplyAsync("demo", ComposeOperation.Down, null);
        noToken.Success.Should().BeFalse();
        noToken.FailureReason.Should().Be("invalid_token");
        harness.Driver.MutatingCalls.Should().BeEmpty();

        var downReview = await harness.Service.ReviewAsync("demo", ComposeOperation.Down, Array.Empty<string>());
        await harness.Service.ImportAsync(new ComposeImportRequest(RichYaml.Replace("8080:80", "8081:80", StringComparison.Ordinal)));
        var drifted = await harness.Service.ApplyAsync("demo", ComposeOperation.Down, downReview!.ReviewToken);
        drifted.Success.Should().BeFalse();
        drifted.FailureReason.Should().Be("config_drift");
        harness.Driver.MutatingCalls.Should().BeEmpty();
    }

    private static WslcCapabilities MissingCapability(string missing)
    {
        var all = WslcCapabilities.AllSupported();
        return all with
        {
            SupportedCapabilities = WslcCapabilityNames.All
                .Where(name => !string.Equals(name, missing, StringComparison.Ordinal))
                .ToList(),
            MissingCapabilities = [missing]
        };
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
        public string Protect(string plaintext)
        {
            var payload = "protected:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plaintext));
            return payload.Replace(EnvSecret, "masked", StringComparison.Ordinal);
        }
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
        public Task<WinContainers.Core.ImageBuildExecutionResult> BuildImageAsync(WinContainers.Core.ImageBuildRequest request, CancellationToken ct)
        {
            BuildRequests.Add(request);
            if (BuildHandler is not null)
                return BuildHandler(request);
            return Task.FromResult(new WinContainers.Core.ImageBuildExecutionResult(0, "build output", string.Empty, false));
        }

        private readonly List<FakeContainer> _containers = [];
        private readonly HashSet<string> _networks = new(StringComparer.Ordinal);
        private readonly HashSet<string> _volumes = new(StringComparer.Ordinal);
        private readonly List<(string Repository, string Tag, string Id)> _images = [];

        public List<string> AllCalls { get; } = [];
        public List<string> MutatingCalls { get; } = [];
        public List<WinContainers.Core.ImageBuildRequest> BuildRequests { get; } = [];
        public Func<WinContainers.Core.ImageBuildRequest, Task<WinContainers.Core.ImageBuildExecutionResult>>? BuildHandler { get; set; }
        public List<ResourceCreateCall> NetworkCreates { get; } = [];
        public List<ResourceCreateCall> VolumeCreates { get; } = [];
        public List<ContainerRunSpec> RunSpecs { get; } = [];
        public string? RunContainerError { get; set; }
        public string? NetworkListError { get; set; }
        public WslcCapabilities Capabilities { get; set; } = WslcCapabilities.AllSupported();

        public void AddContainer(string id, string name, IReadOnlyDictionary<string, string>? labels = null)
        {
            _containers.Add(new FakeContainer
            {
                Id = id,
                Name = name,
                Labels = labels ?? new Dictionary<string, string>()
            });
        }

        public void SetContainerStatus(string idOrName, string status)
        {
            var container = _containers.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, idOrName, StringComparison.Ordinal)
                || string.Equals(candidate.Name, idOrName, StringComparison.Ordinal));
            container.Should().NotBeNull();
            container!.Status = status;
        }

        public void AddVolume(string name) => _volumes.Add(name);
        public void AddNetwork(string name) => _networks.Add(name);
        public void AddImage(string repository, string tag, string id) => _images.Add((repository, tag, id));

        public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);
        public Task<string> GetVersionAsync(CancellationToken ct) => Task.FromResult("wslc 3.0.5.0");
        public Task<WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) => Task.FromResult(Capabilities);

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
            _containers.RemoveAll(container =>
                string.Equals(container.Id, id, StringComparison.Ordinal)
                || string.Equals(container.Name, id, StringComparison.Ordinal));
            return Task.FromResult("ok");
        }

        public Task<string> InspectContainerAsync(string id, CancellationToken ct) => Task.FromResult("{}");
        public Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct) => Task.FromResult("");

        public Task<string> GetImagesAsync(CancellationToken ct)
        {
            AllCalls.Add("images");
            var json = JsonSerializer.Serialize(_images.Select(image => new
            {
                Repository = image.Repository,
                Tag = image.Tag,
                ID = image.Id
            }));
            return Task.FromResult(json);
        }

        public Task<string> PullImageAsync(string image, CancellationToken ct)
        {
            MutatingCalls.Add($"pull {image}");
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
            return Task.FromResult(JsonSerializer.Serialize(_volumes.OrderBy(name => name).Select(name => new { Name = name })));
        }

        public Task<string> CreateVolumeAsync(string name, CancellationToken ct) =>
            CreateVolumeAsync(name, new Dictionary<string, string>(), ct);

        public Task<string> CreateVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct)
        {
            MutatingCalls.Add($"volume {name}");
            VolumeCreates.Add(new ResourceCreateCall(name, labels));
            _volumes.Add(name);
            return Task.FromResult($"created {name}");
        }

        public Task<string> RemoveVolumeAsync(string name, CancellationToken ct)
        {
            MutatingCalls.Add($"rm-volume {name}");
            _volumes.Remove(name);
            return Task.FromResult("ok");
        }

        public Task<string> InspectVolumeAsync(string name, CancellationToken ct) => Task.FromResult("{}");

        public Task<string> GetNetworksAsync(CancellationToken ct)
        {
            AllCalls.Add("networks");
            if (NetworkListError is not null)
                return Task.FromResult(NetworkListError);
            return Task.FromResult(JsonSerializer.Serialize(_networks.OrderBy(name => name).Select(name => new { Name = name })));
        }

        public Task<string> InspectNetworkAsync(string name, CancellationToken ct) => Task.FromResult("[]");

        public Task<string> CreateNetworkAsync(string name, CancellationToken ct) =>
            CreateNetworkAsync(name, new Dictionary<string, string>(), ct);

        public Task<string> CreateNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct)
        {
            MutatingCalls.Add($"network {name}");
            NetworkCreates.Add(new ResourceCreateCall(name, labels));
            _networks.Add(name);
            return Task.FromResult($"created {name}");
        }

        public Task<string> RemoveNetworkAsync(string name, CancellationToken ct)
        {
            MutatingCalls.Add($"rm-network {name}");
            _networks.Remove(name);
            return Task.FromResult("ok");
        }

        public Task<string> StopContainerAsync(string id, string? signal, int? timeoutSeconds, CancellationToken ct) => StopContainerAsync(id, ct);


        public Task<string> ConnectNetworkAsync(string network, string container, IReadOnlyList<string>? aliases, CancellationToken ct) =>

            Task.FromResult(string.Empty);


        public Task<string> AddHostEntryAsync(string container, string hostname, string ip, CancellationToken ct) =>

            Task.FromResult(string.Empty);


        public Task<string> RunContainerAsync(
            string image,
            string? name = null,
            IEnumerable<string>? ports = null,
            IEnumerable<string>? volumes = null,
            IEnumerable<string>? env = null,
            CancellationToken ct = default,
            string? network = null,
            string? entrypoint = null,
            string? command = null) =>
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

