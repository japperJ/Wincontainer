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

    /// <summary>
    /// Effective image tag for a Dockerfile-backed Compose Service when no <c>image:</c> is
    /// declared: <c>${project}-${service}</c>, lowercased and sanitized for image naming.
    /// Container naming is intentionally unchanged by Image Build support.
    /// </summary>
    public static string DefaultBuildImage(string project, string service)
    {
        var raw = $"{project}-{service}".Trim().ToLowerInvariant();
        var builder = new System.Text.StringBuilder(raw.Length);
        foreach (var character in raw)
        {
            if (char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or '-')
                builder.Append(character);
            else if (builder.Length > 0 && builder[^1] != '-')
                builder.Append('-');
        }

        var sanitized = builder.ToString().Trim('-', '_', '.');
        return sanitized.Length == 0 ? "compose-image" : sanitized;
    }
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
    public bool IsTmpfs { get; init; }
}

/// <summary>A value-backed top-level Compose secret. The value is intentionally not part of
/// any review or outcome contract; it is only available to the local protected store and the
/// staging projection while a project is being applied.</summary>
public sealed record ComposeSecretConfig
{
    public required string Name { get; init; }
    public required string Value { get; init; }
}

/// <summary>A value-backed top-level Compose config. Both file and inline content are normalized
/// to content before persistence so the source path is never retained in the project document.</summary>
public sealed record ComposeConfigConfig
{
    public required string Name { get; init; }
    public required string Content { get; init; }
}

public sealed record ComposeSecretMount
{
    public required string Source { get; init; }
    public required string Target { get; init; }
    public string? Mode { get; init; }
}

public sealed record ComposeConfigMount
{
    public required string Source { get; init; }
    public required string Target { get; init; }
    public string? Mode { get; init; }
}

public sealed record ComposeServiceNetwork
{
    public IReadOnlyList<string> Aliases { get; init; } = [];
}

public sealed record ComposeHealthcheck
{
    public IReadOnlyList<string> Test { get; init; } = [];
    public string? Interval { get; init; }
    public string? Timeout { get; init; }
    public int? Retries { get; init; }
    public string? StartPeriod { get; init; }
    public bool Disabled { get; init; }
}

public sealed record ComposeDeployResources
{
    public string? Cpus { get; init; }
    public string? Memory { get; init; }
    public int? PidsLimit { get; init; }
}

/// <summary>
/// Typed Image Build configuration for a Compose Service. <see cref="Context"/> and
/// <see cref="Dockerfile"/> are resolved to absolute paths when validation succeeds; Build
/// Arguments values are protected when persisted and must never appear in public payloads.
/// </summary>
public sealed record ComposeBuildConfig
{
    public string Context { get; init; } = string.Empty;
    public string? Dockerfile { get; init; }
    public IReadOnlyDictionary<string, string> Args { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
    public string? Target { get; init; }
    public IReadOnlyDictionary<string, string> Labels { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
    public bool Pull { get; init; }
    public bool NoCache { get; init; }

    public IReadOnlyList<string> ArgumentNames => Args.Keys
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToList();

    public WinContainers.Core.ImageBuildRequest ToImageBuildRequest(string tag) => new()
    {
        Tag = tag,
        ContextPath = Context,
        Dockerfile = Dockerfile,
        BuildArgs = Args.Count == 0 ? null : new Dictionary<string, string>(Args, StringComparer.Ordinal),
        Target = Target,
        Labels = Labels.Count == 0 ? null : new Dictionary<string, string>(Labels, StringComparer.Ordinal),
        NoCache = NoCache,
        Pull = Pull
    };
}

public sealed record ComposeServiceConfig
{
    public required string Name { get; init; }
    public required string Image { get; init; }
    public string? ContainerName { get; init; }
    public IReadOnlyList<string> Ports { get; init; } = [];
    public IReadOnlyList<ComposeVolumeMount> Volumes { get; init; } = [];
    public IReadOnlyDictionary<string, string> Environment { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
    public IReadOnlyList<string> Profiles { get; init; } = [];
    public IReadOnlyList<string> EnvFiles { get; init; } = [];
    public IReadOnlyList<ComposeSecretMount> Secrets { get; init; } = [];
    public IReadOnlyList<ComposeConfigMount> Configs { get; init; } = [];
    public IReadOnlyDictionary<string, string> DependsOn { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, ComposeServiceNetwork> Networks { get; init; } =
        new Dictionary<string, ComposeServiceNetwork>(StringComparer.Ordinal);
    public ComposeHealthcheck? Healthcheck { get; init; }
    public IReadOnlyList<string> Tmpfs { get; init; } = [];
    public IReadOnlyList<string> Dns { get; init; } = [];
    public IReadOnlyList<string> DnsSearch { get; init; } = [];
    public IReadOnlyList<string> DnsOptions { get; init; } = [];
    public IReadOnlyDictionary<string, string> ExtraHosts { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, string> Labels { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
    public string? Restart { get; init; }
    public string? StopGracePeriod { get; init; }
    public string? StopSignal { get; init; }
    public ComposeDeployResources? DeployResources { get; init; }
    public ComposeBuildConfig? Build { get; init; }
    public bool HasBuild => Build is not null;
}

/// <summary>
/// Profile activation follows Compose semantics: services without profiles are always active;
/// profiled services are active only when one of their profiles was selected.
/// </summary>
public static class ComposeProfiles
{
    public static bool IsServiceActive(ComposeServiceConfig service, IReadOnlyCollection<string>? selectedProfiles)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (service.Profiles.Count == 0)
            return true;
        if (selectedProfiles is null || selectedProfiles.Count == 0)
            return false;

        return service.Profiles.Any(profile =>
            selectedProfiles.Contains(profile, StringComparer.Ordinal));
    }

    public static IReadOnlyList<string> NormalizeSelection(IReadOnlyCollection<string>? profiles)
    {
        if (profiles is null || profiles.Count == 0)
            return [];

        return profiles
            .Where(profile => !string.IsNullOrWhiteSpace(profile))
            .Select(profile => profile.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(profile => profile, StringComparer.Ordinal)
            .ToList();
    }

    public static string SelectionKey(IReadOnlyCollection<string>? profiles)
        => string.Join("\n", NormalizeSelection(profiles));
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
    public IReadOnlyDictionary<string, ComposeSecretConfig> Secrets { get; init; } =
        new Dictionary<string, ComposeSecretConfig>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, ComposeConfigConfig> Configs { get; init; } =
        new Dictionary<string, ComposeConfigConfig>(StringComparer.Ordinal);
    public string ConfigHash { get; init; } = string.Empty;
    public IReadOnlyList<ComposeReviewRow> ReviewRows { get; init; } = [];
}

public sealed record ComposeAppliedServiceSnapshot(
    string Service,
    string ConfigHash,
    string Image,
    string? ContainerId,
    string? ContainerName,
    DateTimeOffset AppliedAt)
{
    /// <summary>
    /// Normalized per-service Desired Configuration fingerprint captured when this service
    /// was applied. Drives selective recreation after an app restart.
    /// </summary>
    public string? Fingerprint { get; init; }

    /// <summary>
    /// Runtime image identity (digest or image ID) observed when this service was applied.
    /// </summary>
    public string? ImageIdentity { get; init; }

    /// <summary>
    /// True when the container was created but post-start configuration (secondary networks,
    /// extra hosts) did not finish. A retry must reconcile the container instead of keeping it.
    /// </summary>
    public bool ConfigurationPending { get; init; }
}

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
    int VolumeCount)
{
    public IReadOnlyList<string> Profiles { get; init; } = [];

    /// <summary>Build Argument names only; values are protected and never part of public contracts.</summary>
    public IReadOnlyList<string> BuildArgumentNames { get; init; } = [];
}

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

    public IReadOnlyList<string> Profiles { get; init; } = [];

    /// <summary>The lifecycle operation this review token authorizes.</summary>
    public ComposeOperation Operation { get; init; } = ComposeOperation.Up;

    /// <summary>
    /// Reconciliation preview for the upcoming <c>up</c> operation produced by the same
    /// planner used during apply.
    /// </summary>
    public ComposeReconciliationPlan? Plan { get; init; }

    public bool HasBlockers => Rows.Any(row => row.Outcome == ComposeReviewOutcome.Blocked);

    public bool CanApply => !HasBlockers && (Plan?.CanApply ?? true);

    /// <summary>
    /// Rows surfaced in Compatibility Review summaries (desktop dialog and AI preview).
    /// Routine Supported rows stay hidden, but a Supported build row is included so
    /// build-backed services show their ImageBuild capability evidence and argument names.
    /// </summary>
    public IReadOnlyList<ComposeReviewRow> GetDisplayRows() =>
        Rows.Where(row =>
                row.Outcome != ComposeReviewOutcome.Supported
                || string.Equals(row.Setting, ComposeBuildSettings.Build, StringComparison.Ordinal))
            .ToList();
}

public sealed record ComposeProjectSummary(
    string ProjectName,
    string? SourcePath,
    string ConfigHash,
    IReadOnlyList<string> Services);

public sealed record ComposeImportRequest(string Yaml, string? Name = null, string? SourcePath = null)
{
    /// <summary>Full ordered file graph (first entry is the base Compose file).</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>Additional override files merged after the base YAML/file.</summary>
    public IReadOnlyList<string> MergeFiles { get; init; } = [];

    /// <summary>Explicit interpolation environment for deterministic/testing callers.</summary>
    public IReadOnlyDictionary<string, string?>? Environment { get; init; }

    /// <summary>
    /// Optional request-path identity. A conflicting explicit Compose <c>name</c> is rejected
    /// instead of silently creating or overwriting a different project.
    /// </summary>
    public string? ExpectedProjectName { get; init; }
}

public sealed record ComposeImportResult(ComposeProjectSummary Project, ComposeReview Review);

public sealed record ComposeServiceStatus(
    string Service,
    string State,
    string? ContainerId = null,
    string? ContainerName = null);

public sealed record ComposeProjectStatus(
    string ProjectName,
    string ConfigHash,
    IReadOnlyList<ComposeServiceStatus> Services)
{
    public string? SourcePath { get; init; }
}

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
    string? Error = null)
{
    /// <summary>
    /// Underlying failure classification for build outcomes (for example
    /// <c>policy_blocked</c> or <c>build_failed</c>). Never contains Build Arguments values.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FailureKind { get; init; }
}

public sealed record ComposeApplyOutcome
{
    public required string ProjectName { get; init; }
    public required ComposeOperation Operation { get; init; }
    public bool Success { get; init; }
    public string? FailureReason { get; init; }

    /// <summary>
    /// Underlying failure classification for build failures when available.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FailureKind { get; init; }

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
