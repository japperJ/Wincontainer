using System.Globalization;
using System.Text.RegularExpressions;

namespace WinContainers.Core.Templates;

/// <summary>
/// The validated install plan derived from one catalog entry. Producing it is the only
/// way to prove an entry is installable; nothing here is inferred from Compose text.
/// </summary>
public sealed record TemplateInstallPlan(
    string TemplateId,
    string CatalogRevision,
    int SchemaVersion,
    string Image,
    TemplateInstallServicePlan Service,
    IReadOnlyList<TemplateInstallParameterPlan> Parameters,
    IReadOnlyList<TemplateInstallSecretPlan> Secrets,
    TemplateInstallReadinessPlan Readiness);

public sealed record TemplateInstallServicePlan(
    string Name,
    string ContainerName,
    string? Network,
    IReadOnlyList<TemplateInstallPortPlan> Ports,
    IReadOnlyList<TemplateInstallVolumePlan> Volumes);

public sealed record TemplateInstallPortPlan(int Container, string Protocol);

public sealed record TemplateInstallVolumePlan(string Name, string ContainerPath);

public sealed record TemplateInstallParameterPlan(
    string Name,
    string Label,
    string Type,
    string Target,
    bool Required,
    string DefaultValue,
    int? MinLength,
    int? MaxLength,
    string? Pattern,
    int? Minimum,
    int? Maximum,
    int? ServicePort);

public sealed record TemplateInstallSecretPlan(string Name, string Label);

public sealed record TemplateInstallReadinessPlan(string Kind, int? Port, string? Path, int? ExpectedStatus);

/// <summary>
/// The outcome of evaluating one catalog entry against the install schema. A failure
/// names the offending field so Template Discovery can report an honest reason without
/// hiding the entry.
/// </summary>
public sealed class TemplateInstallEvaluation
{
    private TemplateInstallEvaluation(string status, string reason, string? field, TemplateInstallPlan? plan)
    {
        Status = status;
        Reason = reason;
        Field = field;
        Plan = plan;
    }

    public string Status { get; }

    public string Reason { get; }

    /// <summary>The schema field that failed, or <c>null</c> when installable.</summary>
    public string? Field { get; }

    public TemplateInstallPlan? Plan { get; }

    public bool IsInstallable => Plan is not null;

    internal static TemplateInstallEvaluation Installable(TemplateInstallPlan plan) => new(
        TemplateInstallValidator.InstallableStatus,
        string.Create(
            CultureInfo.InvariantCulture,
            $"The template publishes a validated schema v{plan.SchemaVersion} install definition: one service, {plan.Parameters.Count} typed Install Parameter(s), {plan.Secrets.Count} named required secret(s) and a '{plan.Readiness.Kind}' Readiness Check."),
        null,
        plan);

    internal static TemplateInstallEvaluation NotInstallable(string field, string requirement) => new(
        TemplateInstallValidator.NotInstallableStatus,
        string.Create(CultureInfo.InvariantCulture, $"'{field}' {requirement}"),
        field,
        null);
}

/// <summary>
/// The single place that turns a catalog entry plus a schema version into either a
/// validated install plan or a structured, field-named reason. Both hosts and tests use
/// this instead of re-parsing a definition.
/// </summary>
public static class TemplateInstallValidator
{
    public const string InstallableStatus = "installable";

    public const string NotInstallableStatus = "not_installable";

    public const int CurrentSchemaVersion = 1;

    public const string StringParameterType = "string";

    public const string IntegerParameterType = "integer";

    public const string PortParameterType = "port";

    public const string VolumeNameParameterType = "volume_name";

    public static readonly IReadOnlySet<string> ParameterTypes =
        new HashSet<string>(
            [StringParameterType, IntegerParameterType, PortParameterType, VolumeNameParameterType],
            StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> ParameterTargets =
        new HashSet<string>(["container_name", "host_port", "volume_name", "network_name"], StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> ReadinessKinds =
        new HashSet<string>(["stable-running", "tcp", "http"], StringComparer.Ordinal);

    private static readonly Regex DigestPinnedImage = new(
        "^[a-z0-9][a-z0-9._/-]*(?::[0-9]+)?:[A-Za-z0-9_][A-Za-z0-9._-]{0,127}@sha256:[a-f0-9]{64}$",
        RegexOptions.CultureInvariant);

    private static readonly Regex ParameterName = new(
        "^[a-z][a-z0-9_]{0,63}$",
        RegexOptions.CultureInvariant);

    private static readonly Regex TemplateIdValue = new(
        "^[a-z0-9][a-z0-9-]{0,63}$",
        RegexOptions.CultureInvariant);

    private static readonly Regex ServiceName = new(
        "^[a-z][a-z0-9_-]{0,62}$",
        RegexOptions.CultureInvariant);
    private static readonly Regex ContainerName = new(
        "^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,254}$",
        RegexOptions.CultureInvariant);

    private static readonly Regex NamedVolume = new(
        "^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,63}$",
        RegexOptions.CultureInvariant);

    private static readonly Regex ContainerPath = new(
        "^/[^\\s:]*$",
        RegexOptions.CultureInvariant);

    private static readonly Regex SecretName = new(
        "^[A-Z][A-Z0-9_]{0,63}$",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Evaluates <paramref name="entry"/> against schema version
    /// <paramref name="schemaVersion"/>. Never throws: every catalogue entry gets a verdict.
    /// </summary>
    public static TemplateInstallEvaluation Evaluate(
        TemplateCatalogSnapshot snapshot,
        TemplateCatalogEntry entry,
        int schemaVersion = CurrentSchemaVersion)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(entry);

        var definition = entry.Install;
        if (definition is null || definition.IsEmpty)
        {
            return TemplateInstallEvaluation.NotInstallable(
                "install",
                "is absent; the template does not publish a versioned installable definition, so no plan can be derived from its Compose text.");
        }

        if (definition.ReadError is { } readError)
        {
            return TemplateInstallEvaluation.NotInstallable(
                "install",
                $"could not be read as schema data ({readError}).");
        }

        if (definition.UnsupportedFields.Count > 0)
        {
            var names = string.Join(", ", definition.UnsupportedFields.Select(field => field.Name));
            return TemplateInstallEvaluation.NotInstallable(
                $"install.{definition.UnsupportedFields[0].Name}",
                $"is not defined by schema v{schemaVersion}; the schema has no field for executable configuration ({names}).");
        }

        if (schemaVersion != CurrentSchemaVersion)
        {
            return TemplateInstallEvaluation.NotInstallable(
                "schema_version",
                $"must be the supported version {CurrentSchemaVersion}; {schemaVersion.ToString(CultureInfo.InvariantCulture)} is not supported.");
        }

        if (definition.SchemaVersion != schemaVersion)
        {
            return TemplateInstallEvaluation.NotInstallable(
                "schema_version",
                $"declares {definition.SchemaVersion.ToString(CultureInfo.InvariantCulture)} but only {schemaVersion.ToString(CultureInfo.InvariantCulture)} is supported.");
        }

        var templateId = TemplateIds.FromName(entry.Name);
        if (!TemplateIdValue.IsMatch(definition.TemplateId)
            || !string.Equals(definition.TemplateId, templateId, StringComparison.Ordinal))
        {
            return TemplateInstallEvaluation.NotInstallable(
                "template_id",
                "must be the stable lowercase template ID derived from the template name.");
        }

        if (snapshot.Entries.Count(other => string.Equals(TemplateIds.For(other), templateId, StringComparison.Ordinal)) > 1)
        {
            return TemplateInstallEvaluation.NotInstallable(
                "template_id",
                "must uniquely identify this entry; another catalog entry declares the same stable ID.");
        }

        if (!DigestPinnedImage.IsMatch(definition.Image))
        {
            return TemplateInstallEvaluation.NotInstallable(
                "image",
                "must be a digest-pinned immutable reference (repository:tag@sha256:<64 hex>); mutable tags are not installable.");
        }

        if (definition.Services.Count != 1)
        {
            return TemplateInstallEvaluation.NotInstallable(
                "services",
                $"must declare exactly one service; {definition.Services.Count.ToString(CultureInfo.InvariantCulture)} were declared.");
        }

        var service = definition.Services[0];
        if (!ServiceName.IsMatch(service.Name))
        {
            return TemplateInstallEvaluation.NotInstallable(
                "services[0].name",
                "must be a lowercase service name.");
        }

        if (!ContainerName.IsMatch(service.ContainerName))
        {
            return TemplateInstallEvaluation.NotInstallable(
                "services[0].container_name",
                "must be a bounded container name.");
        }

        if (service.Network.Length > 0 && !NamedVolume.IsMatch(service.Network))
        {
            return TemplateInstallEvaluation.NotInstallable(
                "services[0].network",
                "must be a bounded runtime network name.");
        }

        var ports = new List<TemplateInstallPortPlan>();
        for (var index = 0; index < service.Ports.Count; index++)
        {
            var port = service.Ports[index];
            if (port.Container is < 1 or > 65535)
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"services[0].ports[{index.ToString(CultureInfo.InvariantCulture)}].container",
                    "must be a container port between 1 and 65535.");
            }

            if (port.Protocol is not ("tcp" or "udp"))
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"services[0].ports[{index.ToString(CultureInfo.InvariantCulture)}].protocol",
                    "must be 'tcp' or 'udp'.");
            }

            if (ports.Exists(declared => declared.Container == port.Container && declared.Protocol == port.Protocol))
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"services[0].ports[{index.ToString(CultureInfo.InvariantCulture)}].container",
                    "duplicates another declared container port.");
            }

            ports.Add(new TemplateInstallPortPlan(port.Container, port.Protocol));
        }

        var volumes = new List<TemplateInstallVolumePlan>();
        for (var index = 0; index < service.Volumes.Count; index++)
        {
            var volume = service.Volumes[index];
            var prefix = $"services[0].volumes[{index.ToString(CultureInfo.InvariantCulture)}]";
            if (!IsNamedVolumeValue(volume.Name))
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.name",
                    "must be a named volume; host-path bind mounts are not permitted.");
            }

            if (!NamedVolume.IsMatch(volume.Name))
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.name",
                    "must match the named-volume character set.");
            }

            if (!ContainerPath.IsMatch(volume.ContainerPath))
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.container_path",
                    "must be an absolute container path without whitespace.");
            }

            if (volumes.Exists(declared => string.Equals(declared.Name, volume.Name, StringComparison.Ordinal)))
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.name",
                    "duplicates another declared named volume.");
            }

            volumes.Add(new TemplateInstallVolumePlan(volume.Name, volume.ContainerPath));
        }

        var parameters = new List<TemplateInstallParameterPlan>();
        for (var index = 0; index < definition.Parameters.Count; index++)
        {
            var parameter = definition.Parameters[index];
            var prefix = $"parameters[{index.ToString(CultureInfo.InvariantCulture)}]";

            if (!ParameterName.IsMatch(parameter.Name))
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.name",
                    "must be a lowercase parameter name.");
            }

            if (parameters.Exists(declared => string.Equals(declared.Name, parameter.Name, StringComparison.Ordinal)))
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.name",
                    "duplicates another declared Install Parameter.");
            }

            if (parameter.Label.Length is 0 or > 80)
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.label",
                    "must be a non-empty prompt label of at most 80 characters.");
            }

            if (!ParameterTypes.Contains(parameter.Type))
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.type",
                    "must be one of string, integer, port or volume_name.");
            }

            if (!ParameterTargets.Contains(parameter.Target))
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.target",
                    "must be container_name, host_port, volume_name or network_name.");
            }

            if (!parameter.Required && parameter.DefaultValue.Length == 0)
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.default",
                    "is required for an optional Install Parameter so a preview can always resolve it.");
            }

            switch (parameter.Type)
            {
                case StringParameterType:
                    if (parameter.MaxLength is not { } maxLength || maxLength is < 1 or > 256)
                    {
                        return TemplateInstallEvaluation.NotInstallable(
                            $"{prefix}.max_length",
                            "must bound the string length between 1 and 256 characters.");
                    }

                    if (parameter.MinLength is { } minLength && (minLength < 0 || minLength > maxLength))
                    {
                        return TemplateInstallEvaluation.NotInstallable(
                            $"{prefix}.min_length",
                            "must not exceed max_length.");
                    }

                    if (parameter.Minimum is not null)
                    {
                        return TemplateInstallEvaluation.NotInstallable(
                            $"{prefix}.minimum",
                            "only applies to an integer Install Parameter.");
                    }

                    if (parameter.Maximum is not null)
                    {
                        return TemplateInstallEvaluation.NotInstallable(
                            $"{prefix}.maximum",
                            "only applies to an integer Install Parameter.");
                    }

                    if (parameter.Pattern.Length > 0)
                    {
                        if (parameter.Pattern.Length > 128)
                        {
                            return TemplateInstallEvaluation.NotInstallable(
                                $"{prefix}.pattern",
                                "must be at most 128 characters.");
                        }

                        try
                        {
                            _ = new Regex(parameter.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                        }
                        catch (ArgumentException)
                        {
                            return TemplateInstallEvaluation.NotInstallable(
                                $"{prefix}.pattern",
                                "must be a valid regular expression.");
                        }
                    }

                    break;

                case IntegerParameterType:
                    if (parameter.Minimum is not { } minimum || parameter.Maximum is not { } maximum)
                    {
                        return TemplateInstallEvaluation.NotInstallable(
                            $"{prefix}.minimum",
                            "and maximum are required to bound an integer Install Parameter.");
                    }

                    if (maximum < minimum)
                    {
                        return TemplateInstallEvaluation.NotInstallable(
                            $"{prefix}.maximum",
                            "must not be less than minimum.");
                    }

                    if (parameter.MaxLength is not null || parameter.Pattern.Length > 0)
                    {
                        return TemplateInstallEvaluation.NotInstallable(
                            $"{prefix}.max_length",
                            "does not apply to an integer Install Parameter.");
                    }

                    break;

                case PortParameterType:
                    if (parameter.ServicePort is not { } servicePort || servicePort is < 1 or > 65535)
                    {
                        return TemplateInstallEvaluation.NotInstallable(
                            $"{prefix}.service_port",
                            "must name the declared container port the value binds to.");
                    }

                    if (!ports.Exists(port => port.Container == servicePort))
                    {
                        return TemplateInstallEvaluation.NotInstallable(
                            $"{prefix}.service_port",
                            "must match a declared container port.");
                    }

                    if (parameter.MaxLength is not null || parameter.Pattern.Length > 0
                        || parameter.Minimum is not null || parameter.Maximum is not null)
                    {
                        return TemplateInstallEvaluation.NotInstallable(
                            $"{prefix}.maximum",
                            "does not apply to a port Install Parameter; the range is 1-65535.");
                    }

                    break;

                case VolumeNameParameterType:
                    if (parameter.ServicePort is not null)
                    {
                        return TemplateInstallEvaluation.NotInstallable(
                            $"{prefix}.service_port",
                            "only applies to a port Install Parameter.");
                    }

                    if (parameter.MaxLength is not null || parameter.Pattern.Length > 0
                        || parameter.Minimum is not null || parameter.Maximum is not null)
                    {
                        return TemplateInstallEvaluation.NotInstallable(
                            $"{prefix}.pattern",
                            "does not apply to a volume_name Install Parameter.");
                    }

                    break;
            }

            if (parameter.Target == "host_port" && parameter.Type != PortParameterType)
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.target",
                    "host_port binds only a port Install Parameter.");
            }

            if (parameter.Target == "volume_name" && parameter.Type != VolumeNameParameterType)
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.target",
                    "volume_name binds only a volume_name Install Parameter.");
            }

            if (parameter.Target == "container_name" && parameter.Type != StringParameterType)
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.target",
                    "container_name binds only a string Install Parameter.");
            }

            if (parameter.Type == PortParameterType && parameter.Target != "host_port")
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.target",
                    "a port Install Parameter must bind host_port.");
            }

            if (parameter.Type == VolumeNameParameterType && parameter.Target != "volume_name")
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.target",
                    "a volume_name Install Parameter must bind volume_name.");
            }

            if (parameter.DefaultValue.Length > 0 && !DefaultFits(parameter, volumes, out var defaultField))
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.{defaultField}",
                    "does not satisfy the declared parameter bounds.");
            }

            parameters.Add(new TemplateInstallParameterPlan(
                parameter.Name,
                parameter.Label,
                parameter.Type,
                parameter.Target,
                parameter.Required,
                parameter.DefaultValue,
                parameter.MinLength,
                parameter.MaxLength,
                parameter.Pattern.Length == 0 ? null : parameter.Pattern,
                parameter.Minimum,
                parameter.Maximum,
                parameter.ServicePort));
        }

        var secrets = new List<TemplateInstallSecretPlan>();
        for (var index = 0; index < definition.Secrets.Count; index++)
        {
            var secret = definition.Secrets[index];
            var prefix = $"secrets[{index.ToString(CultureInfo.InvariantCulture)}]";
            if (!SecretName.IsMatch(secret.Name))
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.name",
                    "must be an uppercase environment variable name.");
            }

            if (secrets.Exists(declared => string.Equals(declared.Name, secret.Name, StringComparison.Ordinal)))
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.name",
                    "duplicates another named required secret.");
            }

            if (secret.Label.Length is 0 or > 80)
            {
                return TemplateInstallEvaluation.NotInstallable(
                    $"{prefix}.label",
                    "must be a non-empty prompt label of at most 80 characters.");
            }

            secrets.Add(new TemplateInstallSecretPlan(secret.Name, secret.Label));
        }

        foreach (var parameter in parameters)
        {
            if (secrets.Exists(secret => string.Equals(secret.Name, parameter.Name, StringComparison.OrdinalIgnoreCase)))
            {
                return TemplateInstallEvaluation.NotInstallable(
                    "secrets",
                    "must not reuse an Install Parameter name; secret values never come from catalog data.");
            }
        }

        var readiness = definition.Readiness;
        if (!ReadinessKinds.Contains(readiness.Kind))
        {
            return TemplateInstallEvaluation.NotInstallable(
                "readiness.kind",
                "must be one of stable-running, tcp or http; catalog-provided commands are not permitted.");
        }

        switch (readiness.Kind)
        {
            case "tcp":
                if (readiness.Port is not { } tcpPort || tcpPort is < 1 or > 65535)
                {
                    return TemplateInstallEvaluation.NotInstallable(
                        "readiness.port",
                        "must name the declared container port a tcp Readiness Check probes.");
                }

                if (!ports.Exists(port => port.Container == tcpPort && port.Protocol == "tcp"))
                {
                    return TemplateInstallEvaluation.NotInstallable(
                        "readiness.port",
                        "must match a declared tcp container port.");
                }

                if (readiness.Path.Length > 0 || readiness.ExpectedStatus is not null)
                {
                    return TemplateInstallEvaluation.NotInstallable(
                        "readiness.path",
                        "does not apply to a tcp Readiness Check.");
                }

                break;

            case "http":
                if (readiness.Port is not { } httpPort
                    || !ports.Exists(port => port.Container == httpPort && port.Protocol == "tcp"))
                {
                    return TemplateInstallEvaluation.NotInstallable(
                        "readiness.port",
                        "must match a declared tcp container port.");
                }

                if (!ContainerPath.IsMatch(readiness.Path))
                {
                    return TemplateInstallEvaluation.NotInstallable(
                        "readiness.path",
                        "must be an absolute request path for an http Readiness Check.");
                }

                if (readiness.ExpectedStatus is { } status && status is < 100 or > 599)
                {
                    return TemplateInstallEvaluation.NotInstallable(
                        "readiness.expected_status",
                        "must be an HTTP status between 100 and 599.");
                }

                break;

            default:
                if (readiness.Port is not null || readiness.Path.Length > 0 || readiness.ExpectedStatus is not null)
                {
                    return TemplateInstallEvaluation.NotInstallable(
                        "readiness.port",
                        "does not apply to a stable-running Readiness Check.");
                }

                break;
        }

        var plan = new TemplateInstallPlan(
            templateId,
            snapshot.Revision,
            definition.SchemaVersion,
            definition.Image,
            new TemplateInstallServicePlan(service.Name, service.ContainerName, service.Network.Length == 0 ? null : service.Network, ports, volumes),
            parameters,
            secrets,
            new TemplateInstallReadinessPlan(
                readiness.Kind,
                readiness.Port,
                readiness.Path.Length == 0 ? null : readiness.Path,
                readiness.ExpectedStatus));

        return TemplateInstallEvaluation.Installable(plan);
    }

    /// <summary>
    /// Evaluates every entry of a snapshot, preserving order so Template Discovery can
    /// report a verdict per entry without ever throwing.
    /// </summary>
    public static IReadOnlyList<TemplateInstallEvaluation> EvaluateAll(TemplateCatalogSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.Entries.Select(entry => Evaluate(snapshot, entry)).ToArray();
    }

    private static bool PatternMatches(string value, string pattern)
    {
        try
        {
            return Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsNamedVolumeValue(string value) =>
        value.Length > 0
        && !value.Any(char.IsWhiteSpace)
        && !value.StartsWith('/')
        && !value.StartsWith('.')
        && !value.StartsWith('~')
        && !value.Contains('\\')
        && !value.Contains(':');

    private static bool DefaultFits(
        TemplateInstallParameter parameter,
        IReadOnlyList<TemplateInstallVolumePlan> volumes,
        out string field)
    {
        field = "default";
        switch (parameter.Type)
        {
            case StringParameterType:
                if (parameter.DefaultValue.Length > (parameter.MaxLength ?? 0)
                    || (parameter.MinLength is { } minLength && parameter.DefaultValue.Length < minLength))
                {
                    return false;
                }

                if (parameter.Pattern.Length > 0 && !PatternMatches(parameter.DefaultValue, parameter.Pattern))
                {
                    return false;
                }

                return true;

            case IntegerParameterType:
                if (!int.TryParse(parameter.DefaultValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                {
                    return false;
                }

                return parameter.Minimum is not { } minimum || parameter.Maximum is not { } maximum
                    ? true
                    : number >= minimum && number <= maximum;

            case PortParameterType:
                if (!int.TryParse(parameter.DefaultValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
                {
                    return false;
                }

                return port is >= 1 and <= 65535;

            case VolumeNameParameterType:
                if (!IsNamedVolumeValue(parameter.DefaultValue) || !NamedVolume.IsMatch(parameter.DefaultValue))
                {
                    return false;
                }

                return volumes.Count == 0
                    || volumes.Any(volume => string.Equals(volume.Name, parameter.DefaultValue, StringComparison.Ordinal));

            default:
                return true;
        }
    }
}
