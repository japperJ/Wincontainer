using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using WinContainers.Core;
using WinContainers_App.Services;

namespace WinContainers.Tests.Unit.ImageBuild;

public sealed class ImageBuildDialogPresenterTests
{
    private const string Secret = "super-secret-value";

    private static ImageBuildFormInput ValidInput(string? buildArguments = null) => new(
        ContextPath: @"C:\src\app",
        Dockerfile: null,
        Tag: "myapp:latest",
        BuildArguments: buildArguments,
        Target: null,
        Labels: null,
        NoCache: false,
        Pull: false);

    private static Func<ImageBuildRequest, CancellationToken, Task<ImageBuildResult>> Failing(Exception exception) =>
        (_, _) => Task.FromException<ImageBuildResult>(exception);

    [Fact]
    public async Task SubmitAsync_ShouldReportFormValidationErrorWithoutCallingService()
    {
        var calls = 0;
        var logger = new RecordingLogger<ImageBuildDialogPresenter>();
        var presenter = new ImageBuildDialogPresenter(
            (_, _) =>
            {
                calls++;
                return Task.FromResult(new ImageBuildResult(true, "myapp:latest", "output", false, 0));
            },
            logger);

        await presenter.SubmitAsync(ValidInput() with { Tag = "" });

        calls.Should().Be(0);
        presenter.IsBuilding.Should().BeFalse();
        presenter.OutputText.Should().BeNull();
        presenter.Status.Should().NotBeNull();
        presenter.Status!.Kind.Should().Be(ImageBuildDialogStatusKind.Error);
        presenter.Status.Title.Should().Be("Validation error");
        presenter.Status.Message.Should().Contain("tag");
        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task SubmitAsync_ShouldMapApiValidationErrorToClearMessage()
    {
        var logger = new RecordingLogger<ImageBuildDialogPresenter>();
        var presenter = new ImageBuildDialogPresenter(
            Failing(new ImageBuildApiException(
                "The Dockerfile must resolve to an existing file.",
                HttpStatusCode.BadRequest,
                failureKind: null)),
            logger);

        await presenter.SubmitAsync(ValidInput($"TOKEN={Secret}"));

        presenter.IsBuilding.Should().BeFalse();
        presenter.ProgressText.Should().BeEmpty();
        presenter.OutputText.Should().BeNull();
        presenter.Status.Should().NotBeNull();
        presenter.Status!.Kind.Should().Be(ImageBuildDialogStatusKind.Error);
        presenter.Status.Title.Should().Be("Validation error");
        presenter.Status.Message.Should().Be("The Dockerfile must resolve to an existing file.");
        presenter.Status.Message.Should().NotContain(Secret);
        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task SubmitAsync_ShouldMapPolicyBlockedApiErrorToGuidanceAndRedactArguments()
    {
        var serverOutput = $"base image denied by policy\nTOKEN={Secret}\nWSLC_E_REGISTRY_BLOCKED_BY_POLICY";
        var logger = new RecordingLogger<ImageBuildDialogPresenter>();
        var presenter = new ImageBuildDialogPresenter(
            Failing(new ImageBuildApiException(
                serverOutput,
                HttpStatusCode.Forbidden,
                ImageBuildFailureKinds.PolicyBlocked)),
            logger);

        await presenter.SubmitAsync(ValidInput($"TOKEN={Secret}"));

        presenter.Status.Should().NotBeNull();
        presenter.Status!.Kind.Should().Be(ImageBuildDialogStatusKind.Error);
        presenter.Status.Title.Should().Be("Blocked by policy");
        presenter.Status.Message.Should().Contain("WSLContainerRegistryAllowlist");
        presenter.Status.Message.Should().Contain("allowlisted base image");
        presenter.Status.Message.Should().NotContain(Secret);
        presenter.OutputText.Should().NotBeNull();
        presenter.OutputText.Should().Contain("WSLC_E_REGISTRY_BLOCKED_BY_POLICY");
        presenter.OutputText.Should().Contain("***");
        presenter.OutputText.Should().NotContain(Secret);
        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task SubmitAsync_ShouldMapUnknownApiFailureToSafeBuildFailure()
    {
        var logger = new RecordingLogger<ImageBuildDialogPresenter>();
        var presenter = new ImageBuildDialogPresenter(
            Failing(new ImageBuildApiException(
                $"server failed with detail {Secret}",
                HttpStatusCode.InternalServerError,
                failureKind: null)),
            logger);

        await presenter.SubmitAsync(ValidInput($"TOKEN={Secret}"));

        presenter.Status.Should().NotBeNull();
        presenter.Status!.Kind.Should().Be(ImageBuildDialogStatusKind.Error);
        presenter.Status.Title.Should().Be("Build failed");
        presenter.Status.Message.Should().Contain("failed");
        presenter.Status.Message.Should().NotContain("server failed with detail");
        presenter.Status.Message.Should().NotContain(Secret);
        presenter.OutputText.Should().NotBeNull();
        presenter.OutputText.Should().Contain("***");
        presenter.OutputText.Should().NotContain(Secret);
        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task SubmitAsync_ShouldMapCancellationToClearMessageWithoutExceptionDetails()
    {
        var logger = new RecordingLogger<ImageBuildDialogPresenter>();
        var presenter = new ImageBuildDialogPresenter(
            Failing(new OperationCanceledException("sensitive cancellation detail")),
            logger);

        await presenter.SubmitAsync(ValidInput());

        presenter.IsBuilding.Should().BeFalse();
        presenter.ProgressText.Should().BeEmpty();
        presenter.OutputText.Should().BeNull();
        presenter.Status.Should().NotBeNull();
        presenter.Status!.Kind.Should().Be(ImageBuildDialogStatusKind.Cancelled);
        presenter.Status.Title.Should().Be("Build cancelled");
        presenter.Status.Message.Should().Contain("cancelled");
        presenter.Status.Message.Should().NotContain("sensitive");
        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Cancel_ShouldCancelInFlightBuildAndReturnToClearCancelledState()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken observedToken = default;
        var logger = new RecordingLogger<ImageBuildDialogPresenter>();
        var presenter = new ImageBuildDialogPresenter(
            async (_, ct) =>
            {
                observedToken = ct;
                started.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return new ImageBuildResult(true, "myapp:latest", "output", false, 0);
            },
            logger);

        var submitTask = presenter.SubmitAsync(ValidInput($"TOKEN={Secret}"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        presenter.IsBuilding.Should().BeTrue();
        presenter.CanSubmit.Should().BeFalse();
        presenter.CanCancel.Should().BeTrue();

        presenter.Cancel();

        presenter.IsCancelling.Should().BeTrue();
        presenter.CanCancel.Should().BeFalse();
        presenter.ProgressText.Should().Contain("Cancelling");

        await submitTask.WaitAsync(TimeSpan.FromSeconds(5));

        observedToken.CanBeCanceled.Should().BeTrue();
        observedToken.IsCancellationRequested.Should().BeTrue();
        presenter.IsBuilding.Should().BeFalse();
        presenter.IsCancelling.Should().BeFalse();
        presenter.CanSubmit.Should().BeTrue();
        presenter.CanCancel.Should().BeFalse();
        presenter.ProgressText.Should().BeEmpty();
        presenter.OutputText.Should().BeNull();
        presenter.Status.Should().NotBeNull();
        presenter.Status!.Kind.Should().Be(ImageBuildDialogStatusKind.Cancelled);
        presenter.Status.Title.Should().Be("Build cancelled");
        presenter.Status.Message.Should().Contain("cancelled");
        presenter.Status.Message.Should().NotContain(Secret);
        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Cancel_ShouldBeNoOpWhenNoBuildIsRunning()
    {
        var notifications = 0;
        var presenter = new ImageBuildDialogPresenter(
            (_, _) => Task.FromResult(new ImageBuildResult(true, "myapp:latest", "output", false, 0)));
        presenter.StateChanged += () => notifications++;

        presenter.Cancel();

        presenter.IsBuilding.Should().BeFalse();
        presenter.IsCancelling.Should().BeFalse();
        presenter.CanCancel.Should().BeFalse();
        presenter.CanSubmit.Should().BeTrue();
        notifications.Should().Be(0);
    }

    [Fact]
    public async Task SubmitAsync_ShouldAllowRetryAfterCancellation()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var presenter = new ImageBuildDialogPresenter(async (request, ct) =>
        {
            calls++;
            if (calls == 1)
            {
                firstStarted.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }

            return new ImageBuildResult(true, request.Tag, "retried output", false, 0);
        });

        var firstSubmit = presenter.SubmitAsync(ValidInput());
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        presenter.Cancel();
        await firstSubmit.WaitAsync(TimeSpan.FromSeconds(5));

        presenter.Status!.Kind.Should().Be(ImageBuildDialogStatusKind.Cancelled);
        presenter.CanSubmit.Should().BeTrue();

        await presenter.SubmitAsync(ValidInput()).WaitAsync(TimeSpan.FromSeconds(5));

        calls.Should().Be(2);
        presenter.IsBuilding.Should().BeFalse();
        presenter.Status.Should().NotBeNull();
        presenter.Status!.Kind.Should().Be(ImageBuildDialogStatusKind.Success);
        presenter.Status.Title.Should().Be("Build succeeded");
        presenter.OutputText.Should().Be("retried output");
    }

    [Fact]
    public async Task SubmitAsync_ShouldMapTaskCancellationWithTimeoutToClearMessage()
    {
        var logger = new RecordingLogger<ImageBuildDialogPresenter>();
        var presenter = new ImageBuildDialogPresenter(
            Failing(new TaskCanceledException(
                "sensitive timeout detail",
                new TimeoutException("sensitive inner timeout detail"))),
            logger);

        await presenter.SubmitAsync(ValidInput());

        presenter.IsBuilding.Should().BeFalse();
        presenter.OutputText.Should().BeNull();
        presenter.Status.Should().NotBeNull();
        presenter.Status!.Kind.Should().Be(ImageBuildDialogStatusKind.Error);
        presenter.Status.Title.Should().Be("Build timed out");
        presenter.Status.Message.Should().Contain("timed out");
        presenter.Status.Message.Should().NotContain("sensitive");
        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task SubmitAsync_ShouldMapHttpRequestFailureToSafeConnectionMessage()
    {
        var logger = new RecordingLogger<ImageBuildDialogPresenter>();
        var presenter = new ImageBuildDialogPresenter(
            Failing(new HttpRequestException("connect to http://internal-host:5000 failed with token=secret")),
            logger);

        await presenter.SubmitAsync(ValidInput());

        presenter.IsBuilding.Should().BeFalse();
        presenter.OutputText.Should().BeNull();
        presenter.Status.Should().NotBeNull();
        presenter.Status!.Kind.Should().Be(ImageBuildDialogStatusKind.Error);
        presenter.Status.Title.Should().Be("Connection error");
        presenter.Status.Message.Should().Contain("Wincontainer service");
        presenter.Status.Message.Should().NotContain("internal-host");
        presenter.Status.Message.Should().NotContain("token=secret");
        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task SubmitAsync_ShouldLogRedactedUnexpectedFailureAndShowSafeMessage()
    {
        var logger = new RecordingLogger<ImageBuildDialogPresenter>();
        var exception = new InvalidOperationException($"boom {Secret} at C:\\internal\\path");
        var presenter = new ImageBuildDialogPresenter(Failing(exception), logger);

        await presenter.SubmitAsync(ValidInput($"TOKEN={Secret}"));

        presenter.IsBuilding.Should().BeFalse();
        presenter.ProgressText.Should().BeEmpty();
        presenter.OutputText.Should().BeNull();
        presenter.Status.Should().NotBeNull();
        presenter.Status!.Kind.Should().Be(ImageBuildDialogStatusKind.Error);
        presenter.Status.Title.Should().Be("Build failed");
        presenter.Status.Message.Should().Contain("logs");
        presenter.Status.Message.Should().NotContain("boom");
        presenter.Status.Message.Should().NotContain("internal");
        presenter.Status.Message.Should().NotContain(Secret);

        logger.Entries.Should().ContainSingle();
        var entry = logger.Entries[0];
        entry.Level.Should().Be(LogLevel.Error);
        entry.Message.Should().Contain("myapp:latest");
        entry.Message.Should().Contain(nameof(InvalidOperationException));
        entry.Message.Should().Contain("***");
        entry.Message.Should().NotContain(Secret);
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
