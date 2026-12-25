using System.Security.Cryptography;
using System.Text;
using WinContainers.Core.Compose;

namespace WinContainers.Runtime.Compose;

/// <summary>One verified host file projected into a service as a read-only bind mount.</summary>
public sealed record ComposeStagedFile(string Kind, string Name, string Path);

/// <summary>The staging session kept alive while the project-owned containers use its files.</summary>
public sealed record ComposeStagingSession(
    string ProjectName,
    string DirectoryPath,
    IReadOnlyDictionary<string, ComposeStagedFile> Files);

/// <summary>Raised without embedding a source path or value in its message.</summary>
public sealed class ComposeStagingException : InvalidOperationException
{
    public ComposeStagingException(string message, IReadOnlyList<string>? retainedCandidates = null)
        : base(message)
    {
        RetainedCandidates = retainedCandidates ?? [];
    }

    public IReadOnlyList<string> RetainedCandidates { get; }
}

/// <summary>
/// Converts protected in-memory Compose values into a verified, read-only host projection.
/// The projection is deliberately independent from the runtime command builder: callers receive
/// ordinary typed mount strings only after the directory and every file have been verified.
/// </summary>
public sealed class ComposeSecretConfigStager
{
    public const string DefaultDirectoryName = "compose-staging";

    public ComposeSecretConfigStager(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        RootDirectory = Path.GetFullPath(rootDirectory);
    }

    public string RootDirectory { get; }

    public ComposeStagingSession Stage(
        ComposeDesiredConfiguration desired,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(desired);
        cancellationToken.ThrowIfCancellationRequested();

        var projectDirectory = SafeChildDirectory(desired.ProjectName);
        var sessionDirectory = SafeChildDirectory(desired.ProjectName, desired.ConfigHash);
        var files = new Dictionary<string, ComposeStagedFile>(StringComparer.Ordinal);
        var hasMounts = desired.Services.Values.Any(service =>
            service.Secrets.Count > 0 || service.Configs.Count > 0);
        if (!hasMounts)
            return new ComposeStagingSession(desired.ProjectName, sessionDirectory, files);

        var sessionExisted = Directory.Exists(sessionDirectory);
        try
        {
            VerifyDirectory(RootDirectory, create: true);
            VerifyDirectory(projectDirectory, create: true);
            VerifyDirectory(sessionDirectory, create: true);

            foreach (var service in desired.Services.Values.OrderBy(value => value.Name, StringComparer.Ordinal))
            {
                foreach (var mount in service.Secrets)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!desired.Secrets.TryGetValue(mount.Source, out var definition))
                        throw new ComposeStagingException("A Compose secret/config reference could not be resolved.");
                    var key = FileKey("secret", mount.Source);
                    if (!files.ContainsKey(key))
                        files[key] = WriteVerified(sessionDirectory, "secret", definition.Name, definition.Value);
                }

                foreach (var mount in service.Configs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!desired.Configs.TryGetValue(mount.Source, out var definition))
                        throw new ComposeStagingException("A Compose secret/config reference could not be resolved.");
                    var key = FileKey("config", mount.Source);
                    if (!files.ContainsKey(key))
                        files[key] = WriteVerified(sessionDirectory, "config", definition.Name, definition.Content);
                }
            }

            return new ComposeStagingSession(desired.ProjectName, sessionDirectory, files);
        }
        catch (OperationCanceledException)
        {
            CleanupNewSessionAfterFailure(desired.ProjectName, sessionDirectory, sessionExisted);
            throw;
        }
        catch (ComposeStagingException ex)
        {
            var retained = CleanupNewSessionAfterFailure(desired.ProjectName, sessionDirectory, sessionExisted);
            throw new ComposeStagingException(ex.Message, retained);
        }
        catch
        {
            var retained = CleanupNewSessionAfterFailure(desired.ProjectName, sessionDirectory, sessionExisted);
            throw new ComposeStagingException(
                "Compose secret/config staging failed before the project was changed.",
                retained);
        }
    }

    /// <summary>Reports a retained staging candidate when staging data still exists for a project.</summary>
    public IReadOnlyList<string> RetainedCandidates(string projectName)
    {
        var projectDirectory = SafeChildDirectory(projectName);
        return Directory.Exists(projectDirectory)
            ? [$"staging:{SafeDisplayName(projectName)}"]
            : [];
    }

    /// <summary>
    /// Deletes staging sessions for a project that do not match the current configuration hash.
    /// Reports a retained candidate honestly when any stale session could not be removed.
    /// </summary>
    public IReadOnlyList<string> CleanupStaleSessions(string projectName, string currentConfigHash)
        => CleanupStaleSessions(projectName, [currentConfigHash]);

    /// <summary>
    /// Deletes staging sessions for a project unless at least one live Applied Snapshot still
    /// references their configuration hash. Reports a retained candidate honestly when any
    /// stale session could not be removed.
    /// </summary>
    public IReadOnlyList<string> CleanupStaleSessions(
        string projectName,
        IEnumerable<string> retainedConfigHashes)
    {
        var projectDirectory = SafeChildDirectory(projectName);
        if (!Directory.Exists(projectDirectory))
            return [];

        var retainedNames = retainedConfigHashes
            .Where(hash => !string.IsNullOrWhiteSpace(hash))
            .Select(SafeDisplayName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var session in Directory.EnumerateDirectories(projectDirectory).ToList())
            {
                if (retainedNames.Contains(Path.GetFileName(session)))
                    continue;
                DeleteDirectoryTree(session);
            }

            if (!Directory.EnumerateFileSystemEntries(projectDirectory).Any())
                Directory.Delete(projectDirectory, recursive: false);
            return [];
        }
        catch
        {
            return [$"staging:{SafeDisplayName(projectName)}"];
        }
    }

    /// <summary>Deletes all staging candidates for a project and reports failures honestly.</summary>
    public IReadOnlyList<string> Cleanup(string projectName)
    {
        var projectDirectory = SafeChildDirectory(projectName);
        if (!Directory.Exists(projectDirectory))
            return [];

        try
        {
            DeleteDirectoryTree(projectDirectory);
            return [];
        }
        catch
        {
            return [$"staging:{SafeDisplayName(projectName)}"];
        }
    }

    public static string FileKey(string kind, string name) => $"{kind}:{name}";

    private IReadOnlyList<string> CleanupNewSessionAfterFailure(
        string projectName,
        string sessionDirectory,
        bool sessionExisted)
    {
        if (sessionExisted)
            return Directory.Exists(sessionDirectory)
                ? [$"staging:{SafeDisplayName(projectName)}"]
                : [];

        if (!Directory.Exists(sessionDirectory))
            return [];

        try
        {
            DeleteDirectoryTree(sessionDirectory);
            return [];
        }
        catch
        {
            return [$"staging:{SafeDisplayName(projectName)}"];
        }
    }

    private ComposeStagedFile WriteVerified(
        string sessionDirectory,
        string kind,
        string name,
        string content)
    {
        var safeName = SafeDisplayName(name);
        var fileName = $"{kind}-{safeName}-{ShortHash(name)}.stage";
        var path = Path.Combine(sessionDirectory, fileName);
        VerifyPathUnderRoot(path);

        var tempPath = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            if (File.Exists(path))
            {
                var existingAttributes = File.GetAttributes(path);
                if ((existingAttributes & FileAttributes.ReparsePoint) != 0)
                    throw new ComposeStagingException("A staged Compose secret/config file failed verification.");
                if ((existingAttributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path, existingAttributes & ~FileAttributes.ReadOnly);
            }

            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, path, overwrite: true);
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
            VerifyFile(path, content);
            return new ComposeStagedFile(kind, name, path);
        }
        catch (ComposeStagingException)
        {
            throw;
        }
        catch
        {
            throw new ComposeStagingException("A staged Compose secret/config file could not be verified.");
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    var attributes = File.GetAttributes(tempPath);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(tempPath, attributes & ~FileAttributes.ReadOnly);
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // The session cleanup/reporting path remains the source of truth for retained data.
            }
        }
    }

    private void VerifyFile(string path, string expected)
    {
        VerifyPathUnderRoot(path);
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0
            || (attributes & FileAttributes.ReadOnly) == 0)
        {
            throw new ComposeStagingException("A staged Compose secret/config file failed verification.");
        }

        var actual = File.ReadAllText(path, Encoding.UTF8);
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
            throw new ComposeStagingException("A staged Compose secret/config file failed verification.");
    }

    private void VerifyDirectory(string path, bool create)
    {
        VerifyPathUnderRoot(path);
        if (create)
            Directory.CreateDirectory(path);
        if (!Directory.Exists(path))
            throw new ComposeStagingException("Compose staging directory verification failed.");
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new ComposeStagingException("Compose staging directory verification failed.");
    }

    private void DeleteDirectoryTree(string root)
    {
        VerifyPathUnderRoot(root);
        var rootAttributes = File.GetAttributes(root);
        if ((rootAttributes & FileAttributes.ReparsePoint) != 0)
            throw new ComposeStagingException("Compose staging path verification failed.");

        var files = new List<string>();
        var directories = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            VerifyPathUnderRoot(directory);
            var directoryAttributes = File.GetAttributes(directory);
            if ((directoryAttributes & FileAttributes.ReparsePoint) != 0)
                throw new ComposeStagingException("Compose staging path verification failed.");
            directories.Add(directory);

            foreach (var file in Directory.EnumerateFiles(directory))
            {
                VerifyPathUnderRoot(file);
                var attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new ComposeStagingException("Compose staging path verification failed.");
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                files.Add(file);
            }

            foreach (var child in Directory.EnumerateDirectories(directory))
                pending.Push(child);
        }

        foreach (var file in files)
            File.Delete(file);
        for (var index = directories.Count - 1; index >= 0; index--)
            Directory.Delete(directories[index], recursive: false);
    }

    private string SafeChildDirectory(params string[] parts)
    {
        var path = RootDirectory;
        foreach (var part in parts)
            path = Path.Combine(path, SafeDisplayName(part));
        VerifyPathUnderRoot(path);
        return path;
    }

    private void VerifyPathUnderRoot(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var root = RootDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(fullPath, RootDirectory, StringComparison.OrdinalIgnoreCase))
        {
            throw new ComposeStagingException("Compose staging path verification failed.");
        }
    }

    private static string SafeDisplayName(string value)
    {
        var builder = new StringBuilder();
        foreach (var character in value)
            builder.Append(char.IsLetterOrDigit(character) || character is '-' or '_' or '.' ? character : '_');
        return builder.Length == 0 ? "project" : builder.ToString();
    }

    private static string ShortHash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..12].ToLowerInvariant();
}
