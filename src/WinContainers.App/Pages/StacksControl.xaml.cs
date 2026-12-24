using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinContainers.Core.Compose;
using WinContainers_App.Models;
using WinContainers_App.ViewModels;

namespace WinContainers_App.Pages;

public sealed partial class StacksControl : UserControl
{
    private readonly StacksViewModel _viewModel;
    private readonly ContainersViewModel _containersViewModel;

    public StacksControl()
    {
        InitializeComponent();
        _viewModel = ViewModelLocator.StacksViewModel;
        _containersViewModel = ViewModelLocator.ContainersViewModel;
        DataContext = _viewModel;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _containersViewModel.PropertyChanged += ContainersViewModel_PropertyChanged;
        await _viewModel.RefreshAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
        => _containersViewModel.PropertyChanged -= ContainersViewModel_PropertyChanged;

    private async void ContainersViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ContainersViewModel.LastRefreshText))
            await _viewModel.RefreshAsync();
    }

    private async void ImportYaml_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
            return;
        using var guard = new ButtonGuard(button);
        await _viewModel.ImportAsync();
    }

    private void EditProject_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: StackProjectViewModel project })
            return;

        _viewModel.BeginEdit(project);
    }

    private async void Up_Click(object sender, RoutedEventArgs e)
        => await ReviewAndApplyAsync(sender, ComposeOperation.Up);

    private async void Restart_Click(object sender, RoutedEventArgs e)
        => await ReviewAndApplyAsync(sender, ComposeOperation.Restart);

    private async void Down_Click(object sender, RoutedEventArgs e)
        => await ReviewAndApplyAsync(sender, ComposeOperation.Down);

    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: StackProjectViewModel project } button)
            return;
        using var guard = new ButtonGuard(button);
        if (!await ConfirmAsync($"Stop {project.ProjectName}?", "This stops all Project-Owned containers.", "Stop"))
            return;
        await _viewModel.StopAsync(project);
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: StackProjectViewModel project } button)
            return;
        using var guard = new ButtonGuard(button);
        if (!await ConfirmAsync($"Remove {project.ProjectName}?", "This removes only Project-Owned resources and forgets the saved project.", "Remove"))
            return;
        await _viewModel.RemoveAsync(project);
    }

    private async Task ReviewAndApplyAsync(object sender, ComposeOperation operation)
    {
        if (sender is not Button { DataContext: StackProjectViewModel project } button)
            return;
        using var guard = new ButtonGuard(button);
        var review = await _viewModel.ReviewAsync(project);
        if (review is null || string.IsNullOrWhiteSpace(project.ReviewToken)
            || review.HasBlockers || review.Plan?.CanApply == false)
            return;

        var result = await new ContentDialog
        {
            Title = $"Review {operation} for {project.ProjectName}",
            Content = BuildReviewContent(review),
            PrimaryButtonText = "Apply reviewed plan",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        }.ShowAsync();
        if (result == ContentDialogResult.Primary)
            await _viewModel.ApplyReviewedAsync(project, operation);
    }

    private async Task<bool> ConfirmAsync(string title, string message, string action)
    {
        var result = await new ContentDialog
        {
            Title = title,
            Content = message,
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        }.ShowAsync();
        return result == ContentDialogResult.Primary;
    }

    private static object BuildReviewContent(ComposeReview review)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock
        {
            Text = $"{review.Services.Count} service(s) · {review.Rows.Count} review row(s)",
            TextWrapping = TextWrapping.Wrap
        });
        foreach (var row in review.Rows.Where(row => row.Outcome != ComposeReviewOutcome.Supported))
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"{row.Service}: {row.Setting} — {row.Outcome}: {row.Message}",
                TextWrapping = TextWrapping.Wrap
            });
        }
        return panel;
    }

    private sealed class ButtonGuard : IDisposable
    {
        private readonly Button _button;
        private readonly object? _content;

        public ButtonGuard(Button button)
        {
            _button = button;
            _content = button.Content;
            button.Content = "Working…";
            button.IsEnabled = false;
        }

        public void Dispose()
        {
            _button.Content = _content;
            _button.IsEnabled = true;
        }
    }
}
