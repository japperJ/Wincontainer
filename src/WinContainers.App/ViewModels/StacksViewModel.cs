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
    private string? _message;

    public StacksViewModel(IWslcServiceClient serviceClient, IOutputService output)
    {
        _serviceClient = serviceClient;
        _output = output;
        Projects = new ObservableCollection<StackProjectViewModel>();
    }

    public ObservableCollection<StackProjectViewModel> Projects { get; }
    public bool IsLoading { get => _isLoading; private set => SetProperty(ref _isLoading, value); }
    public string ImportYaml { get => _importYaml; set => SetProperty(ref _importYaml, value); }
    public string ImportFilePath { get => _importFilePath; set => SetProperty(ref _importFilePath, value); }
    public string ImportProjectName { get => _importProjectName; set => SetProperty(ref _importProjectName, value); }
    public string? Message { get => _message; set => SetProperty(ref _message, value); }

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
        var yaml = ImportYaml;
        var sourcePath = string.IsNullOrWhiteSpace(ImportFilePath) ? null : ImportFilePath.Trim();
        if (string.IsNullOrWhiteSpace(yaml) && sourcePath is null)
        {
            Message = "Paste Compose YAML or provide a file path first.";
            return;
        }

        await RunAsync(async () =>
        {
            var result = _editingProjectName is null
                ? await _serviceClient.ImportComposeProjectAsync(yaml, EmptyToNull(ImportProjectName), sourcePath)
                : await _serviceClient.UpdateComposeProjectAsync(_editingProjectName, yaml, sourcePath);
            UpdateProject(result.Project.ProjectName, result.Review);
            ImportYaml = string.Empty;
            ImportFilePath = string.Empty;
            ImportProjectName = string.Empty;
            _editingProjectName = null;
            Message = $"Imported {result.Project.ProjectName}. Review the plan before applying it.";
        });
    }

    public async Task<ComposeReview?> ReviewAsync(StackProjectViewModel project)
    {
        ComposeReview? review = null;
        await RunAsync(async () =>
        {
            review = await _serviceClient.ReviewComposeProjectAsync(project.ProjectName);
            if (review is null)
            {
                Message = $"Compose Project '{project.ProjectName}' was not found.";
                return;
            }

            project.SetReview(review);
            Message = review.HasBlockers || review.Plan?.CanApply == false
                ? "Review blocked: resolve the listed issues before applying."
                : "Review is ready. Click Apply in the review dialog to approve it.";
        });
        return review;
    }

    public async Task<ComposeApplyOutcome?> ApplyReviewedAsync(StackProjectViewModel project, ComposeOperation operation)
    {
        var review = project.Review;
        if (review is null || string.IsNullOrWhiteSpace(project.ReviewToken))
        {
            Message = "This operation has no reviewed plan. Review it again before applying.";
            return null;
        }

        if (review.HasBlockers || review.Plan?.CanApply == false)
        {
            Message = "The reviewed plan is blocked and cannot be applied.";
            return null;
        }

        ComposeApplyOutcome? outcome = null;
        await RunAsync(async () =>
        {
            outcome = await _serviceClient.ApplyComposeOperationAsync(
                project.ProjectName,
                operation,
                project.ReviewToken!);
            project.ClearReview();
            Message = outcome.Success
                ? $"{operation} completed for {project.ProjectName}."
                : outcome.Message ?? "The reviewed plan was refused as stale or blocked.";
            await RefreshAsync();
        });
        return outcome;
    }

    public async Task<ComposeApplyOutcome?> StopAsync(StackProjectViewModel project)
        => await RunOutcomeAsync(
            () => _serviceClient.StopComposeProjectAsync(project.ProjectName),
            $"Stop completed for {project.ProjectName}.");

    public async Task<ComposeApplyOutcome?> RemoveAsync(StackProjectViewModel project)
        => await RunOutcomeAsync(
            () => _serviceClient.RemoveComposeProjectAsync(project.ProjectName),
            $"Removed {project.ProjectName}.");

    public void BeginEdit(StackProjectViewModel project)
    {
        _editingProjectName = project.ProjectName;
        ImportProjectName = project.ProjectName;
        ImportFilePath = project.SourcePath ?? string.Empty;
        Message = project.SourcePath is null
            ? "Paste the updated YAML for this project, then import it with the same project name."
            : $"Edit the source file and import it again: {project.SourcePath}";
    }

    private async Task<ComposeApplyOutcome?> RunOutcomeAsync(
        Func<Task<ComposeApplyOutcome>> operation,
        string successMessage)
    {
        ComposeApplyOutcome? outcome = null;
        await RunAsync(async () =>
        {
            outcome = await operation();
            Message = outcome.Success ? successMessage : outcome.Message ?? "The Stack operation was refused.";
            await RefreshAsync();
        });
        return outcome;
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
            _output.Write($"Stacks operation failed: {ex.Message}", ServiceLogLevel.Warning);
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

    private void UpdateProject(string projectName, ComposeReview review)
    {
        var existing = Projects.FirstOrDefault(project =>
            string.Equals(project.ProjectName, projectName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.SetReview(review);
            return;
        }

        Projects.Add(new StackProjectViewModel(new ComposeProjectStatus(
            projectName,
            review.ConfigHash,
            review.Services.Select(service => new ComposeServiceStatus(service.Service, "not applied")).ToList())));
        Projects[^1].SetReview(review);
    }

    private static string? EmptyToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
