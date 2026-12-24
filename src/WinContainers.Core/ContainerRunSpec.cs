namespace WinContainers.Core;

/// <summary>
/// Typed options for a single container run. Compose orchestration passes this shape to
/// <c>IWslcDriver</c> instead of raw command-line arguments so command construction stays typed.
/// </summary>
public sealed record ContainerRunSpec
{
    public required string Image { get; init; }
    public string? Name { get; init; }
    public IReadOnlyList<string> Ports { get; init; } = [];
    public IReadOnlyList<string> Volumes { get; init; } = [];
    public IReadOnlyList<string> Environment { get; init; } = [];
    public string? Network { get; init; }
    public IReadOnlyList<string> NetworkAliases { get; init; } = [];
    public IReadOnlyList<string> Tmpfs { get; init; } = [];
    public IReadOnlyList<string> Dns { get; init; } = [];
    public IReadOnlyList<string> DnsSearch { get; init; } = [];
    public IReadOnlyList<string> DnsOptions { get; init; } = [];
    public string? RestartPolicy { get; init; }
    public string? StopSignal { get; init; }
    public int? StopTimeoutSeconds { get; init; }
    public string? CpuLimit { get; init; }
    public string? MemoryLimit { get; init; }
    public int? PidsLimit { get; init; }
    public IReadOnlyDictionary<string, string> ExtraHosts { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
    public string? Entrypoint { get; init; }
    public string? Command { get; init; }
    public ContainerHealthcheckSpec? Healthcheck { get; init; }
    public IReadOnlyDictionary<string, string> Labels { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>Typed health-check options passed to the WSLC run command.</summary>
public sealed record ContainerHealthcheckSpec
{
    public IReadOnlyList<string> Test { get; init; } = [];
    public string? Interval { get; init; }
    public string? Timeout { get; init; }
    public int? Retries { get; init; }
    public string? StartPeriod { get; init; }
    public bool Disabled { get; init; }
}
