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
    private readonly SemaphoreSlim _extraSourceGate = new(1, 1);

    // Swapped from fire-and-forget background refreshes while readers keep resolving
    // entries, so the swap has to be published: volatile gives the release/acquire pair
    // that makes the fully-built snapshot and metadata visible once the reference is.
    private volatile TemplateCatalogSnapshot? _snapshot;

    private volatile IReadOnlyList<TemplateCatalogEntry>? _firstPartyEntries;

    private volatile IReadOnlyDictionary<string, TemplateMetadataEntry>? _metadata;

    private readonly IReadOnlyList<TemplateCatalogSource> _extraSources;

    private volatile IReadOnlyList<TemplateCatalogEntry>? _extraSourceEntries;

    public TemplateCatalog(TemplateCatalogOptions? options = null)
    {
        _options = options ?? new TemplateCatalogOptions();
        _extraSources = _options.ExtraSources;
    }

    public string CatalogIdentity => FirstPartyCatalogId;

    public TemplateCatalogSnapshot? CurrentSnapshot => _snapshot;

    public async Task<TemplateCatalogSnapshot> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        if (_snapshot is not null)
            return _snapshot;

        await EnsureExtraSourceEntriesAsync(cancellationToken);

        var loaded = await TryLoadFromCacheAsync(cancellationToken);
        if (loaded is not null)
        {
            var snapshot = SetEntries(loaded.Value.Entries);
            if (_options.EnableBackgroundRefresh)
                _ = RefreshInBackgroundAsync();
            return snapshot;
        }

        loaded = await TryFetchFromRemoteAsync(cancellationToken);
        if (loaded is not null)
        {
            var snapshot = SetEntries(loaded.Value.Entries);
            await SaveToCacheAsync(loaded.Value.RawText, cancellationToken);
            return snapshot;
        }

        Log("Using built-in seed templates (no network or cache)", TemplateCatalogLogLevel.Warning);
        return SetEntries(TemplateCatalogSeed.Entries);
    }

    public async Task<TemplateCatalogSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
    {
        Log("Refreshing template catalog...");

        await ReloadExtraSourceEntriesAsync(cancellationToken);

        var loaded = await TryFetchFromRemoteAsync(cancellationToken);
        if (loaded is not null)
        {
            var snapshot = SetEntries(loaded.Value.Entries);
            await SaveToCacheAsync(loaded.Value.RawText, cancellationToken);
            Log($"Template catalog refreshed ({loaded.Value.Entries.Count} templates)");
            return snapshot;
        }

        Log("Refresh failed — keeping first-party entries and reloaded extra sources", TemplateCatalogLogLevel.Warning);
        return SetEntries(_firstPartyEntries ?? TemplateCatalogSeed.Entries);
    }

    public async Task<IReadOnlyDictionary<string, TemplateMetadataEntry>> GetMetadataAsync(CancellationToken cancellationToken = default)
    {
        if (_metadata is not null)
            return _metadata;

        var loaded = await TryLoadMetadataFromCacheAsync(cancellationToken);
        if (loaded is not null)
        {
            _metadata = loaded.Value.Entries;
            if (_options.EnableBackgroundRefresh)
                _ = RefreshMetadataInBackgroundAsync();
            return _metadata;
        }

        loaded = await TryFetchMetadataFromRemoteAsync(cancellationToken);
        if (loaded is not null)
        {
            _metadata = loaded.Value.Entries;
            await SaveMetadataToCacheAsync(loaded.Value.RawText, cancellationToken);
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
            _metadata = loaded.Value.Entries;
            await SaveMetadataToCacheAsync(loaded.Value.RawText, cancellationToken);
            Log($"Template metadata refreshed ({loaded.Value.Entries.Count} entries)");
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
        _firstPartyEntries = entries;
        entries = MergeExtraSourceEntries(entries, _extraSourceEntries);
        entries = MergeBundledInstallDefinitions(entries);
        _snapshot = new TemplateCatalogSnapshot(FirstPartyCatalogId, ComputeRevision(entries), entries);
        return _snapshot;
    }

    /// <summary>
    /// Appends entries from the configured extra sources. Template identity is the
    /// stable template ID, the name-derived ID and the container name; an entry whose
    /// identity is already present is dropped so first-party entries always win.
    /// </summary>
    private static IReadOnlyList<TemplateCatalogEntry> MergeExtraSourceEntries(
        IReadOnlyList<TemplateCatalogEntry> entries,
        IReadOnlyList<TemplateCatalogEntry>? extraEntries)
    {
        if (extraEntries is not { Count: > 0 })
            return entries;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
            RegisterIdentity(seen, entry);

        List<TemplateCatalogEntry>? merged = null;
        foreach (var entry in extraEntries)
        {
            if (string.IsNullOrWhiteSpace(entry.Name))
                continue;

            if (IdentityKeys(entry).Any(seen.Contains))
                continue;

            merged ??= [.. entries];
            merged.Add(entry);
            RegisterIdentity(seen, entry);
        }

        return merged ?? entries;
    }

    private static IEnumerable<string> IdentityKeys(TemplateCatalogEntry entry)
    {
        var templateId = TemplateIds.For(entry);
        if (!string.IsNullOrWhiteSpace(templateId))
            yield return templateId;

        var nameId = TemplateIds.FromName(entry.Name);
        if (!string.IsNullOrWhiteSpace(nameId))
            yield return nameId;

        if (!string.IsNullOrWhiteSpace(entry.ContainerName))
            yield return entry.ContainerName;
    }

    private static void RegisterIdentity(HashSet<string> seen, TemplateCatalogEntry entry)
    {
        foreach (var key in IdentityKeys(entry))
            seen.Add(key);
    }

    /// <summary>
    /// Catalog documents publish entry metadata and Install Definitions separately, and the
    /// remote catalog can lag behind the definitions shipped in this build. An entry that
    /// publishes no Install Definition inherits the bundled, already-validated definition for
    /// the same template - matched by published name, declared template ID or container name -
    /// so a known-installable template never reports itself as non-installable merely because
    /// the catalog document is older than the binary. An entry that does publish a definition
    /// always wins.
    /// </summary>
    private static IReadOnlyList<TemplateCatalogEntry> MergeBundledInstallDefinitions(
        IReadOnlyList<TemplateCatalogEntry> entries)
    {
        Dictionary<string, (string Name, TemplateInstallDefinition Install)>? bundled = null;
        HashSet<string>? ambiguous = null;

        void Register(string? key, string name, TemplateInstallDefinition install)
        {
            if (string.IsNullOrWhiteSpace(key))
                return;

            bundled ??= new Dictionary<string, (string, TemplateInstallDefinition)>(StringComparer.OrdinalIgnoreCase);
            ambiguous ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (ambiguous.Contains(key))
                return;

            if (bundled.TryGetValue(key, out var existing))
            {
                if (!ReferenceEquals(existing.Install, install))
                {
                    bundled.Remove(key);
                    ambiguous.Add(key);
                }

                return;
            }

            bundled[key] = (name, install);
        }

        foreach (var seed in TemplateCatalogSeed.Entries)
        {
            if (seed.Install is not { IsEmpty: false } install)
                continue;

            // A catalog document that publishes no definition identifies its entry only by
            // presentation, so the bundled name, the declared template ID and the container
            // name are all treated as identity. A key two definitions disagree on is dropped.
            Register(TemplateIds.FromName(seed.Name), seed.Name, install);
            Register(TemplateIds.FromName(install.TemplateId), seed.Name, install);
            Register(seed.ContainerName, seed.Name, install);
            Register(install.Services.FirstOrDefault()?.ContainerName, seed.Name, install);
        }

        if (bundled is null)
            return entries;

        List<TemplateCatalogEntry>? merged = null;

        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            if (entry.Install is { IsEmpty: false })
                continue;

            if (!TryFind(entry, out var match))
                continue;

            merged ??= [.. entries];
            merged[index] = new TemplateCatalogEntry
            {
                // The inherited definition is authored against its own stable identity
                // (template ID derived from the bundled name), so the merged entry takes that
                // name. A catalog-only name would leave the definition unable to validate.
                Name = match.Name,
                Description = entry.Description,
                Category = entry.Category,
                Image = entry.Image,
                Compose = entry.Compose,
                ContainerName = entry.ContainerName,
                Website = entry.Website,
                Install = match.Install,
            };
        }

        return merged ?? entries;

        bool TryFind(TemplateCatalogEntry entry, out (string Name, TemplateInstallDefinition Install) match)
        {
            foreach (var key in new[] { TemplateIds.FromName(entry.Name), entry.ContainerName, TemplateIds.For(entry) })
            {
                if (!string.IsNullOrWhiteSpace(key) && bundled!.TryGetValue(key, out match))
                    return true;
            }

            match = default;
            return false;
        }
    }

    private async Task RefreshInBackgroundAsync()
    {
        try
        {
            await Task.Delay(3000);
            var remote = await TryFetchFromRemoteAsync(CancellationToken.None);
            if (remote is not null)
            {
                SetEntries(remote.Value.Entries);
                await SaveToCacheAsync(remote.Value.RawText, CancellationToken.None);
                Log($"Template catalog refreshed ({remote.Value.Entries.Count} templates)");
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
                _metadata = remote.Value.Entries;
                await SaveMetadataToCacheAsync(remote.Value.RawText, CancellationToken.None);
                Log($"Template metadata refreshed ({remote.Value.Entries.Count} entries)");
            }
        }
        catch (Exception ex)
        {
            Log($"Background metadata refresh failed: {ex.Message}", TemplateCatalogLogLevel.Warning);
        }
    }

    private async Task EnsureExtraSourceEntriesAsync(CancellationToken cancellationToken)
    {
        if (_extraSourceEntries is not null)
            return;

        await _extraSourceGate.WaitAsync(cancellationToken);
        try
        {
            if (_extraSourceEntries is null)
                _extraSourceEntries = await LoadExtraSourceEntriesAsync(cancellationToken);
        }
        finally
        {
            _extraSourceGate.Release();
        }
    }

    private async Task ReloadExtraSourceEntriesAsync(CancellationToken cancellationToken)
    {
        await _extraSourceGate.WaitAsync(cancellationToken);
        try
        {
            _extraSourceEntries = await LoadExtraSourceEntriesAsync(cancellationToken);
        }
        finally
        {
            _extraSourceGate.Release();
        }
    }

    /// <summary>
    /// Reads every configured extra source. A source that is unreachable, missing or
    /// malformed is logged and skipped so it can never fail the catalog load.
    /// </summary>
    private async Task<IReadOnlyList<TemplateCatalogEntry>> LoadExtraSourceEntriesAsync(CancellationToken cancellationToken)
    {
        var sources = _extraSources;
        if (sources.Count == 0)
            return [];

        var entries = new List<TemplateCatalogEntry>();

        foreach (var source in sources)
        {
            try
            {
                switch (source.Kind)
                {
                    case TemplateCatalogSourceKind.Http:
                        await LoadHttpSourceAsync(source.Location, entries, cancellationToken);
                        break;
                    case TemplateCatalogSourceKind.Folder:
                        await LoadFolderSourceAsync(source.Location, entries, cancellationToken);
                        break;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log($"Template source '{source.Location}' unavailable: {ex.Message}", TemplateCatalogLogLevel.Warning);
            }
        }

        return entries;
    }

    private async Task LoadHttpSourceAsync(
        string url,
        List<TemplateCatalogEntry> entries,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            Log($"Template source is not an HTTP(S) URL: {url}", TemplateCatalogLogLevel.Warning);
            return;
        }

        var text = await FetchTextAsync(url, cancellationToken);
        var parsed = ParseCatalogText(text);
        if (parsed is null)
        {
            Log($"Template source '{url}' did not contain a valid catalog", TemplateCatalogLogLevel.Warning);
            return;
        }

        entries.AddRange(parsed);
    }

    private async Task LoadFolderSourceAsync(
        string folder,
        List<TemplateCatalogEntry> entries,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(folder))
        {
            Log($"Template folder not found: {folder}", TemplateCatalogLogLevel.Warning);
            return;
        }

        var files = Directory.EnumerateFiles(folder)
            .Where(IsCatalogFile)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            try
            {
                var text = await File.ReadAllTextAsync(file, cancellationToken);
                var parsed = ParseCatalogText(text);
                if (parsed is null)
                {
                    Log($"Template file could not be parsed: {file}", TemplateCatalogLogLevel.Warning);
                    continue;
                }

                entries.AddRange(parsed);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log($"Template file could not be read: {file}: {ex.Message}", TemplateCatalogLogLevel.Warning);
            }
        }
    }

    private static bool IsCatalogFile(string path) =>
        path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions CatalogJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions CatalogJsonSnakeCaseOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static IReadOnlyList<TemplateCatalogEntry>? ParseCatalogText(string text)
    {
        var trimmed = text.TrimStart();
        if (trimmed.StartsWith('[') || trimmed.StartsWith('{'))
        {
            var jsonEntries = ParseJsonCatalog(text);
            if (jsonEntries is not null)
                return jsonEntries;
        }

        return ParseYaml(text);
    }

    private static IReadOnlyList<TemplateCatalogEntry>? ParseJsonCatalog(string text)
    {
        // Catalog documents are published in both camelCase and the snake_case shape
        // used by the first-party YAML. A snake_case read also succeeds for a camelCase
        // document (unknown properties are ignored and shared fields such as "name" still
        // populate), so the document's own property names choose the convention instead of
        // the first attempt that yields a name.
        var options = SelectJsonCatalogOptions(text);
        if (options is null)
            return null;

        foreach (var candidate in options)
        {
            try
            {
                var entries = JsonSerializer.Deserialize<List<TemplateCatalogEntry?>>(text, candidate);
                var catalog = entries?.OfType<TemplateCatalogEntry>().ToList();
                if (catalog is { Count: > 0 } && catalog.Any(entry => !string.IsNullOrWhiteSpace(entry.Name)))
                    return catalog;
            }
            catch (JsonException)
            {
            }
        }

        return null;
    }

    private static JsonSerializerOptions[]? SelectJsonCatalogOptions(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var snakeCaseNames = 0;
            var camelCaseNames = 0;
            CountPropertyNameConventions(document.RootElement, ref snakeCaseNames, ref camelCaseNames);

            return snakeCaseNames >= camelCaseNames
                ? [CatalogJsonSnakeCaseOptions, CatalogJsonOptions]
                : [CatalogJsonOptions, CatalogJsonSnakeCaseOptions];
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void CountPropertyNameConventions(JsonElement element, ref int snakeCaseNames, ref int camelCaseNames)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name.Contains('_'))
                        snakeCaseNames++;
                    else if (property.Name.Any(char.IsUpper))
                        camelCaseNames++;

                    CountPropertyNameConventions(property.Value, ref snakeCaseNames, ref camelCaseNames);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    CountPropertyNameConventions(item, ref snakeCaseNames, ref camelCaseNames);

                break;
        }
    }

    private async Task<(IReadOnlyList<TemplateCatalogEntry> Entries, string RawText)?> TryFetchFromRemoteAsync(CancellationToken cancellationToken)
    {
        try
        {
            var yaml = await FetchTextAsync(_options.TemplatesUrl, cancellationToken);
            if (!VerifyIntegrity(yaml, _options.TemplatesSha256, "remote template catalog"))
                return null;

            var entries = ParseYaml(yaml);
            return entries is null ? null : (entries, yaml);
        }
        catch (Exception ex)
        {
            Log($"Template fetch failed: {ex.Message}", TemplateCatalogLogLevel.Warning);
            return null;
        }
    }

    private async Task<(IReadOnlyList<TemplateCatalogEntry> Entries, string RawText)?> TryLoadFromCacheAsync(CancellationToken cancellationToken)
    {
        try
        {
            var path = Path.Combine(_options.CacheDirectory, _options.TemplatesCacheFileName);
            if (!File.Exists(path)) return null;

            var lastModified = File.GetLastWriteTimeUtc(path);
            if (DateTime.UtcNow - lastModified > _options.CacheStaleness)
                return null;

            var yaml = await File.ReadAllTextAsync(path, cancellationToken);
            if (!VerifyIntegrity(yaml, _options.TemplatesSha256, "cached template catalog"))
                return null;

            var entries = ParseYaml(yaml);
            return entries is null ? null : (entries, yaml);
        }
        catch (Exception ex)
        {
            Log($"Template cache read failed: {ex.Message}", TemplateCatalogLogLevel.Warning);
            return null;
        }
    }

    private async Task SaveToCacheAsync(string yaml, CancellationToken cancellationToken)
    {
        try
        {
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
            var entries = deserializer.Deserialize<List<TemplateCatalogEntry?>>(yaml);
            return entries?.OfType<TemplateCatalogEntry>().ToList();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Template YAML parse failed: {ex.Message}");
            return null;
        }
    }

    private async Task<(IReadOnlyDictionary<string, TemplateMetadataEntry> Entries, string RawText)?> TryFetchMetadataFromRemoteAsync(CancellationToken cancellationToken)
    {
        try
        {
            var json = await FetchTextAsync(_options.MetadataUrl, cancellationToken);
            if (!VerifyIntegrity(json, _options.MetadataSha256, "remote template metadata"))
                return null;

            var entries = ParseMetadataJson(json);
            return entries is null ? null : (entries, json);
        }
        catch (Exception ex)
        {
            Log($"Metadata fetch failed: {ex.Message}", TemplateCatalogLogLevel.Warning);
            return null;
        }
    }

    private async Task<(IReadOnlyDictionary<string, TemplateMetadataEntry> Entries, string RawText)?> TryLoadMetadataFromCacheAsync(CancellationToken cancellationToken)
    {
        try
        {
            var path = Path.Combine(_options.CacheDirectory, _options.MetadataCacheFileName);
            if (!File.Exists(path)) return null;

            var lastModified = File.GetLastWriteTimeUtc(path);
            if (DateTime.UtcNow - lastModified > _options.CacheStaleness)
                return null;

            var json = await File.ReadAllTextAsync(path, cancellationToken);
            if (!VerifyIntegrity(json, _options.MetadataSha256, "cached template metadata"))
                return null;

            var entries = ParseMetadataJson(json);
            return entries is null ? null : (entries, json);
        }
        catch (Exception ex)
        {
            Log($"Metadata cache read failed: {ex.Message}", TemplateCatalogLogLevel.Warning);
            return null;
        }
    }

    private async Task SaveMetadataToCacheAsync(string json, CancellationToken cancellationToken)
    {
        try
        {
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

    private bool VerifyIntegrity(string text, string? expectedHash, string source)
    {
        if (string.IsNullOrWhiteSpace(expectedHash))
            return true;

        var actualHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        if (string.Equals(actualHash, expectedHash.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;

        Log($"Template catalog integrity verification failed for {source}: expected SHA-256 {expectedHash}, actual {actualHash}", TemplateCatalogLogLevel.Warning);
        return false;
    }

    private void Log(string message, TemplateCatalogLogLevel level = TemplateCatalogLogLevel.Information)
        => _options.Log?.Invoke(message, level);
}
