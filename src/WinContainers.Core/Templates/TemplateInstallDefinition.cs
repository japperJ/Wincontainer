using System.Globalization;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace WinContainers.Core.Templates;

/// <summary>
/// The versioned installable definition an entry declares to become an Installable
/// Template. Every field is data: there is deliberately no field for a command,
/// entrypoint, environment map, script, host path or raw Compose, so executable
/// configuration can never be expressed. Unknown fields are captured and rejected
/// by <see cref="TemplateInstallValidator"/>.
/// </summary>
public sealed class TemplateInstallDefinition : IYamlConvertible
{
    public int SchemaVersion { get; set; }

    public string TemplateId { get; set; } = "";

    /// <summary>
    /// Optional pin of the catalog revision this definition was published against.
    /// The validated plan always reports the authoritative revision of the loaded snapshot.
    /// </summary>
    public string CatalogRevision { get; set; } = "";

    public string Image { get; set; } = "";

    public List<TemplateInstallService> Services { get; set; } = [];

    public List<TemplateInstallParameter> Parameters { get; set; } = [];

    public List<TemplateSecretRequirement> Secrets { get; set; } = [];

    public TemplateReadinessCheck Readiness { get; set; } = new();

    /// <summary>
    /// Fields declared by a catalog document that the schema does not define, including
    /// fields nested under a service, parameter, secret or the Readiness Check. A
    /// non-empty list always makes the entry non-installable.
    /// </summary>
    public IReadOnlyList<TemplateInstallUnsupportedField> UnsupportedFields
    {
        get
        {
            var fields = new List<TemplateInstallUnsupportedField>(_unsupported);
            for (var index = 0; index < Services.Count; index++)
            {
                var service = Services[index];
                AppendNested(fields, $"services[{index}]", service.UnsupportedFields);
                for (var portIndex = 0; portIndex < service.Ports.Count; portIndex++)
                    AppendNested(fields, $"services[{index}].ports[{portIndex}]", service.Ports[portIndex].UnsupportedFields);
                for (var volumeIndex = 0; volumeIndex < service.Volumes.Count; volumeIndex++)
                    AppendNested(fields, $"services[{index}].volumes[{volumeIndex}]", service.Volumes[volumeIndex].UnsupportedFields);
            }
            for (var index = 0; index < Parameters.Count; index++)
                AppendNested(fields, $"parameters[{index}]", Parameters[index].UnsupportedFields);
            for (var index = 0; index < Secrets.Count; index++)
                AppendNested(fields, $"secrets[{index}]", Secrets[index].UnsupportedFields);
            AppendNested(fields, "readiness", Readiness.UnsupportedFields);
            return fields;
        }
    }

    private static void AppendNested(
        List<TemplateInstallUnsupportedField> fields,
        string prefix,
        IReadOnlyList<TemplateInstallUnsupportedField> nested)
    {
        foreach (var field in nested)
            fields.Add(field with { Name = $"{prefix}.{field.Name}" });
    }

    /// <summary>
    /// Set when the definition could not be read as schema data at all.
    /// </summary>
    public string? ReadError { get; internal set; }

    /// <summary>
    /// True when a document declared nothing at all. Serializing an entry without a
    /// definition writes an empty mapping, so an empty read must not become a definition.
    /// </summary>
    public bool IsEmpty =>
        SchemaVersion == 0
        && TemplateId.Length == 0
        && CatalogRevision.Length == 0
        && Image.Length == 0
        && Services.Count == 0
        && Parameters.Count == 0
        && Secrets.Count == 0
        && Readiness.Kind.Length == 0
        && Readiness.Port is null
        && Readiness.Path.Length == 0
        && Readiness.ExpectedStatus is null
        && _unsupported.Count == 0
        && Services.All(service => service.UnsupportedFields.Count == 0)
        && Services.All(service => service.Ports.All(port => port.UnsupportedFields.Count == 0))
        && Services.All(service => service.Volumes.All(volume => volume.UnsupportedFields.Count == 0))
        && Parameters.All(parameter => parameter.UnsupportedFields.Count == 0)
        && Secrets.All(secret => secret.UnsupportedFields.Count == 0)
        && Readiness.UnsupportedFields.Count == 0
        && ReadError is null;

    private readonly List<TemplateInstallUnsupportedField> _unsupported = [];

    void IYamlConvertible.Read(IParser parser, Type expectedType, ObjectDeserializer nestedObjectDeserializer)
    {
        if (TemplateInstallYaml.TryConsumeNull(parser))
            return;

        try
        {
            parser.Consume<MappingStart>();
            while (!parser.TryConsume<MappingEnd>(out _))
            {
                var key = parser.Consume<Scalar>().Value;
                switch (key)
                {
                    case "schema_version":
                        SchemaVersion = TemplateInstallYaml.ReadInt(nestedObjectDeserializer);
                        break;
                    case "template_id":
                        TemplateId = TemplateInstallYaml.ReadText(nestedObjectDeserializer);
                        break;
                    case "catalog_revision":
                        CatalogRevision = TemplateInstallYaml.ReadText(nestedObjectDeserializer);
                        break;
                    case "image":
                        Image = TemplateInstallYaml.ReadText(nestedObjectDeserializer);
                        break;
                    case "services":
                        Services = TemplateInstallYaml.ReadList<TemplateInstallService>(nestedObjectDeserializer);
                        break;
                    case "parameters":
                        Parameters = TemplateInstallYaml.ReadList<TemplateInstallParameter>(nestedObjectDeserializer);
                        break;
                    case "secrets":
                        Secrets = TemplateInstallYaml.ReadList<TemplateSecretRequirement>(nestedObjectDeserializer);
                        break;
                    case "readiness":
                        Readiness = nestedObjectDeserializer(typeof(TemplateReadinessCheck)) as TemplateReadinessCheck
                            ?? new TemplateReadinessCheck();
                        break;
                    default:
                        _unsupported.Add(new TemplateInstallUnsupportedField(
                            key,
                            nestedObjectDeserializer(typeof(object))));
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            ReadError = ex.Message;
        }
    }

    void IYamlConvertible.Write(IEmitter emitter, ObjectSerializer nestedObjectSerializer)
    {
        var document = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["schema_version"] = SchemaVersion,
            ["template_id"] = TemplateId,
            ["catalog_revision"] = CatalogRevision,
            ["image"] = Image,
            ["services"] = Services,
            ["parameters"] = Parameters,
            ["secrets"] = Secrets,
            ["readiness"] = Readiness,
        };

        foreach (var field in _unsupported)
            document[field.Name] = field.Value;

        nestedObjectSerializer(document);
    }

    /// <summary>
    /// Appends a deterministic representation used by the catalog revision digest. Two
    /// hosts that load the same definition produce the same text.
    /// </summary>
    internal void AppendRevisionText(StringBuilder builder)
    {
        Append(builder, SchemaVersion.ToString(CultureInfo.InvariantCulture));
        Append(builder, TemplateId);
        Append(builder, CatalogRevision);
        Append(builder, Image);
        Append(builder, ReadError ?? "");
        Append(builder, Services.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var service in Services)
        {
            Append(builder, service.Name);
            Append(builder, service.ContainerName);
            Append(builder, service.Network);
            Append(builder, service.Ports.Count.ToString(CultureInfo.InvariantCulture));
            foreach (var port in service.Ports)
            {
                Append(builder, port.Container.ToString(CultureInfo.InvariantCulture));
                Append(builder, port.Protocol);
            }

            Append(builder, service.Volumes.Count.ToString(CultureInfo.InvariantCulture));
            foreach (var volume in service.Volumes)
            {
                Append(builder, volume.Name);
                Append(builder, volume.ContainerPath);
            }
        }

        Append(builder, Parameters.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var parameter in Parameters)
        {
            Append(builder, parameter.Name);
            Append(builder, parameter.Label);
            Append(builder, parameter.Type);
            Append(builder, parameter.Target);
            Append(builder, parameter.Required ? "1" : "0");
            Append(builder, parameter.DefaultValue);
            Append(builder, parameter.MinLength?.ToString(CultureInfo.InvariantCulture));
            Append(builder, parameter.MaxLength?.ToString(CultureInfo.InvariantCulture));
            Append(builder, parameter.Pattern);
            Append(builder, parameter.Minimum?.ToString(CultureInfo.InvariantCulture));
            Append(builder, parameter.Maximum?.ToString(CultureInfo.InvariantCulture));
            Append(builder, parameter.ServicePort?.ToString(CultureInfo.InvariantCulture));
        }

        Append(builder, Secrets.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var secret in Secrets)
        {
            Append(builder, secret.Name);
            Append(builder, secret.Label);
        }

        Append(builder, Readiness.Kind);
        Append(builder, Readiness.Port?.ToString(CultureInfo.InvariantCulture));
        Append(builder, Readiness.Path);
        Append(builder, Readiness.ExpectedStatus?.ToString(CultureInfo.InvariantCulture));

        Append(builder, UnsupportedFields.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var field in UnsupportedFields.OrderBy(field => field.Name, StringComparer.Ordinal))
        {
            Append(builder, field.Name);
            Append(builder, field.Value?.ToString());
        }
    }

    private static void Append(StringBuilder builder, string? value)
    {
        var text = value ?? "";
        builder.Append(text.Length).Append(':').Append(text).Append('\n');
    }

}

/// <summary>Shared mapping reader/writer for the install schema nodes.</summary>
internal static class TemplateInstallYaml
{
    public static bool TryConsumeNull(IParser parser)
    {
        if (!parser.Accept<Scalar>(out var scalar))
            return false;

        if (!(scalar.Style is ScalarStyle.Plain or ScalarStyle.Any
            && scalar.Value is "~" or "null" or "Null" or "NULL" or ""))
        {
            return false;
        }

        parser.Consume<Scalar>();
        return true;
    }

    /// <summary>
    /// Reads one mapping node, routing defined keys to <paramref name="onKnownField"/> and
    /// capturing every other key so the validator can name the offending field.
    /// </summary>
    public static void ReadMapping(
        IParser parser,
        ObjectDeserializer nestedObjectDeserializer,
        List<TemplateInstallUnsupportedField> unsupported,
        Func<string, ObjectDeserializer, bool> onKnownField)
    {
        if (TryConsumeNull(parser))
            return;

        parser.Consume<MappingStart>();
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var key = parser.Consume<Scalar>().Value;
            if (!onKnownField(key, nestedObjectDeserializer))
                unsupported.Add(new TemplateInstallUnsupportedField(key, nestedObjectDeserializer(typeof(object))));
        }
    }

    public static void WriteMapping(
        Dictionary<string, object?> document,
        List<TemplateInstallUnsupportedField> unsupported,
        ObjectSerializer nestedObjectSerializer)
    {
        foreach (var field in unsupported)
            document[field.Name] = field.Value;

        nestedObjectSerializer(document);
    }

    public static int ReadInt(ObjectDeserializer nestedObjectDeserializer) =>
        nestedObjectDeserializer(typeof(int)) is { } value ? Convert.ToInt32(value, CultureInfo.InvariantCulture) : 0;

    public static int? ReadNullableInt(ObjectDeserializer nestedObjectDeserializer) =>
        nestedObjectDeserializer(typeof(object)) is { } value and not null
            ? Convert.ToInt32(value, CultureInfo.InvariantCulture)
            : null;

    public static string ReadText(ObjectDeserializer nestedObjectDeserializer) =>
        nestedObjectDeserializer(typeof(string)) as string ?? "";

    public static List<T> ReadList<T>(ObjectDeserializer nestedObjectDeserializer) =>
        nestedObjectDeserializer(typeof(List<T>)) as List<T> ?? [];
}

/// <summary>One service definition. The schema allows exactly one service per template.</summary>
public sealed class TemplateInstallService : IYamlConvertible
{
    private readonly List<TemplateInstallUnsupportedField> _unsupported = [];

    public string Name { get; set; } = "";

    public string ContainerName { get; set; } = "";

    /// <summary>
    /// The runtime network the service must join. Schema v1 does not create networks, so a
    /// requested network has to already exist and the preview reports it as a conflict.
    /// </summary>
    public string Network { get; set; } = "";

    public List<TemplateInstallPort> Ports { get; set; } = [];

    public List<TemplateInstallVolume> Volumes { get; set; } = [];

    public IReadOnlyList<TemplateInstallUnsupportedField> UnsupportedFields => _unsupported;

    void IYamlConvertible.Read(IParser parser, Type expectedType, ObjectDeserializer nestedObjectDeserializer) =>
        TemplateInstallYaml.ReadMapping(parser, nestedObjectDeserializer, _unsupported, (key, nested) =>
        {
            switch (key)
            {
                case "name":
                    Name = TemplateInstallYaml.ReadText(nested);
                    return true;
                case "container_name":
                    ContainerName = TemplateInstallYaml.ReadText(nested);
                    return true;
                case "network":
                    Network = TemplateInstallYaml.ReadText(nested);
                    return true;
                case "ports":
                    Ports = TemplateInstallYaml.ReadList<TemplateInstallPort>(nested);
                    return true;
                case "volumes":
                    Volumes = TemplateInstallYaml.ReadList<TemplateInstallVolume>(nested);
                    return true;
                default:
                    return false;
            }
        });

    void IYamlConvertible.Write(IEmitter emitter, ObjectSerializer nestedObjectSerializer) =>
        TemplateInstallYaml.WriteMapping(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = Name,
                ["container_name"] = ContainerName,
                ["network"] = Network,
                ["ports"] = Ports,
                ["volumes"] = Volumes,
            },
            _unsupported,
            nestedObjectSerializer);
}

/// <summary>A container port the definition exposes. Host binding comes from an Install Parameter.</summary>
public sealed class TemplateInstallPort : IYamlConvertible
{
    private readonly List<TemplateInstallUnsupportedField> _unsupported = [];

    public int Container { get; set; }

    public string Protocol { get; set; } = "tcp";

    public IReadOnlyList<TemplateInstallUnsupportedField> UnsupportedFields => _unsupported;

    void IYamlConvertible.Read(IParser parser, Type expectedType, ObjectDeserializer nestedObjectDeserializer) =>
        TemplateInstallYaml.ReadMapping(parser, nestedObjectDeserializer, _unsupported, (key, nested) =>
        {
            switch (key)
            {
                case "container":
                    Container = TemplateInstallYaml.ReadInt(nested);
                    return true;
                case "protocol":
                    Protocol = TemplateInstallYaml.ReadText(nested);
                    return true;
                default:
                    return false;
            }
        });

    void IYamlConvertible.Write(IEmitter emitter, ObjectSerializer nestedObjectSerializer) =>
        TemplateInstallYaml.WriteMapping(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["container"] = Container,
                ["protocol"] = Protocol,
            },
            _unsupported,
            nestedObjectSerializer);
}

/// <summary>A named volume the definition needs. Host-path bind mounts are not representable.</summary>
public sealed class TemplateInstallVolume : IYamlConvertible
{
    private readonly List<TemplateInstallUnsupportedField> _unsupported = [];

    public string Name { get; set; } = "";

    public string ContainerPath { get; set; } = "";

    public IReadOnlyList<TemplateInstallUnsupportedField> UnsupportedFields => _unsupported;

    void IYamlConvertible.Read(IParser parser, Type expectedType, ObjectDeserializer nestedObjectDeserializer) =>
        TemplateInstallYaml.ReadMapping(parser, nestedObjectDeserializer, _unsupported, (key, nested) =>
        {
            switch (key)
            {
                case "name":
                    Name = TemplateInstallYaml.ReadText(nested);
                    return true;
                case "container_path":
                    ContainerPath = TemplateInstallYaml.ReadText(nested);
                    return true;
                default:
                    return false;
            }
        });

    void IYamlConvertible.Write(IEmitter emitter, ObjectSerializer nestedObjectSerializer) =>
        TemplateInstallYaml.WriteMapping(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = Name,
                ["container_path"] = ContainerPath,
            },
            _unsupported,
            nestedObjectSerializer);
}

/// <summary>
/// A bounded, typed Install Parameter. <see cref="Target"/> binds the value to a plan
/// element so a preview can resolve it deterministically.
/// </summary>
public sealed class TemplateInstallParameter : IYamlConvertible
{
    private readonly List<TemplateInstallUnsupportedField> _unsupported = [];

    public string Name { get; set; } = "";

    public string Label { get; set; } = "";

    public string Type { get; set; } = "";

    public string Target { get; set; } = "";

    public bool Required { get; set; }

    /// <summary>A non-secret default value. Defaults are public catalog data.</summary>
    public string DefaultValue { get; set; } = "";

    public int? MinLength { get; set; }

    public int? MaxLength { get; set; }

    public string Pattern { get; set; } = "";

    public int? Minimum { get; set; }

    public int? Maximum { get; set; }

    /// <summary>The declared container port a <c>host_port</c> parameter binds to.</summary>
    public int? ServicePort { get; set; }

    public IReadOnlyList<TemplateInstallUnsupportedField> UnsupportedFields => _unsupported;

    void IYamlConvertible.Read(IParser parser, Type expectedType, ObjectDeserializer nestedObjectDeserializer) =>
        TemplateInstallYaml.ReadMapping(parser, nestedObjectDeserializer, _unsupported, (key, nested) =>
        {
            switch (key)
            {
                case "name":
                    Name = TemplateInstallYaml.ReadText(nested);
                    return true;
                case "label":
                    Label = TemplateInstallYaml.ReadText(nested);
                    return true;
                case "type":
                    Type = TemplateInstallYaml.ReadText(nested);
                    return true;
                case "target":
                    Target = TemplateInstallYaml.ReadText(nested);
                    return true;
                case "required":
                    Required = nested(typeof(bool)) is true;
                    return true;
                case "default":
                    DefaultValue = TemplateInstallYaml.ReadText(nested);
                    return true;
                case "min_length":
                    MinLength = TemplateInstallYaml.ReadNullableInt(nested);
                    return true;
                case "max_length":
                    MaxLength = TemplateInstallYaml.ReadNullableInt(nested);
                    return true;
                case "pattern":
                    Pattern = TemplateInstallYaml.ReadText(nested);
                    return true;
                case "minimum":
                    Minimum = TemplateInstallYaml.ReadNullableInt(nested);
                    return true;
                case "maximum":
                    Maximum = TemplateInstallYaml.ReadNullableInt(nested);
                    return true;
                case "service_port":
                    ServicePort = TemplateInstallYaml.ReadNullableInt(nested);
                    return true;
                default:
                    return false;
            }
        });

    void IYamlConvertible.Write(IEmitter emitter, ObjectSerializer nestedObjectSerializer) =>
        TemplateInstallYaml.WriteMapping(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = Name,
                ["label"] = Label,
                ["type"] = Type,
                ["target"] = Target,
                ["required"] = Required,
                ["default"] = DefaultValue,
                ["min_length"] = MinLength,
                ["max_length"] = MaxLength,
                ["pattern"] = Pattern,
                ["minimum"] = Minimum,
                ["maximum"] = Maximum,
                ["service_port"] = ServicePort,
            },
            _unsupported,
            nestedObjectSerializer);
}

/// <summary>A named required secret. The name is the container environment variable; no value is ever declared.</summary>
public sealed class TemplateSecretRequirement : IYamlConvertible
{
    private readonly List<TemplateInstallUnsupportedField> _unsupported = [];

    public string Name { get; set; } = "";

    public string Label { get; set; } = "";

    public IReadOnlyList<TemplateInstallUnsupportedField> UnsupportedFields => _unsupported;

    void IYamlConvertible.Read(IParser parser, Type expectedType, ObjectDeserializer nestedObjectDeserializer) =>
        TemplateInstallYaml.ReadMapping(parser, nestedObjectDeserializer, _unsupported, (key, nested) =>
        {
            switch (key)
            {
                case "name":
                    Name = TemplateInstallYaml.ReadText(nested);
                    return true;
                case "label":
                    Label = TemplateInstallYaml.ReadText(nested);
                    return true;
                default:
                    return false;
            }
        });

    void IYamlConvertible.Write(IEmitter emitter, ObjectSerializer nestedObjectSerializer) =>
        TemplateInstallYaml.WriteMapping(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = Name,
                ["label"] = Label,
            },
            _unsupported,
            nestedObjectSerializer);
}

/// <summary>The predefined, non-executable Readiness Check. The kind set is closed.</summary>
public sealed class TemplateReadinessCheck : IYamlConvertible
{
    private readonly List<TemplateInstallUnsupportedField> _unsupported = [];

    public string Kind { get; set; } = "";

    public int? Port { get; set; }

    public string Path { get; set; } = "";

    public int? ExpectedStatus { get; set; }

    public IReadOnlyList<TemplateInstallUnsupportedField> UnsupportedFields => _unsupported;

    void IYamlConvertible.Read(IParser parser, Type expectedType, ObjectDeserializer nestedObjectDeserializer) =>
        TemplateInstallYaml.ReadMapping(parser, nestedObjectDeserializer, _unsupported, (key, nested) =>
        {
            switch (key)
            {
                case "kind":
                    Kind = TemplateInstallYaml.ReadText(nested);
                    return true;
                case "port":
                    Port = TemplateInstallYaml.ReadNullableInt(nested);
                    return true;
                case "path":
                    Path = TemplateInstallYaml.ReadText(nested);
                    return true;
                case "expected_status":
                    ExpectedStatus = TemplateInstallYaml.ReadNullableInt(nested);
                    return true;
                default:
                    return false;
            }
        });

    void IYamlConvertible.Write(IEmitter emitter, ObjectSerializer nestedObjectSerializer) =>
        TemplateInstallYaml.WriteMapping(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["kind"] = Kind,
                ["port"] = Port,
                ["path"] = Path,
                ["expected_status"] = ExpectedStatus,
            },
            _unsupported,
            nestedObjectSerializer);
}

/// <summary>A field a catalog document declared that the install schema does not define.</summary>
public sealed record TemplateInstallUnsupportedField(string Name, object? Value);
