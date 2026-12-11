using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace WinContainers.Core.Templates;

/// <summary>
/// The first-party Template Catalog. Resolves entries from the local cache, then the
/// remote catalog, then the bundled seed set, and exposes a content-derived revision.
/// </summary>
public sealed class TemplateCatalog : ITemplateCatalog
{
    public const string FirstPartyCatalogId = "wincontainer.first-party";

    private readonly TemplateCatalogOptions _options;

    // Swapped from fire-and-forget background refreshes while readers keep resolving
    // entries, so the swap has to be published: volatile gives the release/acquire pair
    // that makes the fully-built snapshot and metadata visible once the reference is.
    private volatile TemplateCatalogSnapshot? _snapshot;

    private volatile IReadOnlyDictionary<string, TemplateMetadataEntry>? _metadata;

    public TemplateCatalog(TemplateCatalogOptions? options = null)
    {
        _options = options ?? new TemplateCatalogOptions();
    }

    public string CatalogIdentity => FirstPartyCatalogId;

    public TemplateCatalogSnapshot? CurrentSnapshot => _snapshot;

    public async Task<TemplateCatalogSnapshot> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        if (_snapshot is not null)
            return _snapshot;

        var loaded = await TryLoadFromCacheAsync(cancellationToken);
        if (loaded is not null)
        {
            var snapshot = SetEntries(loaded);
            if (_options.EnableBackgroundRefresh)
                _ = RefreshInBackgroundAsync();
            return snapshot;
        }

        loaded = await TryFetchFromRemoteAsync(cancellationToken);
        if (loaded is not null)
        {
            var snapshot = SetEntries(loaded);
            await SaveToCacheAsync(loaded, cancellationToken);
            return snapshot;
        }

        Log("Using built-in seed templates (no network or cache)", TemplateCatalogLogLevel.Warning);
        return SetEntries(TemplateCatalogSeed.Entries);
    }

    public async Task<TemplateCatalogSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
    {
        Log("Refreshing template catalog...");

        var loaded = await TryFetchFromRemoteAsync(cancellationToken);
        if (loaded is not null)
        {
            var snapshot = SetEntries(loaded);
            await SaveToCacheAsync(loaded, cancellationToken);
            Log($"Template catalog refreshed ({loaded.Count} templates)");
            return snapshot;
        }

        Log("Refresh failed — keeping current catalog", TemplateCatalogLogLevel.Warning);
        return _snapshot ?? SetEntries(TemplateCatalogSeed.Entries);
    }

    public async Task<IReadOnlyDictionary<string, TemplateMetadataEntry>> GetMetadataAsync(CancellationToken cancellationToken = default)
    {
        if (_metadata is not null)
            return _metadata;

        var loaded = await TryLoadMetadataFromCacheAsync(cancellationToken);
        if (loaded is not null)
        {
            _metadata = loaded;
            if (_options.EnableBackgroundRefresh)
                _ = RefreshMetadataInBackgroundAsync();
            return _metadata;
        }

        loaded = await TryFetchMetadataFromRemoteAsync(cancellationToken);
        if (loaded is not null)
        {
            _metadata = loaded;
            await SaveMetadataToCacheAsync(loaded, cancellationToken);
            return _metadata;
        }

        Log("Template metadata unavailable — enrichments won't be shown", TemplateCatalogLogLevel.Warning);
        return _metadata = new Dictionary<string, TemplateMetadataEntry>();
    }

    public async Task<IReadOnlyDictionary<string, TemplateMetadataEntry>> RefreshMetadataAsync(CancellationToken cancellationToken = default)
    {
        Log("Refreshing template metadata...");

        var loaded = await TryFetchMetadataFromRemoteAsync(cancellationToken);
        if (loaded is not null)
        {
            _metadata = loaded;
            await SaveMetadataToCacheAsync(loaded, cancellationToken);
            Log($"Template metadata refreshed ({loaded.Count} entries)");
            return _metadata;
        }

        Log("Metadata refresh failed — keeping current metadata", TemplateCatalogLogLevel.Warning);
        return _metadata ?? new Dictionary<string, TemplateMetadataEntry>();
    }

    /// <summary>
    /// A stable digest of the loaded entry set. Two processes that resolve the same
    /// entries report the same revision.
    /// </summary>
    public static string ComputeRevision(IEnumerable<TemplateCatalogEntry> entries)
    {
        var canonical = new StringBuilder();
        foreach (var entry in entries)
        {
            AppendField(canonical, entry.Name);
            AppendField(canonical, entry.Description);
            AppendField(canonical, entry.Category);
            AppendField(canonical, entry.Image);
            AppendField(canonical, entry.Compose);
            AppendField(canonical, entry.ContainerName);
            AppendField(canonical, entry.Website);
            if (entry.Install is { IsEmpty: false } install)
            {
                AppendField(canonical, "install");
                install.AppendRevisionText(canonical);
            }
            else
            {
                AppendField(canonical, "no-install");
            }
        }

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()));
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    private static void AppendField(StringBuilder builder, string? value)
    {
        var text = value ?? "";
        builder.Append(text.Length).Append(':').Append(text).Append('\n');
    }

    private TemplateCatalogSnapshot SetEntries(IReadOnlyList<TemplateCatalogEntry> entries)
    {
        _snapshot = new TemplateCatalogSnapshot(FirstPartyCatalogId, ComputeRevision(entries), entries);
        return _snapshot;
    }

    private async Task RefreshInBackgroundAsync()
    {
        try
        {
            await Task.Delay(3000);
            var remote = await TryFetchFromRemoteAsync(CancellationToken.None);
            if (remote is not null)
            {
                SetEntries(remote);
                await SaveToCacheAsync(remote, CancellationToken.None);
                Log($"Template catalog refreshed ({remote.Count} templates)");
            }
        }
        catch (Exception ex)
        {
            Log($"Background template refresh failed: {ex.Message}", TemplateCatalogLogLevel.Warning);
        }
    }

    private async Task RefreshMetadataInBackgroundAsync()
    {
        try
        {
            await Task.Delay(3000);
            var remote = await TryFetchMetadataFromRemoteAsync(CancellationToken.None);
            if (remote is not null)
            {
                _metadata = remote;
                await SaveMetadataToCacheAsync(remote, CancellationToken.None);
                Log($"Template metadata refreshed ({remote.Count} entries)");
            }
        }
        catch (Exception ex)
        {
            Log($"Background metadata refresh failed: {ex.Message}", TemplateCatalogLogLevel.Warning);
        }
    }

    private async Task<IReadOnlyList<TemplateCatalogEntry>?> TryFetchFromRemoteAsync(CancellationToken cancellationToken)
    {
        try
        {
            var yaml = await FetchTextAsync(_options.TemplatesUrl, cancellationToken);
            return ParseYaml(yaml);
        }
        catch (Exception ex)
        {
            Log($"Template fetch failed: {ex.Message}", TemplateCatalogLogLevel.Warning);
            return null;
        }
    }

    private async Task<IReadOnlyList<TemplateCatalogEntry>?> TryLoadFromCacheAsync(CancellationToken cancellationToken)
    {
        try
        {
            var path = Path.Combine(_options.CacheDirectory, _options.TemplatesCacheFileName);
            if (!File.Exists(path)) return null;

            var lastModified = File.GetLastWriteTimeUtc(path);
            if (DateTime.UtcNow - lastModified > _options.CacheStaleness)
                return null;

            var yaml = await File.ReadAllTextAsync(path, cancellationToken);
            return ParseYaml(yaml);
        }
        catch (Exception ex)
        {
            Log($"Template cache read failed: {ex.Message}", TemplateCatalogLogLevel.Warning);
            return null;
        }
    }

    private async Task SaveToCacheAsync(IReadOnlyList<TemplateCatalogEntry> templates, CancellationToken cancellationToken)
    {
        try
        {
            var serializer = new SerializerBuilder()
                .WithNamingConvention(UnderscoredNamingConvention.Instance)
                .Build();
            var yaml = serializer.Serialize(templates);
            Directory.CreateDirectory(_options.CacheDirectory);
            await File.WriteAllTextAsync(
                Path.Combine(_options.CacheDirectory, _options.TemplatesCacheFileName),
                yaml,
                cancellationToken);
        }
        catch (Exception ex)
        {
            Log($"Template cache write failed: {ex.Message}", TemplateCatalogLogLevel.Warning);
        }
    }

    private static IReadOnlyList<TemplateCatalogEntry>? ParseYaml(string yaml)
    {
        try
        {
            var deserializer = new DeserializerBuilder()
                .WithNamingConvention(UnderscoredNamingConvention.Instance)
                .IgnoreUnmatchedProperties()
                .Build();
            return deserializer.Deserialize<List<TemplateCatalogEntry>>(yaml);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Template YAML parse failed: {ex.Message}");
            return null;
        }
    }

    private async Task<IReadOnlyDictionary<string, TemplateMetadataEntry>?> TryFetchMetadataFromRemoteAsync(CancellationToken cancellationToken)
    {
        try
        {
            var json = await FetchTextAsync(_options.MetadataUrl, cancellationToken);
            return ParseMetadataJson(json);
        }
        catch (Exception ex)
        {
            Log($"Metadata fetch failed: {ex.Message}", TemplateCatalogLogLevel.Warning);
            return null;
        }
    }

    private async Task<IReadOnlyDictionary<string, TemplateMetadataEntry>?> TryLoadMetadataFromCacheAsync(CancellationToken cancellationToken)
    {
        try
        {
            var path = Path.Combine(_options.CacheDirectory, _options.MetadataCacheFileName);
            if (!File.Exists(path)) return null;

            var lastModified = File.GetLastWriteTimeUtc(path);
            if (DateTime.UtcNow - lastModified > _options.CacheStaleness)
                return null;

            var json = await File.ReadAllTextAsync(path, cancellationToken);
            return ParseMetadataJson(json);
        }
        catch (Exception ex)
        {
            Log($"Metadata cache read failed: {ex.Message}", TemplateCatalogLogLevel.Warning);
            return null;
        }
    }

    private async Task SaveMetadataToCacheAsync(IReadOnlyDictionary<string, TemplateMetadataEntry> metadata, CancellationToken cancellationToken)
    {
        try
        {
            var json = JsonSerializer.Serialize(metadata.Values.ToList(), new JsonSerializerOptions { WriteIndented = true });
            Directory.CreateDirectory(_options.CacheDirectory);
            await File.WriteAllTextAsync(
                Path.Combine(_options.CacheDirectory, _options.MetadataCacheFileName),
                json,
                cancellationToken);
        }
        catch (Exception ex)
        {
            Log($"Metadata cache write failed: {ex.Message}", TemplateCatalogLogLevel.Warning);
        }
    }

    private static IReadOnlyDictionary<string, TemplateMetadataEntry>? ParseMetadataJson(string json)
    {
        try
        {
            var entries = JsonSerializer.Deserialize<List<TemplateMetadataEntry>>(json);
            if (entries is null) return null;
            return entries.ToDictionary(e => e.Name, e => e);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Metadata JSON parse failed: {ex.Message}");
            return null;
        }
    }

    private async Task<string> FetchTextAsync(string url, CancellationToken cancellationToken)
    {
        if (_options.FetchAsync is { } fetch)
            return await fetch(url, cancellationToken);

        using var client = new HttpClient { Timeout = _options.RequestTimeout };
        return await client.GetStringAsync(url, cancellationToken);
    }

    private void Log(string message, TemplateCatalogLogLevel level = TemplateCatalogLogLevel.Information)
        => _options.Log?.Invoke(message, level);
}
