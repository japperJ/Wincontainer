using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime.Models;

namespace WinContainers.Runtime.Compose;

/// <summary>
/// Compose review/apply façade. Up applies the reviewed Desired Configuration; Stop, Down,
/// and Remove operate from durable ownership labels and stay available even when the saved
/// Desired Configuration is blocked or its source file can no longer be parsed.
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
        var desired = ParseRequest(request);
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

        var review = await CreateReviewAsync(project, Array.Empty<string>(), ct);
        var summary = new ComposeProjectSummary(
            desired.ProjectName,
            desired.SourcePath,
            desired.ConfigHash,
            desired.Services.Keys.OrderBy(name => name, StringComparer.Ordinal).ToList());
        return new ComposeImportResult(summary, review);
    }

    private static ComposeDesiredConfiguration ParseRequest(ComposeImportRequest request)
    {
        var options = new ComposeParseOptions
        {
            DefaultProjectName = request.Name,
            SourcePath = string.IsNullOrWhiteSpace(request.SourcePath) ? null : request.SourcePath,
            MergeFiles = request.MergeFiles,
            Environment = request.Environment
        };

        var files = request.Files.Count > 0 ? request.Files : request.ComposeFiles;
        if (files.Count > 0)
            return ComposeFileParser.ParseFiles(files, options);

        if (string.IsNullOrWhiteSpace(request.Yaml)
            && !string.IsNullOrWhiteSpace(request.SourcePath)
            && File.Exists(request.SourcePath))
        {
            return ComposeFileParser.ParseFile(request.SourcePath, options);
        }

        // Preserve the existing standalone-paste behavior and error message for empty YAML.
        if (string.IsNullOrWhiteSpace(request.Yaml))
            return ComposeFileParser.Parse(request.Yaml, options);

        return ComposeFileParser.Parse(request.Yaml, options);
    }

    public async Task<ComposeReview?> ReviewAsync(string projectName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var project = store.Get(projectName);
        return project is null ? null : await CreateReviewAsync(project, Array.Empty<string>(), ct);
    }

    public async Task<ComposeReview?> ReviewAsync(
        string projectName,
        IReadOnlyList<string> profiles,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var project = store.Get(projectName);
        return project is null ? null : await CreateReviewAsync(project, profiles, ct);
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
        return operation switch
        {
            ComposeOperation.Up => await ApplyUpAsync(projectName, reviewToken, profiles, ct),
            ComposeOperation.Down => await ApplyDownAsync(projectName, reviewToken, profiles, ct),
            ComposeOperation.Stop => await StopAsync(projectName, ct),
            ComposeOperation.Remove => await RemoveAsync(projectName, ct),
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

    public async Task<ComposeApplyOutcome> StopAsync(string projectName, CancellationToken ct = default)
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

            var stopResult = await driver.StopContainerAsync(container.Id, ct);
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

    public async Task<ComposeApplyOutcome> RemoveAsync(string projectName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var project = store.Get(projectName);
        var desired = project?.Desired;

        var containersOutput = await driver.GetContainersAsync(ct);
        if (IsRuntimeError(containersOutput))
            return FailRuntime(projectName, desired, ComposeOperation.Remove, containersOutput, [], []);
        var containers = WslcContainerParser.ParseContainers(containersOutput);

        var networksOutput = await driver.GetNetworksAsync(ct);
        if (IsRuntimeError(networksOutput))
            return FailRuntime(projectName, desired, ComposeOperation.Remove, networksOutput, [], []);
        var networks = WslcResourceParser.ParseNetworks(networksOutput);

        var volumesOutput = await driver.GetVolumesAsync(ct);
        if (IsRuntimeError(volumesOutput))
            return FailRuntime(projectName, desired, ComposeOperation.Remove, volumesOutput, [], []);
        var volumes = WslcResourceParser.ParseVolumes(volumesOutput);

        var externalNetworks = ExternalNetworkNames(desired);
        var externalVolumes = ExternalVolumeNames(desired);

        var ownedContainers = containers
            .Where(container => IsOwnedBy(container.Labels, projectName))
            .OrderBy(container => container.Name, StringComparer.Ordinal)
            .ToList();
        var ownedNetworks = networks
            .Where(network => IsOwnedBy(network.Labels, projectName, "network")
                && !externalNetworks.Contains(network.Name))
            .OrderBy(network => network.Name, StringComparer.Ordinal)
            .ToList();
        var ownedVolumes = volumes
            .Where(volume => IsOwnedBy(volume.Labels, projectName, "volume")
                && !externalVolumes.Contains(volume.Name))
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

        var serviceOutcomes = new List<ComposeServiceOutcome>();
        var removedServices = new HashSet<string>(StringComparer.Ordinal);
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
                return FailRuntime(projectName, desired, ComposeOperation.Remove, removeResult, [], serviceOutcomes);
            }

            removedServices.Add(serviceName);
            serviceOutcomes.Add(new ComposeServiceOutcome(serviceName, "removed", "removed", container.Id));
        }

        foreach (var network in ownedNetworks)
        {
            var removeResult = await driver.RemoveNetworkAsync(network.Name, ct);
            if (IsRuntimeError(removeResult))
            {
                return FailRuntime(
                    projectName,
                    desired,
                    ComposeOperation.Remove,
                    removeResult,
                    [],
                    serviceOutcomes,
                    retained: ownedNetworks.Select(entry => $"network:{entry.Name}")
                        .Concat(ownedVolumes.Select(entry => $"volume:{entry.Name}"))
                        .ToList());
            }
        }

        foreach (var volume in ownedVolumes)
        {
            var removeResult = await driver.RemoveVolumeAsync(volume.Name, ct);
            if (IsRuntimeError(removeResult))
            {
                return FailRuntime(
                    projectName,
                    desired,
                    ComposeOperation.Remove,
                    removeResult,
                    [],
                    serviceOutcomes,
                    retained: ownedVolumes.Select(entry => $"volume:{entry.Name}").ToList());
            }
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

    private async Task<ComposeApplyOutcome> ApplyDownAsync(
        string projectName,
        string? reviewToken,
        IReadOnlyList<string> profiles,
        CancellationToken ct)
    {
        var project = store.Get(projectName);
        var desired = project?.Desired;
        var blockedOrInvalid = desired is null
            || desired.Services.Count == 0
            || desired.ReviewRows.Any(row => row.Outcome == ComposeReviewOutcome.Blocked);
        if (project is not null && !blockedOrInvalid && !string.IsNullOrWhiteSpace(reviewToken))
        {
            var consumed = reviewStore.Consume(
                reviewToken,
                desired!.ProjectName,
                desired.ConfigHash,
                ComposeProfiles.NormalizeSelection(profiles));
            if (!consumed.IsConsumed)
                return RefusalForConsumeStatus(projectName, ComposeOperation.Down, consumed.Status);
        }

        var containersOutput = await driver.GetContainersAsync(ct);
        if (IsRuntimeError(containersOutput))
            return FailRuntime(projectName, desired, ComposeOperation.Down, containersOutput, [], []);
        var containers = WslcContainerParser.ParseContainers(containersOutput);

        var networksOutput = await driver.GetNetworksAsync(ct);
        if (IsRuntimeError(networksOutput))
            return FailRuntime(projectName, desired, ComposeOperation.Down, networksOutput, [], []);
        var networks = WslcResourceParser.ParseNetworks(networksOutput);

        var externalNetworks = ExternalNetworkNames(desired);
        var projectContainers = containers
            .Where(container => IsOwnedBy(container.Labels, projectName))
            .OrderBy(container => container.Name, StringComparer.Ordinal)
            .ToList();
        var ownedNetworks = networks
            .Where(network => IsOwnedBy(network.Labels, projectName, "network")
                && !externalNetworks.Contains(network.Name))
            .OrderBy(network => network.Name, StringComparer.Ordinal)
            .ToList();

        if (project is null && projectContainers.Count == 0 && ownedNetworks.Count == 0)
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                ComposeOperation.Down,
                "project_not_found",
                "Compose Project was not found.");
        }

        var serviceOutcomes = new List<ComposeServiceOutcome>();
        var removedByService = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var container in projectContainers)
        {
            var removeResult = await driver.RemoveContainerAsync(container.Id, force: true, ct);
            if (IsRuntimeError(removeResult))
            {
                serviceOutcomes.Add(new ComposeServiceOutcome(
                    ResolveServiceName(container),
                    "remove",
                    "failed",
                    container.Id,
                    ComposeRedaction.Redact(removeResult, desired)));
                return FailRuntime(projectName, desired, ComposeOperation.Down, removeResult, [], serviceOutcomes);
            }

            var serviceName = ResolveServiceName(container);
            removedByService[serviceName] = container.Id;
            serviceOutcomes.Add(new ComposeServiceOutcome(serviceName, "removed", "removed", container.Id));
        }

        if (desired is not null)
        {
            foreach (var serviceName in desired.Services.Keys.OrderBy(name => name, StringComparer.Ordinal))
            {
                if (!removedByService.ContainsKey(serviceName))
                    serviceOutcomes.Add(new ComposeServiceOutcome(serviceName, "remove", "missing"));
            }
        }

        var removedNetworks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var network in ownedNetworks)
        {
            var removeResult = await driver.RemoveNetworkAsync(network.Name, ct);
            if (IsRuntimeError(removeResult))
                return FailRuntime(projectName, desired, ComposeOperation.Down, removeResult, [], serviceOutcomes);
            removedNetworks.Add(network.Name);
        }

        var preservedVolumes = (project?.Applied?.CreatedVolumes ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (project is not null)
        {
            var remainingNetworks = (project.Applied?.CreatedNetworks ?? [])
                .Where(network => !removedNetworks.Contains(network))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var now = timeProvider.GetUtcNow();
            var updatedApplied = new ComposeAppliedSnapshot
            {
                ConfigHash = desired!.ConfigHash,
                Services = new Dictionary<string, ComposeAppliedServiceSnapshot>(StringComparer.Ordinal),
                CreatedNetworks = remainingNetworks,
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
            RetainedResources = preservedVolumes.Select(volume => $"volume:{volume}").ToList()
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

        var desired = project.Desired;
        var selectedProfiles = ComposeProfiles.NormalizeSelection(profiles);
        var consumed = reviewStore.Consume(
            reviewToken ?? string.Empty,
            desired.ProjectName,
            desired.ConfigHash,
            selectedProfiles);
        if (!consumed.IsConsumed)
            return RefusalForConsumeStatus(projectName, ComposeOperation.Up, consumed.Status);

        var activeServices = desired.Services.Values
            .Where(service => ComposeProfiles.IsServiceActive(service, selectedProfiles))
            .OrderBy(service => service.Name, StringComparer.Ordinal)
            .ToList();
        var activeServiceNames = activeServices
            .Select(service => service.Name)
            .ToHashSet(StringComparer.Ordinal);

        if (desired.ReviewRows.Any(row =>
                row.Outcome == ComposeReviewOutcome.Blocked
                && (string.IsNullOrEmpty(row.Service) || activeServiceNames.Contains(row.Service))))
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                ComposeOperation.Up,
                "blocked_configuration",
                "The Compose Project has blocked settings and cannot be applied.");
        }

        if (activeServices.Count == 0)
        {
            return new ComposeApplyOutcome
            {
                ProjectName = desired.ProjectName,
                Operation = ComposeOperation.Up,
                Success = true
            };
        }

        // Whole-graph preflight: any fixed container_name collision with an unowned container
        // blocks the apply before a single network, volume, or container is mutated.
        var containersOutput = await driver.GetContainersAsync(ct);
        if (IsRuntimeError(containersOutput))
            return FailRuntime(projectName, desired, ComposeOperation.Up, containersOutput, [], []);
        var containers = WslcContainerParser.ParseContainers(containersOutput);
        var conflict = FindContainerNameConflict(desired, containers);
        if (conflict is not null)
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                ComposeOperation.Up,
                "container_name_conflict",
                conflict);
        }

        var createdResources = new List<string>();
        var serviceOutcomes = new List<ComposeServiceOutcome>();
        var createdNetworkNames = new List<string>();
        var createdVolumeNames = new List<string>();

        var networksOutput = await driver.GetNetworksAsync(ct);
        if (IsRuntimeError(networksOutput))
            return FailRuntime(projectName, desired, ComposeOperation.Up, networksOutput, createdResources, serviceOutcomes);

        var existingNetworks = WslcResourceParser.ParseNetworks(networksOutput)
            .Select(network => network.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var requiredNetworkKeys = activeServices
            .Select(ServiceNetworkKey)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        foreach (var networkKey in requiredNetworkKeys)
        {
            if (desired.Networks.TryGetValue(networkKey, out var networkConfig) && networkConfig.External)
                continue;

            var networkName = ResolveNetworkName(desired, networkKey);
            if (existingNetworks.Contains(networkName))
                continue;

            var networkResult = await driver.CreateNetworkAsync(
                networkName,
                ComposeLabels.ForNetwork(desired.ProjectName),
                ct);
            if (IsRuntimeError(networkResult))
                return FailRuntime(projectName, desired, ComposeOperation.Up, networkResult, createdResources, serviceOutcomes);
            createdResources.Add($"network:{networkName}");
            createdNetworkNames.Add(networkName);
        }

        var volumesOutput = await driver.GetVolumesAsync(ct);
        if (IsRuntimeError(volumesOutput))
            return FailRuntime(projectName, desired, ComposeOperation.Up, volumesOutput, createdResources, serviceOutcomes);

        var existingVolumes = WslcResourceParser.ParseVolumes(volumesOutput)
            .Select(volume => volume.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var namedVolumeSources = activeServices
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

            var volumeResult = await driver.CreateVolumeAsync(
                volumeName,
                ComposeLabels.ForVolume(desired.ProjectName),
                ct);
            if (IsRuntimeError(volumeResult))
                return FailRuntime(projectName, desired, ComposeOperation.Up, volumeResult, createdResources, serviceOutcomes);
            createdResources.Add($"volume:{volumeName}");
            createdVolumeNames.Add(volumeName);
        }

        var imagesOutput = await driver.GetImagesAsync(ct);
        if (IsRuntimeError(imagesOutput))
            return FailRuntime(projectName, desired, ComposeOperation.Up, imagesOutput, createdResources, serviceOutcomes);
        var images = WslcContainerParser.ParseImages(imagesOutput);

        var now = timeProvider.GetUtcNow();
        var snapshots = new Dictionary<string, ComposeAppliedServiceSnapshot>(StringComparer.Ordinal);

        foreach (var service in activeServices)
        {
            var existing = containers.FirstOrDefault(container =>
                container.Labels is not null
                && container.Labels.TryGetValue(ComposeLabels.Project, out var owner)
                && string.Equals(owner, desired.ProjectName, StringComparison.Ordinal)
                && container.Labels.TryGetValue(ComposeLabels.Service, out var serviceLabel)
                && string.Equals(serviceLabel, service.Name, StringComparison.Ordinal));

            if (existing is not null)
            {
                var state = WslcContainerParser.IsRunningStatus(existing.Status) ? "running" : "stopped";
                serviceOutcomes.Add(new ComposeServiceOutcome(service.Name, "kept", state, existing.Id));
                snapshots[service.Name] = new ComposeAppliedServiceSnapshot(
                    service.Name,
                    desired.ConfigHash,
                    service.Image,
                    existing.Id,
                    existing.Name,
                    now);
                continue;
            }

            if (string.IsNullOrWhiteSpace(service.Image))
            {
                serviceOutcomes.Add(new ComposeServiceOutcome(
                    service.Name,
                    "create",
                    "failed",
                    null,
                    "Service image is missing."));
                return FailRuntime(
                    projectName,
                    desired,
                    ComposeOperation.Up,
                    "Service image is missing.",
                    createdResources,
                    serviceOutcomes);
            }

            if (!HasImage(images, service.Image))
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
                    return FailRuntime(projectName, desired, ComposeOperation.Up, pullResult, createdResources, serviceOutcomes);
                }
            }

            var spec = BuildRunSpec(desired, service);
            var runResult = await driver.RunContainerAsync(spec, ct);
            if (IsRuntimeError(runResult))
            {
                serviceOutcomes.Add(new ComposeServiceOutcome(
                    service.Name,
                    "create",
                    "failed",
                    null,
                    ComposeRedaction.Redact(runResult, desired)));
                return FailRuntime(projectName, desired, ComposeOperation.Up, runResult, createdResources, serviceOutcomes);
            }

            var containerId = string.IsNullOrWhiteSpace(runResult) ? null : runResult.Trim();
            serviceOutcomes.Add(new ComposeServiceOutcome(service.Name, "created", "created", containerId));
            createdResources.Add($"container:{spec.Name}");
            snapshots[service.Name] = new ComposeAppliedServiceSnapshot(
                service.Name,
                desired.ConfigHash,
                service.Image,
                containerId,
                spec.Name,
                now);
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

    private static ContainerRunSpec BuildRunSpec(
        ComposeDesiredConfiguration desired,
        ComposeServiceConfig service)
    {
        var volumes = service.Volumes.Select(volume =>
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

        return new ContainerRunSpec
        {
            Image = service.Image,
            Name = EffectiveContainerName(desired.ProjectName, service),
            Ports = service.Ports.ToList(),
            Volumes = volumes,
            Environment = environment,
            Network = ResolveServiceNetworkName(desired, service),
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

    private async Task<ComposeReview> CreateReviewAsync(
        ComposeProject project,
        IReadOnlyList<string> profiles,
        CancellationToken ct)
    {
        var desired = project.Desired;
        var selectedProfiles = ComposeProfiles.NormalizeSelection(profiles);
        var rows = new List<ComposeReviewRow>();
        var services = new List<ComposeServiceSummary>();
        var activeServiceNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var pair in desired.Services.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var service = pair.Value;
            if (!ComposeProfiles.IsServiceActive(service, selectedProfiles))
            {
                rows.Add(new ComposeReviewRow(
                    service.Name,
                    "profiles",
                    ComposeReviewOutcome.Ignored,
                    $"Service is inactive because none of its profiles are selected: {string.Join(", ", service.Profiles)}."));
                continue;
            }

            activeServiceNames.Add(service.Name);
            var environmentNames = service.Environment.Keys
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
            services.Add(new ComposeServiceSummary(
                service.Name,
                service.Image,
                service.ContainerName,
                service.Ports.ToList(),
                environmentNames,
                service.Volumes.Count)
            {
                Profiles = service.Profiles.ToList()
            });

            if (service.Profiles.Count > 0)
            {
                rows.Add(new ComposeReviewRow(
                    service.Name,
                    "profiles",
                    ComposeReviewOutcome.Supported,
                    $"Service is active for the selected profiles: {string.Join(", ", service.Profiles)}."));
            }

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
                var externalVolumes = service.Volumes.Count(volume =>
                    volume.IsNamedVolume
                    && desired.Volumes.TryGetValue(volume.Source, out var config)
                    && config.External);
                var projectOwnedVolumes = namedVolumes - externalVolumes;
                rows.Add(new ComposeReviewRow(
                    service.Name,
                    "volumes",
                    ComposeReviewOutcome.Supported,
                    $"{service.Volumes.Count} volume mount(s) will be attached; {projectOwnedVolumes} project-owned named volume(s), {externalVolumes} external named volume(s)."));
            }

            if (service.Networks.Count > 0)
            {
                rows.Add(new ComposeReviewRow(
                    service.Name,
                    "networks",
                    ComposeReviewOutcome.Supported,
                    $"{service.Networks.Count} network membership(s) will be applied."));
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

        foreach (var network in desired.Networks.Values
                     .Where(network => network.External)
                     .OrderBy(network => network.Name, StringComparer.Ordinal))
        {
            rows.Add(new ComposeReviewRow(
                string.Empty,
                "networks",
                ComposeReviewOutcome.Supported,
                $"External network '{network.RuntimeName}' is referenced by its declared name and is never created or removed."));
        }

        foreach (var volume in desired.Volumes.Values
                     .Where(volume => volume.External)
                     .OrderBy(volume => volume.Name, StringComparer.Ordinal))
        {
            rows.Add(new ComposeReviewRow(
                string.Empty,
                "volumes",
                ComposeReviewOutcome.Supported,
                $"External volume '{volume.RuntimeName}' is referenced by its declared name and is never created or removed."));
        }

        rows.AddRange(desired.ReviewRows.Where(row =>
            string.IsNullOrEmpty(row.Service) || activeServiceNames.Contains(row.Service)));

        var containersOutput = await driver.GetContainersAsync(ct);
        if (IsRuntimeError(containersOutput))
        {
            rows.Add(new ComposeReviewRow(
                string.Empty,
                "preflight",
                ComposeReviewOutcome.Blocked,
                "Runtime container inventory could not be read; apply is blocked until the runtime is available."));
        }
        else
        {
            var containers = WslcContainerParser.ParseContainers(containersOutput);
            rows.AddRange(BuildPreflightRows(desired, containers));
        }

        return reviewStore.Create(desired.ProjectName, desired.ConfigHash, rows, services, selectedProfiles);
    }

    private static IEnumerable<ComposeReviewRow> BuildPreflightRows(
        ComposeDesiredConfiguration desired,
        IReadOnlyList<ContainerCardData> containers)
    {
        var duplicateNames = desired.Services.Values
            .GroupBy(service => EffectiveContainerName(desired.ProjectName, service), StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var service in desired.Services.Values.OrderBy(service => service.Name, StringComparer.Ordinal))
        {
            var containerName = EffectiveContainerName(desired.ProjectName, service);
            if (duplicateNames.Contains(containerName))
            {
                yield return new ComposeReviewRow(
                    service.Name,
                    "container_name",
                    ComposeReviewOutcome.Blocked,
                    $"Container name '{containerName}' is declared by more than one service in this Compose Project.");
                continue;
            }

            var existing = containers.FirstOrDefault(container =>
                string.Equals(container.Name.TrimStart('/'), containerName, StringComparison.Ordinal));
            if (existing is null)
                continue;

            if (!IsOwnedBy(existing.Labels, desired.ProjectName))
            {
                yield return new ComposeReviewRow(
                    service.Name,
                    "container_name",
                    ComposeReviewOutcome.Blocked,
                    $"Container name '{containerName}' is already used by a container not owned by this Compose Project.");
                continue;
            }

            if (existing.Labels is not null
                && existing.Labels.TryGetValue(ComposeLabels.Service, out var existingService)
                && !string.Equals(existingService, service.Name, StringComparison.Ordinal))
            {
                yield return new ComposeReviewRow(
                    service.Name,
                    "container_name",
                    ComposeReviewOutcome.Blocked,
                    $"Container name '{containerName}' is already used by another service in this Compose Project.");
            }
        }
    }

    private static string? FindContainerNameConflict(
        ComposeDesiredConfiguration desired,
        IReadOnlyList<ContainerCardData> containers)
    {
        var row = BuildPreflightRows(desired, containers)
            .FirstOrDefault(candidate => candidate.Outcome == ComposeReviewOutcome.Blocked);
        return row?.Message;
    }

    private static string EffectiveContainerName(string projectName, ComposeServiceConfig service) =>
        service.ContainerName ?? ComposeResourceNaming.DefaultContainer(projectName, service.Name);

    private static string ServiceNetworkKey(ComposeServiceConfig service) =>
        service.Networks.Count == 0
            ? ComposeResourceNaming.DefaultNetworkKey
            : service.Networks.Keys.OrderBy(key => key, StringComparer.Ordinal).First();

    private static string ResolveServiceNetworkName(ComposeDesiredConfiguration desired, ComposeServiceConfig service) =>
        ResolveNetworkName(desired, ServiceNetworkKey(service));

    private static string ResolveNetworkName(ComposeDesiredConfiguration desired, string networkKey)
    {
        if (desired.Networks.TryGetValue(networkKey, out var config))
            return ComposeResourceNaming.Network(desired.ProjectName, config);
        return string.Equals(networkKey, ComposeResourceNaming.DefaultNetworkKey, StringComparison.Ordinal)
            ? ComposeResourceNaming.DefaultNetwork(desired.ProjectName)
            : ComposeResourceNaming.Network(desired.ProjectName, networkKey);
    }

    private static string ResolveVolumeName(ComposeDesiredConfiguration desired, string source) =>
        desired.Volumes.TryGetValue(source, out var config)
            ? ComposeResourceNaming.Volume(desired.ProjectName, config)
            : ComposeResourceNaming.Volume(desired.ProjectName, source);

    private static HashSet<string> ExternalNetworkNames(ComposeDesiredConfiguration? desired) =>
        desired is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : desired.Networks.Values
                .Where(network => network.External)
                .Select(network => network.RuntimeName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> ExternalVolumeNames(ComposeDesiredConfiguration? desired) =>
        desired is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : desired.Volumes.Values
                .Where(volume => volume.External)
                .Select(volume => volume.RuntimeName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool IsOwnedBy(
        IReadOnlyDictionary<string, string>? labels,
        string projectName,
        string? resourceType = null)
    {
        if (labels is null)
            return false;
        if (!labels.TryGetValue(ComposeLabels.Project, out var owner)
            || !string.Equals(owner, projectName, StringComparison.Ordinal))
        {
            return false;
        }

        if (!labels.TryGetValue(ComposeLabels.Managed, out var managed)
            || !string.Equals(managed, ComposeLabels.ManagedValue, StringComparison.Ordinal))
        {
            return false;
        }

        if (resourceType is not null
            && labels.TryGetValue(ComposeLabels.Resource, out var resource)
            && !string.Equals(resource, resourceType, StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }
}
