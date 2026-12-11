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
        try
        {
            containersOutput = await driver.GetContainersAsync(ct);
            volumesOutput = await driver.GetVolumesAsync(ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return TemplateInstallConflictProbeResult.Unavailable("The runtime could not be queried.");
        }

        if (!IsParseableResourceOutput(containersOutput))
            return TemplateInstallConflictProbeResult.Unavailable("The runtime container listing could not be read.");

        if (!IsParseableResourceOutput(volumesOutput))
            return TemplateInstallConflictProbeResult.Unavailable("The runtime volume listing could not be read.");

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
            var protocol = ProtocolFor(plan, containerPort);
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

        return TemplateInstallConflictProbeResult.Available(conflicts);
    }

    private static string ParameterNameFor(
        TemplateInstallPlan plan,
        IReadOnlyDictionary<string, string> values,
        string target)
        => plan.Parameters.FirstOrDefault(parameter =>
            parameter.Target == target && values.ContainsKey(parameter.Name))?.Name ?? target;

    private static string ProtocolFor(TemplateInstallPlan plan, int containerPort)
        => plan.Service.Ports.FirstOrDefault(port => port.Container == containerPort)?.Protocol ?? "tcp";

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

    /// <summary>
    /// A runtime listing only counts as known when it is JSON the driver actually returned;
    /// error text or an unrecognized table format is treated as unknown, never as "empty".
    /// </summary>
    private static bool IsParseableResourceOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return false;

        var trimmed = output.Trim();
        if (trimmed[0] == '[')
        {
            try
            {
                using var document = JsonDocument.Parse(trimmed);
                return document.RootElement.ValueKind == JsonValueKind.Array;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        if (trimmed[0] != '{')
            return false;

        var sawObject = false;
        foreach (var line in trimmed.Split('\n'))
        {
            var candidate = line.Trim();
            if (candidate.Length == 0)
                continue;

            if (candidate[0] != '{')
                return false;

            try
            {
                using var document = JsonDocument.Parse(candidate);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    return false;
            }
            catch (JsonException)
            {
                return false;
            }

            sawObject = true;
        }

        return sawObject;
    }
}
