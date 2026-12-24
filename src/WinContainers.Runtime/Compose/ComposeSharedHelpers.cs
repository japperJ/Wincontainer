using WinContainers.Core.Compose;
using WinContainers.Runtime.Models;

namespace WinContainers.Runtime.Compose;

/// <summary>Shared ownership, naming, and image helpers used by review and execution planners.</summary>
internal static class ComposeSharedHelpers
{
    public static string ResolveVolumeName(ComposeDesiredConfiguration desired, string source) =>
        desired.Volumes.TryGetValue(source, out var config)
            ? ComposeResourceNaming.Volume(desired.ProjectName, config)
            : ComposeResourceNaming.Volume(desired.ProjectName, source);

    public static bool HasImage(IReadOnlyList<ImageEntryData> images, string image)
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

    public static bool IsOwnedByLabels(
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

    public static bool IsOwnedByProject(ContainerCardData container, string projectName) =>
        IsOwnedByLabels(container.Labels, projectName);

    public static bool IsOwnedContainer(ContainerCardData container, string projectName, string serviceName) =>
        IsOwnedByProject(container, projectName)
        && container.Labels is not null
        && container.Labels.TryGetValue(ComposeLabels.Service, out var service)
        && string.Equals(service, serviceName, StringComparison.Ordinal);
}
