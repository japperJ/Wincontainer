using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinContainers.Runtime;

/// <summary>
/// Protects values that must not be readable as plaintext on disk.
/// Implementations must throw when protection is unavailable; never fall back to plaintext.
/// </summary>
public interface IContainerConfigProtector
{
    string ProtectionScheme { get; }
    string Protect(string plaintext);
    string Unprotect(string protectedValue);
}

/// <summary>
/// Protects configuration with Windows DPAPI scoped to the current user, matching
/// the protection used for application settings.
/// </summary>
public sealed class DpapiContainerConfigProtector : IContainerConfigProtector
{
    public const string SchemeName = "dpapi-current-user";

    public string ProtectionScheme => SchemeName;

    public string Protect(string plaintext)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Container configuration protection requires Windows.");

        var bytes = Encoding.UTF8.GetBytes(plaintext);
        var protectedBytes = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedBytes);
    }

    public string Unprotect(string protectedValue)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Container configuration protection requires Windows.");

        var bytes = Convert.FromBase64String(protectedValue);
        var unprotectedBytes = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(unprotectedBytes);
    }
}

/// <summary>
/// Persists <see cref="ContainerRunConfig"/> records in a directory. Environment values are
/// stored through an <see cref="IContainerConfigProtector"/>; non-secret fields stay as
/// structured JSON next to a format discriminator so legacy plaintext records remain readable.
/// </summary>
public sealed class ContainerConfigFileStore
{
    private const string FormatId = "wincontainers.container-config";
    private const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false
    };

    private readonly IContainerConfigProtector _protector;

    public ContainerConfigFileStore(string storageDirectory, IContainerConfigProtector protector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        StorageDirectory = storageDirectory;
    }

    public string StorageDirectory { get; }

    public string GetFilePath(string containerName)
    {
        // Sanitize the name so it's safe as a file name
        var safe = string.Join("_", containerName.Split(Path.GetInvalidFileNameChars()));
        return Path.Combine(StorageDirectory, $"{safe}.json");
    }

    public void Save(string containerName, ContainerRunConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var path = GetFilePath(containerName);
        var document = CreateDocument(config);
        var json = JsonSerializer.Serialize(document, JsonOptions);

        WriteAtomically(path, json);
    }

    public ContainerRunConfig? Load(string containerName)
    {
        var path = GetFilePath(containerName);
        if (!File.Exists(path))
            return null;

        try
        {
            var json = File.ReadAllText(path);
            var document = JsonSerializer.Deserialize<ConfigDocument>(json, JsonOptions);
            if (document is null)
                return null;

            if (document.Format is null)
            {
                // Legacy plaintext record: no format discriminator was written.
                return JsonSerializer.Deserialize<ContainerRunConfig>(json, JsonOptions);
            }

            if (!string.Equals(document.Format, FormatId, StringComparison.Ordinal)
                || document.Version != CurrentVersion
                || !string.Equals(document.Protection, _protector.ProtectionScheme, StringComparison.Ordinal))
            {
                // A record that claims protection but cannot be interpreted is never read as plaintext.
                return null;
            }

            var env = document.ProtectedEnv is null
                ? []
                : JsonSerializer.Deserialize<List<string>>(_protector.Unprotect(document.ProtectedEnv), JsonOptions) ?? [];

            return new ContainerRunConfig
            {
                Image = document.Image ?? string.Empty,
                Ports = document.Ports ?? [],
                Volumes = document.Volumes ?? [],
                Env = env,
                Network = document.Network,
                Entrypoint = document.Entrypoint,
                Command = document.Command,
                AllowLocalNetworkAccess = document.AllowLocalNetworkAccess
            };
        }
        catch
        {
            return null;
        }
    }

    public void Delete(string containerName)
    {
        var path = GetFilePath(containerName);
        if (File.Exists(path))
            File.Delete(path);
    }

    private ConfigDocument CreateDocument(ContainerRunConfig config)
    {
        // Protection runs before any file I/O so a failure never produces a partial or
        // plaintext file, and a failed save leaves the previous record untouched.
        var protectedEnv = config.Env.Count == 0
            ? null
            : _protector.Protect(JsonSerializer.Serialize(config.Env, JsonOptions));

        return new ConfigDocument
        {
            Format = FormatId,
            Version = CurrentVersion,
            Protection = _protector.ProtectionScheme,
            ProtectedEnv = protectedEnv,
            Image = config.Image,
            Ports = config.Ports,
            Volumes = config.Volumes,
            Network = config.Network,
            Entrypoint = config.Entrypoint,
            Command = config.Command,
            AllowLocalNetworkAccess = config.AllowLocalNetworkAccess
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
            TryDelete(tempPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best effort cleanup of the temporary file.
        }
    }

    private sealed class ConfigDocument
    {
        public string? Format { get; init; }
        public int Version { get; init; }
        public string? Protection { get; init; }
        public string? ProtectedEnv { get; init; }
        public string? Image { get; init; }
        public List<string>? Ports { get; init; }
        public List<string>? Volumes { get; init; }
        public string? Network { get; init; }
        public string? Entrypoint { get; init; }
        public string? Command { get; init; }
        public bool AllowLocalNetworkAccess { get; init; }
    }
}
