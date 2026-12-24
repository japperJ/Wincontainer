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
                    status = container.Status,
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
        ComposeInventorySnapshot inventory)
    {
        var rows = new List<ComposeReviewRow>();
        var services = new List<ComposeServiceSummary>();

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

            AddImageRow(rows, desired, service, inventory);
            AddContainerNameRow(rows, desired, service, capabilities, inventory);
            AddPortsRow(rows, service, capabilities);
            AddVolumesRow(rows, desired, service, capabilities, inventory);
            AddEnvironmentRow(rows, service, capabilities, environmentNames);
            AddNetworkRow(rows, desired, service, capabilities, inventory);
        }

        foreach (var diagnostic in desired.ReviewRows)
        {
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
        if (string.IsNullOrWhiteSpace(service.ContainerName))
        {
            if (!capabilities.ProbeSucceeded || !capabilities.MeetsMinimumVersion)
                return;
            if (!capabilities.Supports(WslcCapabilityNames.ContainerName))
            {
                rows.Add(new ComposeReviewRow(
                    service.Name,
                    "container_name",
                    ComposeReviewOutcome.Blocked,
                    "The installed wslc runtime does not support assigning container names required for this service."));
            }

            return;
        }

        var declared = service.ContainerName;
        var colliding = inventory.Containers.Any(container =>
            string.Equals(container.Name.TrimStart('/'), declared, StringComparison.Ordinal)
            && !IsOwnedContainer(container, desired.ProjectName, service.Name));
        if (colliding)
        {
            rows.Add(new ComposeReviewRow(
                service.Name,
                "container_name",
                ComposeReviewOutcome.Blocked,
                $"Container name '{declared}' is already in use by a container not owned by this Compose Project."));
            return;
        }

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

        var existing = inventory.Containers.Any(container =>
            string.Equals(container.Name.TrimStart('/'), declared, StringComparison.Ordinal)
            && IsOwnedContainer(container, desired.ProjectName, service.Name));
        rows.Add(new ComposeReviewRow(
            service.Name,
            "container_name",
            ComposeReviewOutcome.Supported,
            existing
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
        if (service.Volumes.Count == 0)
            return;

        if (!capabilities.Supports(WslcCapabilityNames.Volumes))
        {
            rows.Add(new ComposeReviewRow(
                service.Name,
                "volumes",
                ComposeReviewOutcome.Blocked,
                $"{service.Volumes.Count} volume mount(s) require engine support for volume mounts."));
            return;
        }

        var namedCount = service.Volumes.Count(volume => volume.IsNamedVolume);
        var distinctNamedSources = service.Volumes
            .Where(volume => volume.IsNamedVolume)
            .Select(volume => volume.Source)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (namedCount > 0 && !capabilities.Supports(WslcCapabilityNames.VolumeCreate))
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
                ComposeResourceNaming.Volume(desired.ProjectName, source),
                StringComparison.OrdinalIgnoreCase)));
        var missingNamed = distinctNamedSources.Count - existingNamed;
        var message = $"{service.Volumes.Count} volume mount(s) will be attached; {namedCount} project-owned named volume(s) ({existingNamed} existing, {missingNamed} to create).";
        var outcome = ComposeReviewOutcome.Supported;
        if (namedCount > 0 && !capabilities.Supports(WslcCapabilityNames.VolumeLabels))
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
        var networkName = ComposeResourceNaming.DefaultNetwork(desired.ProjectName);
        if (!capabilities.Supports(WslcCapabilityNames.Network)
            || !capabilities.Supports(WslcCapabilityNames.NetworkCreate))
        {
            rows.Add(new ComposeReviewRow(
                service.Name,
                "network",
                ComposeReviewOutcome.Blocked,
                $"Project network '{networkName}' requires engine support for network creation and attachments."));
            return;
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

        rows.Add(new ComposeReviewRow(service.Name, "network", outcome, message));
    }

    private static bool IsOwnedContainer(ContainerCardData container, string projectName, string serviceName) =>
        container.Labels is not null
        && container.Labels.TryGetValue(ComposeLabels.Project, out var owner)
        && string.Equals(owner, projectName, StringComparison.Ordinal)
        && container.Labels.TryGetValue(ComposeLabels.Service, out var service)
        && string.Equals(service, serviceName, StringComparison.Ordinal);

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

    private static string ComputeFingerprint<T>(T value)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, JsonOptions));
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
