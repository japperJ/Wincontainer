using System.ComponentModel;
using FluentAssertions;
using WinContainers.Core;
using WinContainers_App.Services;

namespace WinContainers.Tests.Unit.ImageBuild;

public sealed class ImageBuildDialogStateTests
{
    private static ImageBuildDialogPresenter CreatePresenter(
        Func<ImageBuildRequest, CancellationToken, Task<ImageBuildResult>>? buildImageAsync = null) =>
        new(buildImageAsync ?? ((request, _) =>
            Task.FromResult(new ImageBuildResult(true, request.Tag, "output", false, 0))));

    private static ImageBuildFormInput ValidInput() => new(
        ContextPath: @"C:\src\app",
        Dockerfile: null,
        Tag: "myapp:latest",
        BuildArguments: null,
        Target: null,
        Labels: null,
        NoCache: false,
        Pull: false);

    [Fact]
    public void InitialState_ShouldExposeCleanFormAndEmptyDerivedState()
    {
        var state = new ImageBuildDialogState(CreatePresenter());

        state.ContextPath.Should().BeEmpty();
        state.Dockerfile.Should().BeEmpty();
        state.Tag.Should().BeEmpty();
        state.Target.Should().BeEmpty();
        state.Labels.Should().BeEmpty();
        state.NoCache.Should().BeFalse();
        state.Pull.Should().BeFalse();

        state.CanSubmit.Should().BeTrue();
        state.CanCancel.Should().BeFalse();
        state.IsBuilding.Should().BeFalse();
        state.ProgressText.Should().BeEmpty();
        state.OutputText.Should().BeEmpty();
        state.HasOutput.Should().BeFalse();
        state.IsStatusOpen.Should().BeFalse();
        state.StatusKind.Should().BeNull();
        state.StatusTitle.Should().BeEmpty();
        state.StatusMessage.Should().BeEmpty();
    }

    [Fact]
    public void ToFormInput_ShouldAssembleBoundFormValuesAndBuildArguments()
    {
        var state = new ImageBuildDialogState(CreatePresenter())
        {
            ContextPath = @"C:\src\app",
            Dockerfile = "docker/Dockerfile.dev",
            Tag = "myapp:latest",
            Target = "runtime",
            Labels = "org.example.label=value",
            NoCache = true,
            Pull = true
        };

        var input = state.ToFormInput("TOKEN=secret");

        input.Should().Be(new ImageBuildFormInput(
            ContextPath: @"C:\src\app",
            Dockerfile: "docker/Dockerfile.dev",
            Tag: "myapp:latest",
            BuildArguments: "TOKEN=secret",
            Target: "runtime",
            Labels: "org.example.label=value",
            NoCache: true,
            Pull: true));
    }

    [Fact]
    public void FormProperties_ShouldRaisePropertyChangedAndNotExposeBuildArgumentsStorage()
    {
        var state = new ImageBuildDialogState(CreatePresenter());
        var notifications = new List<string?>();
        ((INotifyPropertyChanged)state).PropertyChanged += (_, args) => notifications.Add(args.PropertyName);

        state.ContextPath = @"C:\src\app";
        state.Dockerfile = "Dockerfile";
        state.Tag = "myapp:latest";
        state.Target = "runtime";
        state.Labels = "a=b";
        state.NoCache = true;
        state.Pull = true;
        state.Tag = "myapp:latest";

        notifications.Should().Contain(new[]
        {
            nameof(ImageBuildDialogState.ContextPath),
            nameof(ImageBuildDialogState.Dockerfile),
            nameof(ImageBuildDialogState.Tag),
            nameof(ImageBuildDialogState.Target),
            nameof(ImageBuildDialogState.Labels),
            nameof(ImageBuildDialogState.NoCache),
            nameof(ImageBuildDialogState.Pull)
        });
        notifications.Count(name => name == nameof(ImageBuildDialogState.Tag)).Should().Be(1);

        typeof(ImageBuildDialogState).GetProperties()
            .Select(property => property.Name)
            .Should()
            .NotContain(name => name.Contains("BuildArg", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task State_ShouldMirrorPresenterBuildingAndSuccessState()
    {
        var completion = new TaskCompletionSource<ImageBuildResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var presenter = CreatePresenter((_, _) => completion.Task);
        var state = new ImageBuildDialogState(presenter);
        var notifications = new List<string?>();
        ((INotifyPropertyChanged)state).PropertyChanged += (_, args) => notifications.Add(args.PropertyName);

        var submit = presenter.SubmitAsync(ValidInput());

        state.IsBuilding.Should().BeTrue();
        state.CanSubmit.Should().BeFalse();
        state.CanCancel.Should().BeTrue();
        state.ProgressText.Should().Be("Building image myapp:latest...");
        state.OutputText.Should().BeEmpty();
        state.HasOutput.Should().BeFalse();
        state.IsStatusOpen.Should().BeFalse();
        notifications.Should().Contain(new[]
        {
            nameof(ImageBuildDialogState.IsBuilding),
            nameof(ImageBuildDialogState.CanSubmit),
            nameof(ImageBuildDialogState.CanCancel),
            nameof(ImageBuildDialogState.ProgressText)
        });

        completion.SetResult(new ImageBuildResult(true, "myapp:latest", "step 1\nstep 2", false, 0));
        await submit;

        state.IsBuilding.Should().BeFalse();
        state.CanSubmit.Should().BeTrue();
        state.CanCancel.Should().BeFalse();
        state.ProgressText.Should().BeEmpty();
        state.OutputText.Should().Be("step 1\nstep 2");
        state.HasOutput.Should().BeTrue();
        state.IsStatusOpen.Should().BeTrue();
        state.StatusKind.Should().Be(ImageBuildDialogStatusKind.Success);
        state.StatusTitle.Should().Be("Build succeeded");
        state.StatusMessage.Should().Be("Built image myapp:latest.");
        notifications.Should().Contain(new[]
        {
            nameof(ImageBuildDialogState.OutputText),
            nameof(ImageBuildDialogState.HasOutput),
            nameof(ImageBuildDialogState.IsStatusOpen),
            nameof(ImageBuildDialogState.StatusKind),
            nameof(ImageBuildDialogState.StatusTitle),
            nameof(ImageBuildDialogState.StatusMessage)
        });
    }

    [Fact]
    public async Task State_ShouldMirrorValidationErrorAndClearStatusOnNextBuild()
    {
        var completion = new TaskCompletionSource<ImageBuildResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var presenter = CreatePresenter((request, _) =>
            request.Tag == "myapp:latest" ? completion.Task : Task.FromResult(new ImageBuildResult(true, request.Tag, "ok", false, 0)));
        var state = new ImageBuildDialogState(presenter);

        await presenter.SubmitAsync(ValidInput() with { Tag = "" });

        state.IsBuilding.Should().BeFalse();
        state.CanSubmit.Should().BeTrue();
        state.IsStatusOpen.Should().BeTrue();
        state.StatusKind.Should().Be(ImageBuildDialogStatusKind.Error);
        state.StatusTitle.Should().Be("Validation error");
        state.StatusMessage.Should().Contain("tag");
        state.HasOutput.Should().BeFalse();

        var submit = presenter.SubmitAsync(ValidInput());

        state.IsStatusOpen.Should().BeFalse();
        state.StatusKind.Should().BeNull();
        state.StatusTitle.Should().BeEmpty();
        state.StatusMessage.Should().BeEmpty();

        completion.SetResult(new ImageBuildResult(true, "myapp:latest", "ok", false, 0));
        await submit;
    }

    [Fact]
    public async Task State_ShouldShowLocalErrorAndDismissItUntilPresenterStateChanges()
    {
        var completion = new TaskCompletionSource<ImageBuildResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var presenter = CreatePresenter((_, _) => completion.Task);
        var state = new ImageBuildDialogState(presenter);
        var notifications = new List<string?>();
        ((INotifyPropertyChanged)state).PropertyChanged += (_, args) => notifications.Add(args.PropertyName);

        state.ShowError("Folder selection failed", "Could not open the folder picker. Try again.");

        state.IsStatusOpen.Should().BeTrue();
        state.StatusKind.Should().Be(ImageBuildDialogStatusKind.Error);
        state.StatusTitle.Should().Be("Folder selection failed");
        state.StatusMessage.Should().Be("Could not open the folder picker. Try again.");
        notifications.Should().Contain(new[]
        {
            nameof(ImageBuildDialogState.IsStatusOpen),
            nameof(ImageBuildDialogState.StatusKind),
            nameof(ImageBuildDialogState.StatusTitle),
            nameof(ImageBuildDialogState.StatusMessage)
        });

        state.DismissStatus();

        state.IsStatusOpen.Should().BeFalse();
        state.StatusTitle.Should().Be("Folder selection failed");

        state.ShowError("Build failed", "Could not start the image build. Try again.");
        var submit = presenter.SubmitAsync(ValidInput());

        state.IsStatusOpen.Should().BeFalse();
        state.StatusKind.Should().BeNull();
        state.StatusTitle.Should().BeEmpty();
        state.StatusMessage.Should().BeEmpty();

        completion.SetResult(new ImageBuildResult(true, "myapp:latest", "ok", false, 0));
        await submit;
    }
}
