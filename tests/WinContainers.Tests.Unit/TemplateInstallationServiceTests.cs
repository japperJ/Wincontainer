using System.Text.Json;
using FluentAssertions;
using WinContainers.Core.Templates;
using WinContainers.Runtime;
using WinContainers.Service.Templates;

namespace WinContainers.Tests.Unit;

/// <summary>
/// Exercises the Template Installation seam: install only from a valid, unconsumed Install Preview,
/// only after human approval, only by the exact pinned digest, with secrets persisted through the
/// protected store and never written anywhere else.
/// </summary>
public sealed class TemplateInstallationServiceTests : IDisposable
{
    private const string CatalogIdentity = "wincontainer.first-party.test";
    private const string CatalogRevision = "revision-test-1";

    private const string PinnedPostgresImage =
        "postgres:16@sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a";

    private const string SecretName = "POSTGRES_PASSWORD";

    // A distinctive value so its absence from every output is meaningful.
    private const string SecretValue = "unit-install-secret-do-not-leak";

    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory,
        "template-install-tests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task InstallAsync_WithUnknownPreview_RefusesWithoutTouchingTheRuntime()
    {
        var harness = new Harness(_directory);

        var result = await harness.Install("not-a-preview-id");

        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be("invalid_preview");
        harness.Driver.PullImageCalls.Should().BeEmpty();
        harness.Driver.RunContainerCalls.Should().BeEmpty();
        harness.Driver.CreateVolumeCalls.Should().BeEmpty();
        File.Exists(harness.ConfigStore.GetFilePath("postgres")).Should().BeFalse();
    }

    [Fact]
    public async Task InstallAsync_WithUnauthorizedApprovalRequest_DoesNotAskWhenPreviewIsInvalid()
    {
        var harness = new Harness(_directory);
        var asked = 0;

        var result = await harness.Install(
            "not-a-preview-id",
            (_, _) =>
            {
                asked++;
                return Task.FromResult(TemplateInstallApproval.Allow(new Dictionary<string, string>
                {
                    [SecretName] = SecretValue,
                }));
            });

        result.Success.Should().BeFalse();
        asked.Should().Be(0);
    }

    [Fact]
    public async Task InstallAsync_WithConsumedPreview_CannotBeReplayed()
    {
        var harness = new Harness(_directory);
        var first = await harness.Install(harness.Preview());

        var replay = await harness.Install(first.PreviewId);

        first.Success.Should().BeTrue(first.Failure?.Message);
        replay.Success.Should().BeFalse();
        replay.Failure!.Reason.Should().Be("invalid_preview");
        harness.Driver.PullImageCalls.Should().HaveCount(1);
        harness.Driver.RunContainerCalls.Should().HaveCount(1);
    }

    [Fact]
    public async Task InstallAsync_WithExpiredPreview_RefusesAndCannotBeReplayed()
    {
        var harness = new Harness(_directory);
        var preview = harness.Preview();
        harness.Clock.Advance(TimeSpan.FromMinutes(11));

        var expired = await harness.Install(preview);
        var retry = await harness.Install(preview);

        expired.Success.Should().BeFalse();
        expired.Failure!.Reason.Should().Be("preview_expired");
        retry.Failure!.Reason.Should().Be("invalid_preview");
        harness.Driver.PullImageCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallAsync_WhenCatalogRevisionDrifts_RefusesAndCannotBeReplayed()
    {
        var harness = new Harness(_directory);
        var preview = harness.Preview();
        harness.Catalog.Revision = "revision-test-2";

        var drifted = await harness.Install(preview);
        var retry = await harness.Install(preview);

        drifted.Success.Should().BeFalse();
        drifted.Failure!.Reason.Should().Be("catalog_revision_changed");
        retry.Failure!.Reason.Should().Be("invalid_preview");
        harness.Driver.PullImageCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallAsync_WhenTheHumanDenies_LeavesNothingInstalled()
    {
        var harness = new Harness(_directory);

        var result = await harness.Install(
            harness.Preview(),
            (_, _) => Task.FromResult(TemplateInstallApproval.Deny("human_approval_denied", "No thanks.")));

        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be("human_approval_denied");
        result.Failure.Message.Should().Be("No thanks.");
        // A refusal before anything exists creates nothing, so it reports no created resources.
        result.CreatedResources.Should().BeEmpty();
        harness.Driver.PullImageCalls.Should().BeEmpty();
        harness.Driver.CreateVolumeCalls.Should().BeEmpty();
        harness.Driver.RunContainerCalls.Should().BeEmpty();
        File.Exists(harness.ConfigStore.GetFilePath("postgres")).Should().BeFalse();
        // Nothing was created, so there is nothing to remember: a pre-creation refusal writes no provenance.
        harness.ProvenanceStore.Find("postgres").Should().BeNull();
    }

    [Fact]
    public async Task InstallAsync_WhenApprovalThrows_FailsClosed()
    {
        var harness = new Harness(_directory);

        var result = await harness.Install(
            harness.Preview(),
            (_, _) => throw new InvalidOperationException("elicitation exploded"));

        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be("elicitation_unavailable");
        harness.Driver.PullImageCalls.Should().BeEmpty();
        harness.Driver.RunContainerCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallAsync_WhenTheRequiredSecretIsMissing_FailsClosedWithoutAPull()
    {
        var harness = new Harness(_directory);

        var result = await harness.Install(
            harness.Preview(),
            (_, _) => Task.FromResult(TemplateInstallApproval.Allow(new Dictionary<string, string>())));

        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be("missing_secret");
        result.Failure.MissingSecrets.Should().Equal(SecretName);
        result.Failure.Message.Should().Contain(SecretName);
        harness.Driver.PullImageCalls.Should().BeEmpty();
        harness.Driver.CreateVolumeCalls.Should().BeEmpty();
        harness.Driver.RunContainerCalls.Should().BeEmpty();
        File.Exists(harness.ConfigStore.GetFilePath("postgres")).Should().BeFalse();
    }

    [Fact]
    public async Task InstallAsync_WhenThePreviewIsNotDigestPinned_Refuses()
    {
        var harness = new Harness(_directory);
        var preview = harness.Store.Create(new TemplateInstallPreviewRequest(
            "postgres",
            new TemplateInstallPreviewCatalog(CatalogIdentity, CatalogRevision),
            1,
            "postgres:16",
            new TemplateInstallPreviewService(
                "db",
                "postgres",
                [new TemplateInstallPreviewPort(5432, "tcp", 5432)],
                [new TemplateInstallPreviewVolume("postgres-data", "/var/lib/postgresql/data")]),
            [],
            [new TemplateInstallPreviewSecret(SecretName, "PostgreSQL superuser password")],
            new TemplateInstallPreviewReadiness("tcp", 5432, null, null),
            []));

        var result = await harness.Install(preview.PreviewId);

        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be("image_not_pinned");
        harness.Driver.PullImageCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallAsync_WhenTheTemplateNamesANetwork_AttachesTheContainerToIt()
    {
        var harness = new Harness(_directory, network: "app-net");
        var preview = harness.Preview();

        var result = await harness.Install(preview);

        result.Success.Should().BeTrue(result.Failure?.Message);
        harness.Driver.RunContainerCalls.Single().Network.Should().Be("app-net");
    }

    [Fact]
    public async Task InstallAsync_WhenTheTemplateNamesANetwork_PersistsItWithTheRunConfiguration()
    {
        var harness = new Harness(_directory, network: "app-net");
        var preview = harness.Preview();

        var result = await harness.Install(preview);

        result.Success.Should().BeTrue(result.Failure?.Message);
        var persisted = harness.ConfigStore.Load("postgres");
        persisted.Should().NotBeNull();
        persisted!.Network.Should().Be("app-net");
    }

    [Fact]
    public async Task InstallAsync_WhenTheContainerNameIsTakenAfterPreview_Refuses()
    {
        var harness = new Harness(_directory);
        var preview = harness.Preview();
        harness.Driver.Containers =
            """[{"ID":"c1","Names":"postgres","Image":"postgres:16","Status":"Up","Ports":""}]""";

        var result = await harness.Install(preview);

        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be("install_conflict");
        result.Failure.Conflicts!.Should().Contain(conflict => conflict.Kind == "container_name");
        harness.Driver.PullImageCalls.Should().BeEmpty();
        harness.Driver.RunContainerCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallAsync_WhenTheHostPortIsTakenAfterPreview_Refuses()
    {
        var harness = new Harness(_directory);
        var preview = harness.Preview();
        harness.Driver.Containers =
            """[{"ID":"c1","Names":"other","Image":"postgres:16","Status":"Up","Ports":"0.0.0.0:5432->5432/tcp"}]""";

        var result = await harness.Install(preview);

        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be("install_conflict");
        result.Failure.Conflicts!.Should().Contain(conflict => conflict.Kind == "host_port");
        harness.Driver.PullImageCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallAsync_WhenTheVolumeIsTakenAfterPreview_Refuses()
    {
        var harness = new Harness(_directory);
        var preview = harness.Preview();
        harness.Driver.Volumes =
            """[{"Name":"postgres-data","Driver":"local","Scope":"local","Mountpoint":"/var/lib/volumes/postgres-data"}]""";

        var result = await harness.Install(preview);

        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be("install_conflict");
        result.Failure.Conflicts!.Should().Contain(conflict => conflict.Kind == "volume_name");
        harness.Driver.CreateVolumeCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallAsync_WhenTheRuntimeCannotBeQueried_Refuses()
    {
        var harness = new Harness(_directory);
        var preview = harness.Preview();
        harness.Driver.ContainersFailure = "wslc error (exit 1): cannot connect to the runtime";

        var result = await harness.Install(preview);

        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be("runtime_unavailable");
        harness.Driver.PullImageCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallAsync_WhenTheRuntimeCannotBeQueried_RecordsNoProvenance()
    {
        var harness = new Harness(_directory);
        var preview = harness.Preview();
        harness.Driver.ContainersFailure = "wslc error (exit 1): cannot connect to the runtime";

        var result = await harness.Install(preview);

        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be("runtime_unavailable");
        result.CreatedResources.Should().BeEmpty();
        // The refusal happened before anything existed, so there is nothing to record.
        result.ProvenanceRecorded.Should().BeFalse();
        result.Provenance.Should().BeNull();
        harness.ProvenanceStore.Find("postgres").Should().BeNull();
        harness.ProvenanceStore.List().Should().BeEmpty();
    }

    [Fact]
    public async Task InstallAsync_WhenAConflictAppearsOnlyAfterThePull_Refuses()
    {
        var harness = new Harness(_directory);
        var preview = harness.Preview();
        harness.Driver.OnPull = () => harness.Driver.Containers =
            """[{"ID":"c1","Names":"postgres","Image":"postgres:16","Status":"Up","Ports":""}]""";

        var result = await harness.Install(preview);

        result.Success.Should().BeFalse();
        // The pre-pull probe saw nothing; the re-probe after the pull has to catch the collision.
        result.Failure!.Reason.Should().Be("install_conflict");
        result.Failure.Conflicts!.Should().Contain(conflict => conflict.Kind == "container_name");
        result.LastCompletedStep.Should().Be(TemplateInstallationService.StepImagePulled);
        harness.Driver.PullImageCalls.Should().Equal(PinnedPostgresImage);
        harness.Driver.CreateVolumeCalls.Should().BeEmpty();
        harness.Driver.RunContainerCalls.Should().BeEmpty();
        result.CreatedResources.Should().BeEmpty();
        result.ProvenanceRecorded.Should().BeFalse();
        harness.ProvenanceStore.Find("postgres").Should().BeNull();
    }

    [Fact]
    public async Task InstallAsync_WithApprovedPreview_PullsTheExactDigestRunsAndPersistsProtectedConfig()
    {
        var harness = new Harness(_directory);

        var result = await harness.Install(harness.Preview());

        result.Success.Should().BeTrue(result.Failure?.Message);
        result.PreviewId.Should().NotBeNullOrWhiteSpace();
        result.ContainerName.Should().Be("postgres");
        result.Image.Should().Be(PinnedPostgresImage);
        result.ImageDigest.Should().Be("sha256:ce81150802644ddfac1db4da9e63be6f2a3818aa6ee98a7a28838aeea65dc37a");
        result.ContainerState.Should().Be("""{"Id":"postgres"}""");
        result.CreatedResources.Should().BeEquivalentTo(
        [
            new TemplateInstallCreatedResource("volume", "postgres-data"),
            new TemplateInstallCreatedResource("container", "postgres"),
        ]);

        harness.Driver.PullImageCalls.Should().Equal(PinnedPostgresImage);
        harness.Driver.CreateVolumeCalls.Should().Equal("postgres-data");

        var run = harness.Driver.RunContainerCalls.Single();
        run.Image.Should().Be(PinnedPostgresImage);
        run.Name.Should().Be("postgres");
        run.Ports.Should().Equal("127.0.0.1:5432:5432/tcp");
        run.Volumes.Should().Equal("postgres-data:/var/lib/postgresql/data");
        run.Env.Should().Equal($"{SecretName}={SecretValue}");

        var persisted = harness.ConfigStore.Load("postgres");
        persisted.Should().NotBeNull();
        persisted!.Image.Should().Be(PinnedPostgresImage);
        persisted.Ports.Should().Equal("127.0.0.1:5432:5432/tcp");
        persisted.Volumes.Should().Equal("postgres-data:/var/lib/postgresql/data");
        persisted.Env.Should().Equal($"{SecretName}={SecretValue}");

        var fileText = File.ReadAllText(harness.ConfigStore.GetFilePath("postgres"));
        fileText.Should().NotContain(SecretValue);
        fileText.Should().NotContain(SecretName);
    }

    [Fact]
    public async Task InstallAsync_WithApprovedPreview_ShouldWarnThatSecretsAreVisibleInProcessArguments()
    {
        var harness = new Harness(_directory);

        var result = await harness.Install(harness.Preview());

        result.Success.Should().BeTrue(result.Failure?.Message);
        result.Warnings.Should().ContainSingle(warning =>
            warning.Code == "secret_visible_in_process_arguments"
            && warning.Message.Contains("--env", StringComparison.Ordinal));
        result.Warnings.Single().Message.Should().NotContain(SecretValue);
    }

    [Fact]
    public async Task InstallAsync_WithApprovedPreview_RecordsProvenanceWithoutSecretValues()
    {
        var harness = new Harness(_directory);

        var result = await harness.Install(harness.Preview());

        result.Success.Should().BeTrue(result.Failure?.Message);
        result.ProvenanceRecorded.Should().BeTrue();

        var provenance = harness.ProvenanceStore.Find("postgres");
        provenance.Should().NotBeNull();
        provenance!.TemplateId.Should().Be("postgres");
        provenance.CatalogIdentity.Should().Be(CatalogIdentity);
        provenance.CatalogRevision.Should().Be(CatalogRevision);
        provenance.SchemaVersion.Should().Be(1);
        provenance.Image.Should().Be(PinnedPostgresImage);
        provenance.ImageDigest.Should().Be(result.ImageDigest);
        provenance.PreviewId.Should().Be(result.PreviewId);
        provenance.ServiceName.Should().Be("db");
        provenance.ContainerName.Should().Be("postgres");
        provenance.SecretNames.Should().Equal(SecretName);
        provenance.Outcome.Should().Be(TemplateInstallationService.OutcomeInstalled);
        provenance.FailureReason.Should().BeNull();
        provenance.PolicyVersion.Should().Be(TemplateInstallationService.PolicyVersion);
        provenance.RecordedAt.Should().Be(harness.Clock.GetUtcNow());

        var fileText = File.ReadAllText(harness.ProvenanceStore.GetFilePath("postgres"));
        fileText.Should().NotContain(SecretValue);
        harness.ProvenanceStore.List().Should().ContainSingle();
    }

    [Fact]
    public async Task InstallAsync_WhenTheRunFails_KeepsTheCreatedVolumeAndReportsIt()
    {
        var harness = new Harness(_directory);
        harness.Driver.RunFailure = "wslc error (exit 1): no such image";

        var result = await harness.Install(harness.Preview());

        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be("run_failed");
        harness.Driver.CreateVolumeCalls.Should().Equal("postgres-data");
        // Created resources are kept for manual diagnosis: no automatic rollback.
        harness.Driver.RemoveVolumeCalls.Should().BeEmpty();
        result.CreatedResources.Should().Equal(new TemplateInstallCreatedResource("volume", "postgres-data"));
        result.LastCompletedStep.Should().Be(TemplateInstallationService.StepVolumeCreated);
        File.Exists(harness.ConfigStore.GetFilePath("postgres")).Should().BeFalse();

        // A resource was created before the failure, so the failed attempt is recorded.
        var provenance = harness.ProvenanceStore.Find("postgres");
        provenance.Should().NotBeNull();
        provenance!.Outcome.Should().Be(TemplateInstallationService.OutcomeFailed);
        provenance.FailureReason.Should().Be("run_failed");
    }

    [Fact]
    public async Task InstallAsync_WhenARunFailureEchoesASecret_RedactsTheFailureDetail()
    {
        var harness = new Harness(_directory);
        harness.Driver.RunFailure =
            $"wslc error (exit 1): the runtime rejected the password {SecretValue} for postgres";

        var result = await harness.Install(harness.Preview());

        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be("run_failed");
        result.Failure.Detail.Should().NotBeNull();
        result.Failure.Detail.Should().Contain(TemplateInstallRedaction.Placeholder);
        result.Failure.Detail.Should().NotContain(SecretValue);
        JsonSerializer.Serialize(result).Should().NotContain(SecretValue);
    }

    [Fact]
    public async Task InstallAsync_WhenThePinnedPullFails_DoesNotCreateAnythingElse()
    {
        var harness = new Harness(_directory);
        harness.Driver.PullFailure = "wslc error (exit 1): manifest for the pinned digest not found";

        var result = await harness.Install(harness.Preview());

        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be("image_pull_failed");
        harness.Driver.PullImageCalls.Should().Equal(PinnedPostgresImage);
        harness.Driver.CreateVolumeCalls.Should().BeEmpty();
        harness.Driver.RunContainerCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallAsync_WhenProtectedConfigCannotBePersisted_KeepsTheContainerAndVolumesForDiagnosis()
    {
        var blockingFile = Path.Combine(_directory, "blocked");
        Directory.CreateDirectory(_directory);
        File.WriteAllText(blockingFile, "not a directory");

        var harness = new Harness(blockingFile);
        harness.Driver.Inspect = """{"Id":"postgres","State":{"Status":"running"}}""";
        harness.Driver.Logs = "database system is ready to accept connections";

        var result = await harness.Install(harness.Preview());

        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be("config_persist_failed");
        // Nothing is rolled back: the container and its volume stay for manual diagnosis.
        harness.Driver.RemoveContainerCalls.Should().BeEmpty();
        harness.Driver.RemoveVolumeCalls.Should().BeEmpty();
        result.CreatedResources.Should().BeEquivalentTo(
        [
            new TemplateInstallCreatedResource("volume", "postgres-data"),
            new TemplateInstallCreatedResource("container", "postgres"),
        ]);
        // A post-creation failure still returns the spec'd diagnostics.
        result.ContainerState.Should().NotBeNull();
        result.Logs.Should().Contain("ready to accept connections");
        result.LastCompletedStep.Should().Be(TemplateInstallationService.StepContainerStarted);
    }

    [Fact]
    public async Task InstallAsync_WhenTheHostPortParameterWasCustomised_UsesThePreviewedPort()
    {
        var harness = new Harness(_directory);

        var result = await harness.Install(harness.Preview(Harness.Parameters("""{"port":"5544"}""")));

        result.Success.Should().BeTrue(result.Failure?.Message);
        harness.Driver.RunContainerCalls.Single().Ports.Should().Equal("127.0.0.1:5544:5432/tcp");
        harness.ConfigStore.Load("postgres")!.Ports.Should().Equal("127.0.0.1:5544:5432/tcp");
    }

    [Fact]
    public async Task InstallAsync_WithAReachableDeclaredPort_ReportsPassedReadinessAndRecordsItInProvenance()
    {
        var harness = new Harness(_directory);

        var result = await harness.Install(harness.Preview());

        result.Success.Should().BeTrue(result.Failure?.Message);
        result.Readiness.Should().NotBeNull();
        result.Readiness!.Kind.Should().Be("tcp");
        result.Readiness.Outcome.Should().Be(TemplateReadinessOutcomes.Passed);
        result.Readiness.Ready.Should().BeTrue();
        result.Readiness.Reason.Should().BeNull();
        result.Readiness.HostPort.Should().Be(5432);
        result.LastCompletedStep.Should().Be(TemplateInstallationService.StepReadinessChecked);
        harness.ReadinessTransport.Connects.Should().Equal(("127.0.0.1", 5432));

        var provenance = harness.ProvenanceStore.Find("postgres");
        provenance.Should().NotBeNull();
        provenance!.Outcome.Should().Be(TemplateInstallationService.OutcomeInstalled);
        provenance.ReadinessKind.Should().Be("tcp");
        provenance.ReadinessOutcome.Should().Be(TemplateReadinessOutcomes.Passed);
        provenance.ReadinessReason.Should().BeNull();
    }

    [Fact]
    public async Task InstallAsync_WhenTheDeclaredPortRefusesConnections_ReportsTheFailureWithRedactedDiagnostics()
    {
        var harness = new Harness(_directory);
        harness.ReadinessTransport.ConnectResult = TemplateReadinessTransportResult.Refused("connection refused");
        harness.Driver.Inspect =
            """{"Id":"postgres","Config":{"Env":["POSTGRES_PASSWORD=unit-install-secret-do-not-leak","PUID=1000"]}}""";
        harness.Driver.Logs = "starting with POSTGRES_PASSWORD=unit-install-secret-do-not-leak\r\nready to accept connections";

        var result = await harness.Install(harness.Preview());

        // The container is created and kept, but a failed Readiness Check is never reported as a
        // successful installation.
        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be(TemplateInstallationService.FailureReadinessFailed);
        result.Readiness!.Outcome.Should().Be(TemplateReadinessOutcomes.Failed);
        result.Readiness.Ready.Should().BeFalse();
        result.Readiness.Reason.Should().Be(TemplateReadinessReasons.ConnectionRefused);
        result.Readiness.Detail.Should().NotBeNullOrWhiteSpace();
        result.LastCompletedStep.Should().Be(TemplateInstallationService.StepReadinessChecked);
        result.CreatedResources.Should().BeEquivalentTo(
        [
            new TemplateInstallCreatedResource("volume", "postgres-data"),
            new TemplateInstallCreatedResource("container", "postgres"),
        ]);
        harness.Driver.RemoveContainerCalls.Should().BeEmpty();
        harness.ConfigStore.Load("postgres").Should().NotBeNull();
        harness.ProvenanceStore.Find("postgres")!.ReadinessOutcome.Should().Be(TemplateReadinessOutcomes.Failed);
        harness.ProvenanceStore.Find("postgres")!.ReadinessReason.Should().Be(TemplateReadinessReasons.ConnectionRefused);

        // Diagnostics carry the inspect state and recent logs, minus the secret value. The whole
        // environment is redacted (not only known secret names), because an inspect dump is not a
        // safe place to reason about which variable is sensitive.
        result.ContainerState.Should().Contain("postgres");
        result.ContainerState.Should().Contain("PUID=");
        result.ContainerState.Should().NotContain("1000");
        result.ContainerState.Should().NotContain(SecretValue);
        result.Logs.Should().Contain("ready to accept connections");
        result.Logs.Should().NotContain(SecretValue);

        var provenanceText = File.ReadAllText(harness.ProvenanceStore.GetFilePath("postgres"));
        provenanceText.Should().NotContain(SecretValue);
    }

    [Fact]
    public async Task InstallAsync_WhenTheReadinessEndpointCannotBeReached_ReportsUnavailableAndNeverReady()
    {
        var harness = new Harness(_directory);
        harness.ReadinessTransport.ConnectResult = TemplateReadinessTransportResult.Unreachable("no route to host");

        var result = await harness.Install(harness.Preview());

        // Unavailable is absence of evidence, not evidence of failure: the creation still counts.
        result.Success.Should().BeTrue(result.Failure?.Message);
        result.Failure.Should().BeNull();
        result.Readiness!.Outcome.Should().Be(TemplateReadinessOutcomes.Unavailable);
        result.Readiness.Ready.Should().BeFalse();
        result.Readiness.Reason.Should().Be(TemplateReadinessReasons.Unreachable);
        result.Readiness.ContainerStableRunning.Should().BeTrue();
        harness.ProvenanceStore.Find("postgres")!.ReadinessOutcome.Should().Be(TemplateReadinessOutcomes.Unavailable);
    }

    [Fact]
    public async Task InstallAsync_WhenTheContainerIsNotStablyRunning_IsNotReportedAsASuccess()
    {
        var harness = new Harness(_directory);
        var preview = harness.Preview();

        // The container is created and then exits: the runtime only reports it after the run, so
        // the conflict probe saw nothing at preview or install time.
        harness.Driver.CreatedContainerStatus = "Exited (1)";
        harness.Driver.Inspect = """{"Id":"postgres","State":{"Status":"exited"}}""";
        harness.Driver.Logs = "database system is shut down";

        var result = await harness.Install(preview);

        // A successful pull followed by a container that will not stay up is not a success, and it
        // is not a rollback either.
        result.Success.Should().BeFalse();
        result.Failure!.Reason.Should().Be(TemplateInstallationService.FailureReadinessFailed);
        result.Readiness!.Outcome.Should().Be(TemplateReadinessOutcomes.Failed);
        result.Readiness.Reason.Should().Be(TemplateReadinessReasons.ContainerExited);
        result.Readiness.ContainerStableRunning.Should().BeFalse();
        result.Readiness.Ready.Should().BeFalse();
        result.CreatedResources.Should().Contain(new TemplateInstallCreatedResource("container", "postgres"));
        result.Logs.Should().Contain("shut down");
        harness.Driver.RemoveContainerCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task InstallAsync_WhenTheNextStepHasNotBeenReached_ReportsTheLastCompletedStepOnRefusal()
    {
        var harness = new Harness(_directory);
        harness.Driver.RunFailure = "wslc error (exit 1): no such image";

        var result = await harness.Install(harness.Preview());

        result.Success.Should().BeFalse();
        result.LastCompletedStep.Should().Be(TemplateInstallationService.StepVolumeCreated);
        result.Readiness.Should().BeNull();
    }

    [Fact]
    public void ProvenanceStore_ShouldFailClosedOnUnreadableOrUnknownDocuments()
    {
        var store = new TemplateInstallProvenanceStore(Path.Combine(_directory, "provenance"));
        Directory.CreateDirectory(store.StorageDirectory);
        File.WriteAllText(store.GetFilePath("broken"), "{ not json");
        File.WriteAllText(
            store.GetFilePath("other-format"),
            """{"format":"some-other-format","version":1,"containerName":"other-format"}""");

        store.Find("broken").Should().BeNull();
        store.Find("other-format").Should().BeNull();
        store.Find("missing").Should().BeNull();
        store.List().Should().BeEmpty();
    }

    [Fact]
    public async Task InstallAsync_WhenAFailedAttemptFollowsASuccessfulInstall_KeepsTheInstalledProvenance()
    {
        var harness = new Harness(_directory);
        var first = await harness.Install(harness.Preview());
        first.Success.Should().BeTrue(first.Failure?.Message);

        var second = await harness.Install(harness.Preview());

        // The container now exists, so the second attempt is refused as a conflict and must not
        // overwrite the provenance of the container that is actually installed.
        second.Success.Should().BeFalse();
        var provenance = harness.ProvenanceStore.Find("postgres");
        provenance!.Outcome.Should().Be(TemplateInstallationService.OutcomeInstalled);
        provenance.PreviewId.Should().Be(first.PreviewId);
    }

    [Fact]
    public void InstallTemplate_IsClassifiedAsADestructiveToolThatRequiresElicitation()
    {
        var method = typeof(WinContainers.Service.Mcp.WincontainerTools).GetMethod("InstallTemplate")!;

        var description = method
            .GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
            .Cast<System.ComponentModel.DescriptionAttribute>()
            .Single()
            .Description;

        description.Should().Contain("DESTRUCTIVE");
        method.GetParameters().Should().Contain(parameter =>
            parameter.ParameterType.Name.Contains("McpServer", StringComparison.Ordinal));
    }

    [Fact]
    public void GetTemplateProvenance_IsAReadOnlyTool()
    {
        var method = typeof(WinContainers.Service.Mcp.WincontainerTools).GetMethod("GetTemplateProvenance")!;

        var description = method
            .GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), inherit: false)
            .Cast<System.ComponentModel.DescriptionAttribute>()
            .Single()
            .Description;

        description.Should().NotContain("DESTRUCTIVE");
        method.GetParameters().Should().NotContain(parameter =>
            parameter.ParameterType.Name.Contains("McpServer", StringComparison.Ordinal));
    }

    private sealed class Harness
    {
        public Harness(string storageDirectory, string? network = null)
        {
            Catalog = new MutableTemplateCatalog(network);
            Clock = new ControllableTimeProvider(DateTimeOffset.Parse("2026-12-11T12:00:00+00:00"));
            Store = new TemplateInstallPreviewStore(Clock);
            Driver = new RecordingWslcDriver();
            ConfigStore = new ContainerConfigFileStore(storageDirectory, new DpapiContainerConfigProtector());
            ProvenanceStore = new TemplateInstallProvenanceStore(storageDirectory);
            ReadinessTransport = new FakeReadinessTransport();
            Service = new TemplateInstallationService(
                Catalog,
                Store,
                new TemplateInstallConflictProbe(Driver),
                Driver,
                ConfigStore,
                ProvenanceStore,
                Clock,
                new TemplateReadinessProbe(
                    Driver,
                    ReadinessTransport,
                    new ImmediateReadinessScheduler(Clock.Advance),
                    Clock,
                    new TemplateReadinessOptions
                    {
                        Timeout = TimeSpan.FromSeconds(5),
                        StableRunningObservation = TimeSpan.FromSeconds(2),
                        PollInterval = TimeSpan.FromMilliseconds(250),
                    }));
        }

        public MutableTemplateCatalog Catalog { get; }

        public ControllableTimeProvider Clock { get; }

        public TemplateInstallPreviewStore Store { get; }

        public RecordingWslcDriver Driver { get; }

        public FakeReadinessTransport ReadinessTransport { get; }

        public ContainerConfigFileStore ConfigStore { get; }

        public TemplateInstallProvenanceStore ProvenanceStore { get; }

        public TemplateInstallationService Service { get; }

        public string Preview(Dictionary<string, JsonElement>? parameters = null)
            => Store.Create(BuildPreviewRequest(parameters)).PreviewId;

        public Task<TemplateInstallResult> Install(
            string previewId,
            Func<TemplateInstallApprovalRequest, CancellationToken, Task<TemplateInstallApproval>>? requestApproval = null)
            => Service.InstallAsync(
                previewId,
                requestApproval ?? Approve,
                CancellationToken.None);

        private TemplateInstallPreviewRequest BuildPreviewRequest(Dictionary<string, JsonElement>? parameters)
        {
            var snapshot = Catalog.GetCatalogAsync().GetAwaiter().GetResult();
            var entry = snapshot.Entries.Single();
            var evaluation = TemplateInstallValidator.Evaluate(snapshot, entry);
            var resolution = TemplateInstallParameterResolver.Resolve(evaluation.Plan!, parameters);

            return TemplateInstallPreviewFactory.Create(
                evaluation.Plan!,
                resolution.Values,
                new TemplateInstallPreviewCatalog(snapshot.CatalogId, snapshot.Revision),
                []);
        }

        public static Dictionary<string, JsonElement> Parameters(string json)
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.EnumerateObject().ToDictionary(
                property => property.Name,
                property => property.Value.Clone(),
                StringComparer.Ordinal);
        }

        private static Task<TemplateInstallApproval> Approve(
            TemplateInstallApprovalRequest request,
            CancellationToken ct)
            => Task.FromResult(TemplateInstallApproval.Allow(
                request.Secrets.ToDictionary(
                    secret => secret.Name,
                    _ => SecretValue,
                    StringComparer.Ordinal)));
    }

    private sealed class MutableTemplateCatalog(string? network = null) : ITemplateCatalog
    {
        public string CatalogIdentity => TemplateInstallationServiceTests.CatalogIdentity;

        public string Revision { get; set; } = TemplateInstallationServiceTests.CatalogRevision;

        public TemplateCatalogSnapshot? CurrentSnapshot { get; private set; }

        public Task<TemplateCatalogSnapshot> GetCatalogAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new TemplateCatalogSnapshot(CatalogIdentity, Revision, [InstallablePostgresEntry(network)]));

        public Task<TemplateCatalogSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
            => GetCatalogAsync(cancellationToken);

        public Task<IReadOnlyDictionary<string, TemplateMetadataEntry>> GetMetadataAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<string, TemplateMetadataEntry>>(
                new Dictionary<string, TemplateMetadataEntry>(StringComparer.Ordinal));

        public Task<IReadOnlyDictionary<string, TemplateMetadataEntry>> RefreshMetadataAsync(CancellationToken cancellationToken = default)
            => GetMetadataAsync(cancellationToken);
    }

    private static TemplateCatalogEntry InstallablePostgresEntry(string? network = null) => new()
    {
        Name = "Postgres",
        Description = "Relational database",
        Category = "Databases",
        Image = PinnedPostgresImage,
        ContainerName = "postgres",
        Install = new TemplateInstallDefinition
        {
            SchemaVersion = 1,
            TemplateId = "postgres",
            Image = PinnedPostgresImage,
            Services =
            [
                new TemplateInstallService
                {
                    Name = "db",
                    ContainerName = "postgres",
                    Network = network ?? "",
                    Ports = [new TemplateInstallPort { Container = 5432, Protocol = "tcp" }],
                    Volumes =
                    [
                        new TemplateInstallVolume
                        {
                            Name = "postgres-data",
                            ContainerPath = "/var/lib/postgresql/data",
                        },
                    ],
                },
            ],
            Parameters =
            [
                new TemplateInstallParameter
                {
                    Name = "container_name",
                    Label = "Container name",
                    Type = "string",
                    Target = "container_name",
                    Required = false,
                    DefaultValue = "postgres",
                    Pattern = "^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$",
                    MaxLength = 63,
                },
                new TemplateInstallParameter
                {
                    Name = "port",
                    Label = "Host port",
                    Type = "port",
                    Target = "host_port",
                    Required = false,
                    DefaultValue = "5432",
                    ServicePort = 5432,
                },
                new TemplateInstallParameter
                {
                    Name = "volume",
                    Label = "Data volume",
                    Type = "volume_name",
                    Target = "volume_name",
                    Required = false,
                    DefaultValue = "postgres-data",
                },
            ],
            Secrets = [new TemplateSecretRequirement { Name = SecretName, Label = "PostgreSQL superuser password" }],
            Readiness = new TemplateReadinessCheck { Kind = "tcp", Port = 5432 },
        },
    };

    private sealed class ControllableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed record RunCall(
        string Image,
        string? Name,
        IReadOnlyList<string> Ports,
        IReadOnlyList<string> Volumes,
        IReadOnlyList<string> Env,
        string? Network = null);

    private sealed class RecordingWslcDriver : IWslcDriver
    {
        public Task<WinContainers.Core.ImageBuildExecutionResult> BuildImageAsync(WinContainers.Core.ImageBuildRequest request, CancellationToken ct) =>
            Task.FromResult(new WinContainers.Core.ImageBuildExecutionResult(0, "build output", string.Empty, false));

        private readonly List<string> _createdContainers = [];

        /// <summary>When set, wins over the containers this driver has actually created.</summary>
        public string? Containers { get; set; }

        /// <summary>Invoked once the image pull has completed, so a conflict can appear only after that stage.</summary>
        public Action? OnPull { get; set; }

        public string Volumes { get; set; } = "[]";

        public string Networks { get; set; } = "[]";

        public string Inspect { get; set; } = """{"Id":"postgres"}""";

        public string Logs { get; set; } = string.Empty;

        /// <summary>The status the runtime reports for the containers this driver created.</summary>
        public string CreatedContainerStatus { get; set; } = "Up";

        public string? ContainersFailure { get; set; }

        public string? VolumesFailure { get; set; }

        public string? NetworksFailure { get; set; }

        public string? PullFailure { get; set; }

        public string? RunFailure { get; set; }

        public List<string> PullImageCalls { get; } = [];

        public List<string> CreateVolumeCalls { get; } = [];

        public List<string> RemoveVolumeCalls { get; } = [];

        public List<string> RemoveContainerCalls { get; } = [];

        public List<RunCall> RunContainerCalls { get; } = [];

        public Task<string> GetContainersAsync(CancellationToken ct)
        {
            if (ContainersFailure is { } failure)
            {
                return Task.FromResult(failure);
            }

            if (Containers is { } containers)
            {
                return Task.FromResult(containers);
            }

            return Task.FromResult(JsonSerializer.Serialize(_createdContainers.Select(name => new
            {
                ID = name,
                Names = name,
                Image = PinnedPostgresImage,
                Status = CreatedContainerStatus,
                Ports = "0.0.0.0:5432->5432/tcp",
            })));
        }

        public Task<string> GetVolumesAsync(CancellationToken ct)
            => Task.FromResult(VolumesFailure ?? Volumes);

        public Task<string> PullImageAsync(string image, CancellationToken ct)
        {
            PullImageCalls.Add(image);
            OnPull?.Invoke();
            return Task.FromResult(PullFailure ?? "Pulled");
        }

        public Task<string> CreateVolumeAsync(string name, CancellationToken ct)
        {
            CreateVolumeCalls.Add(name);
            return Task.FromResult(name);
        }

        public Task<string> CreateVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) =>
            CreateVolumeAsync(name, ct);

        public Task<string> RemoveVolumeAsync(string name, CancellationToken ct)
        {
            RemoveVolumeCalls.Add(name);
            return Task.FromResult(name);
        }

        public Task<string> RemoveContainerAsync(string id, bool force = false, CancellationToken ct = default)
        {
            RemoveContainerCalls.Add(id);
            return Task.FromResult(id);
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
            string? command = null)
        {
            RunContainerCalls.Add(new RunCall(
                image,
                name,
                ports?.ToArray() ?? [],
                volumes?.ToArray() ?? [],
                env?.ToArray() ?? [],
                network));

            if (RunFailure is null)
            {
                _createdContainers.Add(name ?? image);
            }

            return Task.FromResult(RunFailure ?? name ?? image);
        }

        public Task<string> RunContainerAsync(WinContainers.Core.ContainerRunSpec spec, CancellationToken ct) =>
            RunContainerAsync(
                spec.Image,
                spec.Name,
                spec.Ports,
                spec.Volumes,
                spec.Environment,
                ct,
                spec.Network,
                spec.Entrypoint,
                spec.Command);

        public Task<string> InspectContainerAsync(string id, CancellationToken ct)
            => Task.FromResult(Inspect);

        public Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct)
            => Task.FromResult(Logs);

        public Task<bool> IsAvailableAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<string> GetVersionAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<WinContainers.Core.WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) => Task.FromResult(WinContainers.Core.WslcCapabilities.AllSupported());

        public Task<string> StartContainerAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> StopContainerAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RestartContainerAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<WinContainers.Core.ImageIdentityEvidence> GetImageIdentityAsync(string image, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RenameContainerAsync(string id, string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> GetImagesAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<string> LoadImageAsync(string? tarPath, string? tarData, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RemoveImageAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> InspectImageAsync(string id, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> InspectVolumeAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> GetNetworksAsync(CancellationToken ct)
            => Task.FromResult(NetworksFailure ?? Networks);

        public Task<string> InspectNetworkAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> CreateNetworkAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> CreateNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> RemoveNetworkAsync(string name, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> ExecCommandAsync(string id, string command, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> ExecShellAsync(string id, string shellCommand, string? shell = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}

