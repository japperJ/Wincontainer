using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime.Models;

namespace WinContainers.Runtime.Compose;

/// <summary>
/// Fresh evidence supplied to the single reconciliation planner used by review/preview and
/// execution. All values are normalized, value-free runtime observations.
/// </summary>
public sealed record ComposePlanContext
{
    public required ComposeOperation Operation { get; init; }
    public required ComposeDesiredConfiguration Desired { get; init; }

    /// <summary>
    /// All service names declared in the full Compose file, including inactive profiled
    /// services that are not part of the currently scoped Desired Configuration. These are
    /// preserved rather than treated as orphans during a partial-profile <c>up</c>.
    /// </summary>
    public IReadOnlySet<string>? DeclaredServiceNames { get; init; }
    public ComposeAppliedSnapshot? Applied { get; init; }
    public IReadOnlyList<ContainerCardData> Containers { get; init; } = [];
    public IReadOnlyDictionary<string, ImageIdentityEvidence> ImageIdentities { get; init; } =
        new Dictionary<string, ImageIdentityEvidence>(StringComparer.Ordinal);
    public string? InventoryError { get; init; }
    public int MaxInstances { get; init; } = ComposeReconciliationPlanner.MaxPlanEntries;
}

/// <summary>
/// The shared Compose reconciliation planner. Classification comes from normalized service
/// fingerprints, the Applied Snapshot, live inventory, and image identity evidence. The same
/// plan drives review preview and execution; no surface owns a second planner.
/// </summary>
public static class ComposeReconciliationPlanner
{
    public const int MaxPlanEntries = 1024;
    public const string InstanceLimitExceededCode = "instance_limit_exceeded";
    public const string BlockedConfigurationCode = "blocked_configuration";
    public const string ContainerNameConflictCode = "container_name_conflict";
    public const string PortConflictCode = "port_conflict";
    public const string MissingImageCode = "missing_image";
    public const string MissingDependencyCode = "missing_dependency";
    public const string DependencyCycleCode = "dependency_cycle";
    public const string AppliedContainerMissingCode = "applied_container_missing";
    public const string RuntimeErrorCode = "runtime_error";

    public static ComposeReconciliationPlan Build(ComposePlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(context.Desired);

        var desired = context.Desired;
        var issues = new List<ComposePreflightIssue>();
        var maxInstances = context.MaxInstances > 0 ? context.MaxInstances : MaxPlanEntries;

        if (!string.IsNullOrWhiteSpace(context.InventoryError))
        {
            issues.Add(new ComposePreflightIssue(
                string.Empty,
                RuntimeErrorCode,
                "Container inventory could not be read."));
        }

        List<ComposePlanEntry> entries = context.Operation switch
        {
            ComposeOperation.Up => BuildUpEntries(context, maxInstances, issues),
            ComposeOperation.Down => BuildDownEntries(context, maxInstances, issues),
            ComposeOperation.Stop => BuildStopEntries(context, maxInstances, issues),
            ComposeOperation.Restart => BuildRestartEntries(context, maxInstances, issues),
            ComposeOperation.Remove => BuildDownEntries(context, maxInstances, issues),
            _ => []
        };

        return new ComposeReconciliationPlan(
            desired.ProjectName,
            context.Operation,
            desired.ConfigHash,
            entries,
            issues);
    }

    private static List<ComposePlanEntry> BuildUpEntries(
        ComposePlanContext context,
        int maxInstances,
        List<ComposePreflightIssue> issues)
    {
        var desired = context.Desired;
        var applied = context.Applied;
        var desiredServices = desired.Services
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Value)
            .ToList();

        var orphanServices = CollectOrphanServices(context);
        var totalCount = desiredServices.Count + orphanServices.Count;
        if (totalCount > maxInstances)
        {
            issues.Add(new ComposePreflightIssue(
                string.Empty,
                InstanceLimitExceededCode,
                $"The plan would contain {totalCount} service instances, exceeding the maximum of {maxInstances}."));
            return [];
        }

        // Config blockers from the Compatibility Review fail closed for every affected service.
        var blockedReasons = new Dictionary<string, string>(StringComparer.Ordinal);
        var projectBlocked = false;
        foreach (var row in desired.ReviewRows.Where(row => row.Outcome == ComposeReviewOutcome.Blocked))
        {
            issues.Add(new ComposePreflightIssue(row.Service, BlockedConfigurationCode, row.Message));
            if (string.IsNullOrWhiteSpace(row.Service))
            {
                projectBlocked = true;
            }
            else
            {
                blockedReasons.TryAdd(row.Service, row.Message);
            }
        }

        var orderedServices = OrderByDependencies(desiredServices, issues, blockedReasons);

        // Duplicate desired container names are a whole-graph conflict.
        var desiredNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var service in orderedServices)
        {
            var intendedName = IntendedContainerName(desired.ProjectName, service);
            if (desiredNames.TryGetValue(intendedName, out var other))
            {
                var message = $"Container name '{intendedName}' is used by more than one service.";
                issues.Add(new ComposePreflightIssue(service.Name, ContainerNameConflictCode, message));
                blockedReasons.TryAdd(service.Name, message);
                blockedReasons.TryAdd(other, message);
            }
            else
            {
                desiredNames[intendedName] = service.Name;
            }
        }

        // Duplicate host port bindings are a whole-graph conflict so no service is recreated
        // or removed before the doomed binding is discovered mid-apply.
        var boundPorts = new List<(string Service, ComposePortBinding Binding, string Entry)>();
        foreach (var service in orderedServices)
        {
            foreach (var entry in service.Ports)
            {
                if (!ComposePortBinding.TryParse(entry, out var binding, out _) || binding is null)
                    continue;
                foreach (var existing in boundPorts)
                {
                    if (!binding.ConflictsWith(existing.Binding))
                        continue;
                    if (string.Equals(existing.Service, service.Name, StringComparison.Ordinal))
                        continue;
                    var message = $"Published host port '{FormatPublishedPort(binding)}' is bound by more than one service ('{existing.Service}' and '{service.Name}').";
                    issues.Add(new ComposePreflightIssue(service.Name, PortConflictCode, message));
                    blockedReasons.TryAdd(service.Name, message);
                    blockedReasons.TryAdd(existing.Service, message);
                }

                boundPorts.Add((service.Name, binding, entry));
            }
        }

        foreach (var service in orderedServices)
        {
            if (string.IsNullOrWhiteSpace(service.Image))
            {
                var message = "Service image is missing.";
                issues.Add(new ComposePreflightIssue(service.Name, MissingImageCode, message));
                blockedReasons.TryAdd(service.Name, message);
            }

            var intendedName = IntendedContainerName(desired.ProjectName, service);
            var collision = context.Containers.FirstOrDefault(container =>
                string.Equals(NormalizeContainerName(container.Name), intendedName, StringComparison.OrdinalIgnoreCase));
            if (collision is not null && !IsOwnedByService(collision, desired.ProjectName, service.Name))
            {
                var message = $"Container name '{intendedName}' is already used by a container not owned by this Compose Project.";
                issues.Add(new ComposePreflightIssue(service.Name, ContainerNameConflictCode, message));
                blockedReasons.TryAdd(service.Name, message);
            }
        }

        var entries = new List<ComposePlanEntry>();
        foreach (var service in orderedServices)
        {
            var appliedService = applied?.Services.GetValueOrDefault(service.Name);
            var existing = FindOwnedContainer(context, service.Name, appliedService, service.ContainerName);
            var intendedName = IntendedContainerName(desired.ProjectName, service);

            var hasBlockedReason = blockedReasons.TryGetValue(service.Name, out var blockedReason);
            if (projectBlocked || hasBlockedReason)
            {
                entries.Add(new ComposePlanEntry(
                    service.Name,
                    ComposeServiceAction.Blocked,
                    blockedReason ?? "The Compose Project has blocked settings.",
                    existing?.Id,
                    existing?.Name ?? intendedName,
                    service.Image));
                continue;
            }

            if (existing is null)
            {
                entries.Add(new ComposePlanEntry(
                    service.Name,
                    ComposeServiceAction.Create,
                    "Service container is missing.",
                    null,
                    intendedName,
                    service.Image));
                continue;
            }

            var identity = context.ImageIdentities.GetValueOrDefault(service.Name);
            var changeReason = DetectChange(context, service, appliedService, existing, identity);
            if (changeReason is not null)
            {
                entries.Add(new ComposePlanEntry(
                    service.Name,
                    ComposeServiceAction.Recreate,
                    changeReason,
                    existing.Id,
                    existing.Name,
                    service.Image));
                continue;
            }

            if (appliedService?.ConfigurationPending == true)
            {
                entries.Add(new ComposePlanEntry(
                    service.Name,
                    ComposeServiceAction.Configure,
                    "Post-start container configuration did not complete during the previous apply.",
                    existing.Id,
                    existing.Name,
                    service.Image));
                continue;
            }

            if (WslcContainerParser.IsRunningStatus(existing.Status))
            {
                entries.Add(new ComposePlanEntry(
                    service.Name,
                    ComposeServiceAction.Keep,
                    "Service matches the Applied Snapshot and is running.",
                    existing.Id,
                    existing.Name,
                    service.Image));
            }
            else
            {
                entries.Add(new ComposePlanEntry(
                    service.Name,
                    ComposeServiceAction.Start,
                    "Service matches the Applied Snapshot and is stopped.",
                    existing.Id,
                    existing.Name,
                    service.Image));
            }
        }

        foreach (var orphan in orphanServices)
        {
            var appliedService = applied?.Services.GetValueOrDefault(orphan);
            var existing = FindOwnedContainer(context, orphan, appliedService, containerName: null);
            entries.Add(new ComposePlanEntry(
                orphan,
                ComposeServiceAction.Remove,
                "Service is no longer part of Desired Configuration.",
                existing?.Id,
                existing?.Name ?? appliedService?.ContainerName,
                appliedService?.Image));
        }

        return entries;
    }

    private static List<ComposeServiceConfig> OrderByDependencies(
        IReadOnlyList<ComposeServiceConfig> services,
        List<ComposePreflightIssue> issues,
        Dictionary<string, string> blockedReasons)
    {
        var byName = services.ToDictionary(service => service.Name, StringComparer.Ordinal);
        var ordered = new List<ComposeServiceConfig>(services.Count);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var cycleReported = new HashSet<string>(StringComparer.Ordinal);

        void Visit(string serviceName)
        {
            if (visited.Contains(serviceName))
                return;
            if (!byName.TryGetValue(serviceName, out var service))
                return;
            if (!visiting.Add(serviceName))
            {
                var message = $"Service dependency cycle includes '{serviceName}'.";
                if (cycleReported.Add(serviceName))
                {
                    issues.Add(new ComposePreflightIssue(serviceName, DependencyCycleCode, message));
                    blockedReasons.TryAdd(serviceName, message);
                }

                return;
            }

            foreach (var dependency in service.DependsOn.Keys.OrderBy(name => name, StringComparer.Ordinal))
            {
                if (!byName.ContainsKey(dependency))
                {
                    var message = $"Service dependency '{dependency}' is not defined.";
                    issues.Add(new ComposePreflightIssue(service.Name, MissingDependencyCode, message));
                    blockedReasons.TryAdd(service.Name, message);
                    continue;
                }

                Visit(dependency);
            }

            visiting.Remove(serviceName);
            visited.Add(serviceName);
            ordered.Add(service);
        }

        foreach (var service in services.OrderBy(service => service.Name, StringComparer.Ordinal))
            Visit(service.Name);

        // A cycle can be discovered from a downstream node. Mark every member that still has a
        // cycle edge so no service in the cyclic component is accidentally applied.
        foreach (var service in services)
        {
            if (service.DependsOn.Keys.Any(dependency =>
                    byName.ContainsKey(dependency)
                    && HasDependencyPath(byName, dependency, service.Name)))
            {
                var message = "Service dependencies contain a cycle and cannot be started safely.";
                blockedReasons.TryAdd(service.Name, message);
                if (!issues.Any(issue => issue.Service == service.Name && issue.Code == DependencyCycleCode))
                    issues.Add(new ComposePreflightIssue(service.Name, DependencyCycleCode, message));
            }
        }

        return ordered;
    }

    private static bool HasDependencyPath(
        IReadOnlyDictionary<string, ComposeServiceConfig> services,
        string current,
        string target,
        HashSet<string>? seen = null)
    {
        if (string.Equals(current, target, StringComparison.Ordinal))
            return true;
        seen ??= new HashSet<string>(StringComparer.Ordinal);
        if (!seen.Add(current) || !services.TryGetValue(current, out var service))
            return false;
        return service.DependsOn.Keys.Any(dependency => HasDependencyPath(services, dependency, target, seen));
    }

    private static List<ComposePlanEntry> BuildDownEntries(
        ComposePlanContext context,
        int maxInstances,
        List<ComposePreflightIssue> issues)
    {
        var services = CollectCleanupServices(context);
        if (services.Count > maxInstances)
        {
            issues.Add(new ComposePreflightIssue(
                string.Empty,
                InstanceLimitExceededCode,
                $"The plan would contain {services.Count} service instances, exceeding the maximum of {maxInstances}."));
            return [];
        }

        var entries = new List<ComposePlanEntry>();
        foreach (var service in services)
        {
            var appliedService = context.Applied?.Services.GetValueOrDefault(service);
            var existing = FindOwnedContainer(context, service, appliedService, DeclaredContainerName(context.Desired, service));
            if (existing is null)
            {
                entries.Add(new ComposePlanEntry(
                    service,
                    ComposeServiceAction.Keep,
                    "Service container is already absent.",
                    null,
                    appliedService?.ContainerName,
                    appliedService?.Image));
                continue;
            }

            entries.Add(new ComposePlanEntry(
                service,
                ComposeServiceAction.Remove,
                "Service container will be removed.",
                existing.Id,
                existing.Name,
                existing.Image));
        }

        return entries;
    }

    private static List<ComposePlanEntry> BuildStopEntries(
        ComposePlanContext context,
        int maxInstances,
        List<ComposePreflightIssue> issues)
    {
        var services = CollectCleanupServices(context);
        if (services.Count > maxInstances)
        {
            issues.Add(new ComposePreflightIssue(
                string.Empty,
                InstanceLimitExceededCode,
                $"The plan would contain {services.Count} service instances, exceeding the maximum of {maxInstances}."));
            return [];
        }

        var entries = new List<ComposePlanEntry>();
        foreach (var service in services)
        {
            var appliedService = context.Applied?.Services.GetValueOrDefault(service);
            var existing = FindOwnedContainer(context, service, appliedService, DeclaredContainerName(context.Desired, service));
            if (existing is null)
            {
                entries.Add(new ComposePlanEntry(
                    service,
                    ComposeServiceAction.Keep,
                    "Service container is already absent.",
                    null,
                    appliedService?.ContainerName,
                    appliedService?.Image));
                continue;
            }

            if (WslcContainerParser.IsRunningStatus(existing.Status))
            {
                entries.Add(new ComposePlanEntry(
                    service,
                    ComposeServiceAction.Stop,
                    "Service container will be stopped.",
                    existing.Id,
                    existing.Name,
                    existing.Image));
            }
            else
            {
                entries.Add(new ComposePlanEntry(
                    service,
                    ComposeServiceAction.Keep,
                    "Service container is already stopped.",
                    existing.Id,
                    existing.Name,
                    existing.Image));
            }
        }

        return entries;
    }

    private static List<ComposePlanEntry> BuildRestartEntries(
        ComposePlanContext context,
        int maxInstances,
        List<ComposePreflightIssue> issues)
    {
        var applied = context.Applied;
        if (applied is null || applied.Services.Count == 0)
            return [];

        var appliedServices = applied.Services.Values
            .OrderBy(service => service.Service, StringComparer.Ordinal)
            .ToList();
        if (appliedServices.Count > maxInstances)
        {
            issues.Add(new ComposePreflightIssue(
                string.Empty,
                InstanceLimitExceededCode,
                $"The plan would contain {appliedServices.Count} service instances, exceeding the maximum of {maxInstances}."));
            return [];
        }

        var entries = new List<ComposePlanEntry>();
        foreach (var appliedService in appliedServices)
        {
            var existing = FindOwnedContainer(
                context,
                appliedService.Service,
                appliedService,
                appliedService.ContainerName ?? DeclaredContainerName(context.Desired, appliedService.Service));

            if (existing is null)
            {
                var message = "The Applied Snapshot container is missing.";
                issues.Add(new ComposePreflightIssue(appliedService.Service, AppliedContainerMissingCode, message));
                entries.Add(new ComposePlanEntry(
                    appliedService.Service,
                    ComposeServiceAction.Blocked,
                    message,
                    appliedService.ContainerId,
                    appliedService.ContainerName,
                    appliedService.Image));
                continue;
            }

            entries.Add(new ComposePlanEntry(
                appliedService.Service,
                ComposeServiceAction.Restart,
                "Restart uses the Applied Snapshot; pending Desired Configuration edits are not applied.",
                existing.Id,
                existing.Name,
                appliedService.Image));
        }

        return entries;
    }

    private static string? DetectChange(
        ComposePlanContext context,
        ComposeServiceConfig service,
        ComposeAppliedServiceSnapshot? appliedService,
        ContainerCardData existing,
        ImageIdentityEvidence? identity)
    {
        var desiredFingerprint = ComposeConfigurationHasher.ComputeService(service, context.Desired);
        if (appliedService is null)
        {
            var labelHash = existing.Labels?.GetValueOrDefault(ComposeLabels.ConfigHash);
            var imageMatches = IsUnknownImage(existing.Image)
                || string.Equals(existing.Image, service.Image, StringComparison.OrdinalIgnoreCase);
            return string.Equals(labelHash, context.Desired.ConfigHash, StringComparison.Ordinal) && imageMatches
                ? null
                : "Runtime container does not match Desired Configuration.";
        }

        if (!string.Equals(service.Image, appliedService.Image, StringComparison.Ordinal))
            return "Service image changed.";

        if (!string.IsNullOrEmpty(appliedService.Fingerprint))
        {
            if (!string.Equals(appliedService.Fingerprint, desiredFingerprint, StringComparison.Ordinal))
                return "Service configuration changed.";
        }
        else if (!string.Equals(appliedService.ConfigHash, context.Desired.ConfigHash, StringComparison.Ordinal))
        {
            return "Service configuration differs from the Applied Snapshot.";
        }

        if (!IsUnknownImage(existing.Image)
            && !string.Equals(existing.Image, service.Image, StringComparison.OrdinalIgnoreCase))
        {
            return "Runtime container image differs from Desired Configuration.";
        }

        var currentIdentity = identity?.StableIdentity;
        if (!string.IsNullOrEmpty(currentIdentity)
            && !string.IsNullOrEmpty(appliedService.ImageIdentity)
            && !string.Equals(currentIdentity, appliedService.ImageIdentity, StringComparison.Ordinal))
        {
            return "Service image identity changed.";
        }

        return null;
    }

    private static List<string> CollectOrphanServices(ComposePlanContext context)
    {
        var desiredNames = context.Desired.Services.Keys.ToHashSet(StringComparer.Ordinal);
        var declaredNames = context.DeclaredServiceNames?.ToHashSet(StringComparer.Ordinal);
        bool IsPreserved(string service) =>
            desiredNames.Contains(service)
            || (declaredNames is not null && declaredNames.Contains(service));

        var orphans = new HashSet<string>(StringComparer.Ordinal);
        if (context.Applied is not null)
        {
            foreach (var service in context.Applied.Services.Keys)
            {
                if (!IsPreserved(service))
                    orphans.Add(service);
            }
        }

        foreach (var container in context.Containers)
        {
            if (!IsOwnedByProject(container, context.Desired.ProjectName))
                continue;
            var service = ResolveServiceName(container);
            if (!string.IsNullOrWhiteSpace(service) && !IsPreserved(service))
                orphans.Add(service);
        }

        return orphans.OrderBy(service => service, StringComparer.Ordinal).ToList();
    }

    private static List<string> CollectCleanupServices(ComposePlanContext context)
    {
        var services = new HashSet<string>(StringComparer.Ordinal);
        foreach (var service in context.Desired.Services.Keys)
            services.Add(service);
        if (context.Applied is not null)
        {
            foreach (var service in context.Applied.Services.Keys)
                services.Add(service);
        }

        foreach (var container in context.Containers)
        {
            if (!IsOwnedByProject(container, context.Desired.ProjectName))
                continue;
            var service = ResolveServiceName(container);
            if (!string.IsNullOrWhiteSpace(service))
                services.Add(service);
        }

        return services.OrderBy(service => service, StringComparer.Ordinal).ToList();
    }

    private static ContainerCardData? FindOwnedContainer(
        ComposePlanContext context,
        string serviceName,
        ComposeAppliedServiceSnapshot? appliedService,
        string? containerName)
    {
        var project = context.Desired.ProjectName;
        var owned = context.Containers.Where(container => IsOwnedByProject(container, project)).ToList();

        var byLabel = owned.FirstOrDefault(container =>
            container.Labels is not null
            && container.Labels.TryGetValue(ComposeLabels.Service, out var label)
            && string.Equals(label, serviceName, StringComparison.Ordinal));
        if (byLabel is not null)
            return byLabel;

        if (appliedService?.ContainerId is { Length: > 0 } appliedId)
        {
            var byId = owned.FirstOrDefault(container =>
                string.Equals(container.Id, appliedId, StringComparison.Ordinal));
            if (byId is not null)
                return byId;
        }

        var expectedName = appliedService?.ContainerName ?? containerName;
        if (!string.IsNullOrWhiteSpace(expectedName))
        {
            var byName = owned.FirstOrDefault(container =>
                string.Equals(NormalizeContainerName(container.Name), expectedName, StringComparison.OrdinalIgnoreCase));
            if (byName is not null)
                return byName;
        }

        return null;
    }

    private static bool IsOwnedByProject(ContainerCardData container, string project) =>
        ComposeSharedHelpers.IsOwnedByProject(container, project);

    private static bool IsOwnedByService(ContainerCardData container, string project, string service) =>
        ComposeSharedHelpers.IsOwnedContainer(container, project, service);

    private static string FormatPublishedPort(ComposePortBinding binding) =>
        binding.PublishedStart == binding.PublishedEnd
            ? $"{binding.PublishedStart}/{binding.Protocol}"
            : $"{binding.PublishedStart}-{binding.PublishedEnd}/{binding.Protocol}";

    private static string ResolveServiceName(ContainerCardData container)
    {
        if (container.Labels is not null
            && container.Labels.TryGetValue(ComposeLabels.Service, out var service)
            && !string.IsNullOrWhiteSpace(service))
        {
            return service;
        }

        return NormalizeContainerName(container.Name);
    }

    private static string IntendedContainerName(string project, ComposeServiceConfig service) =>
        service.ContainerName ?? ComposeResourceNaming.DefaultContainer(project, service.Name);

    private static string? DeclaredContainerName(ComposeDesiredConfiguration desired, string serviceName) =>
        desired.Services.GetValueOrDefault(serviceName) is { } service
            ? IntendedContainerName(desired.ProjectName, service)
            : null;

    private static string NormalizeContainerName(string name) => name.TrimStart('/');

    private static bool IsUnknownImage(string? image) =>
        string.IsNullOrWhiteSpace(image)
        || string.Equals(image, "unknown", StringComparison.OrdinalIgnoreCase)
        || string.Equals(image, "(unknown)", StringComparison.OrdinalIgnoreCase);
}
