using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using WinContainers.Core;
using WinContainers.Core.Compose;

namespace WinContainers.Runtime.Compose;

/// <summary>
/// Fail-closed Compose parser supporting a base file plus sibling override or explicit merge
/// list, <c>.env</c>, <c>env_file</c>, full <c>${VAR}</c> interpolation, YAML anchors/merge
/// keys/block scalars, and profiles. Unsupported settings are recorded as review rows instead
/// of being silently dropped. Diagnostics are value-free.
/// </summary>
public static class ComposeFileParser
{
    private const string DefaultProjectName = "compose-project";

    private static readonly Regex ValidProjectName = new(
        "^[a-z0-9][a-z0-9_-]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ValidServiceName = new(
        "^[A-Za-z0-9][A-Za-z0-9_.-]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ValidProfileName = new(
        "^[A-Za-z0-9][A-Za-z0-9_.-]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DrivePath = new(
        "^[A-Za-z]:[\\\\/]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> AllowedHealthcheckConditions = new(StringComparer.Ordinal)
    {
        "service_started",
        "service_healthy",
        "service_completed_successfully"
    };

    public static ComposeDesiredConfiguration Parse(
        string yaml,
        string? defaultProjectName = null,
        string? sourcePath = null)
        => Parse(yaml, new ComposeParseOptions
        {
            DefaultProjectName = defaultProjectName,
            SourcePath = sourcePath
        });

    public static ComposeDesiredConfiguration Parse(string yaml, ComposeParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.Files.Count > 0)
            return ParseFilesInternal(options.Files, options);

        if (string.IsNullOrWhiteSpace(yaml))
            throw new ComposeParseException("The Compose YAML is empty.");

        var projectDirectory = ResolveProjectDirectory(options);
        var context = CreateContext(projectDirectory, options);
        var documents = new List<string> { yaml };

        if (options.MergeFiles.Count > 0)
        {
            foreach (var mergeFile in options.MergeFiles)
                documents.Add(ReadFileContent(ResolveRelativePath(mergeFile, projectDirectory)));
        }
        else if (options.IncludeSiblingOverride && !string.IsNullOrWhiteSpace(options.SourcePath))
        {
            var sibling = FindSiblingOverride(options.SourcePath);
            if (sibling is not null)
                documents.Add(ReadFileContent(sibling));
        }

        return BuildFromDocuments(documents, options, projectDirectory, options.SourcePath, context);
    }

    public static ComposeDesiredConfiguration ParseFile(string path, ComposeParseOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        options ??= new ComposeParseOptions();

        var fullPath = ResolveRelativePath(path, null);
        var directory = Path.GetDirectoryName(fullPath);
        var projectDirectory = !string.IsNullOrWhiteSpace(options.ProjectDirectory)
            ? ResolveRelativePath(options.ProjectDirectory, null)
            : directory;
        var sourcePath = string.IsNullOrWhiteSpace(options.SourcePath) ? fullPath : options.SourcePath;
        var context = CreateContext(projectDirectory, options);

        var documents = new List<string> { ReadFileContent(fullPath) };
        if (options.MergeFiles.Count > 0)
        {
            foreach (var mergeFile in options.MergeFiles)
                documents.Add(ReadFileContent(ResolveRelativePath(mergeFile, projectDirectory)));
        }
        else if (options.IncludeSiblingOverride)
        {
            var sibling = FindSiblingOverride(fullPath);
            if (sibling is not null)
                documents.Add(ReadFileContent(sibling));
        }

        return BuildFromDocuments(documents, options, projectDirectory, sourcePath, context);
    }

    public static ComposeDesiredConfiguration ParseFiles(params string[] paths)
        => ParseFiles((IReadOnlyList<string>)paths, null);

    public static ComposeDesiredConfiguration ParseFiles(
        IReadOnlyList<string> paths,
        ComposeParseOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0)
            throw new ComposeParseException("At least one Compose file is required.");

        return ParseFilesInternal(paths, options ?? new ComposeParseOptions());
    }

    public static ComposeDesiredConfiguration ParseMerge(
        IReadOnlyList<string> yamlDocuments,
        ComposeParseOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(yamlDocuments);
        if (yamlDocuments.Count == 0)
            throw new ComposeParseException("At least one Compose document is required.");

        options ??= new ComposeParseOptions();
        var projectDirectory = ResolveProjectDirectory(options);
        var context = CreateContext(projectDirectory, options);
        return BuildFromDocuments(yamlDocuments, options, projectDirectory, options.SourcePath, context);
    }

    private static ComposeDesiredConfiguration ParseFilesInternal(
        IReadOnlyList<string> paths,
        ComposeParseOptions options)
    {
        if (paths.Count == 0)
            throw new ComposeParseException("At least one Compose file is required.");

        var fullPaths = new List<string>(paths.Count);
        var baseDirectory = string.IsNullOrWhiteSpace(options.ProjectDirectory)
            ? null
            : ResolveRelativePath(options.ProjectDirectory, null);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ComposeParseException("A Compose file path is empty.");
            fullPaths.Add(ResolveRelativePath(path, baseDirectory));
        }

        var firstDirectory = Path.GetDirectoryName(fullPaths[0]);
        var projectDirectory = baseDirectory ?? firstDirectory;
        var sourcePath = string.IsNullOrWhiteSpace(options.SourcePath) ? fullPaths[0] : options.SourcePath;
        var context = CreateContext(projectDirectory, options);

        var documents = new List<string>(fullPaths.Count + options.MergeFiles.Count);
        foreach (var fullPath in fullPaths)
            documents.Add(ReadFileContent(fullPath));
        foreach (var mergeFile in options.MergeFiles)
            documents.Add(ReadFileContent(ResolveRelativePath(mergeFile, projectDirectory)));

        return BuildFromDocuments(documents, options, projectDirectory, sourcePath, context);
    }

    private static ComposeDesiredConfiguration BuildFromDocuments(
        IReadOnlyList<string> documents,
        ComposeParseOptions options,
        string? projectDirectory,
        string? sourcePath,
        ParseContext context)
    {
        Dictionary<string, object?>? merged = null;
        foreach (var document in documents)
        {
            var tree = ComposeYamlLoader.LoadDictionary(document, context.Lookup);
            merged = merged is null ? tree : ComposeYamlMerger.MergeRoot(merged, tree);
        }

        if (merged is null)
            throw new ComposeParseException("The Compose YAML is empty.");

        var diagnostics = new List<ComposeReviewRow>();
        var projectName = ReadProjectName(merged, options.DefaultProjectName, sourcePath, options.ExpectedProjectName);

        if (!merged.TryGetValue("services", out var servicesNode)
            || servicesNode is not Dictionary<string, object?> servicesMapping
            || servicesMapping.Count == 0)
        {
            throw new ComposeParseException("The Compose file must define a 'services' mapping.");
        }

        ValidateTopLevel(merged, diagnostics);
        var networks = ParseTopLevelNetworks(merged.GetValueOrDefault("networks"), diagnostics);
        var volumes = ParseTopLevelVolumes(merged.GetValueOrDefault("volumes"), diagnostics);
        var secrets = ParseTopLevelSecrets(merged.GetValueOrDefault("secrets"), diagnostics, context);
        var configs = ParseTopLevelConfigs(merged.GetValueOrDefault("configs"), diagnostics, context);

        var services = new SortedDictionary<string, ComposeServiceConfig>(StringComparer.Ordinal);
        foreach (var pair in servicesMapping)
        {
            var serviceName = pair.Key;
            if (!ValidServiceName.IsMatch(serviceName))
                throw new ComposeParseException("A Compose service name contains unsupported characters.");

            if (pair.Value is not Dictionary<string, object?> serviceMapping)
                throw new ComposeParseException($"Service '{serviceName}' must be a mapping.");

            services[serviceName] = ParseService(
                projectName,
                serviceName,
                serviceMapping,
                diagnostics,
                context,
                secrets,
                configs);
        }

        var desired = new ComposeDesiredConfiguration
        {
            ProjectName = projectName,
            SourcePath = string.IsNullOrWhiteSpace(sourcePath) ? null : sourcePath,
            Services = new Dictionary<string, ComposeServiceConfig>(services, StringComparer.Ordinal),
            Networks = networks,
            Volumes = volumes,
            Secrets = secrets,
            Configs = configs,
            ReviewRows = diagnostics
        };

        return desired with { ConfigHash = ComposeConfigurationHasher.Compute(desired) };
    }

    private static void ValidateTopLevel(Dictionary<string, object?> root, List<ComposeReviewRow> diagnostics)
    {
        foreach (var pair in root)
        {
            var key = pair.Key;
            switch (key)
            {
                case "name":
                case "version":
                case "services":
                    break;
                case "volumes":
                case "networks":
                    ValidateTopLevelDefinitions(key, pair.Value);
                    break;
                case "include":
                case "extends":
                    throw new ComposeParseException(
                        $"Top-level '{key}' is not supported and must be removed from the Compose file.");
                case "secrets":
                case "configs":
                    ValidateTopLevelDefinitions(key, pair.Value);
                    break;
                default:
                    diagnostics.Add(new ComposeReviewRow(
                        string.Empty,
                        key,
                        ComposeReviewOutcome.Ignored,
                        $"Top-level setting '{key}' is not supported yet and was ignored with a warning."));
                    break;
            }
        }
    }

    private static void ValidateTopLevelDefinitions(string key, object? node)
    {
        if (node is string scalar)
        {
            if (string.IsNullOrWhiteSpace(scalar))
                return;
            throw new ComposeParseException($"The Compose file '{key}' section must be a mapping.");
        }

        if (node is not Dictionary<string, object?> definitions)
            throw new ComposeParseException($"The Compose file '{key}' section must be a mapping.");

        foreach (var pair in definitions)
        {
            if (pair.Value is string)
                continue;
            if (pair.Value is null && key is "networks" or "volumes")
                continue;
            if (pair.Value is not Dictionary<string, object?>)
                throw new ComposeParseException($"The Compose file '{key}' definition '{pair.Key}' must be a mapping.");
        }
    }

    private static Dictionary<string, ComposeNetworkConfig> ParseTopLevelNetworks(
        object? node,
        List<ComposeReviewRow> diagnostics)
    {
        var networks = new Dictionary<string, ComposeNetworkConfig>(StringComparer.Ordinal);
        if (node is null || (node is string empty && string.IsNullOrWhiteSpace(empty)))
            return networks;
        if (node is not Dictionary<string, object?> mapping)
            throw new ComposeParseException("Top-level 'networks' must be a mapping.");

        foreach (var pair in mapping)
        {
            var name = pair.Key;
            if (string.IsNullOrWhiteSpace(name))
                throw new ComposeParseException("A Compose network name cannot be empty.");
            var (external, runtimeNameOverride) = ParseResourceDeclaration(
                pair.Value,
                $"networks.{name}",
                diagnostics);
            networks[name] = new ComposeNetworkConfig
            {
                Name = name,
                External = external,
                RuntimeNameOverride = external ? runtimeNameOverride : null
            };
        }

        return networks;
    }

    private static Dictionary<string, ComposeVolumeConfig> ParseTopLevelVolumes(
        object? node,
        List<ComposeReviewRow> diagnostics)
    {
        var volumes = new Dictionary<string, ComposeVolumeConfig>(StringComparer.Ordinal);
        if (node is null || (node is string empty && string.IsNullOrWhiteSpace(empty)))
            return volumes;
        if (node is not Dictionary<string, object?> mapping)
            throw new ComposeParseException("Top-level 'volumes' must be a mapping.");

        foreach (var pair in mapping)
        {
            var name = pair.Key;
            if (string.IsNullOrWhiteSpace(name))
                throw new ComposeParseException("A Compose volume name cannot be empty.");
            var (external, runtimeNameOverride) = ParseResourceDeclaration(
                pair.Value,
                $"volumes.{name}",
                diagnostics);
            volumes[name] = new ComposeVolumeConfig
            {
                Name = name,
                External = external,
                RuntimeNameOverride = external ? runtimeNameOverride : null
            };
        }

        return volumes;
    }

    private static Dictionary<string, ComposeSecretConfig> ParseTopLevelSecrets(
        object? node,
        List<ComposeReviewRow> diagnostics,
        ParseContext context)
    {
        var secrets = new Dictionary<string, ComposeSecretConfig>(StringComparer.Ordinal);
        if (node is null || (node is string empty && string.IsNullOrWhiteSpace(empty)))
            return secrets;
        if (node is not Dictionary<string, object?> mapping)
            throw new ComposeParseException("Top-level 'secrets' must be a mapping.");

        var blocked = 0;
        foreach (var pair in mapping)
        {
            var value = ParseValueBackedDefinition(
                "secret",
                pair.Key,
                pair.Value,
                context,
                diagnostics,
                allowContent: false);
            if (value is not null)
                secrets[pair.Key] = new ComposeSecretConfig { Name = pair.Key, Value = value };
            else
                blocked++;
        }

        var names = string.Join(", ", secrets.Keys.OrderBy(name => name, StringComparer.Ordinal));
        var message = names.Length > 0
            ? $"{secrets.Count} top-level secret definition(s) are available for read-only staging: {names}."
            : "0 top-level secret definition(s) are available for read-only staging.";
        if (blocked > 0)
            message += $" {blocked} top-level secret definition(s) are blocked.";
        diagnostics.Add(new ComposeReviewRow(
            string.Empty,
            "secrets",
            blocked > 0 ? ComposeReviewOutcome.Blocked : ComposeReviewOutcome.Supported,
            message));
        return secrets;
    }

    private static Dictionary<string, ComposeConfigConfig> ParseTopLevelConfigs(
        object? node,
        List<ComposeReviewRow> diagnostics,
        ParseContext context)
    {
        var configs = new Dictionary<string, ComposeConfigConfig>(StringComparer.Ordinal);
        if (node is null || (node is string empty && string.IsNullOrWhiteSpace(empty)))
            return configs;
        if (node is not Dictionary<string, object?> mapping)
            throw new ComposeParseException("Top-level 'configs' must be a mapping.");

        var blocked = 0;
        foreach (var pair in mapping)
        {
            var value = ParseValueBackedDefinition(
                "config",
                pair.Key,
                pair.Value,
                context,
                diagnostics,
                allowContent: true);
            if (value is not null)
                configs[pair.Key] = new ComposeConfigConfig { Name = pair.Key, Content = value };
            else
                blocked++;
        }

        var names = string.Join(", ", configs.Keys.OrderBy(name => name, StringComparer.Ordinal));
        var message = names.Length > 0
            ? $"{configs.Count} top-level config definition(s) are available for read-only staging: {names}."
            : "0 top-level config definition(s) are available for read-only staging.";
        if (blocked > 0)
            message += $" {blocked} top-level config definition(s) are blocked.";
        diagnostics.Add(new ComposeReviewRow(
            string.Empty,
            "configs",
            blocked > 0 ? ComposeReviewOutcome.Blocked : ComposeReviewOutcome.Supported,
            message));
        return configs;
    }

    private static string? ParseValueBackedDefinition(
        string kind,
        string name,
        object? node,
        ParseContext context,
        List<ComposeReviewRow> diagnostics,
        bool allowContent)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ComposeParseException($"A top-level {kind} name cannot be empty.");

        if (node is string)
        {
            diagnostics.Add(new ComposeReviewRow(
                string.Empty,
                $"{kind}s.{name}",
                ComposeReviewOutcome.Blocked,
                $"Top-level {kind} '{name}' must declare a file-backed value."));
            return null;
        }

        if (node is not Dictionary<string, object?> mapping)
            throw new ComposeParseException($"Top-level {kind} definition '{name}' must be a mapping.");

        string? file = null;
        string? content = null;
        var blocked = false;
        foreach (var pair in mapping)
        {
            switch (pair.Key)
            {
                case "file":
                    file = RequireScalar(pair.Value, $"Top-level {kind} '{name}' file");
                    break;
                case "content" when allowContent:
                    content = RequireScalar(pair.Value, $"Top-level {kind} '{name}' content");
                    break;
                case "environment":
                    blocked = true;
                    diagnostics.Add(new ComposeReviewRow(
                        string.Empty,
                        $"{kind}s.{name}.environment",
                        ComposeReviewOutcome.Blocked,
                        $"Environment-backed {kind}s are not supported; use a file-backed value."));
                    break;
                case "external":
                    blocked = true;
                    diagnostics.Add(new ComposeReviewRow(
                        string.Empty,
                        $"{kind}s.{name}.external",
                        ComposeReviewOutcome.Blocked,
                        $"External {kind}s are not supported; use a local file-backed value."));
                    break;
                case "content":
                    blocked = true;
                    diagnostics.Add(new ComposeReviewRow(
                        string.Empty,
                        $"{kind}s.{name}.content",
                        ComposeReviewOutcome.Blocked,
                        $"Inline content is supported only for top-level configs."));
                    break;
                default:
                    blocked = true;
                    diagnostics.Add(new ComposeReviewRow(
                        string.Empty,
                        $"{kind}s.{name}.{pair.Key}",
                        ComposeReviewOutcome.Blocked,
                        $"Top-level {kind} setting '{pair.Key}' is not supported."));
                    break;
            }
        }

        if (!string.IsNullOrWhiteSpace(file) && content is not null)
        {
            blocked = true;
            diagnostics.Add(new ComposeReviewRow(
                string.Empty,
                $"{kind}s.{name}",
                ComposeReviewOutcome.Blocked,
                "A top-level value cannot declare both file and content."));
        }

        if (string.IsNullOrWhiteSpace(file) && content is null && !blocked)
        {
            blocked = true;
            diagnostics.Add(new ComposeReviewRow(
                string.Empty,
                $"{kind}s.{name}",
                ComposeReviewOutcome.Blocked,
                $"Top-level {kind} must declare a local file{(allowContent ? " or inline content" : string.Empty)}."));
        }

        if (blocked)
            return null;
        if (content is not null)
            return content;

        try
        {
            var path = ResolveRelativePath(file!, context.ProjectDirectory);
            if (!File.Exists(path))
                throw new IOException();
            return File.ReadAllText(path);
        }
        catch
        {
            // Do not include the source path or file contents in a parser diagnostic. Both can
            // contain a user secret and all public diagnostics must remain value-free.
            diagnostics.Add(new ComposeReviewRow(
                string.Empty,
                $"{kind}s.{name}.file",
                ComposeReviewOutcome.Blocked,
                $"Top-level {kind} '{name}' could not be read from its local file."));
            return null;
        }
    }

    private static void ParseSecretMounts(
        string serviceName,
        object? node,
        List<ComposeSecretMount> mounts,
        List<ComposeReviewRow> diagnostics,
        IReadOnlyDictionary<string, ComposeSecretConfig> definitions)
        => ParseMounts(
            serviceName,
            "secrets",
            node,
            mounts,
            diagnostics,
            definitions.Keys.ToHashSet(StringComparer.Ordinal),
            static (source, target, mode) => new ComposeSecretMount { Source = source, Target = target, Mode = mode });

    private static void ParseConfigMounts(
        string serviceName,
        object? node,
        List<ComposeConfigMount> mounts,
        List<ComposeReviewRow> diagnostics,
        IReadOnlyDictionary<string, ComposeConfigConfig> definitions)
        => ParseMounts(
            serviceName,
            "configs",
            node,
            mounts,
            diagnostics,
            definitions.Keys.ToHashSet(StringComparer.Ordinal),
            static (source, target, mode) => new ComposeConfigMount { Source = source, Target = target, Mode = mode });

    private static void ParseMounts<TMount>(
        string serviceName,
        string kind,
        object? node,
        List<TMount> mounts,
        List<ComposeReviewRow> diagnostics,
        IReadOnlySet<string> definitions,
        Func<string, string, string?, TMount> create)
    {
        if (node is not List<object?> sequence)
            throw new ComposeParseException($"Service '{serviceName}' {kind} must be a list.");

        var hasBlocked = false;
        var mountedSources = new List<string>();
        foreach (var item in sequence)
        {
            string? source;
            string? target = null;
            string? mode = null;
            var unsupported = false;
            if (item is Dictionary<string, object?> mapping)
            {
                source = GetScalar(mapping, "source");
                target = GetScalar(mapping, "target");
                mode = GetScalar(mapping, "mode");
                foreach (var key in mapping.Keys)
                {
                    if (key is "source" or "target" or "mode")
                        continue;
                    unsupported = true;
                    hasBlocked = true;
                    diagnostics.Add(new ComposeReviewRow(
                        serviceName,
                        kind,
                        ComposeReviewOutcome.Blocked,
                        $"Service {kind} setting '{key}' is not supported."));
                }
                if (!string.IsNullOrWhiteSpace(mode))
                {
                    unsupported = true;
                    hasBlocked = true;
                    diagnostics.Add(new ComposeReviewRow(
                        serviceName,
                        kind,
                        ComposeReviewOutcome.Blocked,
                        "Secret/config ownership and permission overrides are not supported; mounts are always read-only."));
                }
            }
            else
            {
                source = RequireScalar(item, $"Service '{serviceName}' setting '{kind}'");
            }

            if (string.IsNullOrWhiteSpace(source) || !definitions.Contains(source))
            {
                hasBlocked = true;
                diagnostics.Add(new ComposeReviewRow(
                    serviceName,
                    kind,
                    ComposeReviewOutcome.Blocked,
                    $"The service references an undefined or blocked top-level {kind.TrimEnd('s')} '{source ?? "(missing)"}'."));
                continue;
            }

            target ??= kind == "secrets" ? $"/run/secrets/{source}" : $"/{source}";
            if (string.IsNullOrWhiteSpace(target))
                throw new ComposeParseException($"Service '{serviceName}' has an empty {kind} target.");
            if (!unsupported)
            {
                mounts.Add(create(source, target, mode));
                mountedSources.Add(source);
            }
        }

        var names = string.Join(", ", mountedSources
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal));
        var message = names.Length > 0
            ? $"{sequence.Count} {kind} mount(s) will be projected read-only: {names}."
            : $"{sequence.Count} {kind} mount(s) will be projected read-only.";
        diagnostics.Add(new ComposeReviewRow(
            serviceName,
            kind,
            hasBlocked ? ComposeReviewOutcome.Blocked : ComposeReviewOutcome.Supported,
            message));
    }

    private static (bool External, string? RuntimeNameOverride) ParseResourceDeclaration(
        object? node,
        string scope,
        List<ComposeReviewRow> diagnostics)
    {
        if (node is null || (node is string empty && string.IsNullOrWhiteSpace(empty)))
            return (false, null);

        if (node is not Dictionary<string, object?> mapping)
            throw new ComposeParseException($"Top-level resource '{scope}' must be a mapping.");

        var external = false;
        string? runtimeNameOverride = null;
        foreach (var pair in mapping)
        {
            var key = pair.Key;
            switch (key)
            {
                case "external":
                    if (pair.Value is Dictionary<string, object?> externalMapping)
                    {
                        external = true;
                        foreach (var externalPair in externalMapping)
                        {
                            var externalKey = externalPair.Key;
                            if (externalKey == "name")
                            {
                                runtimeNameOverride = RequireScalar(
                                    externalPair.Value,
                                    $"Top-level resource '{scope}' setting 'name'");
                                if (string.IsNullOrWhiteSpace(runtimeNameOverride))
                                    throw new ComposeParseException($"Top-level resource '{scope}' has an empty name.");
                            }
                            else
                            {
                                diagnostics.Add(new ComposeReviewRow(
                                    string.Empty,
                                    $"{scope}.external.{externalKey}",
                                    ComposeReviewOutcome.Blocked,
                                    $"Resource setting '{externalKey}' is not supported yet."));
                            }
                        }
                    }
                    else
                    {
                        external = ParseBoolean(pair.Value, $"Top-level resource '{scope}' setting 'external'");
                    }
                    break;
                case "name":
                    runtimeNameOverride = RequireScalar(
                        pair.Value,
                        $"Top-level resource '{scope}' setting 'name'");
                    if (string.IsNullOrWhiteSpace(runtimeNameOverride))
                        throw new ComposeParseException($"Top-level resource '{scope}' has an empty name.");
                    break;
                default:
                    diagnostics.Add(new ComposeReviewRow(
                        string.Empty,
                        $"{scope}.{key}",
                        ComposeReviewOutcome.Blocked,
                        $"Resource setting '{key}' is not supported yet."));
                    break;
            }
        }

        return (external, runtimeNameOverride);
    }

    private static ComposeServiceConfig ParseService(
        string projectName,
        string serviceName,
        Dictionary<string, object?> mapping,
        List<ComposeReviewRow> diagnostics,
        ParseContext context,
        IReadOnlyDictionary<string, ComposeSecretConfig> secrets,
        IReadOnlyDictionary<string, ComposeConfigConfig> configs)
    {
        string? image = null;
        string? containerName = null;
        var ports = new List<string>();
        var volumes = new List<ComposeVolumeMount>();
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        var explicitEnvironment = new Dictionary<string, string?>(StringComparer.Ordinal);
        var profiles = new List<string>();
        var envFiles = new List<string>();
        var envFileSpecs = new List<EnvFileSpec>();
        var serviceSecrets = new List<ComposeSecretMount>();
        var serviceConfigs = new List<ComposeConfigMount>();
        var dependsOn = new Dictionary<string, string>(StringComparer.Ordinal);
        var networks = new Dictionary<string, ComposeServiceNetwork>(StringComparer.Ordinal);
        ComposeHealthcheck? healthcheck = null;
        ComposeDeployResources? deployResources = null;
        var tmpfs = new List<string>();
        var dns = new List<string>();
        var dnsSearch = new List<string>();
        var dnsOptions = new List<string>();
        var extraHosts = new Dictionary<string, string>(StringComparer.Ordinal);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        string? restart = null;
        string? stopGracePeriod = null;
        string? stopSignal = null;
        ComposeBuildConfig? build = null;

        foreach (var pair in mapping)
        {
            var key = pair.Key;
            switch (key)
            {
                case "image":
                    image = RequireScalar(pair.Value, $"Service '{serviceName}' setting 'image'");
                    break;
                case "container_name":
                    containerName = RequireScalar(pair.Value, $"Service '{serviceName}' setting 'container_name'");
                    if (string.IsNullOrWhiteSpace(containerName))
                        throw new ComposeParseException($"Service '{serviceName}' has an empty container_name.");
                    break;
                case "ports":
                    ParsePorts(serviceName, pair.Value, ports, diagnostics);
                    break;
                case "volumes":
                    ParseVolumes(serviceName, pair.Value, volumes, diagnostics, context);
                    break;
                case "environment":
                    ParseEnvironment(serviceName, pair.Value, explicitEnvironment, context);
                    break;
                case "build":
                    build = ParseBuild(projectName, serviceName, pair.Value, diagnostics, context);
                    break;
                case "profiles":
                    profiles = ParseProfiles(serviceName, pair.Value);
                    break;
                case "env_file":
                    envFileSpecs = ParseEnvFileSpecs(serviceName, pair.Value, diagnostics);
                    foreach (var spec in envFileSpecs)
                        envFiles.Add(spec.Path);
                    break;
                case "secrets":
                    ParseSecretMounts(serviceName, pair.Value, serviceSecrets, diagnostics, secrets);
                    break;
                case "configs":
                    ParseConfigMounts(serviceName, pair.Value, serviceConfigs, diagnostics, configs);
                    break;
                case "depends_on":
                    dependsOn = ParseDependsOn(serviceName, pair.Value, diagnostics);
                    diagnostics.Add(new ComposeReviewRow(
                        serviceName,
                        "depends_on",
                        ComposeReviewOutcome.Supported,
                        $"{dependsOn.Count} service dependency(ies) will be started in dependency order."));
                    break;
                case "networks":
                {
                    networks = ParseServiceNetworks(serviceName, pair.Value, diagnostics);
                    diagnostics.Add(new ComposeReviewRow(
                        serviceName,
                        "networks",
                        ComposeReviewOutcome.Supported,
                        $"Service will join {networks.Count} declared network(s), including aliases where configured."));
                    break;
                }
                case "healthcheck":
                    healthcheck = ParseHealthcheck(serviceName, pair.Value, diagnostics);
                    diagnostics.Add(new ComposeReviewRow(
                        serviceName,
                        "healthcheck",
                        ComposeReviewOutcome.Supported,
                        "The declared healthcheck will be used for dependency health gating."));
                    break;
                case "tmpfs":
                    ParseTmpfs(serviceName, pair.Value, tmpfs);
                    break;
                case "dns":
                    dns.AddRange(ParseStringSequence(serviceName, "dns", pair.Value));
                    break;
                case "dns_search":
                    dnsSearch.AddRange(ParseStringSequence(serviceName, "dns_search", pair.Value));
                    break;
                case "dns_opt":
                case "dns_option":
                    dnsOptions.AddRange(ParseStringSequence(serviceName, key, pair.Value));
                    break;
                case "extra_hosts":
                    ParseExtraHosts(serviceName, pair.Value, extraHosts);
                    break;
                case "labels":
                    ParseStringMappingOrList(serviceName, "labels", pair.Value, labels);
                    break;
                case "restart":
                    restart = RequireScalar(pair.Value, $"Service '{serviceName}' setting 'restart'");
                    break;
                case "stop_grace_period":
                    stopGracePeriod = RequireScalar(pair.Value, $"Service '{serviceName}' setting 'stop_grace_period'");
                    if (!ComposeDuration.TryParse(stopGracePeriod, out _))
                        throw new ComposeParseException($"Service '{serviceName}' stop_grace_period must be a valid non-negative duration.");
                    break;
                case "stop_signal":
                    stopSignal = RequireScalar(pair.Value, $"Service '{serviceName}' setting 'stop_signal'");
                    break;
                case "deploy":
                    deployResources = ParseDeployResources(serviceName, pair.Value, diagnostics);
                    break;
                case "include":
                case "extends":
                    throw new ComposeParseException(
                        $"Service '{serviceName}' uses '{key}', which is not supported in this release.");
                default:
                    diagnostics.Add(new ComposeReviewRow(
                        serviceName,
                        key,
                        key.StartsWith("x-", StringComparison.OrdinalIgnoreCase)
                            ? ComposeReviewOutcome.Ignored
                            : ComposeReviewOutcome.Blocked,
                        key.StartsWith("x-", StringComparison.OrdinalIgnoreCase)
                            ? $"Extension setting '{key}' is ignored with a warning."
                            : $"Service setting '{key}' is not supported yet and may change runtime behavior; it must be removed before apply."));
                    break;
            }
        }

        foreach (var spec in envFileSpecs)
        {
            var resolvedPath = ResolveRelativePath(spec.Path, context.ProjectDirectory);
            if (!File.Exists(resolvedPath))
            {
                if (spec.Required)
                    throw new ComposeParseException($"Service '{serviceName}' env_file was not found.");
                continue;
            }

            var entries = LoadEnvFile(resolvedPath, context, interpolateValues: !spec.Raw);
            foreach (var entry in entries)
            {
                if (entry.Value is null)
                    environment.Remove(entry.Key);
                else
                    environment[entry.Key] = entry.Value;
            }
        }

        foreach (var pair in explicitEnvironment)
        {
            if (pair.Value is null)
                environment.Remove(pair.Key);
            else
                environment[pair.Key] = pair.Value;
        }

        if (envFileSpecs.Count > 0)
        {
            diagnostics.Add(new ComposeReviewRow(
                serviceName,
                "env_file",
                ComposeReviewOutcome.Supported,
                $"{envFileSpecs.Count} env file(s) loaded."));
        }

        if (string.IsNullOrWhiteSpace(image) && build is not null)
            image = ComposeResourceNaming.DefaultBuildImage(projectName, serviceName);
        if (string.IsNullOrWhiteSpace(image))
            throw new ComposeParseException($"Service '{serviceName}' must declare an 'image'.");

        if (build is not null
            && !diagnostics.Any(row =>
                row.Service == serviceName
                && row.Setting == "build"
                && row.Outcome == ComposeReviewOutcome.Blocked))
        {
            var message = $"Dockerfile build will produce image '{image}'.";
            if (!string.IsNullOrWhiteSpace(build.Target))
                message += $" Target stage: '{build.Target}'.";
            var argumentNames = build.ArgumentNames;
            if (argumentNames.Count > 0)
                message += $" Build arguments configured: {string.Join(", ", argumentNames)}.";
            diagnostics.Add(new ComposeReviewRow(
                serviceName,
                "build",
                ComposeReviewOutcome.Supported,
                message));
        }

        return new ComposeServiceConfig
        {
            Name = serviceName,
            Image = image!,
            ContainerName = containerName,
            Ports = ports,
            Volumes = volumes,
            Environment = environment,
            Profiles = profiles,
            EnvFiles = envFiles,
            Secrets = serviceSecrets,
            Configs = serviceConfigs,
            DependsOn = dependsOn,
            Networks = networks,
            Healthcheck = healthcheck,
            Tmpfs = tmpfs,
            Dns = dns,
            DnsSearch = dnsSearch,
            DnsOptions = dnsOptions,
            ExtraHosts = extraHosts,
            Labels = labels,
            Restart = restart,
            StopGracePeriod = stopGracePeriod,
            StopSignal = stopSignal,
            DeployResources = deployResources,
            Build = build
        };
    }

    private static void ParsePorts(
        string serviceName,
        object? node,
        List<string> ports,
        List<ComposeReviewRow> diagnostics)
    {
        if (node is not List<object?> sequence)
            throw new ComposeParseException($"Service '{serviceName}' ports must be a list.");

        foreach (var item in sequence)
        {
            if (item is Dictionary<string, object?> mapping)
            {
                foreach (var key in mapping.Keys)
                {
                    switch (key)
                    {
                        case "target":
                        case "published":
                        case "host_ip":
                        case "protocol":
                            break;
                        case "name":
                            diagnostics.Add(new ComposeReviewRow(
                                serviceName,
                                "ports.name",
                                ComposeReviewOutcome.Ignored,
                                "Port name metadata is cosmetic and was ignored with a warning."));
                            break;
                        case "mode":
                        case "app_protocol":
                            diagnostics.Add(new ComposeReviewRow(
                                serviceName,
                                $"ports.{key}",
                                ComposeReviewOutcome.Blocked,
                                $"Port setting '{key}' changes runtime behavior and is not supported."));
                            break;
                        default:
                            diagnostics.Add(new ComposeReviewRow(
                                serviceName,
                                $"ports.{key}",
                                key.StartsWith("x-", StringComparison.OrdinalIgnoreCase)
                                    ? ComposeReviewOutcome.Ignored
                                    : ComposeReviewOutcome.Blocked,
                                $"Port setting '{key}' is not supported{(key.StartsWith("x-", StringComparison.OrdinalIgnoreCase) ? " and was ignored with a warning." : ".")}"));
                            break;
                    }
                }

                var target = RequireScalar(GetValue(mapping, "target"), $"Service '{serviceName}' port target");
                var published = GetScalar(mapping, "published");
                var hostIp = GetScalar(mapping, "host_ip");
                var protocol = GetScalar(mapping, "protocol");
                if (!string.IsNullOrWhiteSpace(hostIp) && hostIp.Contains(':') && !hostIp.StartsWith('['))
                    hostIp = $"[{hostIp}]";
                var longValue = string.IsNullOrWhiteSpace(published)
                    ? target
                    : string.IsNullOrWhiteSpace(hostIp)
                        ? $"{published}:{target}"
                        : $"{hostIp}:{published}:{target}";
                if (!string.IsNullOrWhiteSpace(protocol) && !string.Equals(protocol, "tcp", StringComparison.OrdinalIgnoreCase))
                    longValue += $"/{protocol}";
                ValidatePortEntry(serviceName, longValue);
                ports.Add(longValue);
                continue;
            }

            var value = RequireScalar(item, $"Service '{serviceName}' setting 'ports'");
            if (string.IsNullOrWhiteSpace(value))
                throw new ComposeParseException($"Service '{serviceName}' has an empty port entry.");
            ValidatePortEntry(serviceName, value);
            ports.Add(value);
        }
    }

    private static void ValidatePortEntry(string serviceName, string value)
    {
        if (!ComposePortBinding.TryParse(value, out _, out var error))
            throw new ComposeParseException($"Service '{serviceName}' has an invalid port entry: {error}");
    }

    private static void ParseVolumes(
        string serviceName,
        object? node,
        List<ComposeVolumeMount> volumes,
        List<ComposeReviewRow> diagnostics,
        ParseContext context)
    {
        if (node is not List<object?> sequence)
            throw new ComposeParseException($"Service '{serviceName}' volumes must be a list.");

        foreach (var item in sequence)
        {
            if (item is Dictionary<string, object?> mapping)
            {
                var hasUnsupportedType = false;
                var type = GetScalar(mapping, "type") ?? "volume";
                if (type is not ("volume" or "bind" or "tmpfs"))
                {
                    hasUnsupportedType = true;
                    diagnostics.Add(new ComposeReviewRow(
                        serviceName,
                        "volumes.type",
                        ComposeReviewOutcome.Blocked,
                        "This long-form volume type is not supported; only volume, bind, and tmpfs mounts are supported."));
                }

                foreach (var key in mapping.Keys)
                {
                    switch (key)
                    {
                        case "type":
                        case "source":
                        case "target":
                        case "read_only":
                        case "readonly":
                        case "mode":
                        case "volume.nocopy":
                            break;
                        case "volume":
                            if (mapping[key] is Dictionary<string, object?> volumeOptions)
                            {
                                foreach (var optionKey in volumeOptions.Keys)
                                {
                                    diagnostics.Add(new ComposeReviewRow(
                                        serviceName,
                                        $"volumes.volume.{optionKey}",
                                        optionKey == "nocopy"
                                            ? ComposeReviewOutcome.Supported
                                            : ComposeReviewOutcome.Blocked,
                                        optionKey == "nocopy"
                                            ? "Volume nocopy behavior is applied."
                                            : $"Volume option '{optionKey}' is not supported."));
                                }
                            }
                            else if (mapping[key] is not null)
                            {
                                throw new ComposeParseException($"Service '{serviceName}' long-form volume 'volume' must be a mapping.");
                            }
                            break;
                        case "tmpfs":
                            if (mapping[key] is Dictionary<string, object?> tmpfsOptions)
                            {
                                foreach (var optionKey in tmpfsOptions.Keys)
                                {
                                    diagnostics.Add(new ComposeReviewRow(
                                        serviceName,
                                        $"volumes.tmpfs.{optionKey}",
                                        ComposeReviewOutcome.Blocked,
                                        $"Long-form tmpfs option '{optionKey}' is not supported on this volume entry."));
                                }
                            }
                            else if (mapping[key] is not null)
                            {
                                throw new ComposeParseException($"Service '{serviceName}' long-form volume 'tmpfs' must be a mapping.");
                            }
                            break;
                        case "bind":
                            if (mapping[key] is Dictionary<string, object?> bindOptions)
                            {
                                foreach (var optionKey in bindOptions.Keys)
                                {
                                    diagnostics.Add(new ComposeReviewRow(
                                        serviceName,
                                        $"volumes.bind.{optionKey}",
                                        ComposeReviewOutcome.Blocked,
                                        $"Bind mount option '{optionKey}' is not supported."));
                                }
                            }
                            else if (mapping[key] is not null)
                            {
                                throw new ComposeParseException($"Service '{serviceName}' long-form volume 'bind' must be a mapping.");
                            }
                            break;
                        default:
                            diagnostics.Add(new ComposeReviewRow(
                                serviceName,
                                $"volumes.{key}",
                                key.StartsWith("x-", StringComparison.OrdinalIgnoreCase)
                                    ? ComposeReviewOutcome.Ignored
                                    : ComposeReviewOutcome.Blocked,
                                $"Volume option '{key}' is not supported."));
                            break;
                    }
                }

                if (hasUnsupportedType)
                    continue;

                var target = GetScalar(mapping, "target");
                if (string.IsNullOrWhiteSpace(target))
                    throw new ComposeParseException($"Service '{serviceName}' long-form volume must define a target.");
                var source = GetScalar(mapping, "source") ?? string.Empty;
                var mode = ParseVolumeMode(mapping);
                if (string.Equals(type, "tmpfs", StringComparison.OrdinalIgnoreCase))
                {
                    volumes.Add(new ComposeVolumeMount
                    {
                        Source = "tmpfs",
                        Target = target,
                        Mode = mode,
                        IsNamedVolume = false,
                        IsTmpfs = true
                    });
                }
                else
                {
                    if (string.Equals(type, "volume", StringComparison.OrdinalIgnoreCase)
                        && string.IsNullOrWhiteSpace(source))
                    {
                        diagnostics.Add(new ComposeReviewRow(
                            serviceName,
                            "volumes.source",
                            ComposeReviewOutcome.Blocked,
                            "Anonymous long-form volumes are not supported; declare a source."));
                    }

                    var isNamed = !string.IsNullOrWhiteSpace(source)
                        && !string.Equals(type, "bind", StringComparison.OrdinalIgnoreCase)
                        && IsNamedVolumeSource(source);
                    if (string.Equals(type, "bind", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(source))
                    {
                        source = ResolveBindSource(source, context);
                    }
                    else if (!isNamed && !string.IsNullOrWhiteSpace(source))
                    {
                        source = ResolveBindSource(source, context);
                    }

                    volumes.Add(new ComposeVolumeMount
                    {
                        Source = source,
                        Target = target,
                        Mode = mode,
                        IsNamedVolume = isNamed
                    });
                }
                continue;
            }

            var value = RequireScalar(item, $"Service '{serviceName}' setting 'volumes'");
            volumes.Add(ParseVolumeMount(serviceName, value, context));
        }
    }

    private static ComposeVolumeMount ParseVolumeMount(string serviceName, string value, ParseContext context)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ComposeParseException($"Service '{serviceName}' has an empty volume entry.");

        var parts = SplitVolumeSpec(value);
        if (parts.Count < 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
            throw new ComposeParseException(
                $"Service '{serviceName}' has an invalid volume entry; expected 'source:target[:mode]'.");

        var source = parts[0].Trim();
        var target = parts[1].Trim();
        var mode = parts.Count >= 3 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2].Trim() : null;
        var isNamed = IsNamedVolumeSource(source);
        if (!isNamed)
            source = ResolveBindSource(source, context);

        return new ComposeVolumeMount
        {
            Source = source,
            Target = target,
            Mode = mode,
            IsNamedVolume = isNamed
        };
    }

    private static string ResolveBindSource(string source, ParseContext context)
    {
        if (string.IsNullOrWhiteSpace(source)
            || string.IsNullOrWhiteSpace(context.ProjectDirectory)
            || Path.IsPathRooted(source)
            || DrivePath.IsMatch(source)
            || source.StartsWith('~'))
        {
            return source;
        }

        return ResolveRelativePath(source, context.ProjectDirectory);
    }

    private static string? ParseVolumeMode(Dictionary<string, object?> mapping)
    {
        var mode = GetScalar(mapping, "mode");
        var readOnly = GetBoolean(mapping, "read_only") || GetBoolean(mapping, "readonly");
        if (readOnly && (string.IsNullOrWhiteSpace(mode) || !mode.Contains("ro", StringComparison.OrdinalIgnoreCase)))
            mode = string.IsNullOrWhiteSpace(mode) ? "ro" : $"{mode},ro";
        if (GetBoolean(mapping, "volume.nocopy") || GetNestedBoolean(mapping, "volume", "nocopy"))
            mode = string.IsNullOrWhiteSpace(mode) ? "nocopy" : $"{mode},nocopy";
        return mode;
    }

    private static bool GetNestedBoolean(Dictionary<string, object?> mapping, string section, string key) =>
        mapping.TryGetValue(section, out var node)
        && node is Dictionary<string, object?> nested
        && GetBoolean(nested, key);

    private static void ParseTmpfs(string serviceName, object? node, List<string> tmpfs)
    {
        if (node is not List<object?> sequence)
            sequence = [node];
        foreach (var item in sequence)
        {
            if (item is Dictionary<string, object?> mapping)
            {
                var target = GetScalar(mapping, "target");
                if (string.IsNullOrWhiteSpace(target))
                    throw new ComposeParseException($"Service '{serviceName}' tmpfs entry must define a target.");
                var options = new List<string>();
                var size = GetScalar(mapping, "size");
                var mode = GetScalar(mapping, "mode");
                if (!string.IsNullOrWhiteSpace(size)) options.Add($"size={size}");
                if (!string.IsNullOrWhiteSpace(mode)) options.Add($"mode={mode}");
                tmpfs.Add(options.Count == 0 ? target : $"{target}:{string.Join(',', options)}");
            }
            else
            {
                var value = RequireScalar(item, $"Service '{serviceName}' setting 'tmpfs'");
                if (string.IsNullOrWhiteSpace(value))
                    throw new ComposeParseException($"Service '{serviceName}' has an empty tmpfs entry.");
                tmpfs.Add(value);
            }
        }
    }

    private static IReadOnlyList<string> ParseStringSequence(string serviceName, string setting, object? node)
    {
        if (node is List<object?> sequence)
            return sequence.Select(item => RequireScalar(item, $"Service '{serviceName}' setting '{setting}'")).ToList();
        return [RequireScalar(node, $"Service '{serviceName}' setting '{setting}'")];
    }

    private static void ParseExtraHosts(string serviceName, object? node, Dictionary<string, string> hosts)
    {
        if (node is Dictionary<string, object?> mapping)
        {
            foreach (var pair in mapping)
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                    throw new ComposeParseException($"Service '{serviceName}' extra_hosts contains an empty hostname.");
                hosts[pair.Key] = RequireScalar(pair.Value, $"Service '{serviceName}' extra_hosts");
            }
            return;
        }

        if (node is not List<object?> sequence)
            sequence = [node];
        foreach (var item in sequence)
        {
            var value = RequireScalar(item, $"Service '{serviceName}' setting 'extra_hosts'");
            var separator = value.IndexOf('=', StringComparison.Ordinal);
            if (separator < 0) separator = value.IndexOf(':', StringComparison.Ordinal);
            if (separator <= 0 || separator == value.Length - 1)
                throw new ComposeParseException($"Service '{serviceName}' has an invalid extra_hosts entry.");
            hosts[value[..separator].Trim()] = value[(separator + 1)..].Trim();
        }
    }

    private static void ParseStringMappingOrList(
        string serviceName,
        string setting,
        object? node,
        Dictionary<string, string> values)
    {
        if (node is Dictionary<string, object?> mapping)
        {
            foreach (var pair in mapping)
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                    throw new ComposeParseException($"Service '{serviceName}' has an empty {setting} name.");
                values[pair.Key] = RequireScalar(pair.Value, $"Service '{serviceName}' setting '{setting}'");
            }
            return;
        }
        if (node is List<object?> sequence)
        {
            foreach (var item in sequence)
            {
                var value = RequireScalar(item, $"Service '{serviceName}' setting '{setting}'");
                var separator = value.IndexOf('=', StringComparison.Ordinal);
                if (separator <= 0)
                    throw new ComposeParseException($"Service '{serviceName}' has an invalid {setting} entry.");
                values[value[..separator]] = value[(separator + 1)..];
            }
            return;
        }
        throw new ComposeParseException($"Service '{serviceName}' {setting} must be a mapping or list.");
    }

    private static ComposeDeployResources? ParseDeployResources(
        string serviceName,
        object? node,
        List<ComposeReviewRow> diagnostics)
    {
        if (node is not Dictionary<string, object?> mapping)
            throw new ComposeParseException($"Service '{serviceName}' deploy must be a mapping.");

        var hasBlocked = false;
        void AddBlocked(string setting, string message)
        {
            hasBlocked = true;
            diagnostics.Add(new ComposeReviewRow(serviceName, setting, ComposeReviewOutcome.Blocked, message));
        }

        foreach (var key in mapping.Keys)
        {
            switch (key)
            {
                case "resources":
                    break;
                default:
                    if (key.StartsWith("x-", StringComparison.OrdinalIgnoreCase))
                    {
                        diagnostics.Add(new ComposeReviewRow(
                            serviceName,
                            $"deploy.{key}",
                            ComposeReviewOutcome.Ignored,
                            $"Deploy extension setting '{key}' is ignored with a warning."));
                    }
                    else
                    {
                        AddBlocked(
                            $"deploy.{key}",
                            $"Deploy setting '{key}' changes runtime behavior and is not supported.");
                    }
                    break;
            }
        }

        if (!mapping.TryGetValue("resources", out var resourcesNode) || resourcesNode is null)
        {
            if (!hasBlocked)
            {
                diagnostics.Add(new ComposeReviewRow(serviceName, "deploy", ComposeReviewOutcome.Ignored,
                    "Deploy settings without resource limits are ignored with a warning."));
            }
            return null;
        }

        if (resourcesNode is not Dictionary<string, object?> resources)
            throw new ComposeParseException($"Service '{serviceName}' deploy.resources must be a mapping.");

        foreach (var key in resources.Keys)
        {
            switch (key)
            {
                case "limits":
                    break;
                default:
                    if (key.StartsWith("x-", StringComparison.OrdinalIgnoreCase))
                    {
                        diagnostics.Add(new ComposeReviewRow(
                            serviceName,
                            $"deploy.resources.{key}",
                            ComposeReviewOutcome.Ignored,
                            $"Deploy resource extension setting '{key}' is ignored with a warning."));
                    }
                    else
                    {
                        AddBlocked(
                            $"deploy.resources.{key}",
                            $"Deploy resource setting '{key}' changes runtime behavior and is not supported.");
                    }
                    break;
            }
        }

        if (!resources.TryGetValue("limits", out var limitsNode) || limitsNode is null)
        {
            if (!hasBlocked)
            {
                diagnostics.Add(new ComposeReviewRow(serviceName, "deploy.resources", ComposeReviewOutcome.Ignored,
                    "Deploy resource settings without limits are ignored with a warning."));
            }
            return null;
        }

        if (limitsNode is not Dictionary<string, object?> limits)
            throw new ComposeParseException($"Service '{serviceName}' deploy.resources.limits must be a mapping.");

        foreach (var key in limits.Keys)
        {
            switch (key)
            {
                case "cpus":
                case "memory":
                case "pids":
                    break;
                default:
                    if (key.StartsWith("x-", StringComparison.OrdinalIgnoreCase))
                    {
                        diagnostics.Add(new ComposeReviewRow(
                            serviceName,
                            $"deploy.resources.limits.{key}",
                            ComposeReviewOutcome.Ignored,
                            $"Deploy limit extension setting '{key}' is ignored with a warning."));
                    }
                    else
                    {
                        AddBlocked(
                            $"deploy.resources.limits.{key}",
                            $"Deploy limit setting '{key}' changes runtime behavior and is not supported.");
                    }
                    break;
            }
        }

        int? pids = null;
        var pidsValue = GetScalar(limits, "pids");
        if (!string.IsNullOrWhiteSpace(pidsValue)
            && (!int.TryParse(pidsValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed < 0))
            throw new ComposeParseException($"Service '{serviceName}' deploy resource pids limit must be a non-negative integer.");
        if (!string.IsNullOrWhiteSpace(pidsValue)) pids = int.Parse(pidsValue, CultureInfo.InvariantCulture);

        var cpus = GetScalar(limits, "cpus");
        if (!string.IsNullOrWhiteSpace(cpus)
            && (!double.TryParse(cpus, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedCpus)
                || double.IsNaN(parsedCpus)
                || double.IsInfinity(parsedCpus)
                || parsedCpus <= 0))
        {
            throw new ComposeParseException($"Service '{serviceName}' deploy resource cpus limit must be a positive number.");
        }

        var memory = GetScalar(limits, "memory");
        if (!string.IsNullOrWhiteSpace(memory) && !IsValidMemorySize(memory))
            throw new ComposeParseException($"Service '{serviceName}' deploy resource memory limit is invalid.");

        return new ComposeDeployResources
        {
            Cpus = cpus,
            Memory = memory,
            PidsLimit = pids
        };
    }

    private static bool IsValidMemorySize(string value)
    {
        var match = Regex.Match(
            value.Trim(),
            @"^(?<number>[0-9]+(?:\.[0-9]+)?)\s*(?<unit>[kmgtpe]?i?b?)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success)
            return false;
        if (!double.TryParse(match.Groups["number"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            || double.IsNaN(number)
            || double.IsInfinity(number)
            || number <= 0)
        {
            return false;
        }

        return true;
    }

    private static object? GetValue(Dictionary<string, object?> mapping, string key) =>
        mapping.TryGetValue(key, out var value) ? value : null;

    private static string? GetScalar(Dictionary<string, object?> mapping, string key) =>
        mapping.TryGetValue(key, out var value) && value is not null ? RequireScalar(value, $"Compose setting '{key}'") : null;

    private static bool GetBoolean(Dictionary<string, object?> mapping, string key) =>
        mapping.TryGetValue(key, out var value) && value is not null && ParseBoolean(value, $"Compose setting '{key}'");

    private static List<string> SplitVolumeSpec(string value)
    {
        // Preserve a Windows drive prefix such as C:\data when splitting on ':'.
        var segments = new List<string>();
        var current = new StringBuilder();
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (character == ':'
                && !(current.Length == 1
                    && char.IsLetter(current[0])
                    && index + 1 < value.Length
                    && (value[index + 1] == '\\' || value[index + 1] == '/')))
            {
                segments.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(character);
        }

        segments.Add(current.ToString());
        return segments;
    }

    private static bool IsNamedVolumeSource(string source)
    {
        if (DrivePath.IsMatch(source))
            return false;
        if (source.StartsWith('/') || source.StartsWith('.') || source.StartsWith('~') || source.StartsWith('\\'))
            return false;
        return !source.Contains('\\') && !source.Contains('/');
    }

    private static void ParseEnvironment(
        string serviceName,
        object? node,
        Dictionary<string, string?> environment,
        ParseContext context)
    {
        if (node is Dictionary<string, object?> mapping)
        {
            foreach (var pair in mapping)
            {
                var key = pair.Key;
                if (string.IsNullOrWhiteSpace(key))
                    throw new ComposeParseException($"Service '{serviceName}' has an empty environment variable name.");
                if (pair.Value is null)
                {
                    // YAML null (for example "API_TOKEN:") inherits the matching shell/.env
                    // value, or removes any earlier env_file value when unresolved.
                    environment[key] = context.Environment.TryGetValue(key, out var inherited) && inherited is not null
                        ? inherited
                        : null;
                    continue;
                }

                environment[key] = RequireScalar(
                    pair.Value,
                    $"Service '{serviceName}' setting 'environment'");
            }

            return;
        }

        if (node is List<object?> sequence)
        {
            foreach (var item in sequence)
            {
                var entry = RequireScalar(item, $"Service '{serviceName}' setting 'environment'");
                var separator = entry.IndexOf('=', StringComparison.Ordinal);
                if (separator < 0)
                {
                    if (string.IsNullOrWhiteSpace(entry))
                        throw new ComposeParseException($"Service '{serviceName}' has an empty environment variable name.");
                    environment[entry] = context.Environment.TryGetValue(entry, out var inherited) && inherited is not null
                        ? inherited
                        : null;
                    continue;
                }

                if (separator == 0)
                    throw new ComposeParseException($"Service '{serviceName}' has an empty environment variable name.");
                environment[entry[..separator]] = entry[(separator + 1)..];
            }

            return;
        }

        throw new ComposeParseException($"Service '{serviceName}' environment must be a mapping or list.");
    }

    private static ComposeBuildConfig ParseBuild(
        string projectName,
        string serviceName,
        object? node,
        List<ComposeReviewRow> diagnostics,
        ParseContext context)
    {
        var rawContext = ".";
        string? rawDockerfile = null;
        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        string? target = null;
        var pull = false;
        var noCache = false;
        var blocked = false;

        void Block(string setting, string message)
        {
            blocked = true;
            diagnostics.Add(new ComposeReviewRow(serviceName, setting, ComposeReviewOutcome.Blocked, message));
        }

        if (node is string scalar)
        {
            rawContext = scalar;
        }
        else if (node is Dictionary<string, object?> mapping)
        {
            foreach (var pair in mapping)
            {
                switch (pair.Key)
                {
                    case "context":
                        var contextValue = RequireScalar(pair.Value, $"Service '{serviceName}' build context");
                        rawContext = contextValue;
                        break;
                    case "dockerfile":
                        if (pair.Value is null)
                            rawDockerfile = null;
                        else
                            rawDockerfile = RequireScalar(pair.Value, $"Service '{serviceName}' build dockerfile");
                        break;
                    case "args":
                        ParseBuildArgs(serviceName, pair.Value, args, context);
                        break;
                    case "target":
                        target = pair.Value is null
                            ? null
                            : RequireScalar(pair.Value, $"Service '{serviceName}' build target");
                        break;
                    case "labels":
                        ParseStringMappingOrList(serviceName, "build.labels", pair.Value, labels);
                        break;
                    case "pull":
                        pull = pair.Value is not null && ParseBoolean(pair.Value, $"Service '{serviceName}' build pull");
                        break;
                    case "no_cache":
                        noCache = pair.Value is not null && ParseBoolean(pair.Value, $"Service '{serviceName}' build no_cache");
                        break;
                    default:
                        Block(
                            $"build.{pair.Key}",
                            $"Build setting '{pair.Key}' is not supported yet and must be removed before apply.");
                        break;
                }
            }
        }
        else
        {
            throw new ComposeParseException($"Service '{serviceName}' build must be a string or mapping.");
        }

        var validationTag = ComposeResourceNaming.DefaultBuildImage(projectName, serviceName);
        var resolvedContext = TryResolveBuildContext(rawContext, context, out var contextError);
        var contextValueForModel = resolvedContext ?? rawContext;
        string? dockerfileForModel = rawDockerfile;
        var contextValid = false;

        if (resolvedContext is null)
        {
            Block("build.context", contextError ?? "The build context path is not valid.");
        }
        else
        {
            try
            {
                var normalizedContext = ImageBuildService.ValidateAndNormalize(new ImageBuildRequest
                {
                    Tag = validationTag,
                    ContextPath = resolvedContext
                });
                contextValueForModel = normalizedContext.ContextPath;
                contextValid = true;
            }
            catch (ImageBuildValidationException ex)
            {
                Block("build.context", ex.Message);
                contextValueForModel = resolvedContext;
            }
        }

        if (!string.IsNullOrWhiteSpace(rawDockerfile))
        {
            if (contextValid)
            {
                try
                {
                    var normalized = ImageBuildService.ValidateAndNormalize(new ImageBuildRequest
                    {
                        Tag = validationTag,
                        ContextPath = contextValueForModel,
                        Dockerfile = rawDockerfile
                    });
                    dockerfileForModel = normalized.Dockerfile;
                }
                catch (ImageBuildValidationException ex)
                {
                    Block("build.dockerfile", ex.Message);
                    dockerfileForModel = TryResolveDockerfile(rawDockerfile, contextValueForModel);
                }
            }
            else
            {
                dockerfileForModel = TryResolveDockerfile(rawDockerfile, contextValueForModel);
            }
        }
        else
        {
            dockerfileForModel = null;
        }

        if (blocked)
        {
            diagnostics.Add(new ComposeReviewRow(
                serviceName,
                "build",
                ComposeReviewOutcome.Blocked,
                "Service build configuration has unsupported settings or invalid paths that must be resolved before apply."));
        }

        return new ComposeBuildConfig
        {
            Context = contextValueForModel,
            Dockerfile = dockerfileForModel,
            Args = args,
            Target = target,
            Labels = labels,
            Pull = pull,
            NoCache = noCache
        };
    }

    private static void ParseBuildArgs(
        string serviceName,
        object? node,
        Dictionary<string, string> args,
        ParseContext context)
    {
        if (node is Dictionary<string, object?> mapping)
        {
            foreach (var pair in mapping)
            {
                var key = pair.Key;
                if (string.IsNullOrWhiteSpace(key) || key.Contains('=', StringComparison.Ordinal))
                    throw new ComposeParseException($"Service '{serviceName}' has an invalid build args name.");
                if (pair.Value is null)
                {
                    if (context.Environment.TryGetValue(key, out var inherited) && inherited is not null)
                        args[key] = inherited;
                    continue;
                }

                args[key] = RequireScalar(pair.Value, $"Service '{serviceName}' build args");
            }

            return;
        }

        if (node is List<object?> sequence)
        {
            foreach (var item in sequence)
            {
                var entry = RequireScalar(item, $"Service '{serviceName}' build args");
                var separator = entry.IndexOf('=', StringComparison.Ordinal);
                if (separator < 0)
                {
                    if (string.IsNullOrWhiteSpace(entry))
                        throw new ComposeParseException($"Service '{serviceName}' has an invalid build args entry.");
                    if (context.Environment.TryGetValue(entry, out var inherited) && inherited is not null)
                        args[entry] = inherited;
                    continue;
                }

                if (separator == 0)
                    throw new ComposeParseException($"Service '{serviceName}' has an invalid build args entry.");
                var key = entry[..separator];
                if (string.IsNullOrWhiteSpace(key))
                    throw new ComposeParseException($"Service '{serviceName}' has an invalid build args entry.");
                args[key] = entry[(separator + 1)..];
            }

            return;
        }

        throw new ComposeParseException($"Service '{serviceName}' build args must be a mapping or list.");
    }

    private static string? TryResolveBuildContext(string rawContext, ParseContext context, out string? error)
    {
        if (string.IsNullOrWhiteSpace(rawContext))
        {
            error = "A build context path is required.";
            return null;
        }

        if (Path.IsPathFullyQualified(rawContext))
        {
            error = null;
            return rawContext;
        }

        if (string.IsNullOrWhiteSpace(context.ProjectDirectory))
        {
            error = "The relative build context cannot be resolved because no Compose project directory is known.";
            return null;
        }

        try
        {
            error = null;
            return Path.GetFullPath(rawContext, context.ProjectDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = "The build context path is not a valid filesystem path.";
            return null;
        }
    }

    private static string? TryResolveDockerfile(string rawDockerfile, string resolvedContext)
    {
        try
        {
            return Path.IsPathFullyQualified(rawDockerfile)
                ? Path.GetFullPath(rawDockerfile)
                : Path.GetFullPath(rawDockerfile, resolvedContext);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return rawDockerfile;
        }
    }

    private static List<string> ParseProfiles(string serviceName, object? node)
    {
        if (node is not List<object?> sequence)
            throw new ComposeParseException($"Service '{serviceName}' profiles must be a list.");

        var profiles = new List<string>();
        foreach (var item in sequence)
        {
            var profile = RequireScalar(item, $"Service '{serviceName}' setting 'profiles'");
            if (string.IsNullOrWhiteSpace(profile) || !ValidProfileName.IsMatch(profile))
                throw new ComposeParseException($"Service '{serviceName}' has an invalid profile name.");
            if (!profiles.Contains(profile, StringComparer.Ordinal))
                profiles.Add(profile);
        }

        return profiles;
    }

    private static List<EnvFileSpec> ParseEnvFileSpecs(
        string serviceName,
        object? node,
        List<ComposeReviewRow> diagnostics)
    {
        if (node is string scalar)
            return [ParseSingleEnvFileSpec(serviceName, scalar)];

        if (node is List<object?> sequence)
        {
            var specs = new List<EnvFileSpec>();
            foreach (var item in sequence)
            {
                if (item is string path)
                    specs.Add(ParseSingleEnvFileSpec(serviceName, path));
                else if (item is Dictionary<string, object?> mapping)
                    specs.Add(ParseEnvFileMapping(serviceName, mapping));
                else
                    throw new ComposeParseException($"Service '{serviceName}' env_file entries must be strings or mappings.");
            }

            return specs;
        }

        if (node is Dictionary<string, object?> singleMapping)
            return [ParseEnvFileMapping(serviceName, singleMapping)];

        throw new ComposeParseException($"Service '{serviceName}' env_file must be a string, list, or mapping.");
    }

    private static EnvFileSpec ParseSingleEnvFileSpec(string serviceName, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ComposeParseException($"Service '{serviceName}' has an empty env_file path.");
        return new EnvFileSpec(path.Trim(), Required: true, Raw: false);
    }

    private static EnvFileSpec ParseEnvFileMapping(string serviceName, Dictionary<string, object?> mapping)
    {
        string? path = null;
        var required = true;
        var raw = false;
        foreach (var pair in mapping)
        {
            switch (pair.Key)
            {
                case "path":
                    path = RequireScalar(pair.Value, $"Service '{serviceName}' env_file path");
                    if (string.IsNullOrWhiteSpace(path))
                        throw new ComposeParseException($"Service '{serviceName}' has an empty env_file path.");
                    break;
                case "required":
                    required = ParseBoolean(pair.Value, $"Service '{serviceName}' env_file required");
                    break;
                case "format":
                    var format = RequireScalar(pair.Value, $"Service '{serviceName}' env_file format");
                    raw = string.Equals(format, "raw", StringComparison.Ordinal);
                    break;
                default:
                    throw new ComposeParseException($"Service '{serviceName}' env_file entry has an unsupported setting.");
            }
        }

        if (path is null)
            throw new ComposeParseException($"Service '{serviceName}' env_file entry must define 'path'.");

        return new EnvFileSpec(path.Trim(), required, raw);
    }

    private static Dictionary<string, string> ParseDependsOn(
        string serviceName,
        object? node,
        List<ComposeReviewRow> diagnostics)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (node is List<object?> sequence)
        {
            foreach (var item in sequence)
            {
                var dependency = RequireScalar(item, $"Service '{serviceName}' setting 'depends_on'");
                if (string.IsNullOrWhiteSpace(dependency))
                    throw new ComposeParseException($"Service '{serviceName}' has an empty depends_on entry.");
                result[dependency] = "service_started";
            }

            return result;
        }

        if (node is Dictionary<string, object?> mapping)
        {
            foreach (var pair in mapping)
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                    throw new ComposeParseException($"Service '{serviceName}' has an empty depends_on entry.");

                var condition = "service_started";
                if (pair.Value is null)
                {
                    throw new ComposeParseException($"Service '{serviceName}' depends_on entry must be a mapping.");
                }

                if (pair.Value is not Dictionary<string, object?> details)
                    throw new ComposeParseException($"Service '{serviceName}' depends_on entry must be a mapping.");

                foreach (var detail in details)
                {
                    switch (detail.Key)
                    {
                        case "condition":
                            condition = RequireScalar(detail.Value, $"Service '{serviceName}' depends_on condition");
                            break;
                        case "restart":
                        case "required":
                            diagnostics.Add(new ComposeReviewRow(
                                serviceName,
                                $"depends_on.{detail.Key}",
                                ComposeReviewOutcome.Blocked,
                                $"depends_on setting '{detail.Key}' changes runtime behavior and is not supported."));
                            break;
                        default:
                            diagnostics.Add(new ComposeReviewRow(
                                serviceName,
                                $"depends_on.{detail.Key}",
                                detail.Key.StartsWith("x-", StringComparison.OrdinalIgnoreCase)
                                    ? ComposeReviewOutcome.Ignored
                                    : ComposeReviewOutcome.Blocked,
                                $"depends_on setting '{detail.Key}' is not supported."));
                            break;
                    }
                }

                if (!AllowedHealthcheckConditions.Contains(condition))
                    throw new ComposeParseException($"Service '{serviceName}' depends_on has an unsupported condition.");

                result[pair.Key] = condition;
            }

            return result;
        }

        throw new ComposeParseException($"Service '{serviceName}' depends_on must be a list or mapping.");
    }

    private static Dictionary<string, ComposeServiceNetwork> ParseServiceNetworks(
        string serviceName,
        object? node,
        List<ComposeReviewRow> diagnostics)
    {
        var result = new Dictionary<string, ComposeServiceNetwork>(StringComparer.Ordinal);
        if (node is List<object?> sequence)
        {
            foreach (var item in sequence)
            {
                var network = RequireScalar(item, $"Service '{serviceName}' setting 'networks'");
                if (string.IsNullOrWhiteSpace(network))
                    throw new ComposeParseException($"Service '{serviceName}' has an empty networks entry.");
                result[network] = new ComposeServiceNetwork();
            }

            return result;
        }

        if (node is Dictionary<string, object?> mapping)
        {
            foreach (var pair in mapping)
            {
                if (string.IsNullOrWhiteSpace(pair.Key))
                    throw new ComposeParseException($"Service '{serviceName}' has an empty networks entry.");

                if (pair.Value is null)
                {
                    result[pair.Key] = new ComposeServiceNetwork();
                    continue;
                }

                if (pair.Value is Dictionary<string, object?> details)
                {
                    var aliases = new List<string>();
                    foreach (var detail in details)
                    {
                        switch (detail.Key)
                        {
                            case "aliases":
                                aliases.AddRange(RequireStringList(
                                    detail.Value,
                                    $"Service '{serviceName}' networks aliases"));
                                break;
                            default:
                                diagnostics.Add(new ComposeReviewRow(
                                    serviceName,
                                    $"networks.{detail.Key}",
                                    detail.Key.StartsWith("x-", StringComparison.OrdinalIgnoreCase)
                                        ? ComposeReviewOutcome.Ignored
                                        : ComposeReviewOutcome.Blocked,
                                    $"Service network setting '{detail.Key}' changes runtime behavior and is not supported."));
                                break;
                        }
                    }

                    result[pair.Key] = new ComposeServiceNetwork { Aliases = aliases };
                }
                else
                {
                    throw new ComposeParseException($"Service '{serviceName}' networks entry must be a mapping.");
                }
            }

            return result;
        }

        throw new ComposeParseException($"Service '{serviceName}' networks must be a list or mapping.");
    }

    private static ComposeHealthcheck ParseHealthcheck(
        string serviceName,
        object? node,
        List<ComposeReviewRow> diagnostics)
    {
        if (node is not Dictionary<string, object?> mapping)
            throw new ComposeParseException($"Service '{serviceName}' healthcheck must be a mapping.");

        var test = new List<string>();
        string? interval = null;
        string? timeout = null;
        int? retries = null;
        string? startPeriod = null;
        var disabled = false;

        foreach (var pair in mapping)
        {
            switch (pair.Key)
            {
                case "test":
                    if (pair.Value is List<object?> testList)
                    {
                        test.AddRange(RequireStringList(testList, $"Service '{serviceName}' healthcheck test"));
                    }
                    else
                    {
                        var value = RequireScalar(pair.Value, $"Service '{serviceName}' healthcheck test");
                        if (string.IsNullOrWhiteSpace(value))
                            throw new ComposeParseException($"Service '{serviceName}' healthcheck test cannot be empty.");
                        test.Add(value);
                    }
                    break;
                case "interval":
                    interval = RequireScalar(pair.Value, $"Service '{serviceName}' healthcheck interval");
                    break;
                case "timeout":
                    timeout = RequireScalar(pair.Value, $"Service '{serviceName}' healthcheck timeout");
                    break;
                case "start_period":
                    startPeriod = RequireScalar(pair.Value, $"Service '{serviceName}' healthcheck start_period");
                    break;
                case "retries":
                {
                    var raw = RequireScalar(pair.Value, $"Service '{serviceName}' healthcheck retries");
                    if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 0)
                        throw new ComposeParseException($"Service '{serviceName}' healthcheck retries must be a non-negative integer.");
                    retries = parsed;
                    break;
                }
                case "disable":
                    disabled = ParseBoolean(pair.Value, $"Service '{serviceName}' healthcheck disable");
                    break;
                default:
                    diagnostics.Add(new ComposeReviewRow(
                        serviceName,
                        $"healthcheck.{pair.Key}",
                        ComposeReviewOutcome.Ignored,
                        $"Healthcheck setting '{pair.Key}' is not supported and was ignored with a warning."));
                    break;
            }
        }

        if (test.Count == 0 && !disabled)
            throw new ComposeParseException($"Service '{serviceName}' healthcheck must define 'test'.");

        return new ComposeHealthcheck
        {
            Test = test,
            Interval = interval,
            Timeout = timeout,
            Retries = retries,
            StartPeriod = startPeriod,
            Disabled = disabled
        };
    }

    private static bool ParseBoolean(object? node, string context)
    {
        var value = RequireScalar(node, context);
        if (bool.TryParse(value, out var parsed))
            return parsed;
        if (string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase) || value == "1")
            return true;
        if (string.Equals(value, "no", StringComparison.OrdinalIgnoreCase) || value == "0")
            return false;
        throw new ComposeParseException($"{context} must be a boolean.");
    }

    private static List<string> RequireStringList(object? node, string context)
    {
        if (node is not List<object?> sequence)
            throw new ComposeParseException($"{context} must be a list.");
        var result = new List<string>();
        foreach (var item in sequence)
        {
            var value = RequireScalar(item, context);
            if (string.IsNullOrWhiteSpace(value))
                throw new ComposeParseException($"{context} cannot contain empty entries.");
            result.Add(value);
        }

        return result;
    }

    private static string ReadProjectName(
        Dictionary<string, object?> root,
        string? defaultProjectName,
        string? sourcePath,
        string? expectedProjectName)
    {
        if (root.TryGetValue("name", out var declaredNode))
        {
            var declared = RequireScalar(declaredNode, "Compose 'name'");
            if (!ValidProjectName.IsMatch(declared))
                throw new ComposeParseException("Project name must contain only lowercase letters, digits, '-' and '_'.");
            if (!string.IsNullOrWhiteSpace(expectedProjectName)
                && !string.Equals(declared, expectedProjectName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new ComposeParseException(
                    "The Compose file 'name' conflicts with the requested Compose Project identity.");
            }

            return declared;
        }

        if (!string.IsNullOrWhiteSpace(expectedProjectName))
            return NormalizeDefaultProjectName(expectedProjectName);

        if (!string.IsNullOrWhiteSpace(defaultProjectName))
            return NormalizeDefaultProjectName(defaultProjectName);

        string? candidate = null;
        if (!string.IsNullOrWhiteSpace(sourcePath))
        {
            try
            {
                var fullPath = Path.GetFullPath(sourcePath);
                var directory = Path.GetDirectoryName(fullPath);
                candidate = string.IsNullOrWhiteSpace(directory)
                    ? null
                    : Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                candidate = null;
            }
        }

        return NormalizeDefaultProjectName(string.IsNullOrWhiteSpace(candidate) ? DefaultProjectName : candidate);
    }

    private static string NormalizeDefaultProjectName(string candidate)
    {
        var lowered = candidate.Trim().ToLower(CultureInfo.InvariantCulture);
        var builder = new StringBuilder(lowered.Length);
        foreach (var character in lowered)
        {
            if (char.IsAsciiLetterOrDigit(character) || character == '_' || character == '-')
                builder.Append(character);
            else if (builder.Length > 0 && builder[^1] != '-')
                builder.Append('-');
        }

        var normalized = builder.ToString().Trim('-', '_');
        if (normalized.Length == 0 || !char.IsAsciiLetterOrDigit(normalized[0]))
            normalized = DefaultProjectName;
        return normalized;
    }

    private static string RequireScalar(object? node, string context)
    {
        if (node is not string value)
            throw new ComposeParseException($"{context} must be a scalar value.");
        return value;
    }

    private static string? ResolveProjectDirectory(ComposeParseOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ProjectDirectory))
            return ResolveRelativePath(options.ProjectDirectory, null);

        if (!string.IsNullOrWhiteSpace(options.SourcePath))
        {
            try
            {
                var fullPath = Path.GetFullPath(options.SourcePath);
                return Path.GetDirectoryName(fullPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new ComposeParseException("A Compose file path is invalid.");
            }
        }

        return null;
    }

    private static string ResolveRelativePath(string path, string? baseDirectory)
    {
        try
        {
            if (Path.IsPathRooted(path))
                return Path.GetFullPath(path);
            return Path.GetFullPath(path, baseDirectory ?? Directory.GetCurrentDirectory());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ComposeParseException("A Compose file path is invalid.");
        }
    }

    private static string? FindSiblingOverride(string sourcePath)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(sourcePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            return null;

        var fileName = Path.GetFileName(fullPath);
        var extension = Path.GetExtension(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (stem.EndsWith(".override", StringComparison.OrdinalIgnoreCase))
            return null;

        var candidates = new List<string>();
        if (!string.IsNullOrEmpty(extension))
            candidates.Add(Path.Combine(directory, $"{stem}.override{extension}"));
        candidates.Add(Path.Combine(directory, $"{stem}.override.yml"));
        candidates.Add(Path.Combine(directory, $"{stem}.override.yaml"));

        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!string.Equals(Path.GetFullPath(candidate), fullPath, StringComparison.OrdinalIgnoreCase)
                && File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string ReadFileContent(string fullPath)
    {
        try
        {
            return File.ReadAllText(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new ComposeParseException(
                $"Compose file '{Path.GetFileName(fullPath)}' could not be read.");
        }
    }

    private static ParseContext CreateContext(string? projectDirectory, ComposeParseOptions options)
    {
        var shellEnvironment = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (options.Environment is not null)
        {
            foreach (var pair in options.Environment)
                shellEnvironment[pair.Key] = pair.Value;
        }
        else
        {
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                if (entry.Key is string key && entry.Value is string value)
                    shellEnvironment[key] = value;
            }
        }

        var environment = new Dictionary<string, string?>(StringComparer.Ordinal);
        Dictionary<string, string?>? dotenv = null;
        if (!string.IsNullOrWhiteSpace(projectDirectory))
        {
            var dotenvPath = Path.Combine(projectDirectory, ".env");
            if (File.Exists(dotenvPath))
                dotenv = LoadDotEnv(dotenvPath, shellEnvironment);
        }

        if (dotenv is not null)
        {
            foreach (var pair in dotenv)
                environment[pair.Key] = pair.Value;
        }

        foreach (var pair in shellEnvironment)
            environment[pair.Key] = pair.Value;

        return new ParseContext(
            projectDirectory,
            environment,
            name => environment.TryGetValue(name, out var value) ? value : null);
    }

    private static Dictionary<string, string?> LoadDotEnv(
        string fullPath,
        IReadOnlyDictionary<string, string?>? shellEnvironment = null)
    {
        string content;
        try
        {
            content = File.ReadAllText(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ComposeParseException("The Compose .env file could not be read.");
        }

        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? Lookup(string name)
        {
            if (shellEnvironment is not null
                && shellEnvironment.TryGetValue(name, out var shellValue)
                && shellValue is not null)
            {
                return shellValue;
            }

            return result.TryGetValue(name, out var previous) ? previous : null;
        }

        using var reader = new StringReader(content);
        while (reader.ReadLine() is { } rawLine)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            if (line.StartsWith("export ", StringComparison.Ordinal))
                line = line["export ".Length..].TrimStart();
            if (line.Length == 0)
                continue;

            var separator = line.IndexOf('=', StringComparison.Ordinal);
            if (separator < 0)
            {
                ValidateEnvName(line);
                result[line] = null;
                continue;
            }

            var key = line[..separator].Trim();
            ValidateEnvName(key);
            var value = ParseEnvValue(line[(separator + 1)..], interpolateValues: true, Lookup);
            result[key] = value;
        }

        return result;
    }

    private static Dictionary<string, string?> LoadEnvFile(string fullPath, ParseContext context, bool interpolateValues)
    {
        string content;
        try
        {
            content = File.ReadAllText(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ComposeParseException("A Compose env_file could not be read.");
        }

        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        using var reader = new StringReader(content);
        while (reader.ReadLine() is { } rawLine)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            if (line.StartsWith("export ", StringComparison.Ordinal))
                line = line["export ".Length..].TrimStart();
            if (line.Length == 0)
                continue;

            var separator = line.IndexOf('=', StringComparison.Ordinal);
            if (separator < 0)
            {
                ValidateEnvName(line);
                if (context.Environment.TryGetValue(line, out var inherited))
                    result[line] = inherited;
                continue;
            }

            var key = line[..separator].Trim();
            ValidateEnvName(key);
            var rawValue = line[(separator + 1)..];
            result[key] = interpolateValues
                ? ParseEnvValue(rawValue, interpolateValues: true, context.Lookup)
                : rawValue;
        }

        return result;
    }

    private static string ParseEnvValue(
        string rawValue,
        bool interpolateValues,
        Func<string, string?>? lookup = null)
    {
        var trimmed = rawValue.Trim();
        string value;
        if (trimmed.Length >= 2 && trimmed[0] == '\'' && trimmed[^1] == '\'')
        {
            value = trimmed[1..^1];
            return value;
        }

        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            value = UnescapeDoubleQuoted(trimmed[1..^1]);
        }
        else
        {
            value = StripInlineComment(trimmed);
        }

        return interpolateValues && lookup is not null
            ? ComposeInterpolation.Interpolate(value, lookup)
            : value;
    }

    private static string UnescapeDoubleQuoted(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (character != '\\' || index + 1 >= value.Length)
            {
                builder.Append(character);
                continue;
            }

            var next = value[++index];
            builder.Append(next switch
            {
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                '"' => '"',
                '\\' => '\\',
                _ => next
            });
        }

        return builder.ToString();
    }

    private static string StripInlineComment(string value)
    {
        for (var index = 1; index < value.Length; index++)
        {
            if (value[index] != '#')
                continue;
            if (char.IsWhiteSpace(value[index - 1]))
                return value[..index].TrimEnd();
        }

        return value;
    }

    private static void ValidateEnvName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsWhiteSpace) || name.Contains('=', StringComparison.Ordinal))
            throw new ComposeParseException("A Compose env file contains an invalid entry.");
    }

    private sealed record EnvFileSpec(string Path, bool Required, bool Raw);

    private sealed class ParseContext(
        string? projectDirectory,
        IReadOnlyDictionary<string, string?> environment,
        Func<string, string?> lookup)
    {
        public string? ProjectDirectory { get; } = projectDirectory;
        public IReadOnlyDictionary<string, string?> Environment { get; } = environment;
        public Func<string, string?> Lookup { get; } = lookup;
    }
}
