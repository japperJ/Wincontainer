using System.Text.Json.Serialization;

namespace WinContainers.Core.Compose;

/// <summary>
/// Ownership and identification labels applied to Project-Owned Resources. These labels are
/// the durable record of project ownership after app restarts and drive status and teardown.
/// </summary>
public static class ComposeLabels
{
    public const string Project = "wincontainer.compose.project";
    public const string Service = "wincontainer.compose.service";
    public const string ConfigHash = "wincontainer.compose.config-hash";
    public const string Managed = "wincontainer.compose.managed";
    public const string Resource = "wincontainer.compose.resource";
    public const string ManagedValue = "true";

    public static IReadOnlyDictionary<string, string> ForContainer(string project, string service, string configHash) =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Project] = project,
            [Service] = service,
            [ConfigHash] = configHash,
            [Managed] = ManagedValue
        };

    public static IReadOnlyDictionary<string, string> ForNetwork(string project) =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Project] = project,
            [Managed] = ManagedValue,
            [Resource] = "network"
        };

    public static IReadOnlyDictionary<string, string> ForVolume(string project) =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Project] = project,
            [Managed] = ManagedValue,
            [Resource] = "volume"
        };
}

/// <summary>
/// Project resource naming shared by review, apply, status, and teardown.
/// </summary>
public static class ComposeResourceNaming
{
    public const string DefaultNetworkKey = "default";

    public static string DefaultNetwork(string project) => $"{project}_default";

    public static string Network(string project, string network) =>
        string.Equals(network, DefaultNetworkKey, StringComparison.Ordinal)
            ? DefaultNetwork(project)
            : $"{project}_{network}";

    public static string Volume(string project, string volume) => $"{project}_{volume}";

    public static string Network(string project, ComposeNetworkConfig network) =>
        network.External ? network.RuntimeName : Network(project, network.Name);

    public static string Volume(string project, ComposeVolumeConfig volume) =>
        volume.External ? volume.RuntimeName : Volume(project, volume.Name);

    public static string DefaultContainer(string project, string service) => $"{project}_{service}";
}

/// <summary>
/// A top-level Compose network declaration. External networks are referenced by their
/// declared runtime name and are never created, prefixed, owned, or removed by Wincontainer.
/// </summary>
public sealed record ComposeNetworkConfig
{
    public required string Name { get; init; }
    public bool External { get; init; }
    public string? RuntimeNameOverride { get; init; }

    public string RuntimeName => string.IsNullOrWhiteSpace(RuntimeNameOverride) ? Name : RuntimeNameOverride;
}

/// <summary>
/// A top-level Compose volume declaration. External volumes are referenced by their
/// declared runtime name and are never created, prefixed, owned, or removed by Wincontainer.
/// </summary>
public sealed record ComposeVolumeConfig
{
    public required string Name { get; init; }
    public bool External { get; init; }
    public string? RuntimeNameOverride { get; init; }

    public string RuntimeName => string.IsNullOrWhiteSpace(RuntimeNameOverride) ? Name : RuntimeNameOverride;
}

public sealed record ComposeVolumeMount
{
    public required string Source { get; init; }
    public required string Target { get; init; }
    public string? Mode { get; init; }
    public bool IsNamedVolume { get; init; }
}

public sealed record ComposeServiceConfig
{
    public required string Name { get; init; }
    public required string Image { get; init; }
    public string? ContainerName { get; init; }
    public IReadOnlyList<string> Ports { get; init; } = [];
    public IReadOnlyList<ComposeVolumeMount> Volumes { get; init; } = [];
    public IReadOnlyList<string> Networks { get; init; } = [];
    public IReadOnlyDictionary<string, string> Environment { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

public sealed record ComposeDesiredConfiguration
{
    public required string ProjectName { get; init; }
    public string? SourcePath { get; init; }
    public required IReadOnlyDictionary<string, ComposeServiceConfig> Services { get; init; }
    public IReadOnlyDictionary<string, ComposeNetworkConfig> Networks { get; init; } =
        new Dictionary<string, ComposeNetworkConfig>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, ComposeVolumeConfig> Volumes { get; init; } =
        new Dictionary<string, ComposeVolumeConfig>(StringComparer.Ordinal);
    public string ConfigHash { get; init; } = string.Empty;
    public IReadOnlyList<ComposeReviewRow> ReviewRows { get; init; } = [];
}

public sealed record ComposeAppliedServiceSnapshot(
    string Service,
    string ConfigHash,
    string Image,
    string? ContainerId,
    string? ContainerName,
    DateTimeOffset AppliedAt);

public sealed record ComposeAppliedSnapshot
{
    public string ConfigHash { get; init; } = string.Empty;
    public IReadOnlyDictionary<string, ComposeAppliedServiceSnapshot> Services { get; init; } =
        new Dictionary<string, ComposeAppliedServiceSnapshot>(StringComparer.Ordinal);
    public IReadOnlyList<string> CreatedNetworks { get; init; } = [];
    public IReadOnlyList<string> CreatedVolumes { get; init; } = [];
    public DateTimeOffset AppliedAt { get; init; }
}

public sealed record ComposeProject
{
    public required ComposeDesiredConfiguration Desired { get; init; }
    public ComposeAppliedSnapshot? Applied { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<ComposeReviewOutcome>))]
public enum ComposeReviewOutcome
{
    [JsonStringEnumMemberName("supported")]
    Supported,

    [JsonStringEnumMemberName("approximated")]
    Approximated,

    [JsonStringEnumMemberName("ignored-warning")]
    Ignored,

    [JsonStringEnumMemberName("blocked")]
    Blocked
}

public sealed record ComposeReviewRow(
    string Service,
    string Setting,
    ComposeReviewOutcome Outcome,
    string Message);

public sealed record ComposeEngineEvidence(
    string Version,
    bool MeetsMinimumVersion,
    bool Probed,
    IReadOnlyList<string> SupportedCapabilities,
    IReadOnlyList<string> MissingCapabilities);

public sealed record ComposeInventoryEvidence(
    int Containers,
    int Volumes,
    int Networks,
    int Images,
    bool Available);

public sealed record ComposeServiceSummary(
    string Service,
    string Image,
    string? ContainerName,
    IReadOnlyList<string> Ports,
    IReadOnlyList<string> EnvironmentVariables,
    int VolumeCount);

public sealed record ComposeReview(
    string ProjectName,
    string ConfigHash,
    string ReviewToken,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<ComposeReviewRow> Rows,
    IReadOnlyList<ComposeServiceSummary> Services)
{
    public ComposeEngineEvidence? Engine { get; init; }

    public ComposeInventoryEvidence? Inventory { get; init; }

    [JsonIgnore]
    public string InventoryFingerprint { get; init; } = string.Empty;

    [JsonIgnore]
    public string ImageFingerprint { get; init; } = string.Empty;

    public bool HasBlockers => Rows.Any(row => row.Outcome == ComposeReviewOutcome.Blocked);

    public bool CanApply => !HasBlockers;
}

public sealed record ComposeProjectSummary(
    string ProjectName,
    string? SourcePath,
    string ConfigHash,
    IReadOnlyList<string> Services);

public sealed record ComposeImportRequest(string Yaml, string? Name = null, string? SourcePath = null);

public sealed record ComposeImportResult(ComposeProjectSummary Project, ComposeReview Review);

public sealed record ComposeServiceStatus(
    string Service,
    string State,
    string? ContainerId = null,
    string? ContainerName = null);

public sealed record ComposeProjectStatus(
    string ProjectName,
    string ConfigHash,
    IReadOnlyList<ComposeServiceStatus> Services);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ComposeOperation
{
    Up,
    Down,
    Restart,
    Stop,
    Remove
}

public sealed record ComposeServiceOutcome(
    string Service,
    string Action,
    string Status,
    string? ContainerId = null,
    string? Error = null);

public sealed record ComposeApplyOutcome
{
    public required string ProjectName { get; init; }
    public required ComposeOperation Operation { get; init; }
    public bool Success { get; init; }
    public string? FailureReason { get; init; }
    public string? Message { get; init; }
    public IReadOnlyList<ComposeServiceOutcome> Services { get; init; } = [];
    public IReadOnlyList<string> CreatedResources { get; init; } = [];
    public IReadOnlyList<string> RetainedResources { get; init; } = [];

    public static ComposeApplyOutcome Refused(
        string projectName,
        ComposeOperation operation,
        string failureReason,
        string message) => new()
        {
            ProjectName = projectName,
            Operation = operation,
            Success = false,
            FailureReason = failureReason,
            Message = message
        };
}
