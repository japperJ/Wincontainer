using System.Net;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;
using WinContainers.Core;
using WinContainers.Runtime.Models;
using WinContainers_App.Services;
using WinContainers_App.ViewModels;

namespace WinContainers_App.Pages;

public sealed partial class ImagesPage : Page
{
    private readonly ImagesViewModel _viewModel;
    private static readonly SemaphoreSlim _dialogSemaphore = new(1, 1);

    public ImagesViewModel ViewModel => _viewModel;

    public ImagesPage()
    {
        InitializeComponent();
        _viewModel = ViewModelLocator.ImagesViewModel;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.LoadImagesAsync();
        _viewModel.StartPolling();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _viewModel.StopPolling();
    }

    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        await _dialogSemaphore.WaitAsync();
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            _dialogSemaphore.Release();
        }
    }

    private async void ImageListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ImageEntryData image)
            await _viewModel.LoadImageDetailAsync(image);
    }

    private void BackToImageList_Click(object sender, RoutedEventArgs e)
        => _viewModel.CloseDetail();

    private async void DeleteImageFromList_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not ImageEntryData image) return;

        if (image.InUse)
        {
            var warnDlg = new ContentDialog
            {
                Title = "Image in use",
                Content = $"'{image.FullTag}' is currently used by one or more containers. Stop and remove those containers first.",
                CloseButtonText = "OK",
                XamlRoot = XamlRoot
            };
            await ShowDialogAsync(warnDlg);
            return;
        }

        var dlg = new ContentDialog
        {
            Title = "Delete image",
            Content = $"Remove image '{image.FullTag}'?",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        var result = await ShowDialogAsync(dlg);
        if (result == ContentDialogResult.Primary)
        {
            try
            {
                await _viewModel.DeleteImageAsync(image);
            }
            catch (Exception ex)
            {
                var errDlg = new ContentDialog
                {
                    Title = "Delete failed",
                    Content = ex.Message,
                    CloseButtonText = "OK",
                    XamlRoot = XamlRoot
                };
                await ShowDialogAsync(errDlg);
            }
        }
    }

    private async void DeleteSelectedImage_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedImage is not null)
        {
            var dlg = new ContentDialog
            {
                Title = "Delete image",
                Content = $"Remove image '{_viewModel.SelectedImage.FullTag}'?",
                PrimaryButtonText = "Delete",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot
            };

            var result = await ShowDialogAsync(dlg);
            if (result == ContentDialogResult.Primary)
            {
                try
                {
                    await _viewModel.DeleteImageAsync(_viewModel.SelectedImage);
                }
                catch (Exception ex)
                {
                    var errDlg = new ContentDialog
                    {
                        Title = "Delete failed",
                        Content = ex.Message,
                        CloseButtonText = "OK",
                        XamlRoot = XamlRoot
                    };
                    await ShowDialogAsync(errDlg);
                }
            }
        }
    }

    private async void UpdateImageFromList_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not ImageEntryData image) return;

        var dlg = new ContentDialog
        {
            Title = "Update image",
            Content = $"Pull the latest version of '{image.FullTag}'? Containers using this image may need to be recreated to use the new version.",
            PrimaryButtonText = "Update",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await ShowDialogAsync(dlg) != ContentDialogResult.Primary) return;

        try
        {
            await _viewModel.UpdateImageAsync(image);

            if (image.InUse)
            {
                var recreateDlg = new ContentDialog
                {
                    Title = "Recreate containers?",
                    Content = $"'{image.FullTag}' has been updated. It is used by running containers. Recreate them now? Stopped containers will be recreated too. The original name, ports, and volume mounts are preserved.",
                    PrimaryButtonText = "Recreate",
                    CloseButtonText = "Later",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = XamlRoot
                };

                if (await ShowDialogAsync(recreateDlg) == ContentDialogResult.Primary)
                    await _viewModel.RecreateContainersForImageAsync(image);
            }
        }
        catch (Exception ex)
        {
            var errDlg = new ContentDialog
            {
                Title = "Update failed",
                Content = ex.Message,
                CloseButtonText = "OK",
                XamlRoot = XamlRoot
            };
            await ShowDialogAsync(errDlg);
        }
    }

    private async void UpdateSelectedImage_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedImage is null) return;

        var dlg = new ContentDialog
        {
            Title = "Update image",
            Content = $"Pull the latest version of '{_viewModel.SelectedImage.FullTag}'? Containers using this image may need to be recreated to use the new version.",
            PrimaryButtonText = "Update",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await ShowDialogAsync(dlg) != ContentDialogResult.Primary) return;

        try
        {
            await _viewModel.UpdateImageAsync(_viewModel.SelectedImage);

            if (_viewModel.SelectedImage.InUse)
            {
                var recreateDlg = new ContentDialog
                {
                    Title = "Recreate containers?",
                    Content = $"'{_viewModel.SelectedImage.FullTag}' has been updated. It is used by running containers. Recreate them now? Stopped containers will be recreated too. The original name, ports, and volume mounts are preserved.",
                    PrimaryButtonText = "Recreate",
                    CloseButtonText = "Later",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = XamlRoot
                };

                if (await ShowDialogAsync(recreateDlg) == ContentDialogResult.Primary)
                    await _viewModel.RecreateContainersForImageAsync(_viewModel.SelectedImage);
            }
        }
        catch (Exception ex)
        {
            var errDlg = new ContentDialog
            {
                Title = "Update failed",
                Content = ex.Message,
                CloseButtonText = "OK",
                XamlRoot = XamlRoot
            };
            await ShowDialogAsync(errDlg);
        }
    }

    private async void BuildFromDockerfile_Click(object sender, RoutedEventArgs e)
        => await ShowBuildFromDockerfileDialogAsync();

    private async Task ShowBuildFromDockerfileDialogAsync()
    {
        var contextBox = new TextBox
        {
            Header = "Build Context",
            PlaceholderText = "Choose a build context folder...",
            IsReadOnly = true
        };
        AutomationProperties.SetName(contextBox, "Build Context");

        var browseButton = new Button
        {
            Content = "Browse...",
            VerticalAlignment = VerticalAlignment.Bottom
        };
        AutomationProperties.SetName(browseButton, "Browse for build context folder");

        var contextGrid = new Grid { ColumnSpacing = 8 };
        contextGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        contextGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        contextGrid.Children.Add(contextBox);
        Grid.SetColumn(browseButton, 1);
        contextGrid.Children.Add(browseButton);

        var dockerfileBox = new TextBox
        {
            Header = "Dockerfile path (optional)",
            PlaceholderText = "Dockerfile (relative to build context)"
        };

        var tagBox = new TextBox
        {
            Header = "Image tag",
            PlaceholderText = "e.g. my-app:latest"
        };

        var buildArgumentsBox = new TextBox
        {
            Header = "Build Arguments (KEY=VALUE per line, masked)",
            PlaceholderText = "KEY=VALUE",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 76,
            IsSpellCheckEnabled = false
        };
        AutomationProperties.SetName(buildArgumentsBox, "Build Arguments");
        var buildArgumentsInput = new MaskedMultilineInput(buildArgumentsBox);
        var buildArgumentsHint = new TextBlock
        {
            Text = "Values are masked and cleared after the build is submitted.",
            Foreground = (SolidColorBrush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.Wrap
        };

        var targetBox = new TextBox
        {
            Header = "Target (optional)",
            PlaceholderText = "e.g. runtime"
        };

        var labelsBox = new TextBox
        {
            Header = "Labels (KEY=VALUE per line)",
            PlaceholderText = "org.example.label=value",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 64,
            IsSpellCheckEnabled = false
        };

        var noCacheCheckBox = new CheckBox { Content = "No cache" };
        var pullCheckBox = new CheckBox { Content = "Pull base image" };
        var checkboxPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        checkboxPanel.Children.Add(noCacheCheckBox);
        checkboxPanel.Children.Add(pullCheckBox);

        var statusBar = new InfoBar
        {
            IsOpen = false,
            IsClosable = false
        };

        var progressBar = new ProgressBar
        {
            IsIndeterminate = true,
            Visibility = Visibility.Collapsed
        };

        var progressText = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            Foreground = (SolidColorBrush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        };

        var outputBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas"),
            IsSpellCheckEnabled = false
        };
        AutomationProperties.SetName(outputBox, "Build output");

        var outputScroll = new ScrollViewer
        {
            MaxHeight = 240,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Visibility = Visibility.Collapsed,
            Content = outputBox
        };

        var form = new StackPanel { Spacing = 8, Width = 520 };
        form.Children.Add(contextGrid);
        form.Children.Add(dockerfileBox);
        form.Children.Add(tagBox);
        form.Children.Add(buildArgumentsBox);
        form.Children.Add(buildArgumentsHint);
        form.Children.Add(targetBox);
        form.Children.Add(labelsBox);
        form.Children.Add(checkboxPanel);
        form.Children.Add(progressBar);
        form.Children.Add(progressText);
        form.Children.Add(statusBar);
        form.Children.Add(outputScroll);

        var dialog = new ContentDialog
        {
            Title = "Build from Dockerfile",
            PrimaryButtonText = "Build",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            Content = new ScrollViewer
            {
                MaxHeight = 620,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = form
            }
        };

        var isBuilding = false;
        dialog.Closing += (_, args) =>
        {
            if (isBuilding)
                args.Cancel = true;
        };

        browseButton.Click += async (_, _) =>
        {
            var picker = new FolderPicker();
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
            picker.FileTypeFilter.Add("*");
            var hwnd = WindowNative.GetWindowHandle(MainWindow.Instance);
            InitializeWithWindow.Initialize(picker, hwnd);
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                contextBox.Text = folder.Path;
                statusBar.IsOpen = false;
            }
        };

        var inputControls = new Control[]
        {
            contextBox,
            browseButton,
            dockerfileBox,
            tagBox,
            buildArgumentsBox,
            targetBox,
            labelsBox,
            noCacheCheckBox,
            pullCheckBox
        };

        void ShowStatus(InfoBarSeverity severity, string title, string message)
        {
            statusBar.Severity = severity;
            statusBar.Title = title;
            statusBar.Message = message;
            statusBar.IsOpen = true;
        }

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (isBuilding)
                return;

            var parsed = ImageBuildForm.Parse(new ImageBuildFormInput(
                ContextPath: contextBox.Text,
                Dockerfile: dockerfileBox.Text,
                Tag: tagBox.Text,
                BuildArguments: buildArgumentsInput.ActualText,
                Target: targetBox.Text,
                Labels: labelsBox.Text,
                NoCache: noCacheCheckBox.IsChecked == true,
                Pull: pullCheckBox.IsChecked == true));
            if (!parsed.IsValid)
            {
                ShowStatus(
                    InfoBarSeverity.Error,
                    "Validation error",
                    parsed.Error ?? "Check the image build form.");
                return;
            }

            var request = parsed.Request!;
            buildArgumentsInput.Clear();
            isBuilding = true;
            dialog.IsPrimaryButtonEnabled = false;
            foreach (var control in inputControls)
                control.IsEnabled = false;
            statusBar.IsOpen = false;
            outputScroll.Visibility = Visibility.Collapsed;
            outputBox.Text = string.Empty;
            progressBar.Visibility = Visibility.Visible;
            progressText.Text = $"Building image {request.Tag}...";
            progressText.Visibility = Visibility.Visible;

            try
            {
                var result = await _viewModel.BuildImageAsync(request);
                var displayOutput = ImageBuildForm.FormatDialogOutput(result);
                outputBox.Text = string.IsNullOrEmpty(displayOutput) ? "(no output)" : displayOutput;
                outputScroll.Visibility = Visibility.Visible;
                if (result.Success)
                {
                    ShowStatus(InfoBarSeverity.Success, "Build succeeded", $"Built image {result.Tag}.");
                }
                else
                {
                    ShowStatus(
                        InfoBarSeverity.Error,
                        ImageBuildForm.FormatDialogErrorTitle(result.FailureKind) ?? "Build failed",
                        ImageBuildForm.FormatDialogError(result) ?? "The image build failed.");
                }
            }
            catch (ImageBuildApiException ex)
            {
                var title = ex.IsPolicyBlocked
                    ? "Blocked by policy"
                    : ex.StatusCode == HttpStatusCode.BadRequest
                        ? "Validation error"
                        : ImageBuildForm.FormatDialogErrorTitle(ex.FailureKind) ?? "Build failed";
                ShowStatus(InfoBarSeverity.Error, title, ex.Message);
                if (!string.IsNullOrWhiteSpace(ex.Message) && ex.StatusCode != HttpStatusCode.BadRequest)
                {
                    outputBox.Text = ex.Message;
                    outputScroll.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                ShowStatus(InfoBarSeverity.Error, "Build failed", ex.Message);
            }
            finally
            {
                isBuilding = false;
                dialog.IsPrimaryButtonEnabled = true;
                foreach (var control in inputControls)
                    control.IsEnabled = true;
                progressBar.Visibility = Visibility.Collapsed;
                progressText.Visibility = Visibility.Collapsed;
            }
        };

        await ShowDialogAsync(dialog);
    }

    private async void RefreshImages_Click(object sender, RoutedEventArgs e)
        => await _viewModel.LoadImagesAsync();
}
