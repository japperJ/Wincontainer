using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinContainers.Core.Templates;
using WinContainers.Runtime;

namespace WinContainers.Service.Templates;

/// <summary>
/// The result of inspecting the live runtime for resources the installation would collide with.
/// <see cref="RuntimeAvailable"/> is false when the runtime could not be queried reliably, which
/// must fail the preview closed rather than claim there are no conflicts.
/// </summary>
public sealed record TemplateInstallConflictProbeResult(
    bool RuntimeAvailable,
    IReadOnlyList<TemplateInstallPreviewConflict> Conflicts,
    string? Reason)
{
    public static TemplateInstallConflictProbeResult Unavailable(string reason)
        => new(false, [], reason);

    public static TemplateInstallConflictProbeResult Available(IReadOnlyList<TemplateInstallPreviewConflict> conflicts)
        => new(true, conflicts, null);
}

public interface ITemplateInstallConflictProbe
{
    Task<TemplateInstallConflictProbeResult> ProbeAsync(
        TemplateInstallPlan plan,
        IReadOnlyDictionary<string, string> values,
        CancellationToken ct = default);
}

/// <summary>
/// Reads container and volume listings from the WSLC driver and reports every resource the
/// resolved installation would collide with. Read-only: it never creates, starts or removes.
/// </summary>
public sealed partial class TemplateInstallConflictProbe(IWslcDriver driver) : ITemplateInstallConflictProbe
{
    public async Task<TemplateInstallConflictProbeResult> ProbeAsync(
        TemplateInstallPlan plan,
        IReadOnlyDictionary<string, string> values,
        CancellationToken ct = default)
    {
        string containersOutput;
        string volumesOutput;
        string? networksOutput = null;

        // Schema v1 never creates networks, so a template that names one - by declaration or by a
        // resolved network_name Install Parameter - can only run when that network already exists.
        var networkName = TemplateInstallPreviewFactory.ResolveNetwork(plan, values);

        try
        {
            containersOutput = await driver.GetContainersAsync(ct);
            volumesOutput = await driver.GetVolumesAsync(ct);
            if (networkName is not null)
            {
                networksOutput = await driver.GetNetworksAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return TemplateInstallConflictProbeResult.Unavailable("The runtime could not be queried.");
        }

        if (!TemplateRuntimeListing.IsParseable(containersOutput))
            return TemplateInstallConflictProbeResult.Unavailable("The runtime container listing could not be read.");

        if (!TemplateRuntimeListing.IsParseable(volumesOutput))
            return TemplateInstallConflictProbeResult.Unavailable("The runtime volume listing could not be read.");

        if (networkName is not null && !TemplateRuntimeListing.IsParseable(networksOutput))
            return TemplateInstallConflictProbeResult.Unavailable("The runtime network listing could not be read.");

        var containers = WslcContainerParser.ParseContainers(containersOutput);
        var volumes = WslcResourceParser.ParseVolumes(volumesOutput);

        var conflicts = new List<TemplateInstallPreviewConflict>();

        var containerName = TemplateInstallPreviewFactory.ResolveContainerName(plan, values);
        var containerNameParameter = ParameterNameFor(plan, values, "container_name");
        foreach (var container in containers.Where(container =>
                     string.Equals(container.Name, containerName, StringComparison.OrdinalIgnoreCase)))
        {
            conflicts.Add(new TemplateInstallPreviewConflict(
                "container_name",
                containerName,
                containerNameParameter,
                $"Container name '{containerName}' is already used by container '{container.Name}' ({container.Id})."));
        }

        var hostPorts = TemplateInstallPreviewFactory.ResolveHostPorts(plan, values);
        var portParameter = ParameterNameFor(plan, values, "host_port");
        foreach (var (containerPort, hostPort) in hostPorts.OrderBy(entry => entry.Key))
        {
            // One host_port value binds the host port for every protocol the definition declares
            // on that container port, so each of them can collide independently: an existing
            // 53/udp publication is just as much a conflict as 53/tcp.
            foreach (var protocol in ProtocolsFor(plan, containerPort))
            {
                foreach (var container in containers)
                {
                    var published = PublishedPorts(container.Ports);
                    if (!published.Any(entry =>
                            entry.HostPort == hostPort &&
                            string.Equals(entry.Protocol, protocol, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    conflicts.Add(new TemplateInstallPreviewConflict(
                        "host_port",
                        $"{hostPort}/{protocol}",
                        portParameter,
                        $"Host port {hostPort}/{protocol} is already published by container '{container.Name}' ({container.Id})."));
                }
            }
        }

        var volumeParameter = ParameterNameFor(plan, values, "volume_name");
        foreach (var volume in TemplateInstallPreviewFactory.ResolveVolumes(plan, values))
        {
            if (!volumes.Any(existing => string.Equals(existing.Name, volume.Name, StringComparison.OrdinalIgnoreCase)))
                continue;

            conflicts.Add(new TemplateInstallPreviewConflict(
                "volume_name",
                volume.Name,
                volumeParameter,
                $"Named volume '{volume.Name}' already exists in the runtime."));
        }

        // Schema v1 never creates networks, so a template that names one can only run when that
        // network already exists - and that is a conflict the preview reports, not one it resolves.
        if (networkName is { } existingNetwork
            && WslcResourceParser.ParseNetworks(networksOutput)
                .Any(existing => string.Equals(existing.Name, existingNetwork, StringComparison.OrdinalIgnoreCase)))
        {
            conflicts.Add(new TemplateInstallPreviewConflict(
                "network_name",
                existingNetwork,
                ParameterNameFor(plan, values, "network_name"),
                $"Network '{existingNetwork}' already exists in the runtime, and schema v1 does not create networks."));
        }

        return TemplateInstallConflictProbeResult.Available(conflicts);
    }

    private static string ParameterNameFor(
        TemplateInstallPlan plan,
        IReadOnlyDictionary<string, string> values,
        string target)
        => plan.Parameters.FirstOrDefault(parameter =>
            parameter.Target == target && values.ContainsKey(parameter.Name))?.Name ?? target;

    private static IReadOnlyList<string> ProtocolsFor(TemplateInstallPlan plan, int containerPort)
    {
        var protocols = plan.Service.Ports
            .Where(port => port.Container == containerPort)
            .Select(port => port.Protocol)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return protocols.Length == 0 ? ["tcp"] : protocols;
    }

    private static IEnumerable<(int HostPort, string Protocol)> PublishedPorts(string ports)
    {
        if (string.IsNullOrWhiteSpace(ports))
            yield break;

        foreach (Match match in PublishedPortRegex().Matches(ports))
        {
            if (!int.TryParse(match.Groups["host"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hostPort))
                continue;

            yield return (hostPort, match.Groups["protocol"].Value);
        }
    }

    [GeneratedRegex(@"(?<host>\d+)\s*->\s*\d+/(?<protocol>\w+)")]
    private static partial Regex PublishedPortRegex();
}
