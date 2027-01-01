using System.Collections.ObjectModel;
using WinContainers.Core.Compose;
using WinContainers_App.Models;
using WinContainers_App.Services;
using ServiceLogLevel = WinContainers_App.Services.LogLevel;

namespace WinContainers_App.ViewModels;

public sealed class StacksViewModel : ViewModelBase
{
    private readonly IWslcServiceClient _serviceClient;
    private readonly IOutputService _output;
    private bool _isLoading;
    private string _importYaml = string.Empty;
    private string _importFilePath = string.Empty;
    private string _importProjectName = string.Empty;
    private string? _editingProjectName;
    private long _editorGeneration;
    private string? _message;

    public StacksViewModel(IWslcServiceClient serviceClient, IOutputService output)
    {
        _serviceClient = serviceClient;
        _output = output;
        Projects = new ObservableCollection<StackProjectViewModel>();
    }

    public ObservableCollection<StackProjectViewModel> Projects { get; }
    public bool IsLoading { get => _isLoading; private set => SetProperty(ref _isLoading, value); }
    public string ImportYaml { get => _importYaml; set { if (SetProperty(ref _importYaml, value)) _editorGeneration++; } }
    public string ImportFilePath { get => _importFilePath; set { if (SetProperty(ref _importFilePath, value)) _editorGeneration++; } }
    public string ImportProjectName { get => _importProjectName; set { if (SetProperty(ref _importProjectName, value)) _editorGeneration++; } }
    public string? Message { get => _message; set => SetProperty(ref _message, value); }

    public void BeginImport(string yaml, string projectName)
    {
        _editorGeneration++;
        _editingProjectName = null;
        ImportFilePath = string.Empty;
        ImportProjectName = projectName;
        ImportYaml = yaml;
        Message = "Template loaded. Import YAML to save the project, then review and explicitly apply it.";
    }

    public async Task RefreshAsync()
    {
        await RunAsync(async () =>
        {
            var statuses = await _serviceClient.ListComposeProjectsAsync();
            UpdateProjects(statuses);
        });
    }

    public async Task ImportAsync()
    {
        var generation = _editorGeneration;
        var yaml = ImportYaml;
        var sourcePath = string.IsNullOrWhiteSpace(ImportFilePath) ? null : ImportFilePath.Trim();
        if (string.IsNullOrWhiteSpace(yaml) && sourcePath is null)
        {
            Message = "Paste Compose YAML or provide a file path first.";
            return;
        }

        Log(
            $"[Compose] Importing Compose Project from {(sourcePath is null ? "pasted YAML" : sourcePath)}...",
            ServiceLogLevel.Info);
        await RunAsync(async () =>
        {
            var result = _editingProjectName is null
                ? await _serviceClient.ImportComposeProjectAsync(yaml, EmptyToNull(ImportProjectName), sourcePath)
                : await _serviceClient.UpdateComposeProjectAsync(_editingProjectName, yaml, sourcePath);
            var statuses = await _serviceClient.ListComposeProjectsAsync();
            UpdateProjects(statuses);
            var project = Projects.FirstOrDefault(candidate =>
                string.Equals(candidate.ProjectName, result.Project.ProjectName, StringComparison.OrdinalIgnoreCase));
            if (project is null)
            {
                project = new StackProjectViewModel(new ComposeProjectStatus(
                    result.Project.ProjectName,
                    result.Project.ConfigHash,
                    result.Project.Services.Select(service => new ComposeServiceStatus(service, "not applied")).ToList())
                {
                    SourcePath = result.Project.SourcePath
                });
                Projects.Add(project);
            }

            project.SetReview(result.Review);
            if (generation == _editorGeneration)
            {
                ImportYaml = string.Empty;
                ImportFilePath = string.Empty;
                ImportProjectName = string.Empty;
                _editingProjectName = null;
                Message = $"Imported {result.Project.ProjectName}. Review the plan before applying it.";
            }
            Log(
                $"[Compose] Imported Compose Project '{result.Project.ProjectName}' " +
                $"({result.Project.Services.Count} service(s), {result.Review.Rows.Count} review row(s)).",
                ServiceLogLevel.Info);
        });
    }

    public async Task<ComposeReview?> ReviewAsync(StackProjectViewModel project, ComposeOperation operation)
    {
        ComposeReview? review = null;
        Log(
            $"[Compose] Reviewing {operation} for Compose Project '{project.ProjectName}'...",
            ServiceLogLevel.Info);
        await RunAsync(async () =>
        {
            review = await _serviceClient.ReviewComposeProjectAsync(
                project.ProjectName,
                project.SelectedProfiles(),
                operation);
            if (review is null)
            {
                Message = $"Compose Project '{project.ProjectName}' was not found.";
                Log(
                    $"[Compose] Compose Project '{project.ProjectName}' was not found.",
                    ServiceLogLevel.Warning);
                return;
            }

            project.SetReview(review);
            if (review.HasBlockers)
            {
                Message = IsCleanupOperation(operation)
                    ? "Review includes blocked rows; cleanup can still proceed from ownership labels."
                    : "Review blocked: resolve the listed issues before applying.";
                Log(
                    $"[Compose] Review {operation} for '{project.ProjectName}' has blocked rows: {Message}",
                    ServiceLogLevel.Warning);
            }
            else if (review.Plan?.CanApply == false)
            {
                Message = "Review preflight failed: resolve the listed issues before applying.";
                Log(
                    $"[Compose] Review {operation} for '{project.ProjectName}' failed preflight: {Message}",
                    ServiceLogLevel.Warning);
            }
            else
            {
                Message = "Review is ready. Click Apply in the review dialog to approve it.";
                Log(
                    $"[Compose] Review {operation} for '{project.ProjectName}' is ready " +
                    $"({review.Plan?.Entries.Count ?? 0} plan entry(ies)).",
                    ServiceLogLevel.Info);
            }
        });
        return review;
    }

    public bool CanApplyReview(StackProjectViewModel project, ComposeOperation operation)
    {
        var review = project.Review;
        if (review is null || string.IsNullOrWhiteSpace(project.ReviewToken))
            return false;
        if (review.Plan?.CanApply == false)
            return false;
        return !review.HasBlockers || IsCleanupOperation(operation);
    }

    public async Task<ComposeApplyOutcome?> ApplyReviewedAsync(StackProjectViewModel project, ComposeOperation operation)
    {
        if (!CanApplyReview(project, operation))
        {
            Message = "The reviewed plan is blocked and cannot be applied.";
            return null;
        }

        ComposeApplyOutcome? outcome = null;
        Log(
            $"[Compose] Applying reviewed {operation} for Compose Project '{project.ProjectName}'...",
            ServiceLogLevel.Info);
        await RunAsync(async () =>
        {
            outcome = await _serviceClient.ApplyComposeOperationAsync(
                project.ProjectName,
                operation,
                project.ReviewToken!,
                project.SelectedProfiles());
            project.ClearReview();
            Message = outcome.Success
                ? $"{operation} completed for {project.ProjectName}."
                : outcome.Message ?? "The reviewed plan was refused as stale or blocked.";
            var detail = string.Join(", ", outcome.Services.Select(service =>
                $"{service.Service}: {service.Action} ({service.Status})"));
            Log(
                outcome.Success
                    ? $"[Compose] {operation} completed for '{project.ProjectName}'" +
                      (detail.Length > 0 ? $": {detail}" : ".") +
                      (outcome.CreatedResources.Count > 0
                          ? $" Created: {string.Join(", ", outcome.CreatedResources)}."
                          : string.Empty)
                    : $"[Compose] {operation} failed for '{project.ProjectName}': {outcome.Message}" +
                      (detail.Length > 0 ? $" Services: {detail}." : string.Empty),
                outcome.Success ? ServiceLogLevel.Info : ServiceLogLevel.Warning);
            await RefreshAsync();
        });
        return outcome;
    }

    public void BeginEdit(StackProjectViewModel project)
    {
        _editorGeneration++;
        _editingProjectName = project.ProjectName;
        ImportProjectName = project.ProjectName;
        ImportFilePath = project.SourcePath ?? string.Empty;
        Message = project.SourcePath is null
            ? "Paste the updated YAML for this project, then import it with the same project name."
            : $"Edit the source file and import it again: {project.SourcePath}";
    }

    private static bool IsCleanupOperation(ComposeOperation operation) =>
        operation is ComposeOperation.Stop or ComposeOperation.Down or ComposeOperation.Remove;

    private void Log(string message, ServiceLogLevel level = ServiceLogLevel.Info)
    {
        _output.Write(message, level);
        App.WriteDiagnosticLog(message);
    }

    private async Task RunAsync(Func<Task> action)
    {
        IsLoading = true;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            Log($"[Compose] Compose Project operation failed: {ex.Message}", ServiceLogLevel.Warning);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void UpdateProjects(IReadOnlyList<ComposeProjectStatus> statuses)
    {
        foreach (var existing in Projects.ToList())
        {
            var updated = statuses.FirstOrDefault(status =>
                string.Equals(status.ProjectName, existing.ProjectName, StringComparison.OrdinalIgnoreCase));
            if (updated is null)
                Projects.Remove(existing);
            else
                existing.Update(updated);
        }

        foreach (var status in statuses.Where(status => Projects.All(project =>
                     !string.Equals(project.ProjectName, status.ProjectName, StringComparison.OrdinalIgnoreCase))))
        {
            Projects.Add(new StackProjectViewModel(status));
        }
    }

    private static string? EmptyToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
