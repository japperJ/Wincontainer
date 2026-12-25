using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime.Models;

namespace WinContainers.Runtime.Compose;

/// <summary>
/// Shared Compose review/apply façade. Review previews and every lifecycle operation classify
/// through <see cref="ComposeReconciliationPlanner"/> using the same fresh evidence.
/// </summary>
public sealed class ComposeProjectService(
    ComposeProjectStore store,
    IComposeReviewStore reviewStore,
    IWslcDriver driver,
    TimeProvider timeProvider,
    ImageBuildService imageBuildService,
    IComposeWaitScheduler? waitScheduler = null,
    ComposeDependencyWaitOptions? dependencyWaitOptions = null,
    ComposeSecretConfigStager? staging = null) : IComposeProjectService
{
    private readonly ImageBuildService _imageBuild =
        imageBuildService ?? throw new ArgumentNullException(nameof(imageBuildService));
    private readonly IComposeWaitScheduler _waitScheduler =
        waitScheduler ?? new TimeProviderComposeWaitScheduler(timeProvider);
    private readonly ComposeDependencyWaitOptions _dependencyWaitOptions =
        dependencyWaitOptions ?? new ComposeDependencyWaitOptions();
    private readonly ComposeSecretConfigStager _staging =
        staging ?? new ComposeSecretConfigStager(Path.Combine(store.StorageDirectory, ComposeSecretConfigStager.DefaultDirectoryName));
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _projectGates = new(StringComparer.OrdinalIgnoreCase);

    private async Task<T> RunSerializedAsync<T>(string projectName, Func<Task<T>> action, CancellationToken ct)
    {
        var gate = _projectGates.GetOrAdd(projectName, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            return await action();
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ComposeImportResult> ImportAsync(ComposeImportRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        // Parse before any store or runtime mutation so invalid YAML cannot leave partial state.
        var desired = ParseRequest(request);
        return await RunSerializedAsync(desired.ProjectName, async () =>
        {
            var now = timeProvider.GetUtcNow();
            var existing = store.Get(desired.ProjectName);
            var project = new ComposeProject
            {
                Desired = desired,
                Applied = existing?.Applied,
                CreatedAt = existing?.CreatedAt ?? now,
                UpdatedAt = now
            };
            store.Save(project);

            var review = await CreateReviewAsync(project, ComposeOperation.Up, Array.Empty<string>(), ct);
            var summary = new ComposeProjectSummary(
                desired.ProjectName,
                desired.SourcePath,
                desired.ConfigHash,
                desired.Services.Keys.OrderBy(name => name, StringComparer.Ordinal).ToList());
            return new ComposeImportResult(summary, review);
        }, ct);
    }

    public async Task<ComposeImportResult> ReviewImportAsync(
        ComposeImportRequest request,
        IReadOnlyList<string> profiles,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        // Non-mutating import preview: parse and review a provisional project without saving it.
        var desired = ParseRequest(request);
        return await RunSerializedAsync(desired.ProjectName, async () =>
        {
            var now = timeProvider.GetUtcNow();
            var existing = store.Get(desired.ProjectName);
            var project = new ComposeProject
            {
                Desired = desired,
                Applied = existing?.Applied,
                CreatedAt = existing?.CreatedAt ?? now,
                UpdatedAt = now
            };
            var review = await CreateReviewAsync(project, ComposeOperation.Up, profiles, ct);
            var summary = new ComposeProjectSummary(
                desired.ProjectName,
                desired.SourcePath,
                desired.ConfigHash,
                desired.Services.Keys.OrderBy(name => name, StringComparer.Ordinal).ToList());
            return new ComposeImportResult(summary, review);
        }, ct);
    }

    public async Task<ComposeApplyOutcome> ApplyImportAsync(
        ComposeImportRequest request,
        string? reviewToken,
        IReadOnlyList<string> profiles,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        var desired = ParseRequest(request);
        return await RunSerializedAsync(desired.ProjectName, async () =>
        {
            var now = timeProvider.GetUtcNow();
            var existing = store.Get(desired.ProjectName);
            var project = new ComposeProject
            {
                Desired = desired,
                Applied = existing?.Applied,
                CreatedAt = existing?.CreatedAt ?? now,
                UpdatedAt = now
            };
            return await ApplyUpCoreAsync(project, reviewToken, profiles, saveDesiredBeforeMutating: true, ct);
        }, ct);
    }

    public void DiscardReview(string reviewToken) => reviewStore.Discard(reviewToken);

    private static ComposeDesiredConfiguration ParseRequest(ComposeImportRequest request)
    {
        var options = new ComposeParseOptions
        {
            DefaultProjectName = request.Name,
            ExpectedProjectName = request.ExpectedProjectName,
            SourcePath = string.IsNullOrWhiteSpace(request.SourcePath) ? null : request.SourcePath,
            MergeFiles = request.MergeFiles,
            Environment = request.Environment
        };
        var files = request.Files;
        if (files.Count > 0)
            return ComposeFileParser.ParseFiles(files, options);
        if (string.IsNullOrWhiteSpace(request.Yaml)
            && !string.IsNullOrWhiteSpace(request.SourcePath)
            && File.Exists(request.SourcePath))
            return ComposeFileParser.ParseFile(request.SourcePath, options);
        return ComposeFileParser.Parse(request.Yaml, options);
    }

    public async Task<ComposeReview?> ReviewAsync(string projectName, CancellationToken ct = default)
        => await ReviewAsync(projectName, ComposeOperation.Up, Array.Empty<string>(), ct);

    public async Task<ComposeReview?> ReviewAsync(
        string projectName,
        IReadOnlyList<string> profiles,
        CancellationToken ct = default)
        => await ReviewAsync(projectName, ComposeOperation.Up, profiles, ct);

    public async Task<ComposeReview?> ReviewAsync(
        string projectName,
        ComposeOperation operation,
        IReadOnlyList<string> profiles,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var project = store.Get(projectName);
        if (project is null)
            return null;
        return await CreateReviewAsync(project, operation, profiles, ct);
    }

    public async Task<ComposeReconciliationPlan?> PlanAsync(
        string projectName,
        ComposeOperation operation,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var project = store.Get(projectName);
        if (project is null)
            return null;

        if (operation == ComposeOperation.Up)
            return await BuildUpPlanAsync(project, Array.Empty<string>(), ct);

        var containersOutput = await driver.GetContainersAsync(ct);
        if (IsRuntimeError(containersOutput))
        {
            return ComposeReconciliationPlanner.Build(new ComposePlanContext
            {
                Operation = operation,
                Desired = project.Desired,
                Applied = project.Applied,
                InventoryError = containersOutput
            });
        }

        var containers = WslcContainerParser.ParseContainers(containersOutput);
        return ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = operation,
            Desired = project.Desired,
            Applied = project.Applied,
            Containers = containers
        });
    }

    public Task<ComposeApplyOutcome> ApplyAsync(
        string projectName,
        ComposeOperation operation,
        string? reviewToken,
        CancellationToken ct = default)
        => ApplyAsync(projectName, operation, reviewToken, Array.Empty<string>(), ct);

    public async Task<ComposeApplyOutcome> ApplyAsync(
        string projectName,
        ComposeOperation operation,
        string? reviewToken,
        IReadOnlyList<string> profiles,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return await RunSerializedAsync(projectName, async () => operation switch
        {
            ComposeOperation.Up => await ApplyUpAsync(projectName, reviewToken, profiles, ct),
            ComposeOperation.Down => await ApplyDownAsync(projectName, reviewToken, profiles, ct),
            ComposeOperation.Stop => await ApplyStopAsync(projectName, reviewToken, profiles, ct),
            ComposeOperation.Restart => await ApplyRestartAsync(projectName, reviewToken, profiles, ct),
            ComposeOperation.Remove => await ApplyRemoveAsync(projectName, reviewToken, profiles, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unknown Compose operation.")
        }, ct);
    }

    public async Task<ComposeProjectStatus?> GetStatusAsync(string projectName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var project = store.Get(projectName);
        if (project is null)
            return null;

        var containers = await ReadContainersAsync(ct);
        return BuildStatus(project, containers);
    }

    public async Task<IReadOnlyList<ComposeProjectStatus>> ListStatusAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var projects = store.List();
        if (projects.Count == 0)
            return [];

        var containers = await ReadContainersAsync(ct);
        return projects
            .OrderBy(project => project.Desired.ProjectName, StringComparer.Ordinal)
            .Select(project => BuildStatus(project, containers))
            .ToList();
    }

    public Task<ComposeApplyOutcome> StopAsync(string projectName, CancellationToken ct = default)
        => RunSerializedAsync(projectName, () => StopCoreAsync(projectName, ct), ct);

    private async Task<ComposeApplyOutcome> StopCoreAsync(string projectName, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var project = store.Get(projectName);
        var desired = project?.Desired;

        var containersOutput = await driver.GetContainersAsync(ct);
        if (IsRuntimeError(containersOutput))
            return FailRuntime(projectName, desired, ComposeOperation.Stop, containersOutput, [], []);

        var containers = WslcContainerParser.ParseContainers(containersOutput);
        var ownedContainers = containers
            .Where(container => IsOwnedBy(container.Labels, projectName))
            .OrderBy(container => container.Name, StringComparer.Ordinal)
            .ToList();
        if (project is null && ownedContainers.Count == 0)
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                ComposeOperation.Stop,
                "project_not_found",
                "Compose Project was not found.");
        }

        var serviceOutcomes = new List<ComposeServiceOutcome>();
        var handledServices = new HashSet<string>(StringComparer.Ordinal);
        foreach (var container in ownedContainers)
        {
            var serviceName = ResolveServiceName(container);
            handledServices.Add(serviceName);
            if (!WslcContainerParser.IsRunningStatus(container.Status))
            {
                serviceOutcomes.Add(new ComposeServiceOutcome(serviceName, "stop", "already_stopped", container.Id));
                continue;
            }

            var stopResult = await StopOwnedContainerAsync(container.Id, desired, serviceName, ct);
            if (IsRuntimeError(stopResult))
            {
                serviceOutcomes.Add(new ComposeServiceOutcome(
                    serviceName,
                    "stop",
                    "failed",
                    container.Id,
                    ComposeRedaction.Redact(stopResult, desired)));
                return FailRuntime(projectName, desired, ComposeOperation.Stop, stopResult, [], serviceOutcomes);
            }

            serviceOutcomes.Add(new ComposeServiceOutcome(serviceName, "stop", "stopped", container.Id));
        }

        if (desired is not null)
        {
            foreach (var serviceName in desired.Services.Keys.OrderBy(name => name, StringComparer.Ordinal))
            {
                if (!handledServices.Contains(serviceName))
                    serviceOutcomes.Add(new ComposeServiceOutcome(serviceName, "stop", "missing"));
            }
        }

        return new ComposeApplyOutcome
        {
            ProjectName = projectName,
            Operation = ComposeOperation.Stop,
            Success = true,
            Services = serviceOutcomes
        };
    }

    public Task<ComposeApplyOutcome> RemoveAsync(string projectName, CancellationToken ct = default)
        => RunSerializedAsync(projectName, () => RemoveCoreAsync(projectName, ct), ct);

    private async Task<string> StopOwnedContainerAsync(
        string containerId,
        ComposeDesiredConfiguration? desired,
        string serviceName,
        CancellationToken ct)
    {
        var service = desired?.Services.GetValueOrDefault(serviceName);
        return service is null
            ? await driver.StopContainerAsync(containerId, ct)
            : await driver.StopContainerAsync(
                containerId,
                service.StopSignal,
                ParseStopTimeoutSeconds(service.StopGracePeriod),
                ct);
    }

    private async Task<ComposeApplyOutcome> RemoveCoreAsync(string projectName, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var project = store.Get(projectName);
        var desired = project?.Desired;

        var containersOutput = await driver.GetContainersAsync(ct);
        if (IsRuntimeError(containersOutput))
            return FailRuntime(
                projectName,
                desired,
                ComposeOperation.Remove,
                containersOutput,
                [],
                [],
                retained: RetainedResourceCandidates(
                    [],
                    (project?.Applied?.CreatedNetworks ?? []).Select(name => $"network:{name}"),
                    (project?.Applied?.CreatedVolumes ?? []).Select(name => $"volume:{name}"),
                    _staging.RetainedCandidates(projectName)));
        var containers = WslcContainerParser.ParseContainers(containersOutput);

        var networksOutput = await driver.GetNetworksAsync(ct);
        if (IsRuntimeError(networksOutput))
            return FailRuntime(
                projectName,
                desired,
                ComposeOperation.Remove,
                networksOutput,
                [],
                [],
                retained: RetainedResourceCandidates(
                    [],
                    (project?.Applied?.CreatedNetworks ?? []).Select(name => $"network:{name}"),
                    (project?.Applied?.CreatedVolumes ?? []).Select(name => $"volume:{name}"),
                    _staging.RetainedCandidates(projectName)));
        var networks = WslcResourceParser.ParseNetworks(networksOutput);

        var volumesOutput = await driver.GetVolumesAsync(ct);
        if (IsRuntimeError(volumesOutput))
            return FailRuntime(
                projectName,
                desired,
                ComposeOperation.Remove,
                volumesOutput,
                [],
                [],
                retained: RetainedResourceCandidates(
                    [],
                    (project?.Applied?.CreatedNetworks ?? []).Select(name => $"network:{name}"),
                    (project?.Applied?.CreatedVolumes ?? []).Select(name => $"volume:{name}"),
                    _staging.RetainedCandidates(projectName)));
        var volumes = WslcResourceParser.ParseVolumes(volumesOutput);

        var externalNetworks = ExternalNetworkNames(desired);
        var externalVolumes = ExternalVolumeNames(desired);
        var appliedNetworks = (project?.Applied?.CreatedNetworks ?? [])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var appliedVolumes = (project?.Applied?.CreatedVolumes ?? [])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var ownedContainers = containers
            .Where(container => IsOwnedBy(container.Labels, projectName))
            .OrderBy(container => container.Name, StringComparer.Ordinal)
            .ToList();
        var ownedNetworks = networks
            .Where(network => IsProjectOwnedResource(
                network,
                projectName,
                "network",
                externalNetworks,
                appliedNetworks))
            .OrderBy(network => network.Name, StringComparer.Ordinal)
            .ToList();
        var ownedVolumes = volumes
            .Where(volume => IsProjectOwnedResource(
                volume,
                projectName,
                "volume",
                externalVolumes,
                appliedVolumes))
            .OrderBy(volume => volume.Name, StringComparer.Ordinal)
            .ToList();

        if (project is null && ownedContainers.Count == 0 && ownedNetworks.Count == 0 && ownedVolumes.Count == 0)
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                ComposeOperation.Remove,
                "project_not_found",
                "Compose Project was not found.");
        }

        var stagingCandidates = _staging.RetainedCandidates(projectName).ToList();
        var serviceOutcomes = new List<ComposeServiceOutcome>();
        var removedServices = new HashSet<string>(StringComparer.Ordinal);
        var removedContainers = new HashSet<string>(StringComparer.Ordinal);
        var networkNames = ownedNetworks.Select(network => network.Name).ToList();
        var volumeNames = ownedVolumes.Select(volume => volume.Name).ToList();
        foreach (var container in ownedContainers)
        {
            var removeResult = await driver.RemoveContainerAsync(container.Id, force: true, ct);
            var serviceName = ResolveServiceName(container);
            if (IsRuntimeError(removeResult))
            {
                serviceOutcomes.Add(new ComposeServiceOutcome(
                    serviceName,
                    "remove",
                    "failed",
                    container.Id,
                    ComposeRedaction.Redact(removeResult, desired)));
                var remainingContainers = ownedContainers
                    .Where(candidate => !removedContainers.Contains(candidate.Id))
                    .Select(candidate => $"container:{candidate.Name.TrimStart('/')}")
                    .ToList();
                return FailRuntime(
                    projectName,
                    desired,
                    ComposeOperation.Remove,
                    removeResult,
                    [],
                    serviceOutcomes,
                    retained: RetainedResourceCandidates(
                        remainingContainers,
                        networkNames.Select(name => $"network:{name}"),
                        volumeNames.Select(name => $"volume:{name}"),
                        stagingCandidates));
            }

            removedContainers.Add(container.Id);
            removedServices.Add(serviceName);
            serviceOutcomes.Add(new ComposeServiceOutcome(serviceName, "removed", "removed", container.Id));
        }

        var removedNetworks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var network in ownedNetworks)
        {
            var removeResult = await driver.RemoveNetworkAsync(network.Name, ct);
            if (IsRuntimeError(removeResult))
            {
                var remainingNetworks = networkNames
                    .Where(name => !removedNetworks.Contains(name))
                    .Select(name => $"network:{name}")
                    .ToList();
                return FailRuntime(
                    projectName,
                    desired,
                    ComposeOperation.Remove,
                    removeResult,
                    [],
                    serviceOutcomes,
                    retained: RetainedResourceCandidates(
                        [],
                        remainingNetworks,
                        volumeNames.Select(name => $"volume:{name}"),
                        stagingCandidates));
            }

            removedNetworks.Add(network.Name);
        }

        var removedVolumes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var volume in ownedVolumes)
        {
            var removeResult = await driver.RemoveVolumeAsync(volume.Name, ct);
            if (IsRuntimeError(removeResult))
            {
                var remainingVolumes = volumeNames
                    .Where(name => !removedVolumes.Contains(name))
                    .Select(name => $"volume:{name}")
                    .ToList();
                return FailRuntime(
                    projectName,
                    desired,
                    ComposeOperation.Remove,
                    removeResult,
                    [],
                    serviceOutcomes,
                    retained: RetainedResourceCandidates(
                        [],
                        [],
                        remainingVolumes,
                        stagingCandidates));
            }

            removedVolumes.Add(volume.Name);
        }

        var remainingStaging = _staging.Cleanup(projectName);
        if (remainingStaging.Count > 0)
        {
            return new ComposeApplyOutcome
            {
                ProjectName = projectName,
                Operation = ComposeOperation.Remove,
                Success = false,
                FailureReason = "staging_cleanup_failed",
                Message = "Project resources were removed, but secret/config staging candidates were retained.",
                Services = serviceOutcomes,
                RetainedResources = remainingStaging
            };
        }

        if (desired is not null)
        {
            foreach (var serviceName in desired.Services.Keys.OrderBy(name => name, StringComparer.Ordinal))
            {
                if (!removedServices.Contains(serviceName))
                    serviceOutcomes.Add(new ComposeServiceOutcome(serviceName, "remove", "missing"));
            }
        }

        if (project is not null)
            store.Delete(projectName);

        return new ComposeApplyOutcome
        {
            ProjectName = projectName,
            Operation = ComposeOperation.Remove,
            Success = true,
            Services = serviceOutcomes
        };
    }
    private async Task<ComposeApplyOutcome> ApplyUpAsync(
        string projectName,
        string? reviewToken,
        IReadOnlyList<string> profiles,
        CancellationToken ct)
    {
        var project = store.Get(projectName);
        if (project is null)
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                ComposeOperation.Up,
                "project_not_found",
                "Compose Project was not found.");
        }

        return await ApplyUpCoreAsync(project, reviewToken, profiles, saveDesiredBeforeMutating: false, ct);
    }

    private async Task<ComposeApplyOutcome> ApplyUpCoreAsync(
        ComposeProject project,
        string? reviewToken,
        IReadOnlyList<string> profiles,
        bool saveDesiredBeforeMutating,
        CancellationToken ct)
    {
        var projectName = project.Desired.ProjectName;
        var originalDesired = project.Desired;
        var selectedProfiles = ComposeProfiles.NormalizeSelection(profiles);
        var scopedForCap = ScopeDesired(originalDesired, selectedProfiles);
        if (scopedForCap.Services.Count > ComposeReconciliationPlanner.MaxPlanEntries)
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                ComposeOperation.Up,
                ComposeReconciliationPlanner.InstanceLimitExceededCode,
                $"The plan would contain {scopedForCap.Services.Count} service instances, exceeding the maximum of {ComposeReconciliationPlanner.MaxPlanEntries}.");
        }
        var inventory = await CollectInventoryAsync(ct);
        var capabilities = await ProbeCapabilitiesSafeAsync(ct);
        var consumed = reviewStore.Consume(
            reviewToken ?? string.Empty,
            originalDesired.ProjectName,
            originalDesired.ConfigHash,
            inventory.InventoryFingerprint,
            inventory.ImageFingerprint,
            selectedProfiles,
            ComposeOperation.Up);
        if (!consumed.IsConsumed)
            return RefusalForConsumeStatus(projectName, ComposeOperation.Up, consumed.Status);

        var desired = ScopeDesired(originalDesired, selectedProfiles);

        // Re-run the Compatibility Review planner against the same fresh evidence used for
        // token validation. A capability or inventory regression must refuse before mutation.
        var freshReviewPlan = ComposeReviewPlanner.Build(
            originalDesired,
            capabilities,
            inventory,
            selectedProfiles);
        var hasCompatibilityBlocker = freshReviewPlan.Rows.Any(row =>
            row.Outcome == ComposeReviewOutcome.Blocked
            && (row.Setting != "container_name"
                || (!row.Message.Contains("already used", StringComparison.Ordinal)
                    && !row.Message.Contains("declared by more than one", StringComparison.Ordinal))));
        if (hasCompatibilityBlocker)
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                ComposeOperation.Up,
                "blocked_configuration",
                "The Compose Project has blocked settings and cannot be applied.");
        }

        if (desired.ReviewRows.Any(row => row.Outcome == ComposeReviewOutcome.Blocked))
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                ComposeOperation.Up,
                "blocked_configuration",
                "The Compose Project has blocked settings and cannot be applied.");
        }

        if (desired.Services.Count > ComposeReconciliationPlanner.MaxPlanEntries)
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                ComposeOperation.Up,
                ComposeReconciliationPlanner.InstanceLimitExceededCode,
                $"The plan would contain {desired.Services.Count} service instances, exceeding the maximum of {ComposeReconciliationPlanner.MaxPlanEntries}.");
        }

        var createdResources = new List<string>();
        var serviceOutcomes = new List<ComposeServiceOutcome>();
        var createdNetworkNames = new List<string>();
        var createdVolumeNames = new List<string>();
        var now = timeProvider.GetUtcNow();
        var snapshots = new Dictionary<string, ComposeAppliedServiceSnapshot>(StringComparer.Ordinal);
        var containerIds = new Dictionary<string, string>(StringComparer.Ordinal);
        void PersistPartial() => SavePartialApplied(
            project,
            desired,
            snapshots,
            createdNetworkNames,
            createdVolumeNames,
            now);

        if (!inventory.Available)
            return FailRuntime(project, ComposeOperation.Up, inventory.ErrorOutput, createdResources, serviceOutcomes);

        var images = inventory.Images;
        var containers = inventory.Containers;

        var identities = await ResolveImageIdentitiesAsync(desired, ct);
        var plan = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Up,
            Desired = desired,
            DeclaredServiceNames = DeclaredServiceNames(originalDesired),
            Applied = project.Applied,
            Containers = containers,
            ImageIdentities = identities
        });
        if (!plan.CanApply)
        {
            var nameConflict = plan.PreflightIssues.FirstOrDefault(issue =>
                string.Equals(issue.Code, ComposeReconciliationPlanner.ContainerNameConflictCode, StringComparison.Ordinal));
            if (project.Applied is null && nameConflict is not null)
            {
                return ComposeApplyOutcome.Refused(
                    projectName,
                    ComposeOperation.Up,
                    ComposeReconciliationPlanner.ContainerNameConflictCode,
                    nameConflict.Message);
            }
            return PreflightRefusal(projectName, ComposeOperation.Up, plan);
        }

        // For a reviewed import-and-apply, persist the Desired Configuration only after the
        // review token was accepted and whole-graph preflight passed, immediately before any
        // runtime mutation begins.
        if (saveDesiredBeforeMutating)
        {
            var importNow = timeProvider.GetUtcNow();
            store.Save(project with { UpdatedAt = importNow });
        }

        // Whole-graph preflight passed. Build every active build-backed Compose Service in
        // dependency/plan order before staging, pulls, networks, volumes, or containers. A build
        // failure aborts Up without touching existing containers and leaves retry to reconcile.
        var hasPreflightBuilds = plan.Entries.Any(entry =>
            desired.Services.TryGetValue(entry.Service, out var candidate) && candidate.Build is not null);
        if (hasPreflightBuilds)
        {
            var buildFailure = await BuildServicesInPreflightAsync(
                project,
                desired,
                plan.Entries,
                identities,
                serviceOutcomes,
                ct);
            if (buildFailure is not null)
                return buildFailure;

            // The built image identity may have changed from the identity observed before the
            // build. Re-plan with fresh identity evidence so unchanged services are kept and a
            // changed built image recreates only the affected service.
            plan = ComposeReconciliationPlanner.Build(new ComposePlanContext
            {
                Operation = ComposeOperation.Up,
                Desired = desired,
                DeclaredServiceNames = DeclaredServiceNames(originalDesired),
                Applied = project.Applied,
                Containers = containers,
                ImageIdentities = identities
            });
            if (!plan.CanApply)
            {
                var nameConflict = plan.PreflightIssues.FirstOrDefault(issue =>
                    string.Equals(issue.Code, ComposeReconciliationPlanner.ContainerNameConflictCode, StringComparison.Ordinal));
                if (project.Applied is null && nameConflict is not null)
                {
                    return ComposeApplyOutcome.Refused(
                        projectName,
                        ComposeOperation.Up,
                        ComposeReconciliationPlanner.ContainerNameConflictCode,
                        nameConflict.Message);
                }

                return PreflightRefusal(projectName, ComposeOperation.Up, plan);
            }
        }

        ComposeStagingSession stagingSession;
        try
        {
            stagingSession = _staging.Stage(desired, ct);
            if (stagingSession.Files.Count > 0)
                createdResources.Add($"staging:{desired.ProjectName}");
        }
        catch (ComposeStagingException ex)
        {
            return new ComposeApplyOutcome
            {
                ProjectName = projectName,
                Operation = ComposeOperation.Up,
                Success = false,
                FailureReason = "staging_failed",
                Message = ex.Message,
                RetainedResources = ex.RetainedCandidates
            };
        }

        // Whole-graph preflight passed. Ensure every image needed by create/recreate is
        // available before any destructive step removes an existing container.
        var ensuredImages = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in plan.Entries.Where(entry => entry.Action is ComposeServiceAction.Create or ComposeServiceAction.Recreate))
        {
            var service = desired.Services[entry.Service];
            if (service.Build is not null)
                continue;
            if (!HasImage(images, service.Image) && ensuredImages.Add(service.Image))
            {
                var pullResult = await driver.PullImageAsync(service.Image, ct);
                if (IsRuntimeError(pullResult))
                {
                    serviceOutcomes.Add(new ComposeServiceOutcome(
                        service.Name,
                        "pull",
                        "failed",
                        null,
                        ComposeRedaction.Redact(pullResult, desired)));
                    return FailRuntime(project, ComposeOperation.Up, pullResult, createdResources, serviceOutcomes);
                }

                var refreshed = await driver.GetImageIdentityAsync(service.Image, ct);
                if (!refreshed.HasError)
                    identities[service.Name] = refreshed;
            }
        }

        var existingNetworks = inventory.Networks
            .Select(network => network.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var requiredNetworkKeys = desired.Services.Values
            .SelectMany(service => service.Networks.Keys.DefaultIfEmpty(ComposeResourceNaming.DefaultNetworkKey))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        try
        {
        foreach (var networkKey in requiredNetworkKeys)
        {
            if (desired.Networks.TryGetValue(networkKey, out var networkConfig) && networkConfig.External)
                continue;
            var networkName = ResolveNetworkName(desired, networkKey);
            if (existingNetworks.Contains(networkName))
                continue;
            var networkResult = capabilities.Supports(WslcCapabilityNames.NetworkLabels)
                ? await driver.CreateNetworkAsync(networkName, ComposeLabels.ForNetwork(desired.ProjectName), ct)
                : await driver.CreateNetworkAsync(networkName, ct);
            if (IsRuntimeError(networkResult))
            {
                PersistPartial();
                return FailRuntime(project, ComposeOperation.Up, networkResult, createdResources, serviceOutcomes);
            }
            createdResources.Add($"network:{networkName}");
            createdNetworkNames.Add(networkName);
        }

        var existingVolumes = inventory.Volumes
            .Select(volume => volume.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var namedVolumeSources = desired.Services.Values
            .SelectMany(service => service.Volumes)
            .Where(volume => volume.IsNamedVolume)
            .Select(volume => volume.Source)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(source => source, StringComparer.Ordinal)
            .ToList();
        foreach (var source in namedVolumeSources)
        {
            if (desired.Volumes.TryGetValue(source, out var volumeConfig) && volumeConfig.External)
                continue;
            var volumeName = ResolveVolumeName(desired, source);
            if (existingVolumes.Contains(volumeName))
                continue;

            var volumeResult = capabilities.Supports(WslcCapabilityNames.VolumeLabels)
                ? await driver.CreateVolumeAsync(
                    volumeName,
                    ComposeLabels.ForVolume(desired.ProjectName),
                    ct)
                : await driver.CreateVolumeAsync(volumeName, ct);
            if (IsRuntimeError(volumeResult))
            {
                PersistPartial();
                return FailRuntime(project, ComposeOperation.Up, volumeResult, createdResources, serviceOutcomes);
            }
            createdResources.Add($"volume:{volumeName}");
            createdVolumeNames.Add(volumeName);
        }

        foreach (var entry in plan.Entries)
        {
            if (entry.Action == ComposeServiceAction.Remove)
            {
                if (string.IsNullOrWhiteSpace(entry.ContainerId))
                {
                    serviceOutcomes.Add(new ComposeServiceOutcome(entry.Service, "remove", "missing"));
                    continue;
                }

                var removeResult = await driver.RemoveContainerAsync(entry.ContainerId, force: true, ct);
                if (IsRuntimeError(removeResult))
                {
                    serviceOutcomes.Add(new ComposeServiceOutcome(
                        entry.Service,
                        "remove",
                        "failed",
                        entry.ContainerId,
                        ComposeRedaction.Redact(removeResult, desired)));
                    PersistPartial();
                    return FailRuntime(project, ComposeOperation.Up, removeResult, createdResources, serviceOutcomes);
                }

                serviceOutcomes.Add(new ComposeServiceOutcome(entry.Service, "removed", "removed", entry.ContainerId));
                continue;
            }

            var service = desired.Services[entry.Service];
            var previousSnapshot = project.Applied?.Services.GetValueOrDefault(service.Name);
            if (entry.Action is not ComposeServiceAction.Remove
                and not ComposeServiceAction.Blocked
                and not ComposeServiceAction.Configure)
            {
                var dependencyWait = await WaitForDependenciesAsync(
                    service,
                    desired,
                    containerIds,
                    ct);
                if (dependencyWait is not null)
                {
                    serviceOutcomes.Add(new ComposeServiceOutcome(
                        service.Name,
                        "wait",
                        "failed",
                        entry.ContainerId,
                        dependencyWait));
                    AddNotCreatedOutcomes(desired, serviceOutcomes);
                    PersistPartial();
                    return new ComposeApplyOutcome
                    {
                        ProjectName = desired.ProjectName,
                        Operation = ComposeOperation.Up,
                        Success = false,
                        FailureReason = "dependency_timeout",
                        Message = dependencyWait,
                        Services = serviceOutcomes,
                        CreatedResources = createdResources.ToList(),
                        RetainedResources = createdResources.ToList()
                    };
                }
            }

            switch (entry.Action)
            {
                case ComposeServiceAction.Keep:
                {
                    var existing = containers.FirstOrDefault(container =>
                        string.Equals(container.Id, entry.ContainerId, StringComparison.Ordinal));
                    var state = existing is not null && WslcContainerParser.IsRunningStatus(existing.Status)
                        ? "running"
                        : "stopped";
                    serviceOutcomes.Add(new ComposeServiceOutcome(service.Name, "kept", state, entry.ContainerId));
                    if (!string.IsNullOrWhiteSpace(entry.ContainerId))
                        containerIds[service.Name] = entry.ContainerId;
                    snapshots[service.Name] = BuildSnapshot(
                        desired,
                        service,
                        entry.ContainerId,
                        existing?.Name ?? entry.ContainerName,
                        desired.ConfigHash,
                        identities,
                        previousSnapshot,
                        now,
                        previousSnapshot?.ConfigHash);
                    break;
                }
                case ComposeServiceAction.Configure:
                {
                    if (string.IsNullOrWhiteSpace(entry.ContainerId))
                    {
                        serviceOutcomes.Add(new ComposeServiceOutcome(
                            service.Name,
                            "configure",
                            "failed",
                            null,
                            "Service container is missing."));
                        PersistPartial();
                        return FailRuntime(
                            project,
                            ComposeOperation.Up,
                            "Service container is missing.",
                            createdResources,
                            serviceOutcomes);
                    }

                    var configureError = await ConfigureStartedContainerAsync(
                        entry.ContainerId,
                        desired,
                        service,
                        ct);
                    if (configureError is not null)
                    {
                        var failedSnapshot = BuildSnapshot(
                            desired,
                            service,
                            entry.ContainerId,
                            entry.ContainerName,
                            desired.ConfigHash,
                            identities,
                            previousSnapshot,
                            now,
                            previousSnapshot?.ConfigHash) with
                        {
                            ConfigurationPending = true
                        };
                        snapshots[service.Name] = failedSnapshot;
                        PersistPartial();
                        EnsureRetainedResource(createdResources, entry.ContainerName ?? service.ContainerName ?? ComposeResourceNaming.DefaultContainer(desired.ProjectName, service.Name));
                        serviceOutcomes.Add(new ComposeServiceOutcome(
                            service.Name,
                            "configure",
                            "failed",
                            entry.ContainerId,
                            ComposeRedaction.Redact(configureError, desired)));
                        return FailRuntime(project, ComposeOperation.Up, configureError, createdResources, serviceOutcomes);
                    }

                    containerIds[service.Name] = entry.ContainerId;
                    serviceOutcomes.Add(new ComposeServiceOutcome(service.Name, "configured", "configured", entry.ContainerId));
                    snapshots[service.Name] = BuildSnapshot(
                        desired,
                        service,
                        entry.ContainerId,
                        entry.ContainerName,
                        desired.ConfigHash,
                        identities,
                        previousSnapshot,
                        now,
                        previousSnapshot?.ConfigHash);
                    break;
                }
                case ComposeServiceAction.Start:
                {
                    if (string.IsNullOrWhiteSpace(entry.ContainerId))
                    {
                        serviceOutcomes.Add(new ComposeServiceOutcome(
                            service.Name,
                            "start",
                            "failed",
                            null,
                            "Service container is missing."));
                        PersistPartial();
                        return FailRuntime(
                            project,
                            ComposeOperation.Up,
                            "Service container is missing.",
                            createdResources,
                            serviceOutcomes);
                    }

                    var startResult = await driver.StartContainerAsync(entry.ContainerId, ct);
                    if (IsRuntimeError(startResult))
                    {
                        serviceOutcomes.Add(new ComposeServiceOutcome(
                            service.Name,
                            "start",
                            "failed",
                            entry.ContainerId,
                            ComposeRedaction.Redact(startResult, desired)));
                        PersistPartial();
                        return FailRuntime(project, ComposeOperation.Up, startResult, createdResources, serviceOutcomes);
                    }

                    serviceOutcomes.Add(new ComposeServiceOutcome(service.Name, "started", "running", entry.ContainerId));
                    containerIds[service.Name] = entry.ContainerId;
                    snapshots[service.Name] = BuildSnapshot(
                        desired,
                        service,
                        entry.ContainerId,
                        entry.ContainerName,
                        desired.ConfigHash,
                        identities,
                        previousSnapshot,
                        now,
                        previousSnapshot?.ConfigHash);
                    break;
                }
                case ComposeServiceAction.Recreate:
                {
                    if (!string.IsNullOrWhiteSpace(entry.ContainerId))
                    {
                        var removeResult = await driver.RemoveContainerAsync(entry.ContainerId, force: true, ct);
                        if (IsRuntimeError(removeResult))
                        {
                            serviceOutcomes.Add(new ComposeServiceOutcome(
                                service.Name,
                                "recreate",
                                "failed",
                                entry.ContainerId,
                                ComposeRedaction.Redact(removeResult, desired)));
                            PersistPartial();
                            return FailRuntime(project, ComposeOperation.Up, removeResult, createdResources, serviceOutcomes);
                        }
                    }

                    if (string.IsNullOrWhiteSpace(service.Image))
                    {
                        serviceOutcomes.Add(new ComposeServiceOutcome(
                            service.Name,
                            "recreate",
                            "failed",
                            null,
                            "Service image is missing."));
                        PersistPartial();
                        return FailRuntime(
                            project,
                            ComposeOperation.Up,
                            "Service image is missing.",
                            createdResources,
                            serviceOutcomes);
                    }

                    var recreateSpec = BuildRunSpec(desired, service, stagingSession);
                    var recreateResult = await driver.RunContainerAsync(recreateSpec, ct);
                    if (IsRuntimeError(recreateResult))
                    {
                        serviceOutcomes.Add(new ComposeServiceOutcome(
                            service.Name,
                            "recreate",
                            "failed",
                            null,
                            ComposeRedaction.Redact(recreateResult, desired)));
                        PersistPartial();
                        return FailRuntime(project, ComposeOperation.Up, recreateResult, createdResources, serviceOutcomes);
                    }

                    var recreatedId = string.IsNullOrWhiteSpace(recreateResult) ? null : recreateResult.Trim();
                    createdResources.Add($"container:{recreateSpec.Name}");
                    var recreatedSnapshot = BuildSnapshot(
                        desired,
                        service,
                        recreatedId,
                        recreateSpec.Name,
                        desired.ConfigHash,
                        identities,
                        previousSnapshot,
                        now);
                    snapshots[service.Name] = recreatedSnapshot with { ConfigurationPending = recreatedId is not null };
                    if (recreatedId is not null)
                    {
                        var projectionError = await ConfigureStartedContainerAsync(
                            recreatedId,
                            desired,
                            service,
                            ct);
                        if (projectionError is not null)
                        {
                            PersistPartial();
                            serviceOutcomes.Add(new ComposeServiceOutcome(
                                service.Name,
                                "configure",
                                "failed",
                                recreatedId,
                                ComposeRedaction.Redact(projectionError, desired)));
                            return FailRuntime(project, ComposeOperation.Up, projectionError, createdResources, serviceOutcomes);
                        }
                    }
                    serviceOutcomes.Add(new ComposeServiceOutcome(service.Name, "recreated", "created", recreatedId));
                    if (!string.IsNullOrWhiteSpace(recreatedId))
                        containerIds[service.Name] = recreatedId;
                    snapshots[service.Name] = recreatedSnapshot;
                    break;
                }
                case ComposeServiceAction.Create:
                {
                    if (string.IsNullOrWhiteSpace(service.Image))
                    {
                        serviceOutcomes.Add(new ComposeServiceOutcome(
                            service.Name,
                            "create",
                            "failed",
                            null,
                            "Service image is missing."));
                        PersistPartial();
                        return FailRuntime(
                            project,
                            ComposeOperation.Up,
                            "Service image is missing.",
                            createdResources,
                            serviceOutcomes);
                    }

                    var spec = BuildRunSpec(desired, service, stagingSession);
                    var runResult = await driver.RunContainerAsync(spec, ct);
                    if (IsRuntimeError(runResult))
                    {
                        serviceOutcomes.Add(new ComposeServiceOutcome(
                            service.Name,
                            "create",
                            "failed",
                            null,
                            ComposeRedaction.Redact(runResult, desired)));
                        PersistPartial();
                        return FailRuntime(project, ComposeOperation.Up, runResult, createdResources, serviceOutcomes);
                    }

                    var containerId = string.IsNullOrWhiteSpace(runResult) ? null : runResult.Trim();
                    createdResources.Add($"container:{spec.Name}");
                    var createdSnapshot = BuildSnapshot(
                        desired,
                        service,
                        containerId,
                        spec.Name,
                        desired.ConfigHash,
                        identities,
                        previousSnapshot,
                        now);
                    snapshots[service.Name] = createdSnapshot with { ConfigurationPending = containerId is not null };
                    if (containerId is not null)
                    {
                        var projectionError = await ConfigureStartedContainerAsync(
                            containerId,
                            desired,
                            service,
                            ct);
                        if (projectionError is not null)
                        {
                            PersistPartial();
                            serviceOutcomes.Add(new ComposeServiceOutcome(
                                service.Name,
                                "configure",
                                "failed",
                                containerId,
                                ComposeRedaction.Redact(projectionError, desired)));
                            return FailRuntime(project, ComposeOperation.Up, projectionError, createdResources, serviceOutcomes);
                        }
                    }
                    serviceOutcomes.Add(new ComposeServiceOutcome(service.Name, "created", "created", containerId));
                    if (!string.IsNullOrWhiteSpace(containerId))
                        containerIds[service.Name] = containerId;
                    snapshots[service.Name] = createdSnapshot;
                    break;
                }
            }
        }
        }
        catch (OperationCanceledException)
        {
            PersistPartial();
            throw;
        }

        var appliedServices = MergeAppliedServices(project.Applied, originalDesired, desired, snapshots);
        var applied = new ComposeAppliedSnapshot
        {
            ConfigHash = desired.ConfigHash,
            Services = appliedServices,
            CreatedNetworks = (project.Applied?.CreatedNetworks ?? [])
                .Concat(createdNetworkNames)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            CreatedVolumes = (project.Applied?.CreatedVolumes ?? [])
                .Concat(createdVolumeNames)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            AppliedAt = now
        };
        store.Save(project with { Applied = applied, UpdatedAt = now });

        createdResources.Remove($"staging:{desired.ProjectName}");
        var retainedStagingHashes = applied.Services.Values
            .Select(snapshot => snapshot.ConfigHash)
            .Where(hash => !string.IsNullOrWhiteSpace(hash))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var staleStagingCandidates = _staging.CleanupStaleSessions(desired.ProjectName, retainedStagingHashes);
        if (staleStagingCandidates.Count > 0)
        {
            return new ComposeApplyOutcome
            {
                ProjectName = desired.ProjectName,
                Operation = ComposeOperation.Up,
                Success = false,
                FailureReason = "staging_cleanup_failed",
                Message = "The Compose Project was applied, but stale secret/config staging candidates were retained.",
                Services = serviceOutcomes,
                CreatedResources = createdResources,
                RetainedResources = staleStagingCandidates
            };
        }

        return new ComposeApplyOutcome
        {
            ProjectName = desired.ProjectName,
            Operation = ComposeOperation.Up,
            Success = true,
            Services = serviceOutcomes,
            CreatedResources = createdResources
        };
    }

    private void SavePartialApplied(
        ComposeProject project,
        ComposeDesiredConfiguration desired,
        Dictionary<string, ComposeAppliedServiceSnapshot> snapshots,
        List<string> createdNetworkNames,
        List<string> createdVolumeNames,
        DateTimeOffset now)
    {
        if (createdNetworkNames.Count == 0
            && createdVolumeNames.Count == 0
            && snapshots.Count == 0
            && project.Applied is null)
        {
            return;
        }

        var merged = new Dictionary<string, ComposeAppliedServiceSnapshot>(StringComparer.Ordinal);
        if (project.Applied is not null)
        {
            // Keep every prior snapshot on a partial failure so untouched services do not lose
            // their applied identity; successful progress below overwrites its own entries.
            foreach (var pair in project.Applied.Services)
                merged[pair.Key] = pair.Value;
        }
        foreach (var pair in snapshots)
            merged[pair.Key] = pair.Value;

        var applied = new ComposeAppliedSnapshot
        {
            ConfigHash = desired.ConfigHash,
            Services = merged,
            CreatedNetworks = (project.Applied?.CreatedNetworks ?? [])
                .Concat(createdNetworkNames)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            CreatedVolumes = (project.Applied?.CreatedVolumes ?? [])
                .Concat(createdVolumeNames)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            AppliedAt = now
        };
        store.Save(project with { Applied = applied, UpdatedAt = now });
    }

    private static Dictionary<string, ComposeAppliedServiceSnapshot> MergeAppliedServices(
        ComposeAppliedSnapshot? previous,
        ComposeDesiredConfiguration originalDesired,
        ComposeDesiredConfiguration activeDesired,
        IReadOnlyDictionary<string, ComposeAppliedServiceSnapshot> snapshots)
    {
        var merged = new Dictionary<string, ComposeAppliedServiceSnapshot>(StringComparer.Ordinal);
        if (previous is not null)
        {
            foreach (var pair in previous.Services)
            {
                if (snapshots.ContainsKey(pair.Key))
                    continue;
                var inactiveDeclaredService = originalDesired.Services.ContainsKey(pair.Key)
                    && !activeDesired.Services.ContainsKey(pair.Key);
                if (inactiveDeclaredService)
                    merged[pair.Key] = pair.Value;
            }
        }

        foreach (var pair in snapshots)
            merged[pair.Key] = pair.Value;
        return merged;
    }

    private static void EnsureRetainedResource(List<string> resources, string containerName)
    {
        var entry = $"container:{containerName}";
        if (!resources.Contains(entry, StringComparer.Ordinal))
            resources.Add(entry);
    }

    private async Task<ComposeApplyOutcome> ApplyDownAsync(
        string projectName,
        string? reviewToken,
        IReadOnlyList<string> profiles,
        CancellationToken ct)
    {
        var project = store.Get(projectName);
        var desired = project?.Desired;
        var blockedOrInvalid = IsBlockedOrInvalid(desired);
        if (project is not null && !blockedOrInvalid)
        {
            if (string.IsNullOrWhiteSpace(reviewToken))
            {
                return ComposeApplyOutcome.Refused(
                    projectName,
                    ComposeOperation.Down,
                    "invalid_token",
                    "A Compatibility Review token is required before tearing down a healthy Compose Project.");
            }

            var inventory = await CollectInventoryAsync(ct);
            var consumed = reviewStore.Consume(
                reviewToken,
                desired!.ProjectName,
                desired.ConfigHash,
                inventory.InventoryFingerprint,
                inventory.ImageFingerprint,
                ComposeProfiles.NormalizeSelection(profiles),
                ComposeOperation.Down);
            if (!consumed.IsConsumed)
                return RefusalForConsumeStatus(projectName, ComposeOperation.Down, consumed.Status);
        }

        var serviceOutcomes = new List<ComposeServiceOutcome>();
        var containersOutput = await driver.GetContainersAsync(ct);
        if (IsRuntimeError(containersOutput))
            return FailRuntime(
                projectName,
                desired,
                ComposeOperation.Down,
                containersOutput,
                [],
                serviceOutcomes,
                retained: RetainedResourceCandidates(
                    [],
                    (project?.Applied?.CreatedNetworks ?? []).Select(name => $"network:{name}"),
                    (project?.Applied?.CreatedVolumes ?? []).Select(name => $"volume:{name}"),
                    _staging.RetainedCandidates(projectName)));
        var containers = WslcContainerParser.ParseContainers(containersOutput);

        ComposeReconciliationPlan? plan = null;
        if (project is not null)
        {
            plan = ComposeReconciliationPlanner.Build(new ComposePlanContext
            {
                Operation = ComposeOperation.Down,
                Desired = desired!,
                Applied = project.Applied,
                Containers = containers
            });
            if (!plan.CanApply)
                return PreflightRefusal(projectName, ComposeOperation.Down, plan);
        }

        var ownedContainerList = containers
            .Where(container => IsOwnedBy(container.Labels, projectName))
            .OrderBy(container => container.Name, StringComparer.Ordinal)
            .ToList();
        var cleanupContainers = project is null
            ? ownedContainerList
                .Select(container => new ComposePlanEntry(
                    ResolveServiceName(container),
                    ComposeServiceAction.Remove,
                    "Service container is owned by this Compose Project.",
                    container.Id,
                    container.Name,
                    container.Image))
                .ToList()
            : plan!.Entries;

        var networksOutput = await driver.GetNetworksAsync(ct);
        if (IsRuntimeError(networksOutput))
            return FailRuntime(
                projectName,
                desired,
                ComposeOperation.Down,
                networksOutput,
                [],
                serviceOutcomes,
                retained: RetainedResourceCandidates(
                    ownedContainerList.Select(container => $"container:{container.Name.TrimStart('/')}"),
                    (project?.Applied?.CreatedNetworks ?? []).Select(name => $"network:{name}"),
                    (project?.Applied?.CreatedVolumes ?? []).Select(name => $"volume:{name}"),
                    _staging.RetainedCandidates(projectName)));
        var networks = WslcResourceParser.ParseNetworks(networksOutput);

        var volumesOutput = await driver.GetVolumesAsync(ct);
        var volumesAvailable = !IsRuntimeError(volumesOutput);
        var volumes = volumesAvailable ? WslcResourceParser.ParseVolumes(volumesOutput) : [];

        var externalNetworks = ExternalNetworkNames(desired);
        var externalVolumes = ExternalVolumeNames(desired);
        var appliedNetworks = (project?.Applied?.CreatedNetworks ?? [])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var appliedVolumes = (project?.Applied?.CreatedVolumes ?? [])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Cleanup operates from durable ownership labels or saved creation evidence for engines
        // that could not attach labels; a matching desired name alone is never ownership.
        var networkCandidates = networks
            .Where(network => IsProjectOwnedResource(
                network,
                projectName,
                "network",
                externalNetworks,
                appliedNetworks))
            .Select(network => network.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        var existingNetworkNames = networks
            .Select(network => network.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        networkCandidates = networkCandidates.Where(existingNetworkNames.Contains).ToList();

        var preservedVolumes = appliedVolumes
            .Concat(volumes
                .Where(volume => IsProjectOwnedResource(
                    volume,
                    projectName,
                    "volume",
                    externalVolumes,
                    appliedVolumes))
                .Select(volume => volume.Name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        var retainedVolumes = preservedVolumes.Select(name => $"volume:{name}").ToList();
        var stagingCandidates = _staging.RetainedCandidates(projectName).ToList();

        var removedByService = new HashSet<string>(StringComparer.Ordinal);
        var removedContainerIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in cleanupContainers)
        {
            if (entry.Action != ComposeServiceAction.Remove || string.IsNullOrWhiteSpace(entry.ContainerId))
                continue;

            var removeResult = await driver.RemoveContainerAsync(entry.ContainerId, force: true, ct);
            if (IsRuntimeError(removeResult))
            {
                serviceOutcomes.Add(new ComposeServiceOutcome(
                    entry.Service,
                    "remove",
                    "failed",
                    entry.ContainerId,
                    ComposeRedaction.Redact(removeResult, desired)));
                var remainingContainers = OwnedContainerResourceNames(
                    cleanupContainers,
                    containers,
                    projectName,
                    removedContainerIds);
                return FailRuntime(
                    projectName,
                    desired,
                    ComposeOperation.Down,
                    removeResult,
                    [],
                    serviceOutcomes,
                    retained: RetainedResourceCandidates(
                        remainingContainers,
                        networkCandidates.Select(name => $"network:{name}"),
                        retainedVolumes,
                        stagingCandidates));
            }

            removedContainerIds.Add(entry.ContainerId);
            removedByService.Add(entry.Service);
            serviceOutcomes.Add(new ComposeServiceOutcome(entry.Service, "removed", "removed", entry.ContainerId));
        }

        foreach (var serviceName in (desired?.Services.Keys ?? []).OrderBy(name => name, StringComparer.Ordinal))
        {
            if (!removedByService.Contains(serviceName))
                serviceOutcomes.Add(new ComposeServiceOutcome(serviceName, "remove", "missing"));
        }

        var removedNetworks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var networkName in networkCandidates)
        {
            var removeResult = await driver.RemoveNetworkAsync(networkName, ct);
            if (IsRuntimeError(removeResult))
            {
                var remainingNetworks = networkCandidates
                    .Where(name => !removedNetworks.Contains(name))
                    .Select(name => $"network:{name}")
                    .ToList();
                return FailRuntime(
                    projectName,
                    desired,
                    ComposeOperation.Down,
                    removeResult,
                    [],
                    serviceOutcomes,
                    retained: RetainedResourceCandidates(
                        [],
                        remainingNetworks,
                        retainedVolumes,
                        stagingCandidates));
            }

            removedNetworks.Add(networkName);
        }

        var remainingStaging = _staging.Cleanup(projectName);
        if (remainingStaging.Count > 0)
        {
            return new ComposeApplyOutcome
            {
                ProjectName = projectName,
                Operation = ComposeOperation.Down,
                Success = false,
                FailureReason = "staging_cleanup_failed",
                Message = "Project containers and networks were removed, but secret/config staging candidates were retained.",
                Services = serviceOutcomes,
                RetainedResources = retainedVolumes
                    .Concat(remainingStaging)
                    .ToList()
            };
        }

        var remainingAppliedNetworks = (project?.Applied?.CreatedNetworks ?? [])
            .Where(network => !removedNetworks.Contains(network))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var now = timeProvider.GetUtcNow();
        if (project is not null)
        {
            var updatedApplied = new ComposeAppliedSnapshot
            {
                ConfigHash = desired!.ConfigHash,
                Services = new Dictionary<string, ComposeAppliedServiceSnapshot>(StringComparer.Ordinal),
                CreatedNetworks = remainingAppliedNetworks,
                CreatedVolumes = preservedVolumes,
                AppliedAt = now
            };
            store.Save(project with { Applied = updatedApplied, UpdatedAt = now });
        }

        return new ComposeApplyOutcome
        {
            ProjectName = projectName,
            Operation = ComposeOperation.Down,
            Success = true,
            Services = serviceOutcomes,
            RetainedResources = retainedVolumes
        };
    }

    private async Task<ComposeApplyOutcome> ApplyStopAsync(
        string projectName,
        string? reviewToken,
        IReadOnlyList<string> profiles,
        CancellationToken ct)
    {
        var project = store.Get(projectName);
        if (project is null)
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                ComposeOperation.Stop,
                "project_not_found",
                "Compose Project was not found.");
        }

        var desired = project.Desired;
        if (!IsBlockedOrInvalid(desired))
        {
            if (string.IsNullOrWhiteSpace(reviewToken))
            {
                return ComposeApplyOutcome.Refused(
                    projectName,
                    ComposeOperation.Stop,
                    "invalid_token",
                    "A Compatibility Review token is required before stopping a healthy Compose Project.");
            }

            var inventory = await CollectInventoryAsync(ct);
            var consumed = reviewStore.Consume(
                reviewToken,
                desired.ProjectName,
                desired.ConfigHash,
                inventory.InventoryFingerprint,
                inventory.ImageFingerprint,
                ComposeProfiles.NormalizeSelection(profiles),
                ComposeOperation.Stop);
            if (!consumed.IsConsumed)
                return RefusalForConsumeStatus(projectName, ComposeOperation.Stop, consumed.Status);
        }

        var serviceOutcomes = new List<ComposeServiceOutcome>();
        var containersOutput = await driver.GetContainersAsync(ct);
        if (IsRuntimeError(containersOutput))
            return FailRuntime(project, ComposeOperation.Stop, containersOutput, [], serviceOutcomes);
        var containers = WslcContainerParser.ParseContainers(containersOutput);

        var plan = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Stop,
            Desired = desired,
            Applied = project.Applied,
            Containers = containers
        });
        if (!plan.CanApply)
            return PreflightRefusal(projectName, ComposeOperation.Stop, plan);

        foreach (var entry in plan.Entries)
        {
            if (entry.Action == ComposeServiceAction.Stop && !string.IsNullOrWhiteSpace(entry.ContainerId))
            {
                var stopResult = await StopOwnedContainerAsync(entry.ContainerId, desired, entry.Service, ct);
                if (IsRuntimeError(stopResult))
                {
                    serviceOutcomes.Add(new ComposeServiceOutcome(
                        entry.Service,
                        "stop",
                        "failed",
                        entry.ContainerId,
                        ComposeRedaction.Redact(stopResult, desired)));
                    return FailRuntime(project, ComposeOperation.Stop, stopResult, [], serviceOutcomes);
                }

                serviceOutcomes.Add(new ComposeServiceOutcome(entry.Service, "stopped", "stopped", entry.ContainerId));
                continue;
            }

            if (string.IsNullOrWhiteSpace(entry.ContainerId))
                serviceOutcomes.Add(new ComposeServiceOutcome(entry.Service, "keep", "missing"));
            else
                serviceOutcomes.Add(new ComposeServiceOutcome(entry.Service, "kept", "stopped", entry.ContainerId));
        }

        return new ComposeApplyOutcome
        {
            ProjectName = desired.ProjectName,
            Operation = ComposeOperation.Stop,
            Success = true,
            Services = serviceOutcomes
        };
    }

    private async Task<ComposeApplyOutcome> ApplyRestartAsync(
        string projectName,
        string? reviewToken,
        IReadOnlyList<string> profiles,
        CancellationToken ct)
    {
        var project = store.Get(projectName);
        if (project is null)
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                ComposeOperation.Restart,
                "project_not_found",
                "Compose Project was not found.");
        }

        var desired = project.Desired;
        var inventory = await CollectInventoryAsync(ct);
        var consumed = reviewStore.Consume(
            reviewToken ?? string.Empty,
            desired.ProjectName,
            desired.ConfigHash,
            inventory.InventoryFingerprint,
            inventory.ImageFingerprint,
            ComposeProfiles.NormalizeSelection(profiles),
            ComposeOperation.Restart);
        if (!consumed.IsConsumed)
            return RefusalForConsumeStatus(projectName, ComposeOperation.Restart, consumed.Status);

        if (project.Applied is null || project.Applied.Services.Count == 0)
        {
            return new ComposeApplyOutcome
            {
                ProjectName = desired.ProjectName,
                Operation = ComposeOperation.Restart,
                Success = false,
                FailureReason = "not_applied",
                Message = "Compose Project has no Applied Snapshot to restart. Run Up first."
            };
        }

        var serviceOutcomes = new List<ComposeServiceOutcome>();
        var containersOutput = await driver.GetContainersAsync(ct);
        if (IsRuntimeError(containersOutput))
            return FailRuntime(project, ComposeOperation.Restart, containersOutput, [], serviceOutcomes);
        var containers = WslcContainerParser.ParseContainers(containersOutput);

        var plan = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Restart,
            Desired = desired,
            Applied = project.Applied,
            Containers = containers
        });
        if (!plan.CanApply)
            return PreflightRefusal(projectName, ComposeOperation.Restart, plan);

        foreach (var entry in plan.Entries)
        {
            if (entry.Action != ComposeServiceAction.Restart || string.IsNullOrWhiteSpace(entry.ContainerId))
            {
                serviceOutcomes.Add(new ComposeServiceOutcome(entry.Service, "restart", "blocked", entry.ContainerId, entry.Reason));
                continue;
            }

            var restartResult = await driver.RestartContainerAsync(entry.ContainerId, ct);
            if (IsRuntimeError(restartResult))
            {
                serviceOutcomes.Add(new ComposeServiceOutcome(
                    entry.Service,
                    "restart",
                    "failed",
                    entry.ContainerId,
                    ComposeRedaction.Redact(restartResult, desired)));
                return FailRuntime(project, ComposeOperation.Restart, restartResult, [], serviceOutcomes);
            }

            serviceOutcomes.Add(new ComposeServiceOutcome(entry.Service, "restarted", "restarted", entry.ContainerId));
        }

        return new ComposeApplyOutcome
        {
            ProjectName = desired.ProjectName,
            Operation = ComposeOperation.Restart,
            Success = true,
            Services = serviceOutcomes
        };
    }

    private async Task<ComposeApplyOutcome> ApplyRemoveAsync(
        string projectName,
        string? reviewToken,
        IReadOnlyList<string> profiles,
        CancellationToken ct)
    {
        var project = store.Get(projectName);
        if (project is not null && !IsBlockedOrInvalid(project.Desired))
        {
            if (string.IsNullOrWhiteSpace(reviewToken))
            {
                return ComposeApplyOutcome.Refused(
                    projectName,
                    ComposeOperation.Remove,
                    "invalid_token",
                    "A Compatibility Review token is required before removing a healthy Compose Project.");
            }

            var inventory = await CollectInventoryAsync(ct);
            var desired = project.Desired;
            var consumed = reviewStore.Consume(
                reviewToken,
                desired.ProjectName,
                desired.ConfigHash,
                inventory.InventoryFingerprint,
                inventory.ImageFingerprint,
                ComposeProfiles.NormalizeSelection(profiles),
                ComposeOperation.Remove);
            if (!consumed.IsConsumed)
                return RefusalForConsumeStatus(projectName, ComposeOperation.Remove, consumed.Status);
        }

        return await RemoveCoreAsync(projectName, ct);
    }

    private static bool IsBlockedOrInvalid(ComposeDesiredConfiguration? desired) =>
        desired is null
        || desired.Services.Count == 0
        || desired.ReviewRows.Any(row => row.Outcome == ComposeReviewOutcome.Blocked);

    private static IEnumerable<string> OwnedContainerResourceNames(
        IReadOnlyList<ComposePlanEntry> cleanupContainers,
        IReadOnlyList<ContainerCardData> containers,
        string projectName,
        HashSet<string> removedContainerIds)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in cleanupContainers)
        {
            if (entry.Action != ComposeServiceAction.Remove
                || string.IsNullOrWhiteSpace(entry.ContainerId)
                || removedContainerIds.Contains(entry.ContainerId))
            {
                continue;
            }

            names.Add(entry.ContainerName ?? entry.ContainerId);
        }

        foreach (var container in containers)
        {
            if (!IsOwnedBy(container.Labels, projectName))
                continue;
            if (removedContainerIds.Contains(container.Id))
                continue;
            names.Add(container.Name.TrimStart('/'));
        }

        return names.OrderBy(name => name, StringComparer.Ordinal).Select(name => $"container:{name}");
    }

    private async Task<IReadOnlyList<ContainerCardData>> ReadContainersAsync(CancellationToken ct)
    {
        var containersOutput = await driver.GetContainersAsync(ct);
        if (IsRuntimeError(containersOutput))
            return [];
        return WslcContainerParser.ParseContainers(containersOutput);
    }

    private static ComposeProjectStatus BuildStatus(ComposeProject project, IReadOnlyList<ContainerCardData> containers)
    {
        var desired = project.Desired;
        var services = new List<ComposeServiceStatus>();
        foreach (var pair in desired.Services.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var service = pair.Value;
            var container = containers.FirstOrDefault(candidate =>
                IsOwnedBy(candidate.Labels, desired.ProjectName)
                && candidate.Labels is not null
                && candidate.Labels.TryGetValue(ComposeLabels.Service, out var serviceLabel)
                && string.Equals(serviceLabel, service.Name, StringComparison.Ordinal));

            if (container is null)
            {
                services.Add(new ComposeServiceStatus(service.Name, "missing"));
                continue;
            }

            var running = WslcContainerParser.IsRunningStatus(container.Status);
            services.Add(new ComposeServiceStatus(
                service.Name,
                running ? "running" : "stopped",
                container.Id,
                container.Name));
        }

        return new ComposeProjectStatus(desired.ProjectName, desired.ConfigHash, services)
        {
            SourcePath = desired.SourcePath
        };
    }

    private async Task<ComposeReconciliationPlan> BuildUpPlanAsync(
        ComposeProject project,
        IReadOnlyList<string> profiles,
        CancellationToken ct)
    {
        var desired = ScopeDesired(project.Desired, profiles);
        var applied = project.Applied is null
            ? null
            : project.Applied with
            {
                Services = project.Applied.Services
                    .Where(pair => desired.Services.ContainsKey(pair.Key))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
            };
        if (desired.Services.Count > ComposeReconciliationPlanner.MaxPlanEntries)
        {
            return ComposeReconciliationPlanner.Build(new ComposePlanContext
            {
                Operation = ComposeOperation.Up,
                Desired = desired,
                DeclaredServiceNames = DeclaredServiceNames(project.Desired),
                Applied = applied
            });
        }

        var containersOutput = await driver.GetContainersAsync(ct);
        if (IsRuntimeError(containersOutput))
        {
            return ComposeReconciliationPlanner.Build(new ComposePlanContext
            {
                Operation = ComposeOperation.Up,
                Desired = desired,
                DeclaredServiceNames = DeclaredServiceNames(project.Desired),
                Applied = applied,
                InventoryError = containersOutput
            });
        }

        var containers = WslcContainerParser.ParseContainers(containersOutput);
        var identities = await ResolveImageIdentitiesAsync(desired, ct);
        return ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Up,
            Desired = desired,
            DeclaredServiceNames = DeclaredServiceNames(project.Desired),
            Applied = applied,
            Containers = containers,
            ImageIdentities = identities
        });
    }

    private async Task<Dictionary<string, ImageIdentityEvidence>> ResolveImageIdentitiesAsync(
        ComposeDesiredConfiguration desired,
        CancellationToken ct)
    {
        var identities = new Dictionary<string, ImageIdentityEvidence>(StringComparer.Ordinal);
        foreach (var service in desired.Services.Values.OrderBy(service => service.Name, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(service.Image))
                continue;
            identities[service.Name] = await driver.GetImageIdentityAsync(service.Image, ct);
        }

        return identities;
    }

    private async Task<string?> WaitForDependenciesAsync(
        ComposeServiceConfig service,
        ComposeDesiredConfiguration desired,
        IReadOnlyDictionary<string, string> containerIds,
        CancellationToken ct)
    {
        foreach (var dependency in service.DependsOn.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!desired.Services.TryGetValue(dependency.Key, out var dependencyService))
            {
                return $"Service '{service.Name}' could not start because dependency '{dependency.Key}' is not available.";
            }

            if (!containerIds.TryGetValue(dependency.Key, out var containerId)
                || string.IsNullOrWhiteSpace(containerId))
            {
                return $"Service '{service.Name}' could not start because dependency '{dependency.Key}' was not created.";
            }

            if (string.Equals(dependency.Value, "service_started", StringComparison.Ordinal))
                continue;

            var condition = dependency.Value;
            var timeout = condition == "service_healthy"
                ? DeriveHealthTimeout(dependencyService.Healthcheck)
                : CapWait(_dependencyWaitOptions.MaximumWait);
            var waitError = await WaitForConditionAsync(
                service.Name,
                dependency.Key,
                containerId,
                condition,
                timeout,
                ct);
            if (waitError is not null)
                return waitError;
        }

        return null;
    }

    private async Task<string?> WaitForConditionAsync(
        string serviceName,
        string dependencyName,
        string containerId,
        string condition,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var deadline = timeProvider.GetUtcNow() + timeout;
        var pollInterval = _dependencyWaitOptions.PollInterval > TimeSpan.Zero
            ? _dependencyWaitOptions.PollInterval
            : TimeSpan.FromMilliseconds(100);
        var maxAttempts = Math.Max(2, (int)Math.Min(
            int.MaxValue,
            Math.Ceiling(timeout.TotalMilliseconds / pollInterval.TotalMilliseconds) + 2));

        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var stateText = await driver.InspectContainerAsync(containerId, ct);
            if (IsRuntimeError(stateText))
            {
                if (timeProvider.GetUtcNow() >= deadline)
                    break;
            }
            else
            {
                var state = ComposeContainerStateParser.Parse(stateText);
                if (condition == "service_healthy" && state.IsHealthy)
                    return null;
                if (condition == "service_completed_successfully" && state.CompletedSuccessfully)
                    return null;

                if (condition == "service_completed_successfully"
                    && state.IsExited
                    && state.ExitCode is not null
                    && state.ExitCode != 0)
                {
                    return $"Service '{serviceName}' was not created because dependency '{dependencyName}' exited with code {state.ExitCode.Value}.";
                }
            }

            var remaining = deadline - timeProvider.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
                break;

            await _waitScheduler.DelayAsync(
                remaining < pollInterval ? remaining : pollInterval,
                ct);
        }

        var conditionText = condition == "service_healthy" ? "healthy" : "exit 0";
        return $"Service '{serviceName}' was not created because dependency '{dependencyName}' did not reach {conditionText} within {timeout.TotalSeconds:0.###} seconds.";
    }

    private TimeSpan DeriveHealthTimeout(ComposeHealthcheck? healthcheck)
    {
        var interval = ParseComposeDuration(healthcheck?.Interval, TimeSpan.FromSeconds(30));
        var retries = Math.Max(0, healthcheck?.Retries ?? 3);
        var startPeriod = ParseComposeDuration(healthcheck?.StartPeriod, TimeSpan.Zero);
        var derived = startPeriod + Multiply(interval, retries) + _dependencyWaitOptions.FixedGrace;
        return CapWait(derived);
    }

    private TimeSpan CapWait(TimeSpan value)
    {
        var maximum = _dependencyWaitOptions.MaximumWait > TimeSpan.Zero
            ? _dependencyWaitOptions.MaximumWait
            : ComposeDependencyWaitOptions.DefaultMaximumWait;
        return value < maximum ? value : maximum;
    }

    private static TimeSpan Multiply(TimeSpan value, int multiplier)
    {
        try
        {
            return TimeSpan.FromTicks(checked(value.Ticks * (long)multiplier));
        }
        catch (OverflowException)
        {
            return TimeSpan.MaxValue;
        }
    }

    private static TimeSpan ParseComposeDuration(string? value, TimeSpan fallback) =>
        ComposeDuration.TryParse(value, out var parsed) ? parsed : fallback;

    private async Task<ComposeApplyOutcome?> BuildServicesInPreflightAsync(
        ComposeProject project,
        ComposeDesiredConfiguration desired,
        IReadOnlyList<ComposePlanEntry> planEntries,
        Dictionary<string, ImageIdentityEvidence> identities,
        List<ComposeServiceOutcome> serviceOutcomes,
        CancellationToken ct)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in planEntries)
        {
            if (!visited.Add(entry.Service))
                continue;
            if (!desired.Services.TryGetValue(entry.Service, out var service) || service.Build is null)
                continue;

            ImageBuildResult result;
            try
            {
                result = await _imageBuild.BuildAsync(
                    service.Build.ToImageBuildRequest(service.Image),
                    ct);
            }
            catch (ImageBuildValidationException ex)
            {
                var validationOutput = ComposeRedaction.Redact(ex.Message, desired);
                return FailBuild(
                    project,
                    desired,
                    service,
                    ImageBuildFailureKinds.BuildFailed,
                    validationOutput,
                    serviceOutcomes);
            }

            if (!result.Success)
            {
                var failureKind = string.IsNullOrWhiteSpace(result.FailureKind)
                    ? ImageBuildFailureKinds.BuildFailed
                    : result.FailureKind;
                var output = ComposeRedaction.Redact(result.Output ?? string.Empty, desired);
                if (string.IsNullOrWhiteSpace(output))
                    output = $"Image build failed for '{service.Image}'.";
                return FailBuild(
                    project,
                    desired,
                    service,
                    failureKind,
                    output,
                    serviceOutcomes);
            }

            var identity = await driver.GetImageIdentityAsync(service.Image, ct);
            if (identity.HasError)
            {
                var message = ComposeRedaction.Redact(
                    $"Image identity for built image '{service.Image}' could not be resolved: {identity.Error}",
                    desired);
                serviceOutcomes.Add(new ComposeServiceOutcome(
                    service.Name,
                    "build",
                    "failed",
                    null,
                    message));
                AddNotCreatedOutcomes(
                    desired,
                    serviceOutcomes,
                    "Service was not created because an earlier built image identity could not be resolved.");
                return FailRuntime(project, ComposeOperation.Up, message, [], serviceOutcomes);
            }

            identities[service.Name] = identity;
        }

        return null;
    }

    private static ComposeApplyOutcome FailBuild(
        ComposeProject project,
        ComposeDesiredConfiguration desired,
        ComposeServiceConfig service,
        string failureKind,
        string redactedOutput,
        List<ComposeServiceOutcome> serviceOutcomes)
    {
        serviceOutcomes.Add(new ComposeServiceOutcome(
            service.Name,
            "build",
            "failed",
            null,
            redactedOutput)
        {
            FailureKind = failureKind
        });
        AddNotCreatedOutcomes(
            desired,
            serviceOutcomes,
            "Service was not created because an earlier service build failed.");
        return new ComposeApplyOutcome
        {
            ProjectName = project.Desired.ProjectName,
            Operation = ComposeOperation.Up,
            Success = false,
            FailureReason = failureKind,
            FailureKind = failureKind,
            Message = redactedOutput,
            Services = serviceOutcomes.ToList(),
            CreatedResources = [],
            RetainedResources = []
        };
    }

    private static void AddNotCreatedOutcomes(
        ComposeDesiredConfiguration desired,
        List<ComposeServiceOutcome> serviceOutcomes,
        string? reason = null)
    {
        var completed = serviceOutcomes
            .Select(outcome => outcome.Service)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var service in desired.Services.Values.OrderBy(service => service.Name, StringComparer.Ordinal))
        {
            if (completed.Contains(service.Name))
                continue;
            serviceOutcomes.Add(new ComposeServiceOutcome(
                service.Name,
                "create",
                "not_created",
                null,
                reason ?? "Service was not created because an earlier dependency did not become ready."));
        }
    }

    private ComposeApplyOutcome FailRuntime(
        ComposeProject project,
        ComposeOperation operation,
        string rawError,
        List<string> createdResources,
        List<ComposeServiceOutcome> serviceOutcomes) => new()
        {
            ProjectName = project.Desired.ProjectName,
            Operation = operation,
            Success = false,
            FailureReason = "runtime_error",
            Message = ComposeRedaction.Redact(rawError, project.Desired),
            Services = serviceOutcomes.ToList(),
            CreatedResources = createdResources.ToList(),
            RetainedResources = createdResources.ToList()
        };

    private static ComposeApplyOutcome FailRuntime(
        string projectName,
        ComposeDesiredConfiguration? desired,
        ComposeOperation operation,
        string rawError,
        List<string> createdResources,
        List<ComposeServiceOutcome> serviceOutcomes,
        List<string>? retained = null) => new()
        {
            ProjectName = projectName,
            Operation = operation,
            Success = false,
            FailureReason = "runtime_error",
            Message = ComposeRedaction.Redact(rawError, desired),
            Services = serviceOutcomes.ToList(),
            CreatedResources = createdResources.ToList(),
            RetainedResources = (retained ?? createdResources).ToList()
        };

    private static ComposeApplyOutcome PreflightRefusal(
        string projectName,
        ComposeOperation operation,
        ComposeReconciliationPlan plan)
    {
        var firstIssue = plan.PreflightIssues.FirstOrDefault();
        var code = firstIssue?.Code;
        if (string.Equals(code, ComposeReconciliationPlanner.InstanceLimitExceededCode, StringComparison.Ordinal))
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                operation,
                ComposeReconciliationPlanner.InstanceLimitExceededCode,
                firstIssue!.Message);
        }

        if (string.Equals(code, ComposeReconciliationPlanner.BlockedConfigurationCode, StringComparison.Ordinal))
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                operation,
                "blocked_configuration",
                "The Compose Project has blocked settings and cannot be applied.");
        }

        // Preserve the ownership-era contract for a review whose entire graph is blocked by
        // container-name collisions. Mixed plans use the general preflight failure so callers
        // can distinguish a partial graph conflict from an all-service name collision.
        if (string.Equals(code, ComposeReconciliationPlanner.ContainerNameConflictCode, StringComparison.Ordinal)
            && plan.Entries.Count > 0
            && plan.Entries.All(entry => entry.Action == ComposeServiceAction.Blocked))
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                operation,
                ComposeReconciliationPlanner.ContainerNameConflictCode,
                firstIssue!.Message);
        }

        return ComposeApplyOutcome.Refused(
            projectName,
            operation,
            "preflight_failed",
            firstIssue?.Message
                ?? plan.Entries.FirstOrDefault(entry => entry.Action == ComposeServiceAction.Blocked)?.Reason
                ?? "The Compose Project failed preflight validation.");
    }

    private static ComposeApplyOutcome RefusalForConsumeStatus(
        string projectName,
        ComposeOperation operation,
        ComposeReviewConsumeStatus status) => status switch
        {
            ComposeReviewConsumeStatus.Expired => ComposeApplyOutcome.Refused(
                projectName,
                operation,
                "token_expired",
                "The review token has expired. Request a new Compatibility Review."),
            ComposeReviewConsumeStatus.ProjectMismatch => ComposeApplyOutcome.Refused(
                projectName,
                operation,
                "token_project_mismatch",
                "The review token belongs to a different Compose Project."),
            ComposeReviewConsumeStatus.OperationMismatch => ComposeApplyOutcome.Refused(
                projectName,
                operation,
                "token_operation_mismatch",
                "The review token was issued for a different Compose lifecycle operation."),
            ComposeReviewConsumeStatus.ConfigDrift => ComposeApplyOutcome.Refused(
                projectName,
                operation,
                "config_drift",
                "The Compose Project configuration changed after the review. Request a new Compatibility Review."),
            ComposeReviewConsumeStatus.InventoryDrift => ComposeApplyOutcome.Refused(
                projectName,
                operation,
                "inventory_drift",
                "Runtime container, volume, or network inventory changed after the review. Request a new Compatibility Review."),
            ComposeReviewConsumeStatus.ImageDrift => ComposeApplyOutcome.Refused(
                projectName,
                operation,
                "image_drift",
                "Local image inventory changed after the review. Request a new Compatibility Review."),
            _ => ComposeApplyOutcome.Refused(
                projectName,
                operation,
                "invalid_token",
                "The review token is invalid or has already been used.")
        };

    private static ComposeAppliedServiceSnapshot BuildSnapshot(
        ComposeDesiredConfiguration desired,
        ComposeServiceConfig service,
        string? containerId,
        string? containerName,
        string projectConfigHash,
        IReadOnlyDictionary<string, ImageIdentityEvidence> identities,
        ComposeAppliedServiceSnapshot? previous,
        DateTimeOffset now,
        string? configHashOverride = null)
    {
        var identity = identities.TryGetValue(service.Name, out var evidence)
            ? evidence.StableIdentity
            : null;
        if (string.IsNullOrEmpty(identity))
            identity = previous?.ImageIdentity;

        return new ComposeAppliedServiceSnapshot(
            service.Name,
            string.IsNullOrWhiteSpace(configHashOverride) ? projectConfigHash : configHashOverride,
            service.Image,
            containerId,
            containerName,
            now)
        {
            Fingerprint = ComposeConfigurationHasher.ComputeService(service, desired),
            ImageIdentity = identity
        };
    }

    private static ComposeDesiredConfiguration ScopeDesired(
        ComposeDesiredConfiguration desired,
        IReadOnlyCollection<string>? profiles)
    {
        var selected = ComposeProfiles.NormalizeSelection(profiles);
        var services = desired.Services
            .Where(pair => ComposeProfiles.IsServiceActive(pair.Value, selected))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var activeNames = services.Keys.ToHashSet(StringComparer.Ordinal);
        return desired with
        {
            Services = services,
            ReviewRows = desired.ReviewRows
                .Where(row => string.IsNullOrEmpty(row.Service) || activeNames.Contains(row.Service))
                .ToList()
        };
    }

    private static HashSet<string> DeclaredServiceNames(ComposeDesiredConfiguration desired) =>
        desired.Services.Keys.ToHashSet(StringComparer.Ordinal);

    private static string ServiceNetworkKey(ComposeServiceConfig service) =>
        service.Networks.Count == 0
            ? ComposeResourceNaming.DefaultNetworkKey
            : service.Networks.Keys.OrderBy(key => key, StringComparer.Ordinal).First();

    private static string ResolveServiceName(ContainerCardData container)
    {
        if (container.Labels is not null
            && container.Labels.TryGetValue(ComposeLabels.Service, out var service)
            && !string.IsNullOrWhiteSpace(service))
        {
            return service;
        }

        return container.Name.TrimStart('/');
    }

    private static string ResolveServiceNetworkName(
        ComposeDesiredConfiguration desired,
        ComposeServiceConfig service) => ResolveNetworkName(desired, ServiceNetworkKey(service));

    private static string ResolveNetworkName(ComposeDesiredConfiguration desired, string networkKey)
    {
        if (desired.Networks.TryGetValue(networkKey, out var config))
            return ComposeResourceNaming.Network(desired.ProjectName, config);
        return string.Equals(networkKey, ComposeResourceNaming.DefaultNetworkKey, StringComparison.Ordinal)
            ? ComposeResourceNaming.DefaultNetwork(desired.ProjectName)
            : ComposeResourceNaming.Network(desired.ProjectName, networkKey);
    }

    private static string ResolveVolumeName(ComposeDesiredConfiguration desired, string source) =>
        ComposeSharedHelpers.ResolveVolumeName(desired, source);

    private static HashSet<string> ExternalNetworkNames(ComposeDesiredConfiguration? desired) =>
        desired is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : desired.Networks.Values.Where(network => network.External)
                .Select(network => network.RuntimeName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> ExternalVolumeNames(ComposeDesiredConfiguration? desired) =>
        desired is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : desired.Volumes.Values.Where(volume => volume.External)
                .Select(volume => volume.RuntimeName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> DesiredNetworkNames(ComposeDesiredConfiguration? desired)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (desired is null)
            return names;

        foreach (var service in desired.Services.Values)
        {
            var keys = service.Networks.Count == 0
                ? [ComposeResourceNaming.DefaultNetworkKey]
                : service.Networks.Keys;
            foreach (var key in keys)
                names.Add(ResolveNetworkName(desired, key));
        }

        foreach (var network in desired.Networks.Values.Where(network => !network.External))
            names.Add(ComposeResourceNaming.Network(desired.ProjectName, network));
        return names;
    }

    private static HashSet<string> DesiredVolumeNames(ComposeDesiredConfiguration? desired)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (desired is null)
            return names;

        foreach (var volume in desired.Services.Values.SelectMany(service => service.Volumes))
        {
            if (volume.IsNamedVolume)
                names.Add(ResolveVolumeName(desired, volume.Source));
        }

        foreach (var volume in desired.Volumes.Values.Where(volume => !volume.External))
            names.Add(ComposeResourceNaming.Volume(desired.ProjectName, volume));
        return names;
    }

    private static bool IsProjectOwnedResource(
        ResourceEntryData resource,
        string projectName,
        string resourceType,
        HashSet<string> externalNames,
        HashSet<string> savedCreatedNames)
    {
        if (externalNames.Contains(resource.Name))
            return false;

        var labels = resource.Labels;
        if (labels is null || labels.Count == 0)
        {
            // Old engines cannot attach labels to networks/volumes; durable Applied creation
            // evidence is the only safe ownership proof. Matching desired names is not enough.
            return savedCreatedNames.Contains(resource.Name);
        }

        var hasProject = labels.TryGetValue(ComposeLabels.Project, out var owner);
        if (hasProject && !string.Equals(owner, projectName, StringComparison.Ordinal))
            return false;

        var hasManaged = labels.TryGetValue(ComposeLabels.Managed, out var managed);
        if (hasManaged && !string.Equals(managed, ComposeLabels.ManagedValue, StringComparison.Ordinal))
            return false;

        if (labels.TryGetValue(ComposeLabels.Resource, out var resourceLabel)
            && !string.Equals(resourceLabel, resourceType, StringComparison.Ordinal))
        {
            return false;
        }

        if (hasProject && hasManaged)
            return true;

        return savedCreatedNames.Contains(resource.Name);
    }

    private static List<string> RetainedResourceCandidates(
        IEnumerable<string> containers,
        IEnumerable<string> networks,
        IEnumerable<string> volumes,
        IEnumerable<string> staging) =>
        containers
            .Concat(networks)
            .Concat(volumes)
            .Concat(staging)
            .Where(entry => !string.IsNullOrWhiteSpace(entry))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static ContainerRunSpec BuildRunSpec(
        ComposeDesiredConfiguration desired,
        ComposeServiceConfig service,
        ComposeStagingSession staging)
    {
        var volumes = service.Volumes.Where(volume => !volume.IsTmpfs).Select(volume =>
        {
            var source = volume.IsNamedVolume
                ? ResolveVolumeName(desired, volume.Source)
                : volume.Source;
            return string.IsNullOrWhiteSpace(volume.Mode)
                ? $"{source}:{volume.Target}"
                : $"{source}:{volume.Target}:{volume.Mode}";
        }).ToList();

        var environment = service.Environment
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => $"{entry.Key}={entry.Value}")
            .ToList();

        var tmpfs = service.Tmpfs
            .Concat(service.Volumes.Where(volume => volume.IsTmpfs).Select(volume =>
                string.IsNullOrWhiteSpace(volume.Mode) ? volume.Target : $"{volume.Target}:{volume.Mode}"))
            .ToList();
        foreach (var mount in service.Secrets)
        {
            if (!staging.Files.TryGetValue(ComposeSecretConfigStager.FileKey("secret", mount.Source), out var staged))
                throw new ComposeStagingException("A Compose secret/config staging projection is incomplete.");
            volumes.Add($"{staged.Path}:{mount.Target}:ro");
        }

        foreach (var mount in service.Configs)
        {
            if (!staging.Files.TryGetValue(ComposeSecretConfigStager.FileKey("config", mount.Source), out var staged))
                throw new ComposeStagingException("A Compose secret/config staging projection is incomplete.");
            volumes.Add($"{staged.Path}:{mount.Target}:ro");
        }
        var labels = new Dictionary<string, string>(service.Labels, StringComparer.Ordinal);
        foreach (var ownershipLabel in ComposeLabels.ForContainer(desired.ProjectName, service.Name, desired.ConfigHash))
            labels[ownershipLabel.Key] = ownershipLabel.Value;
        var primaryNetworkKey = ServiceNetworkKey(service);
        var primaryMembership = service.Networks.GetValueOrDefault(primaryNetworkKey);

        return new ContainerRunSpec
        {
            Image = service.Image,
            Name = service.ContainerName ?? ComposeResourceNaming.DefaultContainer(desired.ProjectName, service.Name),
            Ports = service.Ports.ToList(),
            Volumes = volumes,
            Environment = environment,
            Network = ResolveServiceNetworkName(desired, service),
            NetworkAliases = ResolveNetworkAliases(service.Name, primaryMembership),
            Tmpfs = tmpfs,
            Dns = service.Dns,
            DnsSearch = service.DnsSearch,
            DnsOptions = service.DnsOptions,
            RestartPolicy = service.Restart,
            StopSignal = service.StopSignal,
            StopTimeoutSeconds = ParseStopTimeoutSeconds(service.StopGracePeriod),
            CpuLimit = service.DeployResources?.Cpus,
            MemoryLimit = service.DeployResources?.Memory,
            PidsLimit = service.DeployResources?.PidsLimit,
            Healthcheck = service.Healthcheck is { } healthcheck
                ? new ContainerHealthcheckSpec
                {
                    Test = healthcheck.Test,
                    Interval = healthcheck.Interval,
                    Timeout = healthcheck.Timeout,
                    Retries = healthcheck.Retries,
                    StartPeriod = healthcheck.StartPeriod,
                    Disabled = healthcheck.Disabled
                }
                : null,
            Labels = labels
        };
    }

    private async Task<string?> ConfigureStartedContainerAsync(
        string containerId,
        ComposeDesiredConfiguration desired,
        ComposeServiceConfig service,
        CancellationToken ct)
    {
        var primaryNetwork = ServiceNetworkKey(service);
        foreach (var networkKey in service.Networks.Keys
                     .Where(key => !string.Equals(key, primaryNetwork, StringComparison.Ordinal))
                     .OrderBy(key => key, StringComparer.Ordinal))
        {
            var membership = service.Networks[networkKey];
            var result = await driver.ConnectNetworkAsync(
                ResolveNetworkName(desired, networkKey),
                containerId,
                ResolveNetworkAliases(service.Name, membership),
                ct);
            if (IsRuntimeError(result))
                return result;
        }

        foreach (var host in service.ExtraHosts.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var result = await driver.AddHostEntryAsync(containerId, host.Key, host.Value, ct);
            if (IsRuntimeError(result))
                return result;
        }

        return null;
    }

    private static IReadOnlyList<string> ResolveNetworkAliases(
        string serviceName,
        ComposeServiceNetwork? membership)
    {
        var aliases = new List<string> { serviceName };
        if (membership is not null)
        {
            foreach (var alias in membership.Aliases)
            {
                if (!string.IsNullOrWhiteSpace(alias)
                    && !aliases.Contains(alias, StringComparer.Ordinal))
                {
                    aliases.Add(alias);
                }
            }
        }

        return aliases;
    }

    private static int? ParseStopTimeoutSeconds(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (!ComposeDuration.TryParse(value, out var duration))
            return null;
        if (duration.TotalSeconds >= int.MaxValue)
            return int.MaxValue;
        return (int)Math.Ceiling(duration.TotalSeconds);
    }

    private static bool HasImage(IReadOnlyList<ImageEntryData> images, string image) =>
        ComposeSharedHelpers.HasImage(images, image);

    private static bool IsRuntimeError(string? result)
    {
        if (string.IsNullOrWhiteSpace(result))
            return false;
        var trimmed = result.TrimStart();
        return trimmed.StartsWith("wslc error (", StringComparison.Ordinal)
            || trimmed.StartsWith("Validation error:", StringComparison.Ordinal)
            || trimmed.StartsWith("Error:", StringComparison.Ordinal)
            || trimmed.StartsWith("Error response", StringComparison.Ordinal);
    }

    private static bool IsOwnedBy(
        IReadOnlyDictionary<string, string>? labels,
        string projectName,
        string? resourceType = null) =>
        ComposeSharedHelpers.IsOwnedByLabels(labels, projectName, resourceType);

    private async Task<ComposeReview> CreateReviewAsync(
        ComposeProject project,
        ComposeOperation operation,
        IReadOnlyList<string> profiles,
        CancellationToken ct)
    {
        var desired = project.Desired;
        var selectedProfiles = ComposeProfiles.NormalizeSelection(profiles);
        var capabilities = await ProbeCapabilitiesSafeAsync(ct);
        var inventory = await CollectInventoryAsync(ct);
        var compatibilityPlan = ComposeReviewPlanner.Build(
            desired,
            capabilities,
            inventory,
            selectedProfiles);
        var reconciliationPlan = await BuildPlanAsync(project, operation, selectedProfiles, ct, inventory);
        var rows = compatibilityPlan.Rows.ToList();
        foreach (var issue in reconciliationPlan.PreflightIssues)
        {
            if (string.Equals(issue.Code, ComposeReconciliationPlanner.BlockedConfigurationCode, StringComparison.Ordinal)
                || string.Equals(issue.Code, ComposeReconciliationPlanner.ContainerNameConflictCode, StringComparison.Ordinal))
                continue;
            var setting = issue.Code switch
            {
                ComposeReconciliationPlanner.InstanceLimitExceededCode => "instances",
                ComposeReconciliationPlanner.ContainerNameConflictCode => "container_name",
                ComposeReconciliationPlanner.PortConflictCode => "ports",
                ComposeReconciliationPlanner.MissingImageCode => "image",
                ComposeReconciliationPlanner.RuntimeErrorCode => "inventory",
                _ => "preflight"
            };
            rows.Add(new ComposeReviewRow(
                issue.Service,
                setting,
                ComposeReviewOutcome.Blocked,
                ComposeRedaction.Redact(issue.Message, desired)));
        }
        return reviewStore.Create(new ComposeReviewCreateRequest(
            desired.ProjectName,
            desired.ConfigHash,
            rows,
            compatibilityPlan.Services,
            compatibilityPlan.Engine,
            compatibilityPlan.Inventory,
            inventory.InventoryFingerprint,
            inventory.ImageFingerprint,
            selectedProfiles,
            reconciliationPlan,
            operation));
    }

    private async Task<ComposeReconciliationPlan> BuildPlanAsync(
        ComposeProject project,
        ComposeOperation operation,
        IReadOnlyList<string> profiles,
        CancellationToken ct,
        ComposeInventorySnapshot? inventory = null)
    {
        if (operation == ComposeOperation.Up)
            return await BuildUpPlanAsync(project, profiles, ct);

        inventory ??= await CollectInventoryAsync(ct);
        if (!inventory.Available)
        {
            return ComposeReconciliationPlanner.Build(new ComposePlanContext
            {
                Operation = operation,
                Desired = project.Desired,
                Applied = project.Applied,
                InventoryError = inventory.ErrorOutput
            });
        }

        return ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = operation,
            Desired = project.Desired,
            Applied = project.Applied,
            Containers = inventory.Containers
        });
    }

    private async Task<WslcCapabilities> ProbeCapabilitiesSafeAsync(CancellationToken ct)
    {
        try
        {
            return await driver.ProbeCapabilitiesAsync(ct) ?? WslcCapabilities.Unavailable();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return WslcCapabilities.Unavailable();
        }
    }

    private async Task<ComposeInventorySnapshot> CollectInventoryAsync(CancellationToken ct)
    {
        var containersCall = await ReadInventoryTextAsync(token => driver.GetContainersAsync(token), ct);
        var volumesCall = await ReadInventoryTextAsync(token => driver.GetVolumesAsync(token), ct);
        var networksCall = await ReadInventoryTextAsync(token => driver.GetNetworksAsync(token), ct);
        var imagesCall = await ReadInventoryTextAsync(token => driver.GetImagesAsync(token), ct);
        var containers = containersCall.Available ? WslcContainerParser.ParseContainers(containersCall.Output) : [];
        var volumes = volumesCall.Available ? WslcResourceParser.ParseVolumes(volumesCall.Output) : [];
        var networks = networksCall.Available ? WslcResourceParser.ParseNetworks(networksCall.Output) : [];
        var images = imagesCall.Available ? WslcContainerParser.ParseImages(imagesCall.Output) : [];
        var errorOutput = new[] { containersCall, volumesCall, networksCall, imagesCall }
            .Where(call => !call.Available && !string.IsNullOrWhiteSpace(call.Output))
            .Select(call => call.Output)
            .FirstOrDefault() ?? "Runtime inventory could not be read.";

        return ComposeReviewPlanner.CreateSnapshot(
            containers,
            volumes,
            networks,
            images,
            containersCall.Available,
            volumesCall.Available,
            networksCall.Available,
            imagesCall.Available,
            errorOutput);
    }

    private static async Task<(string Output, bool Available)> ReadInventoryTextAsync(
        Func<CancellationToken, Task<string>> call,
        CancellationToken ct)
    {
        try
        {
            var output = await call(ct) ?? string.Empty;
            return IsRuntimeError(output) ? (output, false) : (output, true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (ex.Message, false);
        }
    }
}
