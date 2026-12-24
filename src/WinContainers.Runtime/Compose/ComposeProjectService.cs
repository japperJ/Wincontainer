using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime.Models;

namespace WinContainers.Runtime.Compose;

/// <summary>
/// Compose review/apply façade. Reviews are read-only and value-free, bound to project-scoped,
/// single-use, expiring tokens. Apply consumes the token atomically, re-plans against fresh
/// capability, inventory, config, and image evidence, and rejects drift before any mutation.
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

        var review = await CreateReviewAsync(desired, ct);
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
        return project is null ? null : await CreateReviewAsync(project.Desired, ct);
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
        var inventory = await CollectInventoryAsync(ct);
        var consumed = reviewStore.Consume(
            reviewToken ?? string.Empty,
            desired.ProjectName,
            desired.ConfigHash,
            inventory.InventoryFingerprint,
            inventory.ImageFingerprint);
        if (!consumed.IsConsumed)
            return RefusalForConsumeStatus(projectName, ComposeOperation.Down, consumed.Status);

        var serviceOutcomes = new List<ComposeServiceOutcome>();
        if (!inventory.ContainersAvailable || !inventory.NetworksAvailable)
        {
            return FailRuntime(project, ComposeOperation.Down, inventory.ErrorOutput, [], serviceOutcomes);
        }

        var projectContainers = inventory.Containers.Where(container =>
            container.Labels is not null
            && container.Labels.TryGetValue(ComposeLabels.Project, out var owner)
            && string.Equals(owner, desired.ProjectName, StringComparison.Ordinal)).ToList();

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
                return FailRuntime(project, ComposeOperation.Down, removeResult, [], serviceOutcomes);
            }

            var serviceName = ResolveServiceName(container);
            removedByService[serviceName] = container.Id;
            serviceOutcomes.Add(new ComposeServiceOutcome(serviceName, "removed", "removed", container.Id));
        }

        foreach (var serviceName in desired.Services.Keys.OrderBy(name => name, StringComparer.Ordinal))
        {
            if (!removedByService.ContainsKey(serviceName))
                serviceOutcomes.Add(new ComposeServiceOutcome(serviceName, "remove", "missing"));
        }

        var existingNetworks = inventory.Networks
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
        var inventory = await CollectInventoryAsync(ct);
        var capabilities = await ProbeCapabilitiesSafeAsync(ct);
        var consumed = reviewStore.Consume(
            reviewToken ?? string.Empty,
            desired.ProjectName,
            desired.ConfigHash,
            inventory.InventoryFingerprint,
            inventory.ImageFingerprint);
        if (!consumed.IsConsumed)
            return RefusalForConsumeStatus(projectName, ComposeOperation.Up, consumed.Status);

        // Re-plan against fresh capability and inventory evidence before any mutation.
        var freshPlan = ComposeReviewPlanner.Build(desired, capabilities, inventory);
        if (freshPlan.HasBlockers)
        {
            return ComposeApplyOutcome.Refused(
                projectName,
                ComposeOperation.Up,
                "blocked_configuration",
                "The Compose Project has blocked settings and cannot be applied.");
        }

        var createdResources = new List<string>();
        var serviceOutcomes = new List<ComposeServiceOutcome>();
        var createdNetworkNames = new List<string>();
        var createdVolumeNames = new List<string>();

        var existingNetworks = inventory.Networks
            .Select(network => network.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var networkName = ComposeResourceNaming.DefaultNetwork(desired.ProjectName);
        if (!existingNetworks.Contains(networkName))
        {
            var networkResult = capabilities.Supports(WslcCapabilityNames.NetworkLabels)
                ? await driver.CreateNetworkAsync(
                    networkName,
                    ComposeLabels.ForNetwork(desired.ProjectName),
                    ct)
                : await driver.CreateNetworkAsync(networkName, ct);
            if (IsRuntimeError(networkResult))
                return FailRuntime(project, ComposeOperation.Up, networkResult, createdResources, serviceOutcomes);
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
            var volumeName = ComposeResourceNaming.Volume(desired.ProjectName, source);
            if (existingVolumes.Contains(volumeName))
                continue;

            var volumeResult = capabilities.Supports(WslcCapabilityNames.VolumeLabels)
                ? await driver.CreateVolumeAsync(
                    volumeName,
                    ComposeLabels.ForVolume(desired.ProjectName),
                    ct)
                : await driver.CreateVolumeAsync(volumeName, ct);
            if (IsRuntimeError(volumeResult))
                return FailRuntime(project, ComposeOperation.Up, volumeResult, createdResources, serviceOutcomes);
            createdResources.Add($"volume:{volumeName}");
            createdVolumeNames.Add(volumeName);
        }

        var images = inventory.Images;
        var containers = inventory.Containers;
        var now = timeProvider.GetUtcNow();
        var snapshots = new Dictionary<string, ComposeAppliedServiceSnapshot>(StringComparer.Ordinal);

        foreach (var pair in desired.Services.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var service = pair.Value;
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
                    project,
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
                    return FailRuntime(project, ComposeOperation.Up, pullResult, createdResources, serviceOutcomes);
                }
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
            ComposeReviewConsumeStatus.InventoryDrift => ComposeApplyOutcome.Refused(
                projectName,
                operation,
                "inventory_drift",
                "Runtime inventory changed after the review. Request a new Compatibility Review."),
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

    private async Task<ComposeReview> CreateReviewAsync(
        ComposeDesiredConfiguration desired,
        CancellationToken ct)
    {
        var capabilities = await ProbeCapabilitiesSafeAsync(ct);
        var inventory = await CollectInventoryAsync(ct);
        var plan = ComposeReviewPlanner.Build(desired, capabilities, inventory);
        return reviewStore.Create(new ComposeReviewCreateRequest(
            desired.ProjectName,
            desired.ConfigHash,
            plan.Rows,
            plan.Services,
            plan.Engine,
            plan.Inventory,
            inventory.InventoryFingerprint,
            inventory.ImageFingerprint));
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

        var containers = containersCall.Available
            ? WslcContainerParser.ParseContainers(containersCall.Output)
            : [];
        var volumes = volumesCall.Available
            ? WslcResourceParser.ParseVolumes(volumesCall.Output)
            : [];
        var networks = networksCall.Available
            ? WslcResourceParser.ParseNetworks(networksCall.Output)
            : [];
        var images = imagesCall.Available
            ? WslcContainerParser.ParseImages(imagesCall.Output)
            : [];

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
