namespace WinContainers.Core;

public static class WslcCapabilityNames
{
    public const string ContainerRun = "container_run";
    public const string Labels = "labels";
    public const string Ports = "ports";
    public const string Volumes = "volumes";
    public const string Environment = "environment";
    public const string Network = "network";
    public const string ContainerName = "container_name";
    public const string ContainerRestart = "container_restart";
    public const string RestartPolicy = "restart_policy";
    public const string Healthcheck = "healthcheck";
    public const string HealthcheckInterval = "healthcheck_interval";
    public const string HealthcheckTimeout = "healthcheck_timeout";
    public const string HealthcheckRetries = "healthcheck_retries";
    public const string HealthcheckStartPeriod = "healthcheck_start_period";
    public const string HealthcheckDisable = "healthcheck_disable";
    public const string StopSignal = "stop_signal";
    public const string StopTimeout = "stop_timeout";
    public const string Tmpfs = "tmpfs";
    public const string Dns = "dns";
    public const string DnsSearch = "dns_search";
    public const string DnsOptions = "dns_options";
    public const string ResourceLimits = "resource_limits";
    public const string PidsLimit = "pids_limit";
    public const string NetworkAlias = "network_alias";
    public const string ExtraHosts = "extra_hosts";
    public const string NetworkCreate = "network_create";
    public const string NetworkLabels = "network_labels";
    public const string NetworkConnect = "network_connect";
    public const string VolumeCreate = "volume_create";
    public const string VolumeLabels = "volume_labels";
    public const string ImageBuild = "image_build";

    public static IReadOnlyList<string> All { get; } =
    [
        ContainerRun,
        Labels,
        Ports,
        Volumes,
        Environment,
        Network,
        ContainerName,
        ContainerRestart,
        RestartPolicy,
        Healthcheck,
        HealthcheckInterval,
        HealthcheckTimeout,
        HealthcheckRetries,
        HealthcheckStartPeriod,
        HealthcheckDisable,
        StopSignal,
        StopTimeout,
        Tmpfs,
        Dns,
        DnsSearch,
        DnsOptions,
        ResourceLimits,
        PidsLimit,
        NetworkAlias,
        ExtraHosts,
        NetworkCreate,
        NetworkLabels,
        NetworkConnect,
        VolumeCreate,
        VolumeLabels,
        ImageBuild
    ];
}

/// <summary>
/// Typed result of probing the installed <c>wslc</c> CLI. The WSL prerequisite floor stays
/// <see cref="WslVersionParser.MinimumVersion"/>; engines at or above the floor can still miss
/// optional flags, which callers surface as explicit Compatibility Review blockers or approximations.
/// </summary>
public sealed record WslcCapabilities
{
    public string Version { get; init; } = "unknown";
    public System.Version? ParsedVersion { get; init; }
    public bool ProbeSucceeded { get; init; }
    public bool MeetsMinimumVersion { get; init; }
    public IReadOnlyList<string> SupportedCapabilities { get; init; } = [];
    public IReadOnlyList<string> MissingCapabilities { get; init; } = [];

    public bool Supports(string capability) =>
        ProbeSucceeded
        && SupportedCapabilities.Contains(capability, StringComparer.Ordinal);

    public static WslcCapabilities Unavailable() => new()
    {
        Version = "unknown",
        ParsedVersion = null,
        ProbeSucceeded = false,
        MeetsMinimumVersion = false,
        SupportedCapabilities = [],
        MissingCapabilities = WslcCapabilityNames.All.ToList()
    };

    public static WslcCapabilities AllSupported(string version = "3.0.5.0", System.Version? parsedVersion = null)
    {
        var parsed = parsedVersion ?? (System.Version.TryParse(version, out var value) ? value : new System.Version(3, 0, 5, 0));
        return new WslcCapabilities
        {
            Version = version,
            ParsedVersion = parsed,
            ProbeSucceeded = true,
            MeetsMinimumVersion = WslVersionParser.IsSupported(parsed),
            SupportedCapabilities = WslcCapabilityNames.All.ToList(),
            MissingCapabilities = []
        };
    }
}
