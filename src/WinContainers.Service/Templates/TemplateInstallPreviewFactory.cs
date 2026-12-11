using System.Globalization;
using WinContainers.Core.Templates;

namespace WinContainers.Service.Templates;

/// <summary>
/// Turns a validated Install Plan plus its resolved Install Parameter values into the concrete
/// resource configuration a preview shows. Purely a projection: nothing is applied here.
/// </summary>
public static class TemplateInstallPreviewFactory
{
    private const string ContainerNameTarget = "container_name";
    private const string HostPortTarget = "host_port";
    private const string VolumeNameTarget = "volume_name";
    private const string NetworkNameTarget = "network_name";

    public static TemplateInstallPreviewRequest Create(
        TemplateInstallPlan plan,
        IReadOnlyDictionary<string, string> values,
        TemplateInstallPreviewCatalog catalog,
        IReadOnlyList<TemplateInstallPreviewWarning> warnings)
    {
        var containerName = ResolveContainerName(plan, values);
        var hostPorts = ResolveHostPorts(plan, values);

        var ports = plan.Service.Ports
            .Select(port => new TemplateInstallPreviewPort(
                port.Container,
                port.Protocol,
                hostPorts.TryGetValue(port.Container, out var hostPort) ? hostPort : null))
            .ToArray();

        var volumes = ResolveVolumes(plan, values);

        var parameters = plan.Parameters
            .Where(parameter => values.ContainsKey(parameter.Name))
            .Select(parameter => new TemplateInstallPreviewParameter(
                parameter.Name,
                parameter.Label,
                parameter.Type,
                parameter.Target,
                values[parameter.Name]))
            .ToArray();

        var secrets = plan.Secrets
            .Select(secret => new TemplateInstallPreviewSecret(secret.Name, secret.Label))
            .ToArray();

        var readiness = new TemplateInstallPreviewReadiness(
            plan.Readiness.Kind,
            plan.Readiness.Port,
            plan.Readiness.Path,
            plan.Readiness.ExpectedStatus);

        var previewWarnings = warnings
            .Concat(PrivilegedPortWarnings(hostPorts))
            .ToArray();

        return new TemplateInstallPreviewRequest(
            plan.TemplateId,
            catalog,
            plan.SchemaVersion,
            plan.Image,
            new TemplateInstallPreviewService(
                plan.Service.Name,
                containerName,
                ports,
                volumes,
                ResolveNetwork(plan, values)),
            parameters,
            secrets,
            readiness,
            previewWarnings);
    }

    public static string ResolveContainerName(TemplateInstallPlan plan, IReadOnlyDictionary<string, string> values)
    {
        var parameter = plan.Parameters.FirstOrDefault(candidate =>
            candidate.Target == ContainerNameTarget &&
            values.ContainsKey(candidate.Name));

        return parameter is null ? plan.Service.ContainerName : values[parameter.Name];
    }

    /// <summary>
    /// Schema v1 never creates networks, so a resolved <c>network_name</c> only narrows which
    /// existing network the container joins; the preview still reports it as a conflict.
    /// </summary>
    public static string? ResolveNetwork(TemplateInstallPlan plan, IReadOnlyDictionary<string, string> values)
    {
        var parameter = plan.Parameters.FirstOrDefault(candidate =>
            candidate.Target == NetworkNameTarget &&
            values.ContainsKey(candidate.Name));

        var network = parameter is null ? plan.Service.Network : values[parameter.Name];

        return string.IsNullOrWhiteSpace(network) ? null : network;
    }

    public static Dictionary<int, int> ResolveHostPorts(TemplateInstallPlan plan, IReadOnlyDictionary<string, string> values)
    {
        var hostPorts = new Dictionary<int, int>();
        foreach (var parameter in plan.Parameters)
        {
            if (parameter.Target != HostPortTarget ||
                parameter.ServicePort is not { } containerPort ||
                !values.TryGetValue(parameter.Name, out var raw) ||
                !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hostPort))
            {
                continue;
            }

            hostPorts[containerPort] = hostPort;
        }

        return hostPorts;
    }

    public static TemplateInstallPreviewVolume[] ResolveVolumes(
        TemplateInstallPlan plan,
        IReadOnlyDictionary<string, string> values)
    {
        var volumes = plan.Service.Volumes
            .Select(volume => new TemplateInstallPreviewVolume(volume.Name, volume.ContainerPath))
            .ToArray();

        foreach (var parameter in plan.Parameters)
        {
            if (parameter.Target != VolumeNameTarget ||
                !values.TryGetValue(parameter.Name, out var resolvedName))
            {
                continue;
            }

            var index = Array.FindIndex(volumes, volume =>
                string.Equals(volume.Name, parameter.DefaultValue, StringComparison.Ordinal));

            // A required volume_name parameter has no default, so it can only be matched to the
            // declared volume by position: exactly one named volume means the value binds it.
            if (index < 0 && volumes.Length == 1)
                index = 0;

            if (index >= 0)
                volumes[index] = volumes[index] with { Name = resolvedName };
        }

        return volumes;
    }

    private static IEnumerable<TemplateInstallPreviewWarning> PrivilegedPortWarnings(
        IReadOnlyDictionary<int, int> hostPorts)
    {
        foreach (var hostPort in hostPorts.Values.Where(port => port is > 0 and < 1024).Order())
        {
            yield return new TemplateInstallPreviewWarning(
                "privileged_host_port",
                $"Host port {hostPort} is below 1024 and may require elevation to bind.");
        }
    }
}
