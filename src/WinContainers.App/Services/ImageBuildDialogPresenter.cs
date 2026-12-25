using System.Net;
using WinContainers.Core;

namespace WinContainers_App.Services;

public enum ImageBuildDialogStatusKind
{
    Success,
    Error
}

public sealed record ImageBuildDialogStatus(
    ImageBuildDialogStatusKind Kind,
    string Title,
    string Message);

/// <summary>
/// Owns the Build from Dockerfile dialog workflow and display policy (validation, in-flight
/// state, output formatting, and failure classification) without referencing WinUI controls.
/// The page binds presenter state to its controls and wires events.
/// </summary>
public sealed class ImageBuildDialogPresenter
{
    private readonly Func<ImageBuildRequest, Task<ImageBuildResult>> _buildImageAsync;

    public ImageBuildDialogPresenter(Func<ImageBuildRequest, Task<ImageBuildResult>> buildImageAsync)
    {
        _buildImageAsync = buildImageAsync ?? throw new ArgumentNullException(nameof(buildImageAsync));
    }

    public bool IsBuilding { get; private set; }
    public bool CanSubmit => !IsBuilding;
    public string ProgressText { get; private set; } = string.Empty;
    public string? OutputText { get; private set; }
    public ImageBuildDialogStatus? Status { get; private set; }

    public event Action? StateChanged;

    public async Task SubmitAsync(ImageBuildFormInput input, Action? onRequestAccepted = null)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (IsBuilding)
            return;

        var parsed = ImageBuildForm.Parse(input);
        if (!parsed.IsValid)
        {
            Status = new ImageBuildDialogStatus(
                ImageBuildDialogStatusKind.Error,
                "Validation error",
                parsed.Error ?? "Check the image build form.");
            OutputText = null;
            Notify();
            return;
        }

        var request = parsed.Request!;
        onRequestAccepted?.Invoke();
        IsBuilding = true;
        ProgressText = $"Building image {request.Tag}...";
        Status = null;
        OutputText = null;
        Notify();

        try
        {
            var result = await _buildImageAsync(request);
            var displayOutput = ImageBuildPresentation.FormatDialogOutput(result);
            OutputText = string.IsNullOrEmpty(displayOutput) ? "(no output)" : displayOutput;
            Status = result.Success
                ? new ImageBuildDialogStatus(
                    ImageBuildDialogStatusKind.Success,
                    "Build succeeded",
                    $"Built image {result.Tag}.")
                : new ImageBuildDialogStatus(
                    ImageBuildDialogStatusKind.Error,
                    ImageBuildPresentation.FormatDialogErrorTitle(result.FailureKind) ?? "Build failed",
                    ImageBuildPresentation.FormatDialogError(result) ?? "The image build failed.");
        }
        catch (ImageBuildApiException ex)
        {
            var title = ex.StatusCode == HttpStatusCode.BadRequest
                ? "Validation error"
                : ImageBuildFailureKinds.Describe(ex.FailureKind).DialogTitle;
            Status = new ImageBuildDialogStatus(ImageBuildDialogStatusKind.Error, title, ex.Message);
            OutputText = !string.IsNullOrWhiteSpace(ex.Message) && ex.StatusCode != HttpStatusCode.BadRequest
                ? ex.Message
                : null;
        }
        catch (Exception ex)
        {
            Status = new ImageBuildDialogStatus(ImageBuildDialogStatusKind.Error, "Build failed", ex.Message);
            OutputText = null;
        }
        finally
        {
            IsBuilding = false;
            ProgressText = string.Empty;
            Notify();
        }
    }

    private void Notify() => StateChanged?.Invoke();
}
