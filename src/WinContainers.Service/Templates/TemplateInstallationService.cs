using System.Text.Json;
using WinContainers.Core.Templates;
using WinContainers.Runtime;

namespace WinContainers.Service.Templates;

/// <summary>
/// Everything the human is asked to approve, and the only place a secret is requested.
/// It is rendered from the Install Preview, so approval is always for exactly what was previewed.
/// </summary>
public sealed record TemplateInstallApprovalRequest(
    string PreviewId,
    string TemplateId,
    string CatalogIdentity,
    string CatalogRevision,
    int SchemaVersion,
    string Image,
    string? ImageDigest,
    string ServiceName,
    string ContainerName,
    IReadOnlyList<TemplateInstallPreviewPort> Ports,
    IReadOnlyList<TemplateInstallPreviewVolume> Volumes,
    IReadOnlyList<TemplateInstallPreviewParameter> Parameters,
    IReadOnlyList<TemplateInstallPreviewSecret> Secrets,
    TemplateInstallPreviewReadiness Readiness,
    IReadOnlyList<TemplateInstallPreviewWarning> Warnings);

/// <summary>
/// The human's answer. Secret values are carried only in memory and are never written to
/// provenance, logs or the tool response.
/// </summary>
public sealed record TemplateInstallApproval(
    bool Approved,
    IReadOnlyDictionary<string, string>? Secrets = null,
    string? Reason = null,
    string? Message = null)
{
    public static TemplateInstallApproval Allow(IReadOnlyDictionary<string, string>? secrets = null)
        => new(true, secrets);

    public static TemplateInstallApproval Deny(string reason, string message)
        => new(false, null, reason, message);
}

public sealed record TemplateInstallFailure(
    string Reason,
    string Message,
    string? Detail = null,
    IReadOnlyList<TemplateInstallPreviewConflict>? Conflicts = null,
    IReadOnlyList<string>? MissingSecrets = null,
    IReadOnlyList<TemplateInstallParameterFailure>? ParameterFailures = null);

/// <summary>
/// A runtime resource a Template Installation actually created. Created resources are never
/// rolled back: they stay in place so a failure can be diagnosed by hand.
/// </summary>
public sealed record TemplateInstallCreatedResource(string Kind, string Name)
{
    public const string Container = "container";

    public const string Volume = "volume";
}

/// <summary>
/// The outcome of one Template Installation. On success <see cref="ContainerState"/> and
/// <see cref="Logs"/> describe the container that now exists, and <see cref="Readiness"/> is the
/// Readiness Check that actually ran against it. Both are redacted: no secret value appears in them.
/// <see cref="Success"/> is never true for a creation that did not stay up or whose Readiness Check
/// failed; a check that could not obtain evidence (<c>unavailable</c>) is reported but not fatal.
/// </summary>
public sealed record TemplateInstallResult(
    string PreviewId,
    string? TemplateId,
    string? ContainerName,
    string? Image,
    string? ImageDigest,
    TemplateInstallFailure? Failure,
    TemplateInstallProvenance? Provenance,
    bool ProvenanceRecorded,
    string? ContainerState,
    string? Logs,
    TemplateReadinessResult? Readiness,
    IReadOnlyList<TemplateInstallCreatedResource> CreatedResources,
    IReadOnlyList<TemplateInstallPreviewWarning> Warnings,
    string LastCompletedStep)
{
    public bool Success =>
        Failure is null
        && Readiness is { Outcome: not TemplateReadinessOutcomes.Failed, ContainerStableRunning: true };
}

/// <summary>
/// Installs a template only from a valid, unconsumed Install Preview, and only after explicit
/// human approval. Every refusal is fail-closed and always consumes the preview so an attempt
/// cannot be replayed; a refusal that happens before the runtime is touched creates nothing, and
/// anything created after that is kept and reported rather than deleted.
/// </summary>
public sealed class TemplateInstallationService(
    ITemplateCatalog catalog,
    ITemplateInstallPreviewStore previewStore,
    ITemplateInstallConflictProbe conflictProbe,
    IWslcDriver driver,
    ContainerConfigFileStore configStore,
    ITemplateInstallProvenanceStore provenanceStore,
    TimeProvider timeProvider,
    ITemplateReadinessProbe? readinessProbe = null)
{
    public const string PolicyVersion = "wincontainers.template-install/1";

    public const string OutcomeInstalled = "installed";

    public const string OutcomeFailed = "failed";

    /// <summary>The installation steps a refusal can report as the last one it completed.</summary>
    public const string StepNone = "none";

    public const string StepPreviewConsumed = "preview_consumed";

    public const string StepApprovalReceived = "approval_received";

    public const string StepImagePulled = "image_pulled";

    public const string StepVolumeCreated = "volume_created";

    public const string StepContainerStarted = "container_started";

    public const string StepProtectedConfigPersisted = "protected_config_persisted";

    public const string StepReadinessChecked = "readiness_checked";

    /// <summary>
    /// A creation that happened but did not become a usable installation: the container did not
    /// stay up, or the Readiness Check that ran against it failed.
    /// </summary>
    public const string FailureReadinessFailed = "readiness_failed";

    /// <summary>
    /// Always attached when secrets are passed to the runtime, because they travel on the command
    /// line (<c>--env NAME=value</c>) and are therefore visible to local process listings.
    /// </summary>
    public const string WarningSecretInProcessArguments = "secret_visible_in_process_arguments";

    private const string SecretInProcessArguments =
        "Secrets are passed to the container runtime as --env NAME=value command-line arguments, so "
        + "their values are visible in local process listings while the container is created. The "
        + "runtime offers no other mechanism.";

    private readonly ITemplateReadinessProbe _readinessProbe = readinessProbe
        ?? new TemplateReadinessProbe(
            driver,
            new LoopbackReadinessTransport(),
            new TaskDelayReadinessScheduler(timeProvider),
            timeProvider);

    public async Task<TemplateInstallResult> InstallAsync(
        string previewId,
        Func<TemplateInstallApprovalRequest, CancellationToken, Task<TemplateInstallApproval>> requestApproval,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(requestApproval);

        if (string.IsNullOrWhiteSpace(previewId))
        {
            return NoPreviewRefusal(string.Empty, "invalid_preview", "An Install Preview id is required.");
        }

        TemplateCatalogSnapshot snapshot;
        try
        {
            snapshot = await catalog.GetCatalogAsync(ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return NoPreviewRefusal(
                previewId,
                "catalog_unavailable",
                "The template catalog could not be read, so the Install Preview cannot be validated.",
                exception.Message);
        }

        // Consume before anything else: the preview is single-use on every path, including failure.
        var consumed = previewStore.Consume(previewId, snapshot.Revision);
        switch (consumed.Status)
        {
            case TemplateInstallPreviewConsumeStatus.NotFound:
                return NoPreviewRefusal(
                    previewId,
                    "invalid_preview",
                    "The Install Preview was not found. It may already have been used, expired, or never existed.");
            case TemplateInstallPreviewConsumeStatus.Expired:
                return NoPreviewRefusal(
                    previewId,
                    "preview_expired",
                    "The Install Preview has expired. Create a new Install Preview and approve that instead.");
            case TemplateInstallPreviewConsumeStatus.CatalogRevisionChanged:
                return NoPreviewRefusal(
                    previewId,
                    "catalog_revision_changed",
                    "The template catalog changed since the Install Preview was produced. Create a new Install Preview and approve that instead.");
        }

        var preview = consumed.Preview!;
        var step = StepPreviewConsumed;

        if (string.IsNullOrWhiteSpace(preview.ImageDigest) || !preview.Image.Contains('@', StringComparison.Ordinal))
        {
            return Refuse(
                preview,
                "image_not_pinned",
                "The Install Preview image is not pinned to a digest, so installation cannot honour an exact image.");
        }

        var entry = snapshot.Entries.FirstOrDefault(candidate =>
            string.Equals(TemplateIds.For(candidate), preview.TemplateId, StringComparison.OrdinalIgnoreCase));

        if (entry is null)
        {
            return Refuse(
                preview,
                "repreview_required",
                $"The template '{preview.TemplateId}' is no longer published at catalog revision '{snapshot.Revision}'.");
        }

        var evaluation = TemplateInstallValidator.Evaluate(snapshot, entry);
        if (evaluation.Plan is not { } plan)
        {
            return Refuse(
                preview,
                "repreview_required",
                $"The template is no longer installable ({evaluation.Status}: {evaluation.Reason}). Create a new Install Preview.");
        }

        var supplied = preview.Parameters.ToDictionary(
            parameter => parameter.Name,
            parameter => JsonSerializer.SerializeToElement(parameter.Value),
            StringComparer.Ordinal);

        var resolution = TemplateInstallParameterResolver.Resolve(plan, supplied);
        if (!resolution.IsSuccess)
        {
            return Refuse(
                preview,
                "repreview_required",
                "The previewed Install Parameters no longer satisfy the template definition. Create a new Install Preview.",
                parameterFailures: resolution.Failures);
        }

        var currentDraft = TemplateInstallPreviewFactory.Create(
            plan,
            resolution.Values,
            new TemplateInstallPreviewCatalog(snapshot.CatalogId, snapshot.Revision),
            []);

        if (!MatchesPreview(preview, currentDraft))
        {
            return Refuse(
                preview,
                "repreview_required",
                "The resolved installation changed since the Install Preview was produced. Create a new Install Preview.");
        }

        TemplateInstallConflictProbeResult probe;
        try
        {
            probe = await conflictProbe.ProbeAsync(plan, resolution.Values, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return Refuse(
                preview,
                "runtime_unavailable",
                "The runtime could not be checked for conflicts, so nothing was installed.",
                exception.Message);
        }

        if (!probe.RuntimeAvailable)
        {
            return Refuse(
                preview,
                "runtime_unavailable",
                "The runtime is unavailable, so conflicts could not be checked and nothing was installed.",
                probe.Reason);
        }

        if (probe.Conflicts.Count > 0)
        {
            return Refuse(
                preview,
                "install_conflict",
                "The previewed names, ports or volumes are now taken. Nothing was installed.",
                conflicts: probe.Conflicts);
        }

        var approvalRequest = BuildApprovalRequest(preview, preview.ImageDigest);

        TemplateInstallApproval approval;
        try
        {
            approval = await requestApproval(approvalRequest, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return Refuse(
                preview,
                "elicitation_unavailable",
                "Human approval could not be obtained, so nothing was installed.",
                exception.Message,
                lastCompletedStep: step);
        }

        if (approval is null || !approval.Approved)
        {
            return Refuse(
                preview,
                string.IsNullOrWhiteSpace(approval?.Reason) ? "human_approval_denied" : approval.Reason,
                string.IsNullOrWhiteSpace(approval?.Message)
                    ? "The installation was not approved, so nothing was installed."
                    : approval.Message,
                lastCompletedStep: step);
        }

        step = StepApprovalReceived;

        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var secret in preview.Secrets)
        {
            if (approval.Secrets is null
                || !approval.Secrets.TryGetValue(secret.Name, out var value)
                || string.IsNullOrWhiteSpace(value))
            {
                missing.Add(secret.Name);
                continue;
            }

            secrets[secret.Name] = value;
        }

        if (missing.Count > 0)
        {
            return Refuse(
                preview,
                "missing_secret",
                $"A required secret was not supplied: {string.Join(", ", missing)}. Nothing was installed.",
                missingSecrets: missing,
                lastCompletedStep: step);
        }

        // The human is told, every time, that the runtime makes secrets visible on its command line.
        var warnings = secrets.Count == 0
            ? preview.Warnings
            : [.. preview.Warnings, new TemplateInstallPreviewWarning(WarningSecretInProcessArguments, SecretInProcessArguments)];

        // Everything created from here on is kept and reported, never deleted.
        var created = new List<TemplateInstallCreatedResource>();

        // The exact digest-pinned reference from the preview is the only image ever pulled.
        string pull;
        try
        {
            pull = await driver.PullImageAsync(preview.Image, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return Refuse(preview, "image_pull_failed", "The pinned image could not be pulled. Nothing was installed.", exception.Message, lastCompletedStep: step);
        }

        if (IsRuntimeError(pull))
        {
            return Refuse(
                preview,
                "image_pull_failed",
                $"The pinned image could not be pulled: {preview.Image}. Nothing was installed.",
                pull,
                lastCompletedStep: step);
        }

        step = StepImagePulled;

        // The approval prompt and the image pull can both take a long time, so the conflict probe
        // taken before them is stale by the time anything is created. Re-check against the live
        // runtime at the last moment: what the human approved is only installable if it is still free.
        TemplateInstallConflictProbeResult latestProbe;
        try
        {
            latestProbe = await conflictProbe.ProbeAsync(plan, resolution.Values, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return Refuse(
                preview,
                "runtime_unavailable",
                "The runtime could not be re-checked for conflicts before installation, so nothing was installed.",
                exception.Message,
                lastCompletedStep: step);
        }

        if (!latestProbe.RuntimeAvailable)
        {
            return Refuse(
                preview,
                "runtime_unavailable",
                "The runtime is unavailable, so conflicts could not be re-checked before installation and nothing was installed.",
                latestProbe.Reason,
                lastCompletedStep: step);
        }

        if (latestProbe.Conflicts.Count > 0)
        {
            return Refuse(
                preview,
                "install_conflict",
                "The previewed names, ports or volumes were taken after the preview was approved. Nothing was installed.",
                conflicts: latestProbe.Conflicts,
                lastCompletedStep: step);
        }

        foreach (var volume in preview.Service.Volumes)
        {
            string createdVolume;
            try
            {
                createdVolume = await driver.CreateVolumeAsync(volume.Name, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                return await FailAsync(
                    preview, created, secrets, warnings, "volume_create_failed",
                    "A required volume could not be created.", exception.Message, step, ct);
            }

            if (IsRuntimeError(createdVolume))
            {
                return await FailAsync(
                    preview, created, secrets, warnings, "volume_create_failed",
                    $"The volume '{volume.Name}' could not be created.", createdVolume, step, ct);
            }

            created.Add(new TemplateInstallCreatedResource(TemplateInstallCreatedResource.Volume, volume.Name));
        }

        step = StepVolumeCreated;

        var portSpecs = preview.Service.Ports
            .Where(port => port.HostPort is not null)
            .Select(port => $"{port.HostPort}:{port.Container}/{port.Protocol}")
            .ToArray();

        var bindings = PortBindingConverter.Convert(portSpecs, allowLocalNetworkAccess: false);
        if (!bindings.Success)
        {
            return await FailAsync(
                preview, created, secrets, warnings, "invalid_ports",
                bindings.Error ?? "The previewed ports could not be bound.", detail: null, step, ct);
        }

        var mounts = preview.Service.Volumes
            .Select(volume => $"{volume.Name}:{volume.ContainerPath}")
            .ToArray();

        var environment = preview.Secrets
            .Where(secret => secrets.ContainsKey(secret.Name))
            .Select(secret => $"{secret.Name}={secrets[secret.Name]}")
            .ToArray();

        string run;
        try
        {
            run = await driver.RunContainerAsync(
                preview.Image,
                preview.Service.ContainerName,
                bindings.Bindings,
                mounts,
                environment,
                ct,
                network: preview.Service.Network);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return await FailAsync(
                preview, created, secrets, warnings, "run_failed",
                "The container could not be created.", exception.Message, step, ct);
        }

        if (IsRuntimeError(run))
        {
            return await FailAsync(
                preview, created, secrets, warnings, "run_failed",
                $"The container could not be created from {preview.Image}.", run, step, ct);
        }

        created.Add(new TemplateInstallCreatedResource(TemplateInstallCreatedResource.Container, preview.Service.ContainerName));

        step = StepContainerStarted;

        var config = new ContainerRunConfig
        {
            Image = preview.Image,
            Ports = [.. bindings.Bindings],
            Volumes = [.. mounts],
            Env = [.. environment],
            Network = preview.Service.Network,
            AllowLocalNetworkAccess = false,
        };

        try
        {
            configStore.Save(preview.Service.ContainerName, config);
        }
        catch (Exception exception)
        {
            return await FailAsync(
                preview, created, secrets, warnings, "config_persist_failed",
                "The protected container configuration could not be persisted. The container was left in place.",
                exception.Message, step, ct);
        }

        step = StepProtectedConfigPersisted;

        // The Readiness Check runs only after the container is recorded as installed: a container
        // that exists is never rolled back because its readiness check said no.
        var readiness = await ProbeReadinessAsync(preview, ct);
        step = StepReadinessChecked;

        var state = TemplateInstallRedaction.RedactInspect(await TryInspectAsync(preview.Service.ContainerName, ct), secrets.Values);
        var logs = TemplateInstallRedaction.RedactSecrets(await TryLogsAsync(preview.Service.ContainerName, ct), secrets.Values);

        // The image pull and container creation only add up to a successful creation when the
        // container stayed up and readiness did not fail. `unavailable` is reported, not fatal.
        if (readiness.Outcome == TemplateReadinessOutcomes.Failed || !readiness.ContainerStableRunning)
        {
            return Refuse(
                preview,
                FailureReadinessFailed,
                "The container did not become ready as its Installation declared, so the installation is "
                + "not reported as successful. What was created is kept in place for diagnosis.",
                readiness.Detail,
                lastCompletedStep: step,
                createdResources: created,
                containerState: state,
                logs: logs,
                readiness: readiness,
                warnings: warnings);
        }

        var provenance = RecordProvenance(preview, OutcomeInstalled, failureReason: null, overwrite: true, readiness);

        return new TemplateInstallResult(
            preview.PreviewId,
            preview.TemplateId,
            preview.Service.ContainerName,
            preview.Image,
            preview.ImageDigest,
            null,
            provenance,
            provenance is not null,
            state,
            logs,
            readiness,
            created,
            warnings,
            step);
    }

    /// <summary>
    /// Runs the declared Readiness Check. The probe itself never throws for an expected condition;
    /// anything it does surface is reported as <c>unavailable</c> rather than losing the installation.
    /// </summary>
    private async Task<TemplateReadinessResult> ProbeReadinessAsync(TemplateInstallPreview preview, CancellationToken ct)
    {
        try
        {
            return await _readinessProbe.ProbeAsync(preview, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new TemplateReadinessResult(
                preview.Readiness?.Kind ?? "unknown",
                TemplateReadinessOutcomes.Unavailable,
                Ready: false,
                TemplateReadinessReasons.RuntimeUnavailable,
                preview.Readiness?.Port,
                HostPort: null,
                preview.Readiness?.Path,
                preview.Readiness?.ExpectedStatus,
                ObservedStatus: null,
                exception.Message,
                ContainerStableRunning: false);
        }
    }

    private static TemplateInstallApprovalRequest BuildApprovalRequest(TemplateInstallPreview preview, string? imageDigest) =>
        new(
            preview.PreviewId,
            preview.TemplateId,
            preview.Catalog.Identity,
            preview.Catalog.Revision,
            preview.SchemaVersion,
            preview.Image,
            imageDigest,
            preview.Service.Name,
            preview.Service.ContainerName,
            preview.Service.Ports,
            preview.Service.Volumes,
            preview.Parameters,
            preview.Secrets,
            preview.Readiness,
            preview.Warnings);

    private static bool MatchesPreview(TemplateInstallPreview preview, TemplateInstallPreviewRequest draft) =>
        string.Equals(preview.Image, draft.Image, StringComparison.Ordinal)
        && preview.SchemaVersion == draft.SchemaVersion
        && string.Equals(preview.Service.Name, draft.Service.Name, StringComparison.Ordinal)
        && string.Equals(preview.Service.ContainerName, draft.Service.ContainerName, StringComparison.Ordinal)
        && preview.Service.Ports.SequenceEqual(draft.Service.Ports)
        && preview.Service.Volumes.SequenceEqual(draft.Service.Volumes)
        && preview.Parameters.SequenceEqual(draft.Parameters)
        && preview.Secrets.SequenceEqual(draft.Secrets)
        && preview.Readiness == draft.Readiness;

    private static bool IsRuntimeError(string? response) =>
        response is not null
        && (response.StartsWith("wslc error (", StringComparison.OrdinalIgnoreCase)
            || response.StartsWith("Validation error:", StringComparison.OrdinalIgnoreCase)
            || response.StartsWith("Error:", StringComparison.OrdinalIgnoreCase)
            || response.StartsWith("Error response", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Reports a failure that happened after the runtime was touched. Nothing is deleted: the
    /// created resources are listed, and the container's inspect state and recent logs are
    /// returned (redacted) so the failure can be diagnosed without the attempt being lost.
    /// </summary>
    private async Task<TemplateInstallResult> FailAsync(
        TemplateInstallPreview preview,
        IReadOnlyList<TemplateInstallCreatedResource> createdResources,
        IReadOnlyDictionary<string, string> secrets,
        IReadOnlyList<TemplateInstallPreviewWarning> warnings,
        string reason,
        string message,
        string? detail,
        string step,
        CancellationToken ct,
        TemplateReadinessResult? readiness = null)
    {
        string? containerState = null;
        string? logs = null;
        if (createdResources.Any(resource => resource.Kind == TemplateInstallCreatedResource.Container))
        {
            containerState = TemplateInstallRedaction.RedactInspect(await TryInspectAsync(preview.Service.ContainerName, ct), secrets.Values);
            logs = TemplateInstallRedaction.RedactSecrets(await TryLogsAsync(preview.Service.ContainerName, ct), secrets.Values);
        }

        return Refuse(
            preview,
            reason,
            message,
            TemplateInstallRedaction.RedactSecrets(detail, secrets.Values),
            lastCompletedStep: step,
            createdResources: createdResources,
            containerState: containerState,
            logs: logs,
            readiness: readiness,
            warnings: warnings);
    }

    private TemplateInstallResult Refuse(
        TemplateInstallPreview preview,
        string reason,
        string message,
        string? detail = null,
        IReadOnlyList<TemplateInstallPreviewConflict>? conflicts = null,
        IReadOnlyList<string>? missingSecrets = null,
        IReadOnlyList<TemplateInstallParameterFailure>? parameterFailures = null,
        string lastCompletedStep = StepPreviewConsumed,
        IReadOnlyList<TemplateInstallCreatedResource>? createdResources = null,
        string? containerState = null,
        string? logs = null,
        TemplateReadinessResult? readiness = null,
        IReadOnlyList<TemplateInstallPreviewWarning>? warnings = null)
    {
        // Provenance records what this attempt left in the runtime, so only an attempt that
        // actually created something writes one. A refusal taken before creation leaves nothing
        // behind, and recording it would outlive - and suppress - a later install that succeeds.
        var resources = createdResources ?? [];
        var provenance = resources.Count > 0
            ? RecordProvenance(preview, OutcomeFailed, reason, overwrite: false, readiness)
            : null;

        return new TemplateInstallResult(
            preview.PreviewId,
            preview.TemplateId,
            preview.Service.ContainerName,
            preview.Image,
            preview.ImageDigest,
            new TemplateInstallFailure(reason, message, detail, conflicts, missingSecrets, parameterFailures),
            provenance,
            provenance is not null,
            containerState,
            logs,
            readiness,
            resources,
            warnings ?? preview.Warnings,
            lastCompletedStep);
    }

    private static TemplateInstallResult NoPreviewRefusal(string previewId, string reason, string message, string? detail = null) =>
        new(
            previewId,
            null,
            null,
            null,
            null,
            new TemplateInstallFailure(reason, message, detail),
            null,
            false,
            null,
            null,
            null,
            [],
            [],
            StepNone);

    private TemplateInstallProvenance? RecordProvenance(
        TemplateInstallPreview preview,
        string outcome,
        string? failureReason,
        bool overwrite,
        TemplateReadinessResult? readiness)
    {
        try
        {
            if (!overwrite && provenanceStore.Find(preview.Service.ContainerName) is not null)
            {
                return null;
            }

            var provenance = new TemplateInstallProvenance(
                preview.TemplateId,
                preview.Catalog.Identity,
                preview.Catalog.Revision,
                preview.SchemaVersion,
                preview.Image,
                preview.ImageDigest,
                preview.PreviewId,
                preview.Service.Name,
                preview.Service.ContainerName,
                preview.Service.Ports,
                preview.Service.Volumes,
                preview.Parameters,
                preview.Secrets.Select(secret => secret.Name).ToArray(),
                timeProvider.GetUtcNow(),
                outcome,
                failureReason,
                PolicyVersion,
                readiness?.Kind,
                readiness?.Outcome,
                readiness?.Reason);

            provenanceStore.Record(provenance);
            return provenance;
        }
        catch
        {
            return null;
        }
    }

    private async Task<string?> TryInspectAsync(string containerName, CancellationToken ct)
    {
        try
        {
            return await driver.InspectContainerAsync(containerName, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<string?> TryLogsAsync(string containerName, CancellationToken ct)
    {
        try
        {
            return await driver.GetContainerLogsAsync(containerName, 120, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }
}
