using Windows.Storage.Pickers;
using WinRT.Interop;
using WinContainers_App.Services;

namespace WinContainers_App.Pages;

public sealed partial class ImageBuildDialog : ContentDialog
{
    private readonly ImageBuildDialogPresenter _presenter;
    private readonly MaskedMultilineInput _buildArgumentsInput;

    public ImageBuildDialogState State { get; }

    public ImageBuildDialog(ImageBuildDialogPresenter presenter)
    {
        _presenter = presenter ?? throw new ArgumentNullException(nameof(presenter));
        State = new ImageBuildDialogState(presenter);
        InitializeComponent();
        _buildArgumentsInput = new MaskedMultilineInput(BuildArgumentsBox);
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
        => args.Cancel = State.IsBuilding;

    private void OnCancelClick(object sender, RoutedEventArgs e)
        => _presenter.Cancel();

    private async void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker();
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
            picker.FileTypeFilter.Add("*");
            var hwnd = WindowNative.GetWindowHandle(MainWindow.Instance);
            InitializeWithWindow.Initialize(picker, hwnd);
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                State.ContextPath = folder.Path;
                State.DismissStatus();
            }
        }
        catch (Exception ex)
        {
            State.ShowError("Folder selection failed", "Could not open the folder picker. Try again.");
            ReportBuildDialogFailure("Could not open the folder picker.", ex);
        }
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        try
        {
            args.Cancel = true;
            if (!State.CanSubmit)
                return;

            var input = State.ToFormInput(_buildArgumentsInput.ActualText);
            await _presenter.SubmitAsync(input, onRequestAccepted: () => _buildArgumentsInput.Clear());
        }
        catch (Exception ex)
        {
            State.ShowError("Build failed", "Could not start the image build. Try again.");
            ReportBuildDialogFailure("Could not start the image build.", ex);
        }
    }

    internal static void ReportBuildDialogFailure(string message, Exception exception)
        => OutputService.Instance.Write($"{message} ({exception.GetType().Name})", WinContainers_App.Services.LogLevel.Error);
}
