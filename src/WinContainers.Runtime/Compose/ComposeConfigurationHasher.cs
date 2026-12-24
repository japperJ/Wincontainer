using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinContainers.Core.Compose;

namespace WinContainers.Runtime.Compose;

/// <summary>
/// Produces the deterministic configuration fingerprint stored in ownership labels and used
/// to bind a Compatibility Review token to the Desired Configuration it describes.
/// </summary>
public static class ComposeConfigurationHasher
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string Compute(ComposeDesiredConfiguration desired)
    {
        ArgumentNullException.ThrowIfNull(desired);

        var canonical = new
        {
            project = desired.ProjectName,
            services = desired.Services
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new
                {
                    name = pair.Key,
                    image = pair.Value.Image,
                    containerName = pair.Value.ContainerName,
                    ports = pair.Value.Ports,
                    volumes = pair.Value.Volumes.Select(volume => new
                    {
                        source = volume.Source,
                        target = volume.Target,
                        mode = volume.Mode,
                        named = volume.IsNamedVolume
                    }),
                    environment = pair.Value.Environment
                        .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                        .Select(entry => new { name = entry.Key, value = entry.Value })
                })
        };

        return Hash(canonical);
    }

    /// <summary>
    /// Produces the normalized per-service configuration fingerprint stored in the Applied
    /// Snapshot. Only the changed service differs, so unrelated services are kept on <c>up</c>.
    /// </summary>
    public static string ComputeService(ComposeServiceConfig service)
    {
        ArgumentNullException.ThrowIfNull(service);

        var canonical = new
        {
            name = service.Name,
            image = service.Image,
            containerName = service.ContainerName,
            ports = service.Ports,
            volumes = service.Volumes.Select(volume => new
            {
                source = volume.Source,
                target = volume.Target,
                mode = volume.Mode,
                named = volume.IsNamedVolume
            }),
            environment = service.Environment
                .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => new { name = entry.Key, value = entry.Value })
        };

        return Hash(canonical);
    }

    private static string Hash(object canonical)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical, JsonOptions));
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
