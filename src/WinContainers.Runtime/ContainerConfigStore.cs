namespace WinContainers.Runtime;

/// <summary>
/// Stores container creation configuration locally so it can be retrieved
/// during image update recreation, since WSLC's <c>container inspect</c>
/// does not expose mount or environment information.
/// </summary>
public static class ContainerConfigStore
{
    private static readonly ContainerConfigFileStore DefaultStore = CreateDefaultStore();

    private static ContainerConfigFileStore CreateDefaultStore()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var storageDir = Path.Combine(baseDir, "WinContainers", "container-configs");
        Directory.CreateDirectory(storageDir);
        return new ContainerConfigFileStore(storageDir, new DpapiContainerConfigProtector());
    }

    public static string StorageDir => DefaultStore.StorageDirectory;

    public static void SaveConfig(string containerName, ContainerRunConfig config) =>
        DefaultStore.Save(containerName, config);

    public static ContainerRunConfig? LoadConfig(string containerName) =>
        DefaultStore.Load(containerName);

    public static void DeleteConfig(string containerName) =>
        DefaultStore.Delete(containerName);
}

public sealed record ContainerRunConfig
{
    public string Image { get; init; } = string.Empty;
    public List<string> Ports { get; init; } = [];
    public List<string> Volumes { get; init; } = [];
    public List<string> Env { get; init; } = [];
    public string? Network { get; init; }
    public string? Entrypoint { get; init; }
    public string? Command { get; init; }
    public bool AllowLocalNetworkAccess { get; init; }
}
