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
                        named = volume.IsNamedVolume,
                        tmpfs = volume.IsTmpfs
                    }),
                    environment = pair.Value.Environment
                        .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                        .Select(entry => new { name = entry.Key, value = entry.Value }),
                    profiles = pair.Value.Profiles.OrderBy(profile => profile, StringComparer.Ordinal),
                    envFiles = pair.Value.EnvFiles,
                    secrets = pair.Value.Secrets.Select(secret => new
                    {
                        source = secret.Source,
                        target = secret.Target,
                        mode = secret.Mode
                    }),
                    configs = pair.Value.Configs.Select(config => new
                    {
                        source = config.Source,
                        target = config.Target,
                        mode = config.Mode
                    }),
                    hasBuild = pair.Value.HasBuild,
                    build = pair.Value.Build is { } buildConfig
                        ? new
                        {
                            context = buildConfig.Context,
                            dockerfile = buildConfig.Dockerfile,
                            args = buildConfig.Args
                                .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                                .Select(entry => new { name = entry.Key, value = entry.Value }),
                            target = buildConfig.Target,
                            labels = buildConfig.Labels
                                .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                                .Select(entry => new { name = entry.Key, value = entry.Value }),
                            pull = buildConfig.Pull,
                            noCache = buildConfig.NoCache
                        }
                        : null,
                    dependsOn = pair.Value.DependsOn
                        .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                        .Select(entry => new { service = entry.Key, condition = entry.Value }),
                    networks = pair.Value.Networks
                        .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                        .Select(entry => new
                        {
                            name = entry.Key,
                            aliases = entry.Value.Aliases.OrderBy(alias => alias, StringComparer.Ordinal)
                        }),
                    healthcheck = pair.Value.Healthcheck is { } healthcheck
                        ? new
                        {
                            test = healthcheck.Test,
                            interval = healthcheck.Interval,
                            timeout = healthcheck.Timeout,
                            retries = healthcheck.Retries,
                            startPeriod = healthcheck.StartPeriod,
                            disabled = healthcheck.Disabled
                        }
                        : null,
                    tmpfs = pair.Value.Tmpfs,
                    dns = pair.Value.Dns,
                    dnsSearch = pair.Value.DnsSearch,
                    dnsOptions = pair.Value.DnsOptions,
                    extraHosts = pair.Value.ExtraHosts
                        .OrderBy(entry => entry.Key, StringComparer.Ordinal),
                    labels = pair.Value.Labels
                        .OrderBy(entry => entry.Key, StringComparer.Ordinal),
                    restart = pair.Value.Restart,
                    stopGracePeriod = pair.Value.StopGracePeriod,
                    stopSignal = pair.Value.StopSignal,
                    deployResources = pair.Value.DeployResources
                }),
            networks = desired.Networks.Values
                .OrderBy(network => network.Name, StringComparer.Ordinal)
                .Select(network => new
                {
                    name = network.Name,
                    external = network.External,
                    runtimeName = network.RuntimeNameOverride
                }),
            volumes = desired.Volumes.Values
                .OrderBy(volume => volume.Name, StringComparer.Ordinal)
                .Select(volume => new
                {
                    name = volume.Name,
                    external = volume.External,
                    runtimeName = volume.RuntimeNameOverride
                }),
            secrets = desired.Secrets.Values
                .OrderBy(secret => secret.Name, StringComparer.Ordinal)
                .Select(secret => new { name = secret.Name, value = secret.Value }),
            configs = desired.Configs.Values
                .OrderBy(config => config.Name, StringComparer.Ordinal)
                .Select(config => new { name = config.Name, content = config.Content })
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
        return ComputeService(service, desired: null);
    }

    /// <summary>
    /// Per-service fingerprint including the referenced top-level secret/config values when the
    /// Desired Configuration is available. Rotating a secret or config recreates only the
    /// services that mount it.
    /// </summary>
    public static string ComputeService(ComposeServiceConfig service, ComposeDesiredConfiguration? desired)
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
                named = volume.IsNamedVolume,
                tmpfs = volume.IsTmpfs,
                resolvedSource = volume.IsNamedVolume
                    ? ResolveVolumeName(desired, volume.Source)
                    : volume.Source,
                definition = volume.IsNamedVolume
                    && desired is not null
                    && desired.Volumes.TryGetValue(volume.Source, out var volumeConfig)
                    ? new
                    {
                        name = volumeConfig.Name,
                        external = volumeConfig.External,
                        runtimeNameOverride = volumeConfig.RuntimeNameOverride,
                        runtimeName = volumeConfig.RuntimeName
                    }
                    : null
            }),
            environment = service.Environment
                .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => new { name = entry.Key, value = entry.Value }),
            profiles = service.Profiles,
            envFiles = service.EnvFiles,
            secrets = service.Secrets,
            configs = service.Configs,
            secretValues = service.Secrets
                .OrderBy(mount => mount.Source, StringComparer.Ordinal)
                .ThenBy(mount => mount.Target, StringComparer.Ordinal)
                .Select(mount => new
                {
                    source = mount.Source,
                    target = mount.Target,
                    mode = mount.Mode,
                    value = desired is not null && desired.Secrets.TryGetValue(mount.Source, out var secretDefinition)
                        ? secretDefinition.Value
                        : null
                }),
            configValues = service.Configs
                .OrderBy(mount => mount.Source, StringComparer.Ordinal)
                .ThenBy(mount => mount.Target, StringComparer.Ordinal)
                .Select(mount => new
                {
                    source = mount.Source,
                    target = mount.Target,
                    mode = mount.Mode,
                    content = desired is not null && desired.Configs.TryGetValue(mount.Source, out var configDefinition)
                        ? configDefinition.Content
                        : null
                }),
            dependsOn = service.DependsOn.OrderBy(entry => entry.Key, StringComparer.Ordinal),
            networks = BuildServiceNetworks(service, desired),
            healthcheck = service.Healthcheck,
            tmpfs = service.Tmpfs,
            dns = service.Dns,
            dnsSearch = service.DnsSearch,
            dnsOptions = service.DnsOptions,
            extraHosts = service.ExtraHosts.OrderBy(entry => entry.Key, StringComparer.Ordinal),
            labels = service.Labels.OrderBy(entry => entry.Key, StringComparer.Ordinal),
            restart = service.Restart,
            stopGracePeriod = service.StopGracePeriod,
            stopSignal = service.StopSignal,
            deployResources = service.DeployResources,
            hasBuild = service.HasBuild,
            build = service.Build is { } buildConfig
                ? new
                {
                    context = buildConfig.Context,
                    dockerfile = buildConfig.Dockerfile,
                    args = buildConfig.Args
                        .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                        .Select(entry => new { name = entry.Key, value = entry.Value }),
                    target = buildConfig.Target,
                    labels = buildConfig.Labels
                        .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                        .Select(entry => new { name = entry.Key, value = entry.Value }),
                    pull = buildConfig.Pull,
                    noCache = buildConfig.NoCache
                }
                : null
        };

        return Hash(canonical);
    }

    private static IReadOnlyList<ServiceNetworkFingerprint> BuildServiceNetworks(
        ComposeServiceConfig service,
        ComposeDesiredConfiguration? desired)
    {
        IEnumerable<KeyValuePair<string, ComposeServiceNetwork>> memberships = service.Networks.Count == 0
            ? [new KeyValuePair<string, ComposeServiceNetwork>(
                ComposeResourceNaming.DefaultNetworkKey,
                new ComposeServiceNetwork())]
            : service.Networks.OrderBy(entry => entry.Key, StringComparer.Ordinal);

        var fingerprints = new List<ServiceNetworkFingerprint>();
        foreach (var entry in memberships)
        {
            var key = entry.Key;
            ComposeNetworkConfig? definition = null;
            if (desired is not null)
                desired.Networks.TryGetValue(key, out definition);

            string? resolvedName = null;
            if (desired is not null)
            {
                resolvedName = definition is not null
                    ? ComposeResourceNaming.Network(desired.ProjectName, definition)
                    : string.Equals(key, ComposeResourceNaming.DefaultNetworkKey, StringComparison.Ordinal)
                        ? ComposeResourceNaming.DefaultNetwork(desired.ProjectName)
                        : ComposeResourceNaming.Network(desired.ProjectName, key);
            }

            fingerprints.Add(new ServiceNetworkFingerprint(
                key,
                entry.Value.Aliases.OrderBy(alias => alias, StringComparer.Ordinal).ToList(),
                resolvedName,
                definition?.External,
                definition?.RuntimeNameOverride,
                definition?.RuntimeName));
        }

        return fingerprints;
    }

    private static string ResolveVolumeName(ComposeDesiredConfiguration? desired, string source)
    {
        if (desired is null)
            return source;
        return desired.Volumes.TryGetValue(source, out var config)
            ? ComposeResourceNaming.Volume(desired.ProjectName, config)
            : ComposeResourceNaming.Volume(desired.ProjectName, source);
    }

    private sealed record ServiceNetworkFingerprint(
        string Key,
        IReadOnlyList<string> Aliases,
        string? ResolvedRuntimeName,
        bool? External,
        string? RuntimeNameOverride,
        string? DefinitionRuntimeName);

    private static string Hash(object canonical)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical, JsonOptions));
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
