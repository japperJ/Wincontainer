using System.Text;
using System.Text.Json;
using WinContainers.Core.Compose;

namespace WinContainers.Runtime.Compose;

/// <summary>
/// Persists Compose Projects in a single local <c>compose-projects.json</c> document.
/// Secret-bearing environment values are protected through <see cref="IContainerConfigProtector"/>
/// before any file I/O; records that claim protection this process cannot satisfy fail closed.
/// </summary>
public sealed class ComposeProjectStore
{
    private const string FormatId = "wincontainers.compose-projects";
    private const int CurrentVersion = 1;
    private const string FileName = "compose-projects.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly IContainerConfigProtector _protector;
    private readonly Lock _gate = new();

    public ComposeProjectStore(string storageDirectory, IContainerConfigProtector protector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        StorageDirectory = storageDirectory;
    }

    public static string DefaultStorageDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinContainers");

    public string StorageDirectory { get; }

    public string GetFilePath() => Path.Combine(StorageDirectory, FileName);

    public void Save(ComposeProject project)
    {
        ArgumentNullException.ThrowIfNull(project);

        var document = new ProjectDocument
        {
            Desired = ToDesiredDocument(project.Desired),
            Applied = ToAppliedDocument(project.Applied),
            CreatedAt = project.CreatedAt,
            UpdatedAt = project.UpdatedAt
        };

        lock (_gate)
        {
            var store = ReadDocument(forWrite: true) ?? new StoreDocument
            {
                Format = FormatId,
                Version = CurrentVersion,
                Protection = _protector.ProtectionScheme,
                Projects = []
            };

            var projects = store.Projects ?? [];
            var index = projects.FindIndex(existing =>
                string.Equals(existing.Desired.ProjectName, project.Desired.ProjectName, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                projects[index] = document;
            else
                projects.Add(document);
            store.Projects = projects;

            var json = JsonSerializer.Serialize(store, JsonOptions);
            WriteAtomically(GetFilePath(), json);
        }
    }

    public ComposeProject? Get(string projectName)
    {
        if (string.IsNullOrWhiteSpace(projectName))
            return null;

        lock (_gate)
        {
            var store = ReadDocument();
            if (store is null)
                return null;

            var projects = store.Projects ?? [];
            var document = projects.FirstOrDefault(project =>
                string.Equals(project.Desired.ProjectName, projectName, StringComparison.OrdinalIgnoreCase));
            return document is null ? null : ToProject(document);
        }
    }

    public IReadOnlyList<ComposeProject> List()
    {
        lock (_gate)
        {
            var store = ReadDocument();
            if (store is null)
                return [];
            return (store.Projects ?? []).Select(ToProject).ToList();
        }
    }

    public bool Delete(string projectName)
    {
        if (string.IsNullOrWhiteSpace(projectName))
            return false;

        lock (_gate)
        {
            var store = ReadDocument(forWrite: true);
            if (store is null)
                return false;

            store.Projects ??= [];
            var removed = store.Projects.RemoveAll(project =>
                string.Equals(project.Desired.ProjectName, projectName, StringComparison.OrdinalIgnoreCase));
            if (removed == 0)
                return false;

            var json = JsonSerializer.Serialize(store, JsonOptions);
            WriteAtomically(GetFilePath(), json);
            return true;
        }
    }

    private StoreDocument? ReadDocument(bool forWrite = false)
    {
        var path = GetFilePath();
        if (!File.Exists(path))
            return null;

        try
        {
            var json = File.ReadAllText(path);
            var document = JsonSerializer.Deserialize<StoreDocument>(json, JsonOptions);
            if (document is null)
                throw new InvalidDataException("The saved Compose Project store is empty or invalid.");

            if (!string.Equals(document.Format, FormatId, StringComparison.Ordinal)
                || document.Version != CurrentVersion
                || !string.Equals(document.Protection, _protector.ProtectionScheme, StringComparison.Ordinal))
            {
                throw new InvalidDataException("The saved Compose Project store has an incompatible format or protection scheme.");
            }

            document.Projects ??= [];
            if (forWrite)
            {
                // Verify protected fields can still be decrypted before overwriting the file;
                // otherwise a save would silently discard projects this process cannot read.
                foreach (var project in document.Projects)
                    _ = ToProject(project);
            }

            return document;
        }
        catch (Exception ex)
        {
            if (forWrite)
            {
                throw new InvalidOperationException(
                    "The saved Compose Project store could not be read; refusing to overwrite it.",
                    ex);
            }

            // Fail closed for reads: a corrupt or unusable store reports no project instead of
            // exposing unverified data.
            return null;
        }
    }

    private DesiredDocument ToDesiredDocument(ComposeDesiredConfiguration desired)
    {
        var services = new List<ServiceDocument>();
        foreach (var pair in desired.Services.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var service = pair.Value;
            string? protectedEnvironment = null;
            if (service.Environment.Count > 0)
            {
                var serialized = JsonSerializer.Serialize(service.Environment, JsonOptions);
                protectedEnvironment = _protector.Protect(serialized);
            }

            string? protectedBuildArgs = null;
            if (service.Build is { Args.Count: > 0 } buildConfig)
            {
                var serialized = JsonSerializer.Serialize(buildConfig.Args, JsonOptions);
                protectedBuildArgs = _protector.Protect(serialized);
            }

            services.Add(new ServiceDocument
            {
                Name = service.Name,
                Image = service.Image,
                ContainerName = service.ContainerName,
                Ports = service.Ports.ToList(),
                Volumes = service.Volumes.Select(volume => new VolumeDocument
                {
                    Source = volume.Source,
                    Target = volume.Target,
                    Mode = volume.Mode,
                    IsNamedVolume = volume.IsNamedVolume,
                    IsTmpfs = volume.IsTmpfs
                }).ToList(),
                Tmpfs = service.Tmpfs.ToList(),
                Dns = service.Dns.ToList(),
                DnsSearch = service.DnsSearch.ToList(),
                DnsOptions = service.DnsOptions.ToList(),
                ExtraHosts = service.ExtraHosts.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
                Labels = service.Labels.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
                Restart = service.Restart,
                StopGracePeriod = service.StopGracePeriod,
                StopSignal = service.StopSignal,
                DeployResources = service.DeployResources is { } resources
                    ? new DeployResourcesDocument
                    {
                        Cpus = resources.Cpus,
                        Memory = resources.Memory,
                        PidsLimit = resources.PidsLimit
                    }
                    : null,
                Profiles = service.Profiles.ToList(),
                EnvFiles = service.EnvFiles.ToList(),
                DependsOn = service.DependsOn
                    .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                    .Select(entry => new DependencyDocument
                    {
                        Service = entry.Key,
                        Condition = entry.Value
                    }).ToList(),
                Networks = service.Networks
                    .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                    .Select(entry => new NetworkDocument
                    {
                        Name = entry.Key,
                        Aliases = entry.Value.Aliases.ToList()
                    }).ToList(),
                Secrets = service.Secrets.Select(secret => new MountDocument
                {
                    Source = secret.Source,
                    ProtectedTarget = _protector.Protect(secret.Target),
                    Mode = secret.Mode
                }).ToList(),
                Configs = service.Configs.Select(config => new MountDocument
                {
                    Source = config.Source,
                    ProtectedTarget = _protector.Protect(config.Target),
                    Mode = config.Mode
                }).ToList(),
                Healthcheck = service.Healthcheck is { } healthcheck
                    ? new HealthcheckDocument
                    {
                        Test = healthcheck.Test.ToList(),
                        Interval = healthcheck.Interval,
                        Timeout = healthcheck.Timeout,
                        Retries = healthcheck.Retries,
                        StartPeriod = healthcheck.StartPeriod,
                        Disabled = healthcheck.Disabled
                    }
                    : null,
                HasBuild = service.HasBuild,
                Build = service.Build is { } storedBuild
                    ? new BuildDocument
                    {
                        Context = storedBuild.Context,
                        Dockerfile = storedBuild.Dockerfile,
                        Target = storedBuild.Target,
                        Labels = storedBuild.Labels.ToDictionary(
                            pair => pair.Key,
                            pair => pair.Value,
                            StringComparer.Ordinal),
                        Pull = storedBuild.Pull,
                        NoCache = storedBuild.NoCache,
                        ProtectedArgs = protectedBuildArgs
                    }
                    : null,
                ProtectedEnvironment = protectedEnvironment
            });
        }

        return new DesiredDocument
        {
            ProjectName = desired.ProjectName,
            SourcePath = desired.SourcePath,
            ConfigHash = desired.ConfigHash,
            Services = services,
            Networks = desired.Networks.Values
                .OrderBy(network => network.Name, StringComparer.Ordinal)
                .Select(network => new DeclaredNetworkDocument
                {
                    Name = network.Name,
                    External = network.External,
                    RuntimeNameOverride = network.RuntimeNameOverride
                }).ToList(),
            Volumes = desired.Volumes.Values
                .OrderBy(volume => volume.Name, StringComparer.Ordinal)
                .Select(volume => new DeclaredVolumeDocument
                {
                    Name = volume.Name,
                    External = volume.External,
                    RuntimeNameOverride = volume.RuntimeNameOverride
                }).ToList(),
            Secrets = desired.Secrets.Values
                .OrderBy(secret => secret.Name, StringComparer.Ordinal)
                .Select(secret => new ProtectedValueDocument
                {
                    Name = secret.Name,
                    ProtectedValue = _protector.Protect(secret.Value)
                }).ToList(),
            Configs = desired.Configs.Values
                .OrderBy(config => config.Name, StringComparer.Ordinal)
                .Select(config => new ProtectedValueDocument
                {
                    Name = config.Name,
                    ProtectedValue = _protector.Protect(config.Content)
                }).ToList(),
            ReviewRows = desired.ReviewRows
                .Where(row => !ComposeBuildReview.IsRecomputableRow(row))
                .Select(row => new RowDocument
                {
                    Service = row.Service,
                    Setting = row.Setting,
                    Outcome = row.Outcome,
                    Message = row.Message
                }).ToList()
        };
    }

    private static AppliedDocument? ToAppliedDocument(ComposeAppliedSnapshot? applied)
    {
        if (applied is null)
            return null;

        return new AppliedDocument
        {
            ConfigHash = applied.ConfigHash,
            Services = applied.Services.OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => new AppliedServiceDocument
                {
                    Service = entry.Value.Service,
                    ConfigHash = entry.Value.ConfigHash,
                    Image = entry.Value.Image,
                    ContainerId = entry.Value.ContainerId,
                    ContainerName = entry.Value.ContainerName,
                    Fingerprint = entry.Value.Fingerprint,
                    ImageIdentity = entry.Value.ImageIdentity,
                    ConfigurationPending = entry.Value.ConfigurationPending,
                    AppliedAt = entry.Value.AppliedAt
                }).ToList(),
            CreatedNetworks = applied.CreatedNetworks.ToList(),
            CreatedVolumes = applied.CreatedVolumes.ToList(),
            AppliedAt = applied.AppliedAt
        };
    }

    private ComposeProject ToProject(ProjectDocument document)
    {
        var services = new Dictionary<string, ComposeServiceConfig>(StringComparer.Ordinal);
        var secrets = (document.Desired.Secrets ?? [])
            .ToDictionary(
                secret => secret.Name,
                secret => new ComposeSecretConfig
                {
                    Name = secret.Name,
                    Value = _protector.Unprotect(secret.ProtectedValue)
                },
                StringComparer.Ordinal);
        var configs = (document.Desired.Configs ?? [])
            .ToDictionary(
                config => config.Name,
                config => new ComposeConfigConfig
                {
                    Name = config.Name,
                    Content = _protector.Unprotect(config.ProtectedValue)
                },
                StringComparer.Ordinal);
        foreach (var service in document.Desired.Services ?? [])
        {
            Dictionary<string, string> environment;
            if (string.IsNullOrEmpty(service.ProtectedEnvironment))
            {
                environment = new Dictionary<string, string>(StringComparer.Ordinal);
            }
            else
            {
                var plaintext = _protector.Unprotect(service.ProtectedEnvironment);
                environment = JsonSerializer.Deserialize<Dictionary<string, string>>(plaintext, JsonOptions)
                    ?? new Dictionary<string, string>(StringComparer.Ordinal);
            }

            var dependsOn = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var dependency in service.DependsOn ?? [])
                dependsOn[dependency.Service] = dependency.Condition;

            var serviceNetworks = new Dictionary<string, ComposeServiceNetwork>(StringComparer.Ordinal);
            foreach (var network in service.Networks ?? [])
            {
                serviceNetworks[network.Name] = new ComposeServiceNetwork
                {
                    Aliases = network.Aliases?.ToList() ?? []
                };
            }

            ComposeHealthcheck? healthcheck = null;
            if (service.Healthcheck is { } healthcheckDocument)
            {
                healthcheck = new ComposeHealthcheck
                {
                    Test = healthcheckDocument.Test?.ToList() ?? [],
                    Interval = healthcheckDocument.Interval,
                    Timeout = healthcheckDocument.Timeout,
                    Retries = healthcheckDocument.Retries,
                    StartPeriod = healthcheckDocument.StartPeriod,
                    Disabled = healthcheckDocument.Disabled
                };
            }

            ComposeBuildConfig? build = null;
            if (service.Build is { } buildDocument)
            {
                Dictionary<string, string> buildArgs;
                if (string.IsNullOrEmpty(buildDocument.ProtectedArgs))
                {
                    buildArgs = new Dictionary<string, string>(StringComparer.Ordinal);
                }
                else
                {
                    var plaintext = _protector.Unprotect(buildDocument.ProtectedArgs);
                    buildArgs = JsonSerializer.Deserialize<Dictionary<string, string>>(plaintext, JsonOptions)
                        ?? new Dictionary<string, string>(StringComparer.Ordinal);
                }

                build = new ComposeBuildConfig
                {
                    Context = buildDocument.Context,
                    Dockerfile = buildDocument.Dockerfile,
                    Args = buildArgs,
                    Target = buildDocument.Target,
                    Labels = buildDocument.Labels is null
                        ? new Dictionary<string, string>(StringComparer.Ordinal)
                        : new Dictionary<string, string>(buildDocument.Labels, StringComparer.Ordinal),
                    Pull = buildDocument.Pull,
                    NoCache = buildDocument.NoCache
                };
            }

            services[service.Name] = new ComposeServiceConfig
            {
                Name = service.Name,
                Image = service.Image,
                ContainerName = service.ContainerName,
                Ports = service.Ports?.ToList() ?? [],
                Volumes = service.Volumes?.Select(volume => new ComposeVolumeMount
                {
                    Source = volume.Source,
                    Target = volume.Target,
                    Mode = volume.Mode,
                    IsNamedVolume = volume.IsNamedVolume,
                    IsTmpfs = volume.IsTmpfs
                }).ToList() ?? [],
                Tmpfs = service.Tmpfs?.ToList() ?? [],
                Dns = service.Dns?.ToList() ?? [],
                DnsSearch = service.DnsSearch?.ToList() ?? [],
                DnsOptions = service.DnsOptions?.ToList() ?? [],
                ExtraHosts = service.ExtraHosts is null
                    ? new Dictionary<string, string>(StringComparer.Ordinal)
                    : new Dictionary<string, string>(service.ExtraHosts, StringComparer.Ordinal),
                Labels = service.Labels is null
                    ? new Dictionary<string, string>(StringComparer.Ordinal)
                    : new Dictionary<string, string>(service.Labels, StringComparer.Ordinal),
                Restart = service.Restart,
                StopGracePeriod = service.StopGracePeriod,
                StopSignal = service.StopSignal,
                DeployResources = service.DeployResources is { } resources
                    ? new ComposeDeployResources
                    {
                        Cpus = resources.Cpus,
                        Memory = resources.Memory,
                        PidsLimit = resources.PidsLimit
                    }
                    : null,
                Environment = environment,
                Profiles = service.Profiles?.ToList() ?? [],
                EnvFiles = service.EnvFiles?.ToList() ?? [],
                DependsOn = dependsOn,
                Networks = serviceNetworks,
                Secrets = service.Secrets?.Select(secret => new ComposeSecretMount
                {
                    Source = secret.Source,
                    Target = UnprotectTarget(secret),
                    Mode = secret.Mode
                }).ToList() ?? [],
                Configs = service.Configs?.Select(config => new ComposeConfigMount
                {
                    Source = config.Source,
                    Target = UnprotectTarget(config),
                    Mode = config.Mode
                }).ToList() ?? [],
                Healthcheck = healthcheck,
                Build = build
            };
        }

        var networks = new Dictionary<string, ComposeNetworkConfig>(StringComparer.Ordinal);
        foreach (var network in document.Desired.Networks ?? [])
        {
            networks[network.Name] = new ComposeNetworkConfig
            {
                Name = network.Name,
                External = network.External,
                RuntimeNameOverride = network.RuntimeNameOverride
            };
        }

        var volumes = new Dictionary<string, ComposeVolumeConfig>(StringComparer.Ordinal);
        foreach (var volume in document.Desired.Volumes ?? [])
        {
            volumes[volume.Name] = new ComposeVolumeConfig
            {
                Name = volume.Name,
                External = volume.External,
                RuntimeNameOverride = volume.RuntimeNameOverride
            };
        }

        var desired = new ComposeDesiredConfiguration
        {
            ProjectName = document.Desired.ProjectName,
            SourcePath = document.Desired.SourcePath,
            ConfigHash = document.Desired.ConfigHash,
            Services = services,
            Networks = networks,
            Volumes = volumes,
            Secrets = secrets,
            Configs = configs,
            ReviewRows = document.Desired.ReviewRows?.Select(row => new ComposeReviewRow(
                row.Service,
                row.Setting,
                row.Outcome,
                row.Message))
                .Where(row => !ComposeBuildReview.IsRecomputableRow(row))
                .ToList() ?? []
        };

        ComposeAppliedSnapshot? applied = null;
        if (document.Applied is { } appliedDocument)
        {
            var appliedServices = new Dictionary<string, ComposeAppliedServiceSnapshot>(StringComparer.Ordinal);
            foreach (var service in appliedDocument.Services ?? [])
            {
                appliedServices[service.Service] = new ComposeAppliedServiceSnapshot(
                    service.Service,
                    service.ConfigHash,
                    service.Image,
                    service.ContainerId,
                    service.ContainerName,
                    service.AppliedAt)
                {
                    Fingerprint = service.Fingerprint,
                    ImageIdentity = service.ImageIdentity,
                    ConfigurationPending = service.ConfigurationPending
                };
            }

            applied = new ComposeAppliedSnapshot
            {
                ConfigHash = appliedDocument.ConfigHash,
                Services = appliedServices,
                CreatedNetworks = appliedDocument.CreatedNetworks?.ToList() ?? [],
                CreatedVolumes = appliedDocument.CreatedVolumes?.ToList() ?? [],
                AppliedAt = appliedDocument.AppliedAt
            };
        }

        return new ComposeProject
        {
            Desired = desired,
            Applied = applied,
            CreatedAt = document.CreatedAt,
            UpdatedAt = document.UpdatedAt
        };
    }

    private void WriteAtomically(string path, string json)
    {
        Directory.CreateDirectory(StorageDirectory);
        var tempPath = Path.Combine(
            StorageDirectory,
            $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Best effort cleanup of the temporary file.
            }

            throw;
        }
    }

    private sealed class StoreDocument
    {
        public string? Format { get; set; }
        public int Version { get; set; }
        public string? Protection { get; set; }
        public List<ProjectDocument>? Projects { get; set; } = [];
    }

    private sealed class ProjectDocument
    {
        public DesiredDocument Desired { get; set; } = new();
        public AppliedDocument? Applied { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }

    private sealed class DesiredDocument
    {
        public string ProjectName { get; set; } = string.Empty;
        public string? SourcePath { get; set; }
        public string ConfigHash { get; set; } = string.Empty;
        public List<ServiceDocument>? Services { get; set; } = [];
        public List<DeclaredNetworkDocument>? Networks { get; set; } = [];
        public List<DeclaredVolumeDocument>? Volumes { get; set; } = [];
        public List<ProtectedValueDocument>? Secrets { get; set; } = [];
        public List<ProtectedValueDocument>? Configs { get; set; } = [];
        public List<RowDocument>? ReviewRows { get; set; } = [];
    }

    private sealed class DeclaredNetworkDocument
    {
        public string Name { get; set; } = string.Empty;
        public bool External { get; set; }
        public string? RuntimeNameOverride { get; set; }
    }

    private sealed class DeclaredVolumeDocument
    {
        public string Name { get; set; } = string.Empty;
        public bool External { get; set; }
        public string? RuntimeNameOverride { get; set; }
    }

    private sealed class ServiceDocument
    {
        public string Name { get; set; } = string.Empty;
        public string Image { get; set; } = string.Empty;
        public string? ContainerName { get; set; }
        public List<string>? Ports { get; set; } = [];
        public List<VolumeDocument>? Volumes { get; set; } = [];
        public List<string>? Tmpfs { get; set; } = [];
        public List<string>? Dns { get; set; } = [];
        public List<string>? DnsSearch { get; set; } = [];
        public List<string>? DnsOptions { get; set; } = [];
        public Dictionary<string, string>? ExtraHosts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, string>? Labels { get; set; } = new(StringComparer.Ordinal);
        public string? Restart { get; set; }
        public string? StopGracePeriod { get; set; }
        public string? StopSignal { get; set; }
        public DeployResourcesDocument? DeployResources { get; set; }
        public List<string>? Profiles { get; set; } = [];
        public List<string>? EnvFiles { get; set; } = [];
        public List<DependencyDocument>? DependsOn { get; set; } = [];
        public List<NetworkDocument>? Networks { get; set; } = [];
        public List<MountDocument>? Secrets { get; set; } = [];
        public List<MountDocument>? Configs { get; set; } = [];
        public HealthcheckDocument? Healthcheck { get; set; }
        public bool HasBuild { get; set; }
        public BuildDocument? Build { get; set; }
        public string? ProtectedEnvironment { get; set; }
    }

    private sealed class BuildDocument
    {
        public string Context { get; set; } = string.Empty;
        public string? Dockerfile { get; set; }
        public string? Target { get; set; }
        public Dictionary<string, string>? Labels { get; set; } = new(StringComparer.Ordinal);
        public bool Pull { get; set; }
        public bool NoCache { get; set; }
        public string? ProtectedArgs { get; set; }
    }

    private sealed class DependencyDocument
    {
        public string Service { get; set; } = string.Empty;
        public string Condition { get; set; } = string.Empty;
    }

    private sealed class NetworkDocument
    {
        public string Name { get; set; } = string.Empty;
        public List<string>? Aliases { get; set; } = [];
    }

    private sealed class HealthcheckDocument
    {
        public List<string>? Test { get; set; } = [];
        public string? Interval { get; set; }
        public string? Timeout { get; set; }
        public int? Retries { get; set; }
        public string? StartPeriod { get; set; }
        public bool Disabled { get; set; }
    }

    private sealed class VolumeDocument
    {
        public string Source { get; set; } = string.Empty;
        public string Target { get; set; } = string.Empty;
        public string? Mode { get; set; }
        public bool IsNamedVolume { get; set; }
        public bool IsTmpfs { get; set; }
    }

    private string UnprotectTarget(MountDocument mount) =>
        !string.IsNullOrEmpty(mount.ProtectedTarget)
            ? _protector.Unprotect(mount.ProtectedTarget)
            : mount.Target ?? string.Empty;

    private sealed class MountDocument
    {
        public string Source { get; set; } = string.Empty;
        public string? ProtectedTarget { get; set; }
        public string? Target { get; set; }
        public string? Mode { get; set; }
    }

    private sealed class ProtectedValueDocument
    {
        public string Name { get; set; } = string.Empty;
        public string ProtectedValue { get; set; } = string.Empty;
    }

    private sealed class DeployResourcesDocument
    {
        public string? Cpus { get; set; }
        public string? Memory { get; set; }
        public int? PidsLimit { get; set; }
    }

    private sealed class RowDocument
    {
        public string Service { get; set; } = string.Empty;
        public string Setting { get; set; } = string.Empty;
        public ComposeReviewOutcome Outcome { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    private sealed class AppliedDocument
    {
        public string ConfigHash { get; set; } = string.Empty;
        public List<AppliedServiceDocument>? Services { get; set; } = [];
        public List<string>? CreatedNetworks { get; set; } = [];
        public List<string>? CreatedVolumes { get; set; } = [];
        public DateTimeOffset AppliedAt { get; set; }
    }

    private sealed class AppliedServiceDocument
    {
        public string Service { get; set; } = string.Empty;
        public string ConfigHash { get; set; } = string.Empty;
        public string Image { get; set; } = string.Empty;
        public string? ContainerId { get; set; }
        public string? ContainerName { get; set; }
        public string? Fingerprint { get; set; }
        public string? ImageIdentity { get; set; }
        public bool ConfigurationPending { get; set; }
        public DateTimeOffset AppliedAt { get; set; }
    }
}
