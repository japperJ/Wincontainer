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
    TimeProvider timeProvider) : IComposeProjectService
{
    public async Task<ComposeImportResult> ImportAsync(ComposeImportRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        // Parse before any store or runtime mutation so invalid YAML cannot leave partial state.
        var desired = ComposeFileParser.Parse(request.Yaml, request.Name, request.SourcePath);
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

        var review = await CreateReviewAsync(project, ct);
        var summary = new ComposeProjectSummary(
            desired.ProjectName,
            desired.SourcePath,
            desired.ConfigHash,
            desired.Services.Keys.OrderBy(name => name, StringComparer.Ordinal).ToList());
        return new ComposeImportResult(summary, review);
    }

    public async Task<ComposeReview?> ReviewAsync(string projectName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var project = store.Get(projectName);
        if (project is null)
            return null;
        return await CreateReviewAsync(project, ct);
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
            return await BuildUpPlanAsync(project, ct);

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

    public async Task<ComposeApplyOutcome> ApplyAsync(
        string projectName,
        ComposeOperation operation,
        string? reviewToken,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return operation switch
        {
            ComposeOperation.Up => await ApplyUpAsync(projectName, reviewToken, ct),
            ComposeOperation.Down => await ApplyDownAsync(projectName, reviewToken, ct),
            ComposeOperation.Stop => await ApplyStopAsync(projectName, reviewToken, ct),
            ComposeOperation.Restart => await ApplyRestartAsync(projectName, reviewToken, ct),
            _ => ComposeApplyOutcome.Refused(
                projectName,
                operation,
                "not_implemented",
                "This Compose lifecycle operation is not implemented yet.")
        };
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

    private async Task<ComposeApplyOutcome> ApplyUpAsync(
        string projectName,
        string? reviewToken,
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

        var desired = project.Desired;
        var consumed = reviewStore.Consume(reviewToken ?? string.Empty, desired.ProjectName, desired.ConfigHash);
        if (!consumed.IsConsumed)
            return RefusalForConsumeStatus(projectName, ComposeOperation.Up, consumed.Status);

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

        var networksOutput = await driver.GetNetworksAsync(ct);
        if (IsRuntimeError(networksOutput))
            return FailRuntime(project, ComposeOperation.Up, networksOutput, createdResources, serviceOutcomes);

        var volumesOutput = await driver.GetVolumesAsync(ct);
        if (IsRuntimeError(volumesOutput))
            return FailRuntime(project, ComposeOperation.Up, volumesOutput, createdResources, serviceOutcomes);

        var imagesOutput = await driver.GetImagesAsync(ct);
        if (IsRuntimeError(imagesOutput))
            return FailRuntime(project, ComposeOperation.Up, imagesOutput, createdResources, serviceOutcomes);
        var images = WslcContainerParser.ParseImages(imagesOutput);

        var containersOutput = await driver.GetContainersAsync(ct);
        if (IsRuntimeError(containersOutput))
            return FailRuntime(project, ComposeOperation.Up, containersOutput, createdResources, serviceOutcomes);
        var containers = WslcContainerParser.ParseContainers(containersOutput);

        var identities = await ResolveImageIdentitiesAsync(desired, ct);
        var plan = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Up,
            Desired = desired,
            Applied = project.Applied,
            Containers = containers,
            ImageIdentities = identities
        });
        if (!plan.CanApply)
        {
            return PreflightRefusal(projectName, ComposeOperation.Up, plan);
        }

        // Whole-graph preflight passed. Ensure every image needed by create/recreate is
        // available before any destructive step removes an existing container.
        var ensuredImages = new HashSet<string>(StringComparer.Ordinal);
        var orderedServices = desired.Services.Values
            .OrderBy(service => service.Name, StringComparer.Ordinal)
            .ToList();
        foreach (var entry in plan.Entries.Where(entry => entry.Action is ComposeServiceAction.Create or ComposeServiceAction.Recreate))
        {
            var service = desired.Services[entry.Service];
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

        var existingNetworks = WslcResourceParser.ParseNetworks(networksOutput)
            .Select(network => network.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var networkName = ComposeResourceNaming.DefaultNetwork(desired.ProjectName);
        var createdNetworkNames = new List<string>();
        if (!existingNetworks.Contains(networkName))
        {
            var networkResult = await driver.CreateNetworkAsync(
                networkName,
                ComposeLabels.ForNetwork(desired.ProjectName),
                ct);
            if (IsRuntimeError(networkResult))
                return FailRuntime(project, ComposeOperation.Up, networkResult, createdResources, serviceOutcomes);
            createdResources.Add($"network:{networkName}");
            createdNetworkNames.Add(networkName);
        }

        var existingVolumes = WslcResourceParser.ParseVolumes(volumesOutput)
            .Select(volume => volume.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var namedVolumeSources = desired.Services.Values
            .SelectMany(service => service.Volumes)
            .Where(volume => volume.IsNamedVolume)
            .Select(volume => volume.Source)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(source => source, StringComparer.Ordinal)
            .ToList();
        var createdVolumeNames = new List<string>();
        foreach (var source in namedVolumeSources)
        {
            var volumeName = ComposeResourceNaming.Volume(desired.ProjectName, source);
            if (existingVolumes.Contains(volumeName))
                continue;

            var volumeResult = await driver.CreateVolumeAsync(
                volumeName,
                ComposeLabels.ForVolume(desired.ProjectName),
                ct);
            if (IsRuntimeError(volumeResult))
                return FailRuntime(project, ComposeOperation.Up, volumeResult, createdResources, serviceOutcomes);
            createdResources.Add($"volume:{volumeName}");
            createdVolumeNames.Add(volumeName);
        }

        var now = timeProvider.GetUtcNow();
        var snapshots = new Dictionary<string, ComposeAppliedServiceSnapshot>(StringComparer.Ordinal);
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
                    return FailRuntime(project, ComposeOperation.Up, removeResult, createdResources, serviceOutcomes);
                }

                serviceOutcomes.Add(new ComposeServiceOutcome(entry.Service, "removed", "removed", entry.ContainerId));
                continue;
            }

            var service = desired.Services[entry.Service];
            var previousSnapshot = project.Applied?.Services.GetValueOrDefault(service.Name);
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
                    snapshots[service.Name] = BuildSnapshot(
                        service,
                        entry.ContainerId,
                        existing?.Name ?? entry.ContainerName,
                        desired.ConfigHash,
                        identities,
                        previousSnapshot,
                        now);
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
                        return FailRuntime(project, ComposeOperation.Up, startResult, createdResources, serviceOutcomes);
                    }

                    serviceOutcomes.Add(new ComposeServiceOutcome(service.Name, "started", "running", entry.ContainerId));
                    snapshots[service.Name] = BuildSnapshot(
                        service,
                        entry.ContainerId,
                        entry.ContainerName,
                        desired.ConfigHash,
                        identities,
                        previousSnapshot,
                        now);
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
                        return FailRuntime(
                            project,
                            ComposeOperation.Up,
                            "Service image is missing.",
                            createdResources,
                            serviceOutcomes);
                    }

                    var recreateSpec = BuildRunSpec(desired, service, networkName);
                    var recreateResult = await driver.RunContainerAsync(recreateSpec, ct);
                    if (IsRuntimeError(recreateResult))
                    {
                        serviceOutcomes.Add(new ComposeServiceOutcome(
                            service.Name,
                            "recreate",
                            "failed",
                            null,
                            ComposeRedaction.Redact(recreateResult, desired)));
                        return FailRuntime(project, ComposeOperation.Up, recreateResult, createdResources, serviceOutcomes);
                    }

                    var recreatedId = string.IsNullOrWhiteSpace(recreateResult) ? null : recreateResult.Trim();
                    serviceOutcomes.Add(new ComposeServiceOutcome(service.Name, "recreated", "created", recreatedId));
                    createdResources.Add($"container:{recreateSpec.Name}");
                    snapshots[service.Name] = BuildSnapshot(
                        service,
                        recreatedId,
                        recreateSpec.Name,
                        desired.ConfigHash,
                        identities,
                        previousSnapshot,
                        now);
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
                        return FailRuntime(
                            project,
                            ComposeOperation.Up,
                            "Service image is missing.",
                            createdResources,
                            serviceOutcomes);
                    }

                    var spec = BuildRunSpec(desired, service, networkName);
                    var runResult = await driver.RunContainerAsync(spec, ct);
                    if (IsRuntimeError(runResult))
                    {
                        serviceOutcomes.Add(new ComposeServiceOutcome(
                            service.Name,
                            "create",
                            "failed",
                            null,
                            ComposeRedaction.Redact(runResult, desired)));
                        return FailRuntime(project, ComposeOperation.Up, runResult, createdResources, serviceOutcomes);
                    }

                    var containerId = string.IsNullOrWhiteSpace(runResult) ? null : runResult.Trim();
                    serviceOutcomes.Add(new ComposeServiceOutcome(service.Name, "created", "created", containerId));
                    createdResources.Add($"container:{spec.Name}");
                    snapshots[service.Name] = BuildSnapshot(
                        service,
                        containerId,
                        spec.Name,
                        desired.ConfigHash,
                        identities,
                        previousSnapshot,
                        now);
                    break;
                }
            }
        }

        var applied = new ComposeAppliedSnapshot
        {
            ConfigHash = desired.ConfigHash,
            Services = snapshots,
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

        return new ComposeApplyOutcome
        {
            ProjectName = desired.ProjectName,
            Operation = ComposeOperation.Up,
            Success = true,
            Services = serviceOutcomes,
            CreatedResources = createdResources
        };
    }

    private async Task<ComposeApplyOutcome> ApplyDownAsync(
        string projectName,
        string? reviewToken,
        CancellationToken ct)
    {
        var project = store.Get(projectName);
        if (project is null)
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                ComposeOperation.Down,
                "project_not_found",
                "Compose Project was not found.");
        }

        var desired = project.Desired;
        var consumed = reviewStore.Consume(reviewToken ?? string.Empty, desired.ProjectName, desired.ConfigHash);
        if (!consumed.IsConsumed)
            return RefusalForConsumeStatus(projectName, ComposeOperation.Down, consumed.Status);

        var serviceOutcomes = new List<ComposeServiceOutcome>();
        var containersOutput = await driver.GetContainersAsync(ct);
        if (IsRuntimeError(containersOutput))
            return FailRuntime(project, ComposeOperation.Down, containersOutput, [], serviceOutcomes);
        var containers = WslcContainerParser.ParseContainers(containersOutput);

        var plan = ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Down,
            Desired = desired,
            Applied = project.Applied,
            Containers = containers
        });
        if (!plan.CanApply)
            return PreflightRefusal(projectName, ComposeOperation.Down, plan);

        var removedByService = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in plan.Entries)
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
                return FailRuntime(project, ComposeOperation.Down, removeResult, [], serviceOutcomes);
            }

            removedByService.Add(entry.Service);
            serviceOutcomes.Add(new ComposeServiceOutcome(entry.Service, "removed", "removed", entry.ContainerId));
        }

        foreach (var serviceName in desired.Services.Keys.OrderBy(name => name, StringComparer.Ordinal))
        {
            if (!removedByService.Contains(serviceName))
                serviceOutcomes.Add(new ComposeServiceOutcome(serviceName, "remove", "missing"));
        }

        var networksOutput = await driver.GetNetworksAsync(ct);
        if (IsRuntimeError(networksOutput))
            return FailRuntime(project, ComposeOperation.Down, networksOutput, [], serviceOutcomes);
        var existingNetworks = WslcResourceParser.ParseNetworks(networksOutput)
            .Select(network => network.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var networkCandidates = (project.Applied?.CreatedNetworks ?? [])
            .Concat([ComposeResourceNaming.DefaultNetwork(desired.ProjectName)])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var removedNetworks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var networkName in networkCandidates)
        {
            if (!existingNetworks.Contains(networkName))
                continue;
            var removeResult = await driver.RemoveNetworkAsync(networkName, ct);
            if (IsRuntimeError(removeResult))
                return FailRuntime(project, ComposeOperation.Down, removeResult, [], serviceOutcomes);
            removedNetworks.Add(networkName);
        }

        var preservedVolumes = (project.Applied?.CreatedVolumes ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var remainingNetworks = (project.Applied?.CreatedNetworks ?? [])
            .Where(network => !removedNetworks.Contains(network))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var now = timeProvider.GetUtcNow();
        var updatedApplied = new ComposeAppliedSnapshot
        {
            ConfigHash = desired.ConfigHash,
            Services = new Dictionary<string, ComposeAppliedServiceSnapshot>(StringComparer.Ordinal),
            CreatedNetworks = remainingNetworks,
            CreatedVolumes = preservedVolumes,
            AppliedAt = now
        };
        store.Save(project with { Applied = updatedApplied, UpdatedAt = now });

        return new ComposeApplyOutcome
        {
            ProjectName = desired.ProjectName,
            Operation = ComposeOperation.Down,
            Success = true,
            Services = serviceOutcomes,
            RetainedResources = preservedVolumes.Select(volume => $"volume:{volume}").ToList()
        };
    }

    private async Task<ComposeApplyOutcome> ApplyStopAsync(
        string projectName,
        string? reviewToken,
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
        var consumed = reviewStore.Consume(reviewToken ?? string.Empty, desired.ProjectName, desired.ConfigHash);
        if (!consumed.IsConsumed)
            return RefusalForConsumeStatus(projectName, ComposeOperation.Stop, consumed.Status);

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
                var stopResult = await driver.StopContainerAsync(entry.ContainerId, ct);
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
        var consumed = reviewStore.Consume(reviewToken ?? string.Empty, desired.ProjectName, desired.ConfigHash);
        if (!consumed.IsConsumed)
            return RefusalForConsumeStatus(projectName, ComposeOperation.Restart, consumed.Status);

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
                candidate.Labels is not null
                && candidate.Labels.TryGetValue(ComposeLabels.Project, out var owner)
                && string.Equals(owner, desired.ProjectName, StringComparison.Ordinal)
                && candidate.Labels.TryGetValue(ComposeLabels.Service, out var serviceLabel)
                && string.Equals(serviceLabel, service.Name, StringComparison.Ordinal));

            if (container is null)
            {
                var expectedName = service.ContainerName
                    ?? ComposeResourceNaming.DefaultContainer(desired.ProjectName, service.Name);
                container = containers.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name.TrimStart('/'), expectedName, StringComparison.Ordinal));
            }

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

        return new ComposeProjectStatus(desired.ProjectName, desired.ConfigHash, services);
    }

    private async Task<ComposeReconciliationPlan> BuildUpPlanAsync(ComposeProject project, CancellationToken ct)
    {
        var desired = project.Desired;
        if (desired.Services.Count > ComposeReconciliationPlanner.MaxPlanEntries)
        {
            return ComposeReconciliationPlanner.Build(new ComposePlanContext
            {
                Operation = ComposeOperation.Up,
                Desired = desired,
                Applied = project.Applied
            });
        }

        var containersOutput = await driver.GetContainersAsync(ct);
        if (IsRuntimeError(containersOutput))
        {
            return ComposeReconciliationPlanner.Build(new ComposePlanContext
            {
                Operation = ComposeOperation.Up,
                Desired = desired,
                Applied = project.Applied,
                InventoryError = containersOutput
            });
        }

        var containers = WslcContainerParser.ParseContainers(containersOutput);
        var identities = await ResolveImageIdentitiesAsync(desired, ct);
        return ComposeReconciliationPlanner.Build(new ComposePlanContext
        {
            Operation = ComposeOperation.Up,
            Desired = desired,
            Applied = project.Applied,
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
            ComposeReviewConsumeStatus.ConfigDrift => ComposeApplyOutcome.Refused(
                projectName,
                operation,
                "config_drift",
                "The Compose Project configuration changed after the review. Request a new Compatibility Review."),
            _ => ComposeApplyOutcome.Refused(
                projectName,
                operation,
                "invalid_token",
                "The review token is invalid or has already been used.")
        };

    private static ComposeAppliedServiceSnapshot BuildSnapshot(
        ComposeServiceConfig service,
        string? containerId,
        string? containerName,
        string projectConfigHash,
        IReadOnlyDictionary<string, ImageIdentityEvidence> identities,
        ComposeAppliedServiceSnapshot? previous,
        DateTimeOffset now)
    {
        var identity = identities.TryGetValue(service.Name, out var evidence)
            ? evidence.StableIdentity
            : null;
        if (string.IsNullOrEmpty(identity))
            identity = previous?.ImageIdentity;

        return new ComposeAppliedServiceSnapshot(
            service.Name,
            projectConfigHash,
            service.Image,
            containerId,
            containerName,
            now)
        {
            Fingerprint = ComposeConfigurationHasher.ComputeService(service),
            ImageIdentity = identity
        };
    }

    private static ContainerRunSpec BuildRunSpec(
        ComposeDesiredConfiguration desired,
        ComposeServiceConfig service,
        string networkName)
    {
        var volumes = service.Volumes.Select(volume =>
        {
            var source = volume.IsNamedVolume
                ? ComposeResourceNaming.Volume(desired.ProjectName, volume.Source)
                : volume.Source;
            return string.IsNullOrWhiteSpace(volume.Mode)
                ? $"{source}:{volume.Target}"
                : $"{source}:{volume.Target}:{volume.Mode}";
        }).ToList();

        var environment = service.Environment
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => $"{entry.Key}={entry.Value}")
            .ToList();

        return new ContainerRunSpec
        {
            Image = service.Image,
            Name = service.ContainerName ?? ComposeResourceNaming.DefaultContainer(desired.ProjectName, service.Name),
            Ports = service.Ports.ToList(),
            Volumes = volumes,
            Environment = environment,
            Network = networkName,
            Labels = ComposeLabels.ForContainer(desired.ProjectName, service.Name, desired.ConfigHash)
        };
    }

    private static bool HasImage(IReadOnlyList<ImageEntryData> images, string image)
    {
        if (images.Count == 0)
            return false;

        var reference = image;
        var digestIndex = reference.IndexOf('@');
        if (digestIndex > 0)
            reference = reference[..digestIndex];

        var slashIndex = reference.LastIndexOf('/');
        var colonIndex = reference.LastIndexOf(':');
        string repository;
        string tag;
        if (colonIndex > slashIndex)
        {
            repository = reference[..colonIndex];
            tag = reference[(colonIndex + 1)..];
        }
        else
        {
            repository = reference;
            tag = "latest";
        }

        return images.Any(entry =>
            string.Equals(entry.Repository, repository, StringComparison.OrdinalIgnoreCase)
            && string.Equals(entry.Tag, tag, StringComparison.OrdinalIgnoreCase));
    }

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

    private async Task<ComposeReview> CreateReviewAsync(ComposeProject project, CancellationToken ct)
    {
        var desired = project.Desired;
        var plan = await BuildUpPlanAsync(project, ct);
        var rows = new List<ComposeReviewRow>();
        var services = new List<ComposeServiceSummary>();

        foreach (var pair in desired.Services.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var service = pair.Value;
            var environmentNames = service.Environment.Keys
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
            services.Add(new ComposeServiceSummary(
                service.Name,
                service.Image,
                service.ContainerName,
                service.Ports.ToList(),
                environmentNames,
                service.Volumes.Count));

            if (!string.IsNullOrWhiteSpace(service.Image))
            {
                rows.Add(new ComposeReviewRow(
                    service.Name,
                    "image",
                    ComposeReviewOutcome.Supported,
                    $"Image '{service.Image}' will be used for this service."));
            }

            if (!string.IsNullOrWhiteSpace(service.ContainerName))
            {
                rows.Add(new ComposeReviewRow(
                    service.Name,
                    "container_name",
                    ComposeReviewOutcome.Supported,
                    $"Container name '{service.ContainerName}' will be honored."));
            }

            if (service.Ports.Count > 0)
            {
                rows.Add(new ComposeReviewRow(
                    service.Name,
                    "ports",
                    ComposeReviewOutcome.Supported,
                    $"{service.Ports.Count} published port(s) will be mapped."));
            }

            if (service.Volumes.Count > 0)
            {
                var namedVolumes = service.Volumes.Count(volume => volume.IsNamedVolume);
                rows.Add(new ComposeReviewRow(
                    service.Name,
                    "volumes",
                    ComposeReviewOutcome.Supported,
                    $"{service.Volumes.Count} volume mount(s) will be attached; {namedVolumes} project-owned named volume(s)."));
            }

            if (environmentNames.Count > 0)
            {
                rows.Add(new ComposeReviewRow(
                    service.Name,
                    "environment",
                    ComposeReviewOutcome.Supported,
                    $"{environmentNames.Count} environment variable(s) configured: {string.Join(", ", environmentNames)}."));
            }
        }

        rows.AddRange(desired.ReviewRows);
        foreach (var issue in plan.PreflightIssues)
        {
            if (string.Equals(issue.Code, ComposeReconciliationPlanner.BlockedConfigurationCode, StringComparison.Ordinal))
                continue;
            var setting = issue.Code switch
            {
                ComposeReconciliationPlanner.InstanceLimitExceededCode => "instances",
                ComposeReconciliationPlanner.ContainerNameConflictCode => "container_name",
                ComposeReconciliationPlanner.MissingImageCode => "image",
                ComposeReconciliationPlanner.RuntimeErrorCode => "inventory",
                _ => "preflight"
            };
            rows.Add(new ComposeReviewRow(
                issue.Service,
                setting,
                ComposeReviewOutcome.Blocked,
                issue.Message));
        }

        return reviewStore.Create(desired.ProjectName, desired.ConfigHash, rows, services, plan);
    }
}
