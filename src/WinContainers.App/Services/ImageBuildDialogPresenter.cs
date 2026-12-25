using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WinContainers.Core;
using WinContainers.Runtime;

namespace WinContainers_App.Services;

public enum ImageBuildDialogStatusKind
{
    Success,
    Error,
    Cancelled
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
    private readonly Func<ImageBuildRequest, CancellationToken, Task<ImageBuildResult>> _buildImageAsync;
    private readonly ILogger<ImageBuildDialogPresenter> _logger;
    private CancellationTokenSource? _buildCancellation;

    public ImageBuildDialogPresenter(
        Func<ImageBuildRequest, CancellationToken, Task<ImageBuildResult>> buildImageAsync,
        ILogger<ImageBuildDialogPresenter>? logger = null)
    {
        _buildImageAsync = buildImageAsync ?? throw new ArgumentNullException(nameof(buildImageAsync));
        _logger = logger ?? NullLogger<ImageBuildDialogPresenter>.Instance;
    }

    public bool IsBuilding { get; private set; }
    public bool IsCancelling { get; private set; }
    public bool CanSubmit => !IsBuilding;
    public bool CanCancel => IsBuilding && !IsCancelling;
    public string ProgressText { get; private set; } = string.Empty;
    public string? OutputText { get; private set; }
    public ImageBuildDialogStatus? Status { get; private set; }

    public event Action? StateChanged;

    public void Cancel()
    {
        var cancellation = _buildCancellation;
        if (!IsBuilding || IsCancelling || cancellation is null)
            return;

        IsCancelling = true;
        ProgressText = "Cancelling image build...";
        Notify();
        cancellation.Cancel();
    }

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
        using var cancellation = new CancellationTokenSource();
        _buildCancellation = cancellation;
        IsBuilding = true;
        IsCancelling = false;
        ProgressText = $"Building image {request.Tag}...";
        Status = null;
        OutputText = null;
        Notify();

        try
        {
            var result = await _buildImageAsync(request, cancellation.Token);
            var displayOutput = ImageBuildService.RedactBuildArgumentValues(
                ImageBuildPresentation.FormatDialogOutput(result),
                request.BuildArgs);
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
            ApplyApiFailure(ex, request);
        }
        catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException)
        {
            SetFailure(
                "Build timed out",
                "The image build request timed out before the service responded.");
        }
        catch (OperationCanceledException)
        {
            SetFailure(
                "Build cancelled",
                "The image build was cancelled before it completed.",
                ImageBuildDialogStatusKind.Cancelled);
        }
        catch (HttpRequestException)
        {
            SetFailure(
                "Connection error",
                "Could not reach the Wincontainer service or read its response. Check that the service is running and try again.");
        }
        catch (Exception ex)
        {
            LogUnexpectedFailure(ex, request);
            SetFailure(
                "Build failed",
                "An unexpected error occurred while building the image. Check the logs for details.");
        }
        finally
        {
            _buildCancellation = null;
            IsBuilding = false;
            IsCancelling = false;
            ProgressText = string.Empty;
            Notify();
        }
    }

    private void ApplyApiFailure(ImageBuildApiException exception, ImageBuildRequest request)
    {
        var message = ImageBuildService.RedactBuildArgumentValues(exception.Message, request.BuildArgs);
        if (exception.StatusCode == HttpStatusCode.BadRequest)
        {
            SetFailure(
                "Validation error",
                string.IsNullOrWhiteSpace(message)
                    ? "Check the image build request and try again."
                    : message);
            return;
        }

        var descriptor = ImageBuildPresentation.DescribeFailure(exception.FailureKind);
        var statusMessage = !string.IsNullOrEmpty(descriptor.Guidance)
            ? descriptor.Guidance
            : string.IsNullOrWhiteSpace(message)
                ? "The image build request failed."
                : "The image build request failed. See the output below for details.";
        SetFailure(descriptor.DialogTitle, statusMessage);
        OutputText = string.IsNullOrWhiteSpace(message) ? null : message;
    }

    private void SetFailure(
        string title,
        string message,
        ImageBuildDialogStatusKind kind = ImageBuildDialogStatusKind.Error)
    {
        Status = new ImageBuildDialogStatus(kind, title, message);
        OutputText = null;
    }

    private void LogUnexpectedFailure(Exception exception, ImageBuildRequest request)
    {
        var detail = ImageBuildService.RedactBuildArgumentValues(exception.ToString(), request.BuildArgs);
        _logger.LogError(
            "Unexpected image build dialog failure for tag {Tag}: {Detail}",
            request.Tag,
            detail);
    }

    private void Notify() => StateChanged?.Invoke();
}
