using System.Globalization;
using System.Text.RegularExpressions;
using WinContainers.Core.Compose;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace WinContainers.Runtime.Compose;

/// <summary>
/// Minimal, fail-closed Compose parser for the tracer slice. It accepts the image-only service
/// subset and records unsupported settings as review rows instead of silently dropping them.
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

    private static readonly Regex DrivePath = new(
        "^[A-Za-z]:[\\\\/]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> BlockedServiceSettings = new(StringComparer.Ordinal)
    {
        "build",
        "depends_on",
        "healthcheck",
        "deploy",
        "secrets",
        "configs",
        "tmpfs",
        "dns",
        "dns_search",
        "dns_opt",
        "extra_hosts",
        "restart",
        "stop_grace_period",
        "stop_signal"
    };

    private static readonly HashSet<string> AllowedServiceSettings = new(StringComparer.Ordinal)
    {
        "image",
        "container_name",
        "ports",
        "volumes",
        "environment"
    };

    public static ComposeDesiredConfiguration Parse(
        string yaml,
        string? defaultProjectName = null,
        string? sourcePath = null)
    {
        if (string.IsNullOrWhiteSpace(yaml))
            throw new ComposeParseException("The Compose YAML is empty.");

        YamlStream stream;
        try
        {
            stream = new YamlStream();
            using var reader = new StringReader(yaml);
            stream.Load(reader);
        }
        catch (YamlException ex)
        {
            // Only report the position: YamlDotNet messages can quote the offending scalar,
            // which could be a secret value.
            throw new ComposeParseException(
                $"Invalid Compose YAML at line {ex.Start.Line}, column {ex.Start.Column}.",
                ex);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            throw new ComposeParseException("Invalid Compose YAML.", ex);
        }

        if (stream.Documents.Count != 1)
            throw new ComposeParseException("A Compose file must contain exactly one YAML document.");

        if (stream.Documents[0].RootNode is not YamlMappingNode root)
            throw new ComposeParseException("The Compose file root must be a mapping.");

        var diagnostics = new List<ComposeReviewRow>();

        var projectName = ReadProjectName(root, defaultProjectName, sourcePath);
        var servicesNode = FindNode(root, "services");
        if (servicesNode is null)
            throw new ComposeParseException("The Compose file must define a 'services' mapping.");

        if (servicesNode is not YamlMappingNode servicesMapping || servicesMapping.Children.Count == 0)
            throw new ComposeParseException("The Compose file 'services' section must be a non-empty mapping.");

        ValidateTopLevel(root, diagnostics);
        var networks = ParseTopLevelNetworks(FindNode(root, "networks"), diagnostics);
        var volumes = ParseTopLevelVolumes(FindNode(root, "volumes"), diagnostics);

        var services = new SortedDictionary<string, ComposeServiceConfig>(StringComparer.Ordinal);
        foreach (var pair in servicesMapping.Children)
        {
            var serviceName = ScalarKey(pair.Key, "service");
            if (!ValidServiceName.IsMatch(serviceName))
                throw new ComposeParseException("A Compose service name contains unsupported characters.");

            if (pair.Value is not YamlMappingNode serviceMapping)
                throw new ComposeParseException($"Service '{serviceName}' must be a mapping.");

            services[serviceName] = ParseService(serviceName, serviceMapping, diagnostics);
        }

        var desired = new ComposeDesiredConfiguration
        {
            ProjectName = projectName,
            SourcePath = string.IsNullOrWhiteSpace(sourcePath) ? null : sourcePath,
            Services = new Dictionary<string, ComposeServiceConfig>(services, StringComparer.Ordinal),
            Networks = networks,
            Volumes = volumes,
            ReviewRows = diagnostics
        };

        return desired with { ConfigHash = ComposeConfigurationHasher.Compute(desired) };
    }

    private static void ValidateTopLevel(YamlMappingNode root, List<ComposeReviewRow> diagnostics)
    {
        foreach (var pair in root.Children)
        {
            var key = ScalarKey(pair.Key, "top-level setting");
            switch (key)
            {
                case "name":
                case "version":
                case "services":
                    break;
                case "include":
                case "extends":
                    throw new ComposeParseException($"Top-level '{key}' is not supported.");
                case "volumes":
                case "networks":
                    break;
                default:
                    diagnostics.Add(new ComposeReviewRow(
                        string.Empty,
                        key,
                        ComposeReviewOutcome.Ignored,
                        $"Top-level setting '{key}' is not supported yet and was ignored."));
                    break;
            }
        }
    }

    private static ComposeServiceConfig ParseService(
        string serviceName,
        YamlMappingNode mapping,
        List<ComposeReviewRow> diagnostics)
    {
        string? image = null;
        string? containerName = null;
        var ports = new List<string>();
        var volumes = new List<ComposeVolumeMount>();
        var networks = new List<string>();
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        var hasBuild = false;

        foreach (var pair in mapping.Children)
        {
            var key = ScalarKey(pair.Key, $"service '{serviceName}' setting");
            switch (key)
            {
                case "image":
                    image = ScalarValue(pair.Value, serviceName, "image");
                    break;
                case "container_name":
                    containerName = ScalarValue(pair.Value, serviceName, "container_name");
                    if (string.IsNullOrWhiteSpace(containerName))
                        throw new ComposeParseException($"Service '{serviceName}' has an empty container_name.");
                    break;
                case "ports":
                    ParsePorts(serviceName, pair.Value, ports, diagnostics);
                    break;
                case "volumes":
                    ParseVolumes(serviceName, pair.Value, volumes, diagnostics);
                    break;
                case "networks":
                    ParseServiceNetworks(serviceName, pair.Value, networks, diagnostics);
                    break;
                case "environment":
                    ParseEnvironment(serviceName, pair.Value, environment);
                    break;
                case "build":
                    hasBuild = true;
                    diagnostics.Add(new ComposeReviewRow(
                        serviceName,
                        "build",
                        ComposeReviewOutcome.Blocked,
                        "Dockerfile builds are not supported yet; use an image or wait for build support."));
                    break;
                case "include":
                case "extends":
                    throw new ComposeParseException($"Service '{serviceName}' uses '{key}', which is not supported.");
                default:
                    if (BlockedServiceSettings.Contains(key))
                    {
                        diagnostics.Add(new ComposeReviewRow(
                            serviceName,
                            key,
                            ComposeReviewOutcome.Blocked,
                            $"Service setting '{key}' is not supported yet."));
                    }
                    else if (!AllowedServiceSettings.Contains(key))
                    {
                        diagnostics.Add(new ComposeReviewRow(
                            serviceName,
                            key,
                            ComposeReviewOutcome.Ignored,
                            $"Service setting '{key}' is not supported yet and was ignored."));
                    }
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(image) && !hasBuild)
            throw new ComposeParseException($"Service '{serviceName}' must declare an 'image'.");

        if (networks.Count > 1)
        {
            diagnostics.Add(new ComposeReviewRow(
                serviceName,
                "networks",
                ComposeReviewOutcome.Blocked,
                "Multiple networks per service are not supported yet."));
        }

        return new ComposeServiceConfig
        {
            Name = serviceName,
            Image = image ?? string.Empty,
            ContainerName = containerName,
            Ports = ports,
            Volumes = volumes,
            Networks = networks,
            Environment = environment
        };
    }

    private static Dictionary<string, ComposeNetworkConfig> ParseTopLevelNetworks(
        YamlNode? node,
        List<ComposeReviewRow> diagnostics)
    {
        var networks = new Dictionary<string, ComposeNetworkConfig>(StringComparer.Ordinal);
        if (node is null)
            return networks;

        if (node is not YamlMappingNode mapping)
        {
            if (IsEmptyScalar(node))
                return networks;
            throw new ComposeParseException("Top-level 'networks' must be a mapping.");
        }

        foreach (var pair in mapping.Children)
        {
            var name = ScalarKey(pair.Key, "network");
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
        YamlNode? node,
        List<ComposeReviewRow> diagnostics)
    {
        var volumes = new Dictionary<string, ComposeVolumeConfig>(StringComparer.Ordinal);
        if (node is null)
            return volumes;

        if (node is not YamlMappingNode mapping)
        {
            if (IsEmptyScalar(node))
                return volumes;
            throw new ComposeParseException("Top-level 'volumes' must be a mapping.");
        }

        foreach (var pair in mapping.Children)
        {
            var name = ScalarKey(pair.Key, "volume");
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

    private static (bool External, string? RuntimeNameOverride) ParseResourceDeclaration(
        YamlNode node,
        string scope,
        List<ComposeReviewRow> diagnostics)
    {
        if (IsEmptyScalar(node))
            return (false, null);

        if (node is not YamlMappingNode mapping)
            throw new ComposeParseException($"Top-level resource '{scope}' must be a mapping.");

        var external = false;
        string? runtimeNameOverride = null;
        foreach (var pair in mapping.Children)
        {
            var key = ScalarKey(pair.Key, scope);
            switch (key)
            {
                case "external":
                    if (pair.Value is YamlMappingNode externalMapping)
                    {
                        external = true;
                        foreach (var externalPair in externalMapping.Children)
                        {
                            var externalKey = ScalarKey(externalPair.Key, scope);
                            if (externalKey == "name")
                            {
                                runtimeNameOverride = ScalarValue(externalPair.Value, string.Empty, "name");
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
                        external = ParseBoolean(pair.Value, scope, "external");
                    }
                    break;
                case "name":
                    runtimeNameOverride = ScalarValue(pair.Value, string.Empty, "name");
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

    private static bool ParseBoolean(YamlNode node, string scope, string setting)
    {
        if (node is not YamlScalarNode scalar || string.IsNullOrWhiteSpace(scalar.Value))
            throw new ComposeParseException($"Top-level resource '{scope}' setting '{setting}' must be a boolean.");
        if (bool.TryParse(scalar.Value, out var value))
            return value;
        throw new ComposeParseException($"Top-level resource '{scope}' setting '{setting}' must be a boolean.");
    }

    private static void ParseServiceNetworks(
        string serviceName,
        YamlNode node,
        List<string> networks,
        List<ComposeReviewRow> diagnostics)
    {
        if (node is YamlSequenceNode sequence)
        {
            foreach (var item in sequence.Children)
            {
                if (item is YamlMappingNode)
                {
                    diagnostics.Add(new ComposeReviewRow(
                        serviceName,
                        "networks",
                        ComposeReviewOutcome.Blocked,
                        "Long-form network syntax is not supported yet."));
                    continue;
                }

                var value = ScalarValue(item, serviceName, "networks");
                if (string.IsNullOrWhiteSpace(value))
                    throw new ComposeParseException($"Service '{serviceName}' has an empty network entry.");
                AddNetworkName(networks, value);
            }
            return;
        }

        if (node is YamlMappingNode mapping)
        {
            foreach (var pair in mapping.Children)
            {
                var networkName = ScalarKey(pair.Key, $"service '{serviceName}' networks");
                AddNetworkName(networks, networkName);
                if (!IsEmptyScalar(pair.Value))
                {
                    if (pair.Value is YamlMappingNode options && options.Children.Count == 0)
                        continue;
                    diagnostics.Add(new ComposeReviewRow(
                        serviceName,
                        "networks",
                        ComposeReviewOutcome.Blocked,
                        $"Network options for '{networkName}' are not supported yet."));
                }
            }
            return;
        }

        throw new ComposeParseException($"Service '{serviceName}' networks must be a list or mapping.");
    }

    private static void AddNetworkName(List<string> networks, string name)
    {
        if (!networks.Contains(name, StringComparer.Ordinal))
            networks.Add(name);
    }

    private static bool IsEmptyScalar(YamlNode node)
    {
        if (node is not YamlScalarNode scalar)
            return false;
        if (string.IsNullOrWhiteSpace(scalar.Value))
            return true;
        var value = scalar.Value.Trim();
        return string.Equals(value, "null", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "~", StringComparison.Ordinal);
    }

    private static void ParsePorts(
        string serviceName,
        YamlNode node,
        List<string> ports,
        List<ComposeReviewRow> diagnostics)
    {
        if (node is not YamlSequenceNode sequence)
            throw new ComposeParseException($"Service '{serviceName}' ports must be a list.");

        foreach (var item in sequence.Children)
        {
            if (item is YamlMappingNode)
            {
                diagnostics.Add(new ComposeReviewRow(
                    serviceName,
                    "ports",
                    ComposeReviewOutcome.Blocked,
                    "Long-form port syntax is not supported yet."));
                continue;
            }

            var value = ScalarValue(item, serviceName, "ports");
            if (string.IsNullOrWhiteSpace(value))
                throw new ComposeParseException($"Service '{serviceName}' has an empty port entry.");
            ports.Add(value);
        }
    }

    private static void ParseVolumes(
        string serviceName,
        YamlNode node,
        List<ComposeVolumeMount> volumes,
        List<ComposeReviewRow> diagnostics)
    {
        if (node is not YamlSequenceNode sequence)
            throw new ComposeParseException($"Service '{serviceName}' volumes must be a list.");

        foreach (var item in sequence.Children)
        {
            if (item is YamlMappingNode)
            {
                diagnostics.Add(new ComposeReviewRow(
                    serviceName,
                    "volumes",
                    ComposeReviewOutcome.Blocked,
                    "Long-form volume syntax is not supported yet."));
                continue;
            }

            var value = ScalarValue(item, serviceName, "volumes");
            volumes.Add(ParseVolumeMount(serviceName, value));
        }
    }

    private static ComposeVolumeMount ParseVolumeMount(string serviceName, string value)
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

        return new ComposeVolumeMount
        {
            Source = source,
            Target = target,
            Mode = mode,
            IsNamedVolume = IsNamedVolumeSource(source)
        };
    }

    private static List<string> SplitVolumeSpec(string value)
    {
        // Preserve a Windows drive prefix such as C:\data when splitting on ':'.
        var segments = new List<string>();
        var current = new System.Text.StringBuilder();
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (character == ':' && !(current.Length == 1 && char.IsLetter(current[0]) && index + 1 < value.Length && (value[index + 1] == '\\' || value[index + 1] == '/')))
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
        YamlNode node,
        Dictionary<string, string> environment)
    {
        if (node is YamlMappingNode mapping)
        {
            foreach (var pair in mapping.Children)
            {
                var key = ScalarKey(pair.Key, $"service '{serviceName}' environment");
                if (string.IsNullOrWhiteSpace(key))
                    throw new ComposeParseException($"Service '{serviceName}' has an empty environment variable name.");
                environment[key] = ScalarOrNullValue(pair.Value, serviceName);
            }

            return;
        }

        if (node is YamlSequenceNode sequence)
        {
            foreach (var item in sequence.Children)
            {
                var entry = ScalarValue(item, serviceName, "environment");
                var separator = entry.IndexOf('=', StringComparison.Ordinal);
                if (separator <= 0)
                    throw new ComposeParseException(
                        $"Service '{serviceName}' environment entries must use 'KEY=VALUE' form.");
                environment[entry[..separator]] = entry[(separator + 1)..];
            }

            return;
        }

        throw new ComposeParseException($"Service '{serviceName}' environment must be a mapping or list.");
    }

    private static string ReadProjectName(YamlMappingNode root, string? defaultProjectName, string? sourcePath)
    {
        var declaredNode = FindNode(root, "name");
        if (declaredNode is not null)
        {
            var declared = ScalarValue(declaredNode, string.Empty, "name");
            if (!ValidProjectName.IsMatch(declared))
                throw new ComposeParseException("Project name must contain only lowercase letters, digits, '-' and '_'.");
            return declared;
        }

        var candidate = !string.IsNullOrWhiteSpace(defaultProjectName)
            ? defaultProjectName
            : !string.IsNullOrWhiteSpace(sourcePath)
                ? Path.GetFileNameWithoutExtension(sourcePath)
                : DefaultProjectName;

        var normalized = NormalizeDefaultProjectName(candidate);
        return normalized;
    }

    private static string NormalizeDefaultProjectName(string candidate)
    {
        var lowered = candidate.Trim().ToLower(CultureInfo.InvariantCulture);
        var builder = new System.Text.StringBuilder(lowered.Length);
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

    private static YamlNode? FindNode(YamlMappingNode mapping, string key)
    {
        foreach (var pair in mapping.Children)
        {
            if (pair.Key is YamlScalarNode scalar && string.Equals(scalar.Value, key, StringComparison.Ordinal))
                return pair.Value;
        }

        return null;
    }

    private static string ScalarKey(YamlNode node, string context)
    {
        if (node is not YamlScalarNode { Value: { } key } || string.IsNullOrWhiteSpace(key))
            throw new ComposeParseException($"A Compose {context} key must be a non-empty scalar.");
        return key;
    }

    private static string ScalarValue(YamlNode node, string serviceName, string setting)
    {
        if (node is not YamlScalarNode scalar)
        {
            var scope = string.IsNullOrEmpty(serviceName) ? setting : $"Service '{serviceName}' setting '{setting}'";
            throw new ComposeParseException($"{scope} must be a scalar value.");
        }

        return scalar.Value ?? string.Empty;
    }

    private static string ScalarOrNullValue(YamlNode node, string serviceName)
    {
        if (node is not YamlScalarNode scalar)
            throw new ComposeParseException($"Service '{serviceName}' environment values must be scalars.");
        return scalar.Value ?? string.Empty;
    }
}
