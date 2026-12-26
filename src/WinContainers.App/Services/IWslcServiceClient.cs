using WinContainers.Core;
using WinContainers.Core.Compose;
using WinContainers.Runtime;

namespace WinContainers_App.Services;

public interface IWslcServiceClient
{
    string BaseUrl { get; }
    Task<bool> IsHealthyAsync();
    Task<string> GetVersionAsync();
    Task<string> GetContainersAsync();
    Task<string> StartContainerAsync(string id);
    Task<string> StopContainerAsync(string id);
    Task<string> RenameContainerAsync(string id, string name);
    Task<string> InspectContainerAsync(string id);
    Task<string> RemoveContainerAsync(string id);
    Task<string> GetContainerLogsAsync(string id, int tail = 500);
    IAsyncEnumerable<string> GetContainerLogStreamAsync(string id, DateTimeOffset? since = null, CancellationToken ct = default);
    Task<string> GetImagesAsync();
    Task<string> PullImageAsync(string image);
    Task<ImageBuildResult> BuildImageAsync(ImageBuildRequest request, CancellationToken ct = default);
    Task<string> RunContainerAsync(string image, string? name = null, IEnumerable<string>? ports = null, IEnumerable<string>? volumes = null, IEnumerable<string>? env = null, string? network = null, string? entrypoint = null, string? command = null, bool allowLocalNetworkAccess = false);
    Task<ContainerAccessResult> SetContainerAccessAsync(string containerId, bool allowLocalNetworkAccess, string? containerName = null);
    Task<string> InspectImageAsync(string id);
    Task<string> RemoveImageAsync(string id);
    Task<string> GetVolumesAsync();
    Task<string> CreateVolumeAsync(string name);
    Task<string> RemoveVolumeAsync(string name);
    Task<string> GetNetworksAsync();
    Task<string> CreateNetworkAsync(string name);
    Task<string> RemoveNetworkAsync(string name);
    Task<string> ExecContainerAsync(string id, string command, bool useShell = false, string? shell = null);

    Task<IReadOnlyList<ComposeProjectStatus>> ListComposeProjectsAsync();
    Task<ComposeReview?> ReviewComposeProjectAsync(string projectName, IReadOnlyList<string>? profiles = null, ComposeOperation operation = ComposeOperation.Up);
    Task<ComposeImportResult> ImportComposeProjectAsync(string yaml, string? projectName = null, string? sourcePath = null);
    Task<ComposeImportResult> UpdateComposeProjectAsync(string projectName, string yaml, string? sourcePath = null);
    Task<ComposeApplyOutcome> ApplyComposeOperationAsync(
        string projectName,
        ComposeOperation operation,
        string reviewToken,
        IReadOnlyList<string>? profiles = null);
    Task<ComposeApplyOutcome> StopComposeProjectAsync(string projectName);
    Task<ComposeApplyOutcome> RemoveComposeProjectAsync(string projectName);
}
