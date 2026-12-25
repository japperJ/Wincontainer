using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime.Models;

namespace WinContainers.Runtime.Compose;

internal sealed record ComposeInventorySnapshot(
    IReadOnlyList<ContainerCardData> Containers,
    IReadOnlyList<ResourceEntryData> Volumes,
    IReadOnlyList<ResourceEntryData> Networks,
    IReadOnlyList<ImageEntryData> Images,
    bool ContainersAvailable,
    bool VolumesAvailable,
    bool NetworksAvailable,
    bool ImagesAvailable,
    string ErrorOutput,
    string InventoryFingerprint,
    string ImageFingerprint)
{
    public bool Available => ContainersAvailable && VolumesAvailable && NetworksAvailable && ImagesAvailable;
}

internal sealed record ComposeReviewPlan(
    IReadOnlyList<ComposeReviewRow> Rows,
    IReadOnlyList<ComposeServiceSummary> Services,
    ComposeEngineEvidence Engine,
    ComposeInventoryEvidence Inventory,
    bool HasBlockers);

internal static class ComposeReviewPlanner
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static ComposeInventorySnapshot EmptySnapshot() => new(
        [], [], [], [],
        true, true, true, true,
        string.Empty,
        ComputeFingerprint(new
        {
            containersAvailable = true,
            containers = Array.Empty<object>(),
            volumesAvailable = true,
            volumes = Array.Empty<string>(),
            networksAvailable = true,
            networks = Array.Empty<string>()
        }),
        ComputeFingerprint(new
        {
            imagesAvailable = true,
            images = Array.Empty<object>()
        }));

    public static ComposeInventorySnapshot CreateSnapshot(
        IReadOnlyList<ContainerCardData> containers,
        IReadOnlyList<ResourceEntryData> volumes,
        IReadOnlyList<ResourceEntryData> networks,
        IReadOnlyList<ImageEntryData> images,
        bool containersAvailable,
        bool volumesAvailable,
        bool networksAvailable,
        bool imagesAvailable,
        string errorOutput)
    {
        var inventoryFingerprint = ComputeFingerprint(new
        {
            containersAvailable,
            containers = containers
                .OrderBy(container => container.Id, StringComparer.Ordinal)
                .ThenBy(container => container.Name, StringComparer.Ordinal)
                .Select(container => new
                {
                    id = container.Id,
                    name = container.Name,
                    image = container.Image,
                    status = NormalizeContainerStatus(container.Status),
                    labels = (container.Labels ?? new Dictionary<string, string>())
                        .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                        .Select(pair => new { key = pair.Key, value = pair.Value })
                }),
            volumesAvailable,
            volumes = volumes.Select(volume => volume.Name).OrderBy(name => name, StringComparer.Ordinal),
            networksAvailable,
            networks = networks.Select(network => network.Name).OrderBy(name => name, StringComparer.Ordinal)
        });
        var imageFingerprint = ComputeFingerprint(new
        {
            imagesAvailable,
            images = images
                .OrderBy(image => image.Repository, StringComparer.Ordinal)
                .ThenBy(image => image.Tag, StringComparer.Ordinal)
                .ThenBy(image => image.ID, StringComparer.Ordinal)
                .Select(image => new
                {
                    repository = image.Repository,
                    tag = image.Tag,
                    id = image.ID
                })
        });

        return new ComposeInventorySnapshot(
            containers,
            volumes,
            networks,
            images,
            containersAvailable,
            volumesAvailable,
            networksAvailable,
            imagesAvailable,
            errorOutput,
            inventoryFingerprint,
            imageFingerprint);
    }

    public static ComposeReviewPlan Build(
        ComposeDesiredConfiguration desired,
        WslcCapabilities capabilities,
        ComposeInventorySnapshot inventory,
        IReadOnlyCollection<string>? profiles = null)
    {
        var rows = new List<ComposeReviewRow>();
        var services = new List<ComposeServiceSummary>();
        var selectedProfiles = ComposeProfiles.NormalizeSelection(profiles);

        var engineEvidence = new ComposeEngineEvidence(
            string.IsNullOrWhiteSpace(capabilities.Version) ? "unknown" : capabilities.Version,
            capabilities.MeetsMinimumVersion,
            capabilities.ProbeSucceeded,
            capabilities.SupportedCapabilities.ToList(),
            capabilities.MissingCapabilities.ToList());
        var inventoryEvidence = new ComposeInventoryEvidence(
            inventory.Containers.Count,
            inventory.Volumes.Count,
            inventory.Networks.Count,
            inventory.Images.Count,
            inventory.Available);

        AddEngineRows(rows, capabilities);
        AddInventoryRow(rows, inventory);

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
                Profiles = service.Profiles.ToList(),
                BuildArgumentNames = service.Build?.ArgumentNames ?? []
            });

            if (service.Profiles.Count > 0)
            {
                rows.Add(new ComposeReviewRow(
                    service.Name,
                    "profiles",
                    ComposeReviewOutcome.Supported,
                    $"Service is active for the selected profiles: {string.Join(", ", service.Profiles)}."));
            }

            AddBuildRow(rows, desired, service, capabilities);
            AddImageRow(rows, desired, service, inventory);
            AddContainerNameRow(rows, desired, service, capabilities, inventory);
            AddPortsRow(rows, service, capabilities);
            AddVolumesRow(rows, desired, service, capabilities, inventory);
            AddEnvironmentRow(rows, service, capabilities, environmentNames);
            AddNetworkRow(rows, desired, service, capabilities, inventory);
            AddProjectionRows(rows, service, capabilities);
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

        foreach (var diagnostic in desired.ReviewRows.Where(row =>
                     string.IsNullOrEmpty(row.Service)
                     || services.Any(service => string.Equals(service.Service, row.Service, StringComparison.Ordinal))))
        {
            // Parser-level Supported build rows describe configuration only; the planner's build
            // row adds live ImageBuild capability evidence for the same service.
            if (!string.IsNullOrEmpty(diagnostic.Service)
                && diagnostic.Setting == "build"
                && diagnostic.Outcome == ComposeReviewOutcome.Supported
                && desired.Services.TryGetValue(diagnostic.Service, out var diagnosticService)
                && diagnosticService.Build is not null
                && rows.Any(row => row.Service == diagnostic.Service && row.Setting == "build"))
            {
                continue;
            }

            rows.Add(diagnostic with
            {
                Message = ComposeRedaction.Redact(diagnostic.Message, desired)
            });
        }

        var redactedRows = rows
            .Select(row => row with { Message = ComposeRedaction.Redact(row.Message, desired) })
            .ToList();

        return new ComposeReviewPlan(
            redactedRows,
            services,
            engineEvidence,
            inventoryEvidence,
            redactedRows.Any(row => row.Outcome == ComposeReviewOutcome.Blocked));
    }

    private static void AddEngineRows(List<ComposeReviewRow> rows, WslcCapabilities capabilities)
    {
        if (!capabilities.ProbeSucceeded)
        {
            rows.Add(new ComposeReviewRow(
                string.Empty,
                "engine",
                ComposeReviewOutcome.Blocked,
                "The installed wslc runtime could not be probed. Run 'wsl --update' and retry."));
            return;
        }

        if (!capabilities.MeetsMinimumVersion)
        {
            var message = capabilities.ParsedVersion is null
                ? $"The installed WSL version could not be determined. WSL {WslVersionParser.MinimumVersion} or newer is required; run 'wsl --update'."
                : $"Installed WSL/WSLC version {capabilities.Version} is below the required {WslVersionParser.MinimumVersion}. Run 'wsl --update'.";
            rows.Add(new ComposeReviewRow(
                string.Empty,
                "engine",
                ComposeReviewOutcome.Blocked,
                message));
            return;
        }

        var supportedMessage = $"Installed wslc {capabilities.Version} meets the WSL {WslVersionParser.MinimumVersion} prerequisite.";
        if (capabilities.MissingCapabilities.Count > 0)
        {
            supportedMessage +=
                $" {capabilities.MissingCapabilities.Count} optional engine feature(s) are unavailable: {string.Join(", ", capabilities.MissingCapabilities)}.";
        }

        rows.Add(new ComposeReviewRow(
            string.Empty,
            "engine",
            ComposeReviewOutcome.Supported,
            supportedMessage));

        if (!capabilities.Supports(WslcCapabilityNames.Labels))
        {
            rows.Add(new ComposeReviewRow(
                string.Empty,
                "labels",
                ComposeReviewOutcome.Blocked,
                "The installed wslc runtime does not support container labels required for project ownership."));
        }
    }

    private static void AddInventoryRow(List<ComposeReviewRow> rows, ComposeInventorySnapshot inventory)
    {
        if (!inventory.Available)
        {
            rows.Add(new ComposeReviewRow(
                string.Empty,
                "inventory",
                ComposeReviewOutcome.Blocked,
                "Runtime inventory could not be read completely; no changes can be planned safely."));
            return;
        }

        rows.Add(new ComposeReviewRow(
            string.Empty,
            "inventory",
            ComposeReviewOutcome.Supported,
            $"Runtime inventory inspected: {inventory.Containers.Count} container(s), {inventory.Volumes.Count} volume(s), {inventory.Networks.Count} network(s), {inventory.Images.Count} image(s)."));
    }

    private static void AddBuildRow(
        List<ComposeReviewRow> rows,
        ComposeDesiredConfiguration desired,
        ComposeServiceConfig service,
        WslcCapabilities capabilities)
    {
        var build = service.Build;
        if (build is null)
            return;

        // Parser diagnostics already recorded a Blocked build row (unsupported keys or invalid
        // paths); review copies those rows rather than adding a duplicate capability row.
        if (desired.ReviewRows.Any(row =>
                row.Service == service.Name
                && row.Setting == "build"
                && row.Outcome == ComposeReviewOutcome.Blocked))
        {
            return;
        }

        var pathIssues = ValidateBuildPaths(service);
        if (pathIssues.Count > 0)
        {
            foreach (var issue in pathIssues)
            {
                rows.Add(new ComposeReviewRow(
                    service.Name,
                    issue.Setting,
                    ComposeReviewOutcome.Blocked,
                    issue.Message));
            }

            rows.Add(new ComposeReviewRow(
                service.Name,
                "build",
                ComposeReviewOutcome.Blocked,
                "Service build configuration has invalid paths that must be resolved before apply."));
            return;
        }

        if (!capabilities.Supports(WslcCapabilityNames.ImageBuild))
        {
            rows.Add(new ComposeReviewRow(
                service.Name,
                "build",
                ComposeReviewOutcome.Blocked,
                "Dockerfile builds require engine support for --file, --tag, --build-arg, --target, --label, --no-cache, and --pull; the installed wslc runtime does not report image_build support."));
            return;
        }

        var image = string.IsNullOrWhiteSpace(service.Image)
            ? ComposeResourceNaming.DefaultBuildImage(desired.ProjectName, service.Name)
            : service.Image;
        var message = $"Dockerfile build will produce image '{image}'.";
        if (!string.IsNullOrWhiteSpace(build.Target))
            message += $" Target stage: '{build.Target}'.";
        var argumentNames = build.ArgumentNames;
        if (argumentNames.Count > 0)
            message += $" Build arguments configured: {string.Join(", ", argumentNames)}.";
        message += " Engine image build capability is available.";
        rows.Add(new ComposeReviewRow(
            service.Name,
            "build",
            ComposeReviewOutcome.Supported,
            message));
    }

    private static List<(string Setting, string Message)> ValidateBuildPaths(ComposeServiceConfig service)
    {
        var issues = new List<(string Setting, string Message)>();
        var build = service.Build;
        if (build is null)
            return issues;

        var tag = string.IsNullOrWhiteSpace(service.Image)
            ? ComposeResourceNaming.DefaultBuildImage("compose-project", service.Name)
            : service.Image;
        string normalizedContext;
        try
        {
            var normalized = ImageBuildService.ValidateAndNormalize(new ImageBuildRequest
            {
                Tag = tag,
                ContextPath = build.Context
            });
            normalizedContext = normalized.ContextPath;
        }
        catch (ImageBuildValidationException ex)
        {
            issues.Add(("build.context", ex.Message));
            return issues;
        }

        if (!string.IsNullOrWhiteSpace(build.Dockerfile))
        {
            try
            {
                _ = ImageBuildService.ValidateAndNormalize(new ImageBuildRequest
                {
                    Tag = tag,
                    ContextPath = normalizedContext,
                    Dockerfile = build.Dockerfile
                });
            }
            catch (ImageBuildValidationException ex)
            {
                issues.Add(("build.dockerfile", ex.Message));
            }
        }

        return issues;
    }

    private static void AddImageRow(
        List<ComposeReviewRow> rows,
        ComposeDesiredConfiguration desired,
        ComposeServiceConfig service,
        ComposeInventorySnapshot inventory)
    {
        if (string.IsNullOrWhiteSpace(service.Image))
        {
            rows.Add(new ComposeReviewRow(
                service.Name,
                "image",
                ComposeReviewOutcome.Blocked,
                "Service declares no image."));
            return;
        }

        if (service.Build is not null)
        {
            rows.Add(new ComposeReviewRow(
                service.Name,
                "image",
                ComposeReviewOutcome.Supported,
                $"Image '{service.Image}' will be built from the Dockerfile before apply."));
            return;
        }

        var present = HasImage(inventory.Images, service.Image);
        var message = present
            ? $"Image '{service.Image}' will be used for this service; it is available locally."
            : $"Image '{service.Image}' will be used for this service; it will be pulled if it is not present locally.";
        rows.Add(new ComposeReviewRow(
            service.Name,
            "image",
            ComposeReviewOutcome.Supported,
            message));
    }

    private static void AddContainerNameRow(
        List<ComposeReviewRow> rows,
        ComposeDesiredConfiguration desired,
        ComposeServiceConfig service,
        WslcCapabilities capabilities,
        ComposeInventorySnapshot inventory)
    {
        var declared = service.ContainerName;
        var effectiveName = declared ?? ComposeResourceNaming.DefaultContainer(desired.ProjectName, service.Name);
        var duplicate = desired.Services.Values.Count(candidate =>
            string.Equals(
                candidate.ContainerName ?? ComposeResourceNaming.DefaultContainer(desired.ProjectName, candidate.Name),
                effectiveName,
                StringComparison.Ordinal)) > 1;
        if (duplicate)
        {
            rows.Add(new ComposeReviewRow(
                service.Name,
                "container_name",
                ComposeReviewOutcome.Blocked,
                $"Container name '{effectiveName}' is declared by more than one service in this Compose Project."));
            return;
        }

        var existing = inventory.Containers.FirstOrDefault(container =>
            string.Equals(container.Name.TrimStart('/'), effectiveName, StringComparison.Ordinal));
        if (existing is not null)
        {
            if (!IsOwnedContainer(existing, desired.ProjectName, service.Name))
            {
                var ownedBySameProject = IsOwnedByProject(existing, desired.ProjectName);
                var message = ownedBySameProject
                    ? $"Container name '{effectiveName}' is already used by another service in this Compose Project."
                    : $"Container name '{effectiveName}' is already used by a container not owned by this Compose Project.";
                rows.Add(new ComposeReviewRow(
                    service.Name,
                    "container_name",
                    ComposeReviewOutcome.Blocked,
                    message));
                return;
            }
        }

        if (string.IsNullOrWhiteSpace(declared))
            return;

        if (capabilities.ProbeSucceeded && capabilities.MeetsMinimumVersion
            && !capabilities.Supports(WslcCapabilityNames.ContainerName))
        {
            rows.Add(new ComposeReviewRow(
                service.Name,
                "container_name",
                ComposeReviewOutcome.Blocked,
                "The installed wslc runtime does not support explicitly naming containers."));
            return;
        }

        rows.Add(new ComposeReviewRow(
            service.Name,
            "container_name",
            ComposeReviewOutcome.Supported,
            existing is not null
                ? $"Container name '{declared}' will be honored and matches the existing project container."
                : $"Container name '{declared}' will be honored."));
    }

    private static void AddPortsRow(
        List<ComposeReviewRow> rows,
        ComposeServiceConfig service,
        WslcCapabilities capabilities)
    {
        if (service.Ports.Count == 0)
            return;

        if (!capabilities.Supports(WslcCapabilityNames.Ports))
        {
            rows.Add(new ComposeReviewRow(
                service.Name,
                "ports",
                ComposeReviewOutcome.Blocked,
                $"{service.Ports.Count} published port(s) require engine support for publishing ports."));
            return;
        }

        rows.Add(new ComposeReviewRow(
            service.Name,
            "ports",
            ComposeReviewOutcome.Supported,
            $"{service.Ports.Count} published port(s) will be mapped."));
    }

    private static void AddVolumesRow(
        List<ComposeReviewRow> rows,
        ComposeDesiredConfiguration desired,
        ComposeServiceConfig service,
        WslcCapabilities capabilities,
        ComposeInventorySnapshot inventory)
    {
        var mountedVolumes = service.Volumes.Where(volume => !volume.IsTmpfs).ToList();
        if (mountedVolumes.Count == 0)
            return;

        if (!capabilities.Supports(WslcCapabilityNames.Volumes))
        {
            rows.Add(new ComposeReviewRow(
                service.Name,
                "volumes",
                ComposeReviewOutcome.Blocked,
                $"{mountedVolumes.Count} volume mount(s) require engine support for volume mounts."));
            return;
        }

        var namedVolumes = mountedVolumes.Where(volume => volume.IsNamedVolume).ToList();
        var externalNamedCount = namedVolumes.Count(volume =>
            desired.Volumes.TryGetValue(volume.Source, out var config) && config.External);
        var projectNamedCount = namedVolumes.Count - externalNamedCount;
        var distinctNamedSources = namedVolumes
            .Select(volume => volume.Source)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (projectNamedCount > 0 && !capabilities.Supports(WslcCapabilityNames.VolumeCreate))
        {
            rows.Add(new ComposeReviewRow(
                service.Name,
                "volumes",
                ComposeReviewOutcome.Blocked,
                "Project-owned named volumes require engine support for volume creation."));
            return;
        }

        var existingNamed = distinctNamedSources.Count(source =>
            inventory.Volumes.Any(volume => string.Equals(
                volume.Name,
                ResolveVolumeName(desired, source),
                StringComparison.OrdinalIgnoreCase)));
        var missingOwned = distinctNamedSources.Count(source =>
            !(desired.Volumes.TryGetValue(source, out var config) && config.External)
            && !inventory.Volumes.Any(volume => string.Equals(
                volume.Name,
                ResolveVolumeName(desired, source),
                StringComparison.OrdinalIgnoreCase)));
        var message = $"{mountedVolumes.Count} volume mount(s) will be attached; {projectNamedCount} project-owned named volume(s) ({existingNamed} existing, {missingOwned} to create), {externalNamedCount} external named volume(s).";
        var outcome = ComposeReviewOutcome.Supported;
        if (projectNamedCount > 0 && !capabilities.Supports(WslcCapabilityNames.VolumeLabels))
        {
            outcome = ComposeReviewOutcome.Approximated;
            message += " Project volume labels are not supported by this engine; ownership is tracked by name.";
        }

        rows.Add(new ComposeReviewRow(service.Name, "volumes", outcome, message));
    }

    private static void AddEnvironmentRow(
        List<ComposeReviewRow> rows,
        ComposeServiceConfig service,
        WslcCapabilities capabilities,
        List<string> environmentNames)
    {
        if (environmentNames.Count == 0)
            return;

        if (!capabilities.Supports(WslcCapabilityNames.Environment))
        {
            rows.Add(new ComposeReviewRow(
                service.Name,
                "environment",
                ComposeReviewOutcome.Blocked,
                $"{environmentNames.Count} environment variable(s) are configured but the installed engine does not support environment variables."));
            return;
        }

        rows.Add(new ComposeReviewRow(
            service.Name,
            "environment",
            ComposeReviewOutcome.Supported,
            $"{environmentNames.Count} environment variable(s) configured: {string.Join(", ", environmentNames)}."));
    }

    private static void AddNetworkRow(
        List<ComposeReviewRow> rows,
        ComposeDesiredConfiguration desired,
        ComposeServiceConfig service,
        WslcCapabilities capabilities,
        ComposeInventorySnapshot inventory)
    {
        var networkKeys = service.Networks.Count == 0
            ? [ComposeResourceNaming.DefaultNetworkKey]
            : service.Networks.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
        foreach (var networkKey in networkKeys)
        {
            var hasConfig = desired.Networks.TryGetValue(networkKey, out var networkConfig);
            var external = hasConfig && networkConfig!.External;
            var networkName = hasConfig
                ? ComposeResourceNaming.Network(desired.ProjectName, networkConfig!)
                : ComposeResourceNaming.Network(desired.ProjectName, networkKey);
            if (external)
            {
                rows.Add(new ComposeReviewRow(
                    service.Name,
                    "network",
                    ComposeReviewOutcome.Supported,
                    $"Service will join external network '{networkName}' by its declared name; it is never created or removed."));
                AddNetworkAliasesRow(rows, service, capabilities, networkName);
                continue;
            }

            if (!capabilities.Supports(WslcCapabilityNames.Network)
                || !capabilities.Supports(WslcCapabilityNames.NetworkCreate))
            {
                rows.Add(new ComposeReviewRow(
                    service.Name,
                    "network",
                    ComposeReviewOutcome.Blocked,
                    $"Project network '{networkName}' requires engine support for network creation and attachments."));
                continue;
            }

            var status = !inventory.NetworksAvailable
                ? "inventory unavailable"
                : inventory.Networks.Any(network => string.Equals(network.Name, networkName, StringComparison.OrdinalIgnoreCase))
                    ? "existing"
                    : "will be created";
            var message = $"Service will join project network '{networkName}' ({status}).";
            var outcome = ComposeReviewOutcome.Supported;
            if (!capabilities.Supports(WslcCapabilityNames.NetworkLabels))
            {
                outcome = ComposeReviewOutcome.Approximated;
                message = $"Service will join project network '{networkName}' ({status}); network labels are not supported by this engine, so ownership is tracked by name.";
            }

            AddNetworkAliasesRow(rows, service, capabilities, networkName);

            rows.Add(new ComposeReviewRow(service.Name, "network", outcome, message));
        }

        if (networkKeys.Count > 1)
        {
            var connectSupported = capabilities.Supports(WslcCapabilityNames.NetworkConnect);
            rows.Add(new ComposeReviewRow(
                service.Name,
                "networks",
                connectSupported ? ComposeReviewOutcome.Supported : ComposeReviewOutcome.Blocked,
                connectSupported
                    ? "Additional network memberships will be connected after the container starts."
                    : "Multiple network memberships require engine support for network connections."));
        }
    }

    private static void AddNetworkAliasesRow(
        List<ComposeReviewRow> rows,
        ComposeServiceConfig service,
        WslcCapabilities capabilities,
        string networkName)
    {
        // Compose always attaches the service name as a network alias, even when no explicit
        // aliases were declared. Review must require the same capability the runtime emits.
        var aliasesSupported = capabilities.Supports(WslcCapabilityNames.NetworkAlias);
        rows.Add(new ComposeReviewRow(
            service.Name,
            "network_aliases",
            aliasesSupported ? ComposeReviewOutcome.Supported : ComposeReviewOutcome.Blocked,
            aliasesSupported
                ? $"Network aliases for '{networkName}' will be applied, including the service name '{service.Name}'."
                : $"Network aliases for '{networkName}' require engine support for network aliases."));
    }

    private static void AddProjectionRows(
        List<ComposeReviewRow> rows,
        ComposeServiceConfig service,
        WslcCapabilities capabilities)
    {
        var hasTmpfs = service.Tmpfs.Count > 0 || service.Volumes.Any(volume => volume.IsTmpfs);
        if (hasTmpfs)
        {
            var supported = capabilities.Supports(WslcCapabilityNames.Tmpfs);
            rows.Add(new ComposeReviewRow(service.Name, "tmpfs",
                supported ? ComposeReviewOutcome.Supported : ComposeReviewOutcome.Blocked,
                supported
                    ? "tmpfs mounts will be applied."
                    : "tmpfs mounts require engine support for --tmpfs."));
        }

        if (service.Dns.Count > 0 || service.DnsSearch.Count > 0 || service.DnsOptions.Count > 0)
        {
            var missing = new List<string>();
            if (service.Dns.Count > 0 && !capabilities.Supports(WslcCapabilityNames.Dns))
                missing.Add("--dns");
            if (service.DnsSearch.Count > 0 && !capabilities.Supports(WslcCapabilityNames.DnsSearch))
                missing.Add("--dns-search");
            if (service.DnsOptions.Count > 0 && !capabilities.Supports(WslcCapabilityNames.DnsOptions))
                missing.Add("--dns-option");
            var supported = missing.Count == 0;
            rows.Add(new ComposeReviewRow(service.Name, "dns",
                supported ? ComposeReviewOutcome.Supported : ComposeReviewOutcome.Blocked,
                supported
                    ? "DNS servers, search domains, and options will be applied."
                    : $"DNS settings require unsupported engine flags: {string.Join(", ", missing)}."));
        }

        if (service.ExtraHosts.Count > 0)
        {
            rows.Add(new ComposeReviewRow(service.Name, "extra_hosts",
                ComposeReviewOutcome.Approximated,
                "Extra host entries will be appended to /etc/hosts after start because the engine lacks native --add-host support."));
        }

        if (service.Restart is not null)
        {
            var restartCapability = capabilities.Supports(WslcCapabilityNames.RestartPolicy);
            var restartPolicySupported = IsSupportedRestartPolicy(service.Restart);
            var outcome = restartCapability && restartPolicySupported
                ? ComposeReviewOutcome.Supported
                : ComposeReviewOutcome.Blocked;
            var message = !restartCapability
                ? "The installed engine does not support native restart policies."
                : restartPolicySupported
                    ? "The native restart policy will be applied."
                    : $"Restart policy '{service.Restart}' is not supported by the installed engine; supported values are 'no' and 'always'.";
            rows.Add(new ComposeReviewRow(service.Name, "restart", outcome, message));
        }

        if (service.StopSignal is not null)
            rows.Add(new ComposeReviewRow(service.Name, "stop_signal",
                capabilities.Supports(WslcCapabilityNames.StopSignal) ? ComposeReviewOutcome.Supported : ComposeReviewOutcome.Blocked,
                capabilities.Supports(WslcCapabilityNames.StopSignal)
                    ? "The native stop signal will be applied."
                    : "The installed engine does not support a native stop signal."));

        if (service.StopGracePeriod is not null)
            rows.Add(new ComposeReviewRow(service.Name, "stop_grace_period",
                capabilities.Supports(WslcCapabilityNames.StopTimeout) ? ComposeReviewOutcome.Supported : ComposeReviewOutcome.Blocked,
                capabilities.Supports(WslcCapabilityNames.StopTimeout)
                    ? "The Compose stop grace period will be used when stopping the container."
                    : "The installed engine does not support a native stop timeout."));

        if (service.DeployResources is not null)
        {
            var limitsSupported = capabilities.Supports(WslcCapabilityNames.ResourceLimits)
                && (service.DeployResources.PidsLimit is null || capabilities.Supports(WslcCapabilityNames.PidsLimit));
            rows.Add(new ComposeReviewRow(service.Name, "deploy.resources.limits",
                limitsSupported ? ComposeReviewOutcome.Supported : ComposeReviewOutcome.Blocked,
                limitsSupported
                    ? "CPU, memory, and process limits will be applied where declared."
                    : "Deploy resource limits require native CPU and memory limit support."));
        }

        if (service.Healthcheck is not null)
        {
            var health = service.Healthcheck;
            var missing = new List<string>();
            if (health.Disabled)
            {
                if (!capabilities.Supports(WslcCapabilityNames.HealthcheckDisable))
                    missing.Add("--no-healthcheck");
            }
            else
            {
                if (health.Test.Count > 0 && !capabilities.Supports(WslcCapabilityNames.Healthcheck))
                    missing.Add("--health-cmd");
                if (!string.IsNullOrWhiteSpace(health.Interval) && !capabilities.Supports(WslcCapabilityNames.HealthcheckInterval))
                    missing.Add("--health-interval");
                if (!string.IsNullOrWhiteSpace(health.Timeout) && !capabilities.Supports(WslcCapabilityNames.HealthcheckTimeout))
                    missing.Add("--health-timeout");
                if (health.Retries is not null && !capabilities.Supports(WslcCapabilityNames.HealthcheckRetries))
                    missing.Add("--health-retries");
                if (!string.IsNullOrWhiteSpace(health.StartPeriod) && !capabilities.Supports(WslcCapabilityNames.HealthcheckStartPeriod))
                    missing.Add("--health-start-period");
            }

            var supported = missing.Count == 0;
            rows.Add(new ComposeReviewRow(service.Name, "healthcheck.options",
                supported ? ComposeReviewOutcome.Supported : ComposeReviewOutcome.Blocked,
                supported
                    ? "The native healthcheck options will be applied."
                    : $"Healthcheck options require unsupported engine flags: {string.Join(", ", missing)}."));
        }

        if (service.Labels.Count > 0)
        {
            var supported = capabilities.Supports(WslcCapabilityNames.Labels);
            rows.Add(new ComposeReviewRow(service.Name, "labels",
                supported ? ComposeReviewOutcome.Supported : ComposeReviewOutcome.Blocked,
                supported
                    ? "Service labels will be applied to the container."
                    : "Service labels require engine support for container labels."));
        }

        if (service.Secrets.Count > 0)
        {
            var names = string.Join(", ", service.Secrets.Select(secret => secret.Source)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal));
            var supported = capabilities.Supports(WslcCapabilityNames.Volumes);
            rows.Add(new ComposeReviewRow(
                service.Name,
                "secrets",
                supported ? ComposeReviewOutcome.Supported : ComposeReviewOutcome.Blocked,
                supported
                    ? $"{service.Secrets.Count} secret mount(s) will be staged and bind-mounted read-only: {names}."
                    : "Secret mounts require engine support for read-only bind mounts (--volume)."));
        }

        if (service.Configs.Count > 0)
        {
            var names = string.Join(", ", service.Configs.Select(config => config.Source)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal));
            var supported = capabilities.Supports(WslcCapabilityNames.Volumes);
            rows.Add(new ComposeReviewRow(
                service.Name,
                "configs",
                supported ? ComposeReviewOutcome.Supported : ComposeReviewOutcome.Blocked,
                supported
                    ? $"{service.Configs.Count} config mount(s) will be staged and bind-mounted read-only: {names}."
                    : "Config mounts require engine support for read-only bind mounts (--volume)."));
        }
    }

    private static string ResolveVolumeName(ComposeDesiredConfiguration desired, string source) =>
        ComposeSharedHelpers.ResolveVolumeName(desired, source);

    private static bool IsOwnedByProject(ContainerCardData container, string projectName) =>
        ComposeSharedHelpers.IsOwnedByProject(container, projectName);

    private static bool IsOwnedContainer(ContainerCardData container, string projectName, string serviceName) =>
        ComposeSharedHelpers.IsOwnedContainer(container, projectName, serviceName);

    private static bool HasImage(IReadOnlyList<ImageEntryData> images, string image) =>
        ComposeSharedHelpers.HasImage(images, image);

    private static bool IsSupportedRestartPolicy(string policy) =>
        string.Equals(policy.Trim(), "no", StringComparison.OrdinalIgnoreCase)
        || string.Equals(policy.Trim(), "always", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeContainerStatus(string status)
    {
        if (string.IsNullOrWhiteSpace(status))
            return "unknown";
        if (WslcContainerParser.IsRunningStatus(status))
            return "running";
        if (WslcContainerParser.IsPausedStatus(status))
            return "paused";
        if (WslcContainerParser.IsExitedStatus(status))
            return "exited";
        return "other";
    }

    private static string ComputeFingerprint<T>(T value)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, JsonOptions));
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
