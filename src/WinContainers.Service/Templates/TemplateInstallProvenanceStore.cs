using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinContainers.Service.Templates;

/// <summary>
/// The non-secret record of what produced a container through Template Installation.
/// It carries secret <em>names</em> only: a secret value is never part of provenance.
/// </summary>
public sealed record TemplateInstallProvenance(
    string TemplateId,
    string CatalogIdentity,
    string CatalogRevision,
    int SchemaVersion,
    string Image,
    string? ImageDigest,
    string PreviewId,
    string ServiceName,
    string ContainerName,
    IReadOnlyList<TemplateInstallPreviewPort> Ports,
    IReadOnlyList<TemplateInstallPreviewVolume> Volumes,
    IReadOnlyList<TemplateInstallPreviewParameter> Parameters,
    IReadOnlyList<string> SecretNames,
    DateTimeOffset RecordedAt,
    string Outcome,
    string? FailureReason,
    string PolicyVersion,
    string? ReadinessKind = null,
    string? ReadinessOutcome = null,
    string? ReadinessReason = null);

public interface ITemplateInstallProvenanceStore
{
    string StorageDirectory { get; }

    string GetFilePath(string containerName);

    /// <summary>Persists the record; the newest record for a container name wins.</summary>
    void Record(TemplateInstallProvenance provenance);

    /// <summary>Returns null when no readable record exists for the container.</summary>
    TemplateInstallProvenance? Find(string containerName);

    IReadOnlyList<TemplateInstallProvenance> List();
}

/// <summary>
/// File-backed Template Provenance kept beside the protected container configuration.
/// The record intentionally contains no secret material, so it is written as plain JSON;
/// anything unreadable or of an unknown format is treated as absent.
/// </summary>
public sealed class TemplateInstallProvenanceStore : ITemplateInstallProvenanceStore
{
    public const string FormatId = "wincontainers.template-provenance";

    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    private readonly Lock _gate = new();

    public TemplateInstallProvenanceStore(string storageDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
        StorageDirectory = storageDirectory;
    }

    public string StorageDirectory { get; }

    public string GetFilePath(string containerName)
    {
        var safe = string.Join("_", containerName.Split(Path.GetInvalidFileNameChars()));
        return Path.Combine(StorageDirectory, $"{safe}.template-provenance.json");
    }

    public void Record(TemplateInstallProvenance provenance)
    {
        ArgumentNullException.ThrowIfNull(provenance);

        var document = new ProvenanceDocument
        {
            Format = FormatId,
            Version = CurrentVersion,
            TemplateId = provenance.TemplateId,
            CatalogIdentity = provenance.CatalogIdentity,
            CatalogRevision = provenance.CatalogRevision,
            SchemaVersion = provenance.SchemaVersion,
            Image = provenance.Image,
            ImageDigest = provenance.ImageDigest,
            PreviewId = provenance.PreviewId,
            ServiceName = provenance.ServiceName,
            ContainerName = provenance.ContainerName,
            Ports = provenance.Ports,
            Volumes = provenance.Volumes,
            Parameters = provenance.Parameters,
            SecretNames = provenance.SecretNames,
            RecordedAt = provenance.RecordedAt,
            Outcome = provenance.Outcome,
            FailureReason = provenance.FailureReason,
            PolicyVersion = provenance.PolicyVersion,
            ReadinessKind = provenance.ReadinessKind,
            ReadinessOutcome = provenance.ReadinessOutcome,
            ReadinessReason = provenance.ReadinessReason,
        };

        var json = JsonSerializer.Serialize(document, JsonOptions);
        var path = GetFilePath(provenance.ContainerName);

        lock (_gate)
        {
            WriteAtomically(path, json);
        }
    }

    public TemplateInstallProvenance? Find(string containerName)
    {
        if (string.IsNullOrWhiteSpace(containerName))
        {
            return null;
        }

        var path = GetFilePath(containerName);
        if (!File.Exists(path))
        {
            return null;
        }

        lock (_gate)
        {
            try
            {
                var document = JsonSerializer.Deserialize<ProvenanceDocument>(
                    File.ReadAllText(path),
                    JsonOptions);

                if (document is null
                    || !string.Equals(document.Format, FormatId, StringComparison.Ordinal)
                    || document.Version != CurrentVersion
                    || string.IsNullOrWhiteSpace(document.ContainerName))
                {
                    return null;
                }

                return new TemplateInstallProvenance(
                    document.TemplateId ?? string.Empty,
                    document.CatalogIdentity ?? string.Empty,
                    document.CatalogRevision ?? string.Empty,
                    document.SchemaVersion,
                    document.Image ?? string.Empty,
                    document.ImageDigest,
                    document.PreviewId ?? string.Empty,
                    document.ServiceName ?? string.Empty,
                    document.ContainerName,
                    document.Ports ?? [],
                    document.Volumes ?? [],
                    document.Parameters ?? [],
                    document.SecretNames ?? [],
                    document.RecordedAt,
                    document.Outcome ?? string.Empty,
                    document.FailureReason,
                    document.PolicyVersion ?? string.Empty,
                    document.ReadinessKind,
                    document.ReadinessOutcome,
                    document.ReadinessReason);
            }
            catch
            {
                return null;
            }
        }
    }

    public IReadOnlyList<TemplateInstallProvenance> List()
    {
        if (!Directory.Exists(StorageDirectory))
        {
            return [];
        }

        var records = new List<TemplateInstallProvenance>();
        foreach (var path in Directory.EnumerateFiles(StorageDirectory, "*.template-provenance.json"))
        {
            var record = Find(Path.GetFileName(path).Replace(".template-provenance.json", string.Empty, StringComparison.Ordinal));
            if (record is not null)
            {
                records.Add(record);
            }
        }

        return records
            .OrderByDescending(record => record.RecordedAt)
            .ToArray();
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
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private sealed class ProvenanceDocument
    {
        public string? Format { get; set; }

        public int Version { get; set; }

        public string? TemplateId { get; set; }

        public string? CatalogIdentity { get; set; }

        public string? CatalogRevision { get; set; }

        public int SchemaVersion { get; set; }

        public string? Image { get; set; }

        public string? ImageDigest { get; set; }

        public string? PreviewId { get; set; }

        public string? ServiceName { get; set; }

        public string? ContainerName { get; set; }

        public IReadOnlyList<TemplateInstallPreviewPort>? Ports { get; set; }

        public IReadOnlyList<TemplateInstallPreviewVolume>? Volumes { get; set; }

        public IReadOnlyList<TemplateInstallPreviewParameter>? Parameters { get; set; }

        public IReadOnlyList<string>? SecretNames { get; set; }

        public DateTimeOffset RecordedAt { get; set; }

        public string? Outcome { get; set; }

        public string? FailureReason { get; set; }

        public string? PolicyVersion { get; set; }

        public string? ReadinessKind { get; set; }

        public string? ReadinessOutcome { get; set; }

        public string? ReadinessReason { get; set; }
    }
}
