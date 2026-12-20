using System.Globalization;

namespace WinContainers_App.Services;

public static class StorageSizeFormatter
{
    private const double Kilobyte = 1024;
    private const double Megabyte = Kilobyte * 1024;
    private const double Gigabyte = Megabyte * 1024;
    private const double Terabyte = Gigabyte * 1024;

    public static string Format(long bytes)
    {
        if (bytes < 0)
        {
            return "unknown";
        }

        if (bytes >= Terabyte)
        {
            return string.Create(CultureInfo.CurrentCulture, $"{bytes / Terabyte:0.##} TB");
        }

        if (bytes >= Gigabyte)
        {
            return string.Create(CultureInfo.CurrentCulture, $"{bytes / Gigabyte:0.##} GB");
        }

        if (bytes >= Megabyte)
        {
            return string.Create(CultureInfo.CurrentCulture, $"{bytes / Megabyte:0.#} MB");
        }

        if (bytes >= Kilobyte)
        {
            return string.Create(CultureInfo.CurrentCulture, $"{bytes / Kilobyte:0.#} KB");
        }

        return string.Create(CultureInfo.CurrentCulture, $"{bytes} B");
    }
}

public sealed record StorageLocation(
    string Label,
    string Path,
    bool Exists,
    long SizeBytes,
    bool SizeTruncated,
    string? Note)
{
    public string SizeText => Exists
        ? StorageSizeFormatter.Format(SizeBytes) + (SizeTruncated ? "+" : string.Empty)
        : "not found";

    public string DetailText => Note ?? (SizeTruncated
        ? "Size is a lower bound because the scan limit was reached."
        : string.Empty);
}

public sealed class StorageUsageReport
{
    public IReadOnlyList<StorageLocation> Locations { get; init; } = [];

    public string StoreRoot { get; init; } = string.Empty;

    public long StoreBytes { get; init; }

    public bool StoreMeasured { get; init; }

    public bool StoreTruncated { get; init; }

    public string? DriveRoot { get; init; }

    public bool DriveAvailable { get; init; }

    public long FreeBytes { get; init; }

    public long DriveTotalBytes { get; init; }

    public long WarnFreeBytes { get; init; }

    public long WarnStoreBytes { get; init; }

    public bool HasWarning { get; init; }

    public string WarningTitle { get; init; } = string.Empty;

    public string WarningMessage { get; init; } = string.Empty;

    public string StoreText => StoreMeasured
        ? StorageSizeFormatter.Format(StoreBytes) + (StoreTruncated ? "+" : string.Empty)
        : "unavailable";

    public string DriveText => DriveAvailable
        ? $"{StorageSizeFormatter.Format(FreeBytes)} free of {StorageSizeFormatter.Format(DriveTotalBytes)}"
        : "Drive information unavailable";
}

public sealed class StorageUsageService
{
    public const int DefaultWarnFreeSpaceGb = 10;
    public const int DefaultWarnStoreSizeGb = 50;

    private const int MaxEntriesPerLocation = 100_000;
    private const string WslPackageFolderName = "MicrosoftCorporationII.WindowsSubsystemForLinux_8wekyb3d8bbwe";
    private const long Gigabyte = 1024L * 1024 * 1024;

    public Task<StorageUsageReport> MeasureAsync(int warnFreeSpaceGb, int warnStoreSizeGb, CancellationToken ct) =>
        Task.Run(() => Measure(warnFreeSpaceGb, warnStoreSizeGb, ct), ct);

    private static StorageUsageReport Measure(int warnFreeSpaceGb, int warnStoreSizeGb, CancellationToken ct)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var wslcSettingsRoot = Path.Combine(localAppData, "wslc");
        var configuredStoragePath = ReadConfiguredStoragePath(Path.Combine(wslcSettingsRoot, "settings.yaml"));
        var storeRoot = configuredStoragePath is null
            ? wslcSettingsRoot
            : Path.Combine(configuredStoragePath, "wslc");

        var candidates = new List<(string Path, string Label)>
        {
            (storeRoot, "WSLC session store"),
        };

        if (!string.Equals(storeRoot, wslcSettingsRoot, StringComparison.OrdinalIgnoreCase))
        {
            candidates.Add((wslcSettingsRoot, "WSLC settings"));
        }

        candidates.Add((Path.Combine(userProfile, ".wslc"), "WSLC legacy store"));
        candidates.Add((Path.Combine(localAppData, "wsl"), "WSL distribution disks"));
        candidates.Add((Path.Combine(localAppData, "Packages", WslPackageFolderName), "WSL package data"));

        var locations = new List<StorageLocation>();
        var storeBytes = 0L;
        var storeMeasured = false;
        var storeTruncated = false;
        var storeNote = (string?)null;

        foreach (var (path, label) in candidates)
        {
            ct.ThrowIfCancellationRequested();

            if (!Directory.Exists(path))
            {
                locations.Add(new StorageLocation(label, path, Exists: false, 0, SizeTruncated: false, Note: null));
                continue;
            }

            var measure = MeasureDirectory(path, ct);
            locations.Add(new StorageLocation(label, path, Exists: true, measure.Bytes, measure.Truncated, measure.Note));

            if (string.Equals(path, storeRoot, StringComparison.OrdinalIgnoreCase))
            {
                storeBytes = measure.Bytes;
                storeTruncated = measure.Truncated;
                storeMeasured = true;
                storeNote = measure.Note;
            }
        }

        var drive = GetDriveInfo(storeRoot);

        var warnFree = warnFreeSpaceGb > 0 ? warnFreeSpaceGb * Gigabyte : 0;
        var warnStore = warnStoreSizeGb > 0 ? warnStoreSizeGb * Gigabyte : 0;

        var warnings = new List<string>();
        if (!storeMeasured)
        {
            // No WSLC store yet (for example right after installation). That is not
            // something needing attention: the settings page still reports it as
            // "not found", and there is no size to warn about.
        }
        else if (storeTruncated)
        {
            warnings.Add($"The WSLC store scan reached its {MaxEntriesPerLocation:N0} entry limit, so {StorageSizeFormatter.Format(storeBytes)} is a lower bound.");
        }
        else if (storeNote is not null)
        {
            warnings.Add($"Part of the WSLC store could not be read: {storeNote}");
        }

        if (!drive.Available)
        {
            warnings.Add("Free disk space for the WSLC drive could not be read.");
        }
        else
        {
            if (warnFree > 0 && drive.FreeBytes < warnFree)
            {
                warnings.Add($"Low disk space: only {StorageSizeFormatter.Format(drive.FreeBytes)} free on {drive.Root}.");
            }

            if (warnStore > 0 && storeMeasured && storeBytes > warnStore)
            {
                warnings.Add($"The WSLC store is {StorageSizeFormatter.Format(storeBytes)}, above the {StorageSizeFormatter.Format(warnStore)} warning threshold.");
            }
        }

        return new StorageUsageReport
        {
            Locations = locations,
            StoreRoot = storeRoot,
            StoreBytes = storeBytes,
            StoreMeasured = storeMeasured,
            StoreTruncated = storeTruncated,
            DriveRoot = drive.Root,
            DriveAvailable = drive.Available,
            FreeBytes = drive.FreeBytes,
            DriveTotalBytes = drive.TotalBytes,
            WarnFreeBytes = warnFree,
            WarnStoreBytes = warnStore,
            HasWarning = warnings.Count > 0,
            WarningTitle = "WSLC storage needs attention",
            WarningMessage = string.Join(" ", warnings),
        };
    }

    private static DirectoryMeasure MeasureDirectory(string root, CancellationToken ct)
    {
        var total = 0L;
        var entries = 0;
        var skipped = 0;
        var truncated = false;
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0 && !truncated)
        {
            ct.ThrowIfCancellationRequested();
            var current = pending.Pop();

            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(current))
                {
                    ct.ThrowIfCancellationRequested();
                    if (++entries > MaxEntriesPerLocation)
                    {
                        truncated = true;
                        break;
                    }

                    FileAttributes attributes;
                    try
                    {
                        attributes = File.GetAttributes(entry);
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                    {
                        skipped++;
                        continue;
                    }

                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        pending.Push(entry);
                        continue;
                    }

                    try
                    {
                        var length = new FileInfo(entry).Length;
                        total = total > long.MaxValue - length ? long.MaxValue : total + length;
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                    {
                        skipped++;
                    }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                skipped++;
            }
        }

        ct.ThrowIfCancellationRequested();

        return new DirectoryMeasure(
            total,
            truncated,
            skipped > 0 ? $"{skipped:N0} entries could not be read (access denied or unavailable)." : null);
    }

    private static DriveSnapshot GetDriveInfo(string path)
    {
        string? root = null;
        try
        {
            root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root))
            {
                return new DriveSnapshot(null, false, 0, 0);
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return new DriveSnapshot(root, false, 0, 0);
            }

            return new DriveSnapshot(root, true, drive.AvailableFreeSpace, drive.TotalSize);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return new DriveSnapshot(root, false, 0, 0);
        }
    }

    private static string? ReadConfiguredStoragePath(string settingsFile)
    {
        try
        {
            if (!File.Exists(settingsFile))
            {
                return null;
            }

            foreach (var rawLine in File.ReadLines(settingsFile))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                {
                    continue;
                }

                var index = line.IndexOf("storagePath:", StringComparison.OrdinalIgnoreCase);
                if (index < 0)
                {
                    continue;
                }

                var value = line[(index + "storagePath:".Length)..].Trim();
                var commentIndex = value.IndexOf(" #", StringComparison.Ordinal);
                if (commentIndex >= 0)
                {
                    value = value[..commentIndex].Trim();
                }

                value = value.Trim('"', '\'');
                if (value.Length == 0 || string.Equals(value, "default", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                return Path.IsPathFullyQualified(value) ? value : null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"[StorageUsageService] Could not read {settingsFile}: {ex.Message}");
        }

        return null;
    }

    private readonly record struct DirectoryMeasure(long Bytes, bool Truncated, string? Note);

    private readonly record struct DriveSnapshot(string? Root, bool Available, long FreeBytes, long TotalBytes);
}
