using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using WinContainers.Core.Compose;

namespace WinContainers_App.Models;

public sealed class StackServiceStatusViewModel : ObservableObject
{
    private string _state;
    private string? _containerId;
    private string? _containerName;

    public StackServiceStatusViewModel(ComposeServiceStatus status)
    {
        Service = status.Service;
        _state = status.State;
        _containerId = status.ContainerId;
        _containerName = status.ContainerName;
    }

    public string Service { get; }
    public string State => _state;
    public string? ContainerId => _containerId;
    public string? ContainerName => _containerName;

    public void Update(ComposeServiceStatus status)
    {
        SetProperty(ref _state, status.State, nameof(State));
        SetProperty(ref _containerId, status.ContainerId, nameof(ContainerId));
        SetProperty(ref _containerName, status.ContainerName, nameof(ContainerName));
    }
}

public sealed class StackProjectViewModel : ObservableObject
{
    private string? _reviewToken;
    private ComposeReview? _review;
    private string _profiles = string.Empty;

    public StackProjectViewModel(ComposeProjectStatus status)
    {
        ProjectName = status.ProjectName;
        SourcePath = status.SourcePath;
        Services = new ObservableCollection<StackServiceStatusViewModel>(
            status.Services.Select(service => new StackServiceStatusViewModel(service)));
    }

    public string ProjectName { get; }
    public string? SourcePath { get; private set; }
    public string Profiles
    {
        get => _profiles;
        set => SetProperty(ref _profiles, value);
    }
    public ObservableCollection<StackServiceStatusViewModel> Services { get; }
    public ComposeReview? Review => _review;
    public string? ReviewToken => _reviewToken;
    public string ServiceSummary => Services.Count == 0
        ? "No services"
        : string.Join(" · ", Services.Select(service => $"{service.Service}: {service.State}"));

    public IReadOnlyList<string> SelectedProfiles() =>
        ComposeProfiles.NormalizeSelection(
            Profiles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    public void Update(ComposeProjectStatus status)
    {
        SourcePath = status.SourcePath;
        OnPropertyChanged(nameof(SourcePath));
        foreach (var existing in Services.ToList())
        {
            var updated = status.Services.FirstOrDefault(service =>
                string.Equals(service.Service, existing.Service, StringComparison.Ordinal));
            if (updated is null)
                Services.Remove(existing);
            else
                existing.Update(updated);
        }

        foreach (var added in status.Services.Where(service =>
                     Services.All(existing => !string.Equals(existing.Service, service.Service, StringComparison.Ordinal))))
        {
            Services.Add(new StackServiceStatusViewModel(added));
        }
        OnPropertyChanged(nameof(ServiceSummary));
    }

    public void SetReview(ComposeReview review)
    {
        _review = review;
        _reviewToken = review.ReviewToken;
        OnPropertyChanged(nameof(Review));
        OnPropertyChanged(nameof(ReviewToken));
    }

    public void ClearReview()
    {
        _review = null;
        _reviewToken = null;
        OnPropertyChanged(nameof(Review));
        OnPropertyChanged(nameof(ReviewToken));
    }
}
