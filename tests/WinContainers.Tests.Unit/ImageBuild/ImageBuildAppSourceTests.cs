using FluentAssertions;

namespace WinContainers.Tests.Unit.ImageBuild;

/// <summary>
/// Source-contract tests for the Images page Build from Dockerfile action and dialog. The dialog
/// markup and bindings live in <c>Pages/ImageBuildDialog.xaml</c>, the page code-behind only opens
/// it, and display state mapping lives in the UI-agnostic <c>ImageBuildDialogState</c> adapter.
/// Pure parsing/validation is covered by ImageBuildFormTests; UI presentation and masked editor
/// behavior are covered by ImageBuildPresentationTests and MaskedInputEditorTests.
/// </summary>
public sealed class ImageBuildAppSourceTests
{
    private static string ImagesPageXaml() => AppSource.Read("Pages/ImagesPage.xaml");
    private static string ImagesPageCode() => AppSource.Read("Pages/ImagesPage.xaml.cs");
    private static string ImageBuildDialogXaml() => AppSource.Read("Pages/ImageBuildDialog.xaml");
    private static string ImageBuildDialogCode() => AppSource.Read("Pages/ImageBuildDialog.xaml.cs");
    private static string ImageBuildDialogState() => AppSource.Read("Services/ImageBuildDialogState.cs");
    private static string ImagesViewModel() => AppSource.Read("ViewModels/ImagesViewModel.cs");
    private static string ServiceContract() => AppSource.Read("Services/IWslcServiceClient.cs");
    private static string ServiceClient() => AppSource.Read("Services/WslcServiceClient.cs");
    private static string MaskedInput() => AppSource.Read("Services/MaskedMultilineInput.cs");
    private static string DialogPresenter() => AppSource.Read("Services/ImageBuildDialogPresenter.cs");
    private static string StatusSeverityConverter() => AppSource.Read("Converters/ImageBuildStatusSeverityConverter.cs");

    private static string ImagesPageBuildRegion() =>
        ExtractMember(ImagesPageCode(), "private async void BuildFromDockerfile_Click", "private async void RefreshImages_Click");

    private static string ExtractMember(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, $"expected to find '{startMarker}'");
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start, $"expected to find '{endMarker}' after '{startMarker}'");
        return source[start..end];
    }

    private static string ExtractXamlElement(string xaml, string xName)
    {
        var marker = $"x:Name=\"{xName}\"";
        var index = xaml.IndexOf(marker, StringComparison.Ordinal);
        index.Should().BeGreaterThanOrEqualTo(0, $"expected XAML element x:Name='{xName}'");
        var start = xaml.LastIndexOf('<', index);
        var end = xaml.IndexOf('>', index);
        end.Should().BeGreaterThan(index, $"expected XAML element x:Name='{xName}' to close");
        return xaml[start..(end + 1)];
    }

    [Fact]
    public void ImagesPage_ShouldExposeBuildFromDockerfileToolbarAction()
    {
        var xaml = ImagesPageXaml();
        var code = ImagesPageCode();

        xaml.Should().Contain("Content=\"Build from Dockerfile\"");
        xaml.Should().Contain("Click=\"BuildFromDockerfile_Click\"");
        xaml.Should().Contain("AutomationProperties.Name=\"Build from Dockerfile\"");
        code.Should().Contain("private async void BuildFromDockerfile_Click");
        code.Should().Contain("ShowBuildFromDockerfileDialogAsync");
    }

    [Fact]
    public void ImagesPage_BuildDialog_ShouldOpenXamlDialogWithoutConstructingControlsInPage()
    {
        var pageBuild = ImagesPageBuildRegion();

        pageBuild.Should().Contain("new ImageBuildDialogPresenter(");
        pageBuild.Should().Contain("_viewModel.BuildImageAsync");
        pageBuild.Should().Contain("App.Services.GetRequiredService<ILogger<ImageBuildDialogPresenter>>()");
        pageBuild.Should().Contain("new ImageBuildDialog(presenter)");
        pageBuild.Should().Contain("await ShowDialogAsync(dialog);");

        pageBuild.Should().NotContain("new TextBox");
        pageBuild.Should().NotContain("new Button");
        pageBuild.Should().NotContain("new CheckBox");
        pageBuild.Should().NotContain("new StackPanel");
        pageBuild.Should().NotContain("new ScrollViewer");
        pageBuild.Should().NotContain("new InfoBar");
        pageBuild.Should().NotContain("new ProgressBar");
        pageBuild.Should().NotContain("new TextBlock");
        pageBuild.Should().NotContain("new Grid");
        pageBuild.Should().NotContain("new MaskedMultilineInput");
        pageBuild.Should().NotContain("new FolderPicker");
        pageBuild.Should().NotContain("ApplyState");
        pageBuild.Should().NotContain("ImageBuildFormInput");
        pageBuild.Should().NotContain("BuildArgumentsBox");
    }

    [Fact]
    public void ImageBuildDialog_ShouldDefineBuildFormInXaml()
    {
        var xaml = ImageBuildDialogXaml();
        var code = ImageBuildDialogCode();
        var masked = MaskedInput();

        xaml.Should().Contain("x:Class=\"WinContainers_App.Pages.ImageBuildDialog\"");
        xaml.Should().Contain("Title=\"Build from Dockerfile\"");
        xaml.Should().Contain("PrimaryButtonText=\"Build\"");
        xaml.Should().Contain("CloseButtonText=\"Close\"");
        xaml.Should().Contain("DefaultButton=\"Primary\"");

        xaml.Should().Contain("Header=\"Build Context\"");
        xaml.Should().Contain("PlaceholderText=\"Choose a Build Context...\"");
        xaml.Should().Contain("Header=\"Dockerfile path (optional)\"");
        xaml.Should().Contain("PlaceholderText=\"Dockerfile (relative to Build Context)\"");
        xaml.Should().Contain("Header=\"Image tag\"");
        xaml.Should().Contain("PlaceholderText=\"e.g. my-app:latest\"");
        xaml.Should().Contain("Header=\"Build Arguments (KEY=VALUE per line, masked)\"");
        xaml.Should().Contain("PlaceholderText=\"KEY=VALUE\"");
        xaml.Should().Contain("Header=\"Target (optional)\"");
        xaml.Should().Contain("PlaceholderText=\"e.g. runtime\"");
        xaml.Should().Contain("Header=\"Labels (KEY=VALUE per line)\"");
        xaml.Should().Contain("PlaceholderText=\"org.example.label=value\"");
        xaml.Should().Contain("Content=\"No cache\"");
        xaml.Should().Contain("Content=\"Pull base image\"");
        xaml.Should().Contain("Text=\"Values are masked and cleared after the build is submitted.\"");
        xaml.Should().Contain("AcceptsReturn=\"True\"");
        xaml.Should().Contain("TextWrapping=\"Wrap\"");
        xaml.Should().Contain("IsSpellCheckEnabled=\"False\"");
        xaml.Should().Contain("IsReadOnly=\"True\"");

        code.Should().Contain("new FolderPicker()");
        code.Should().Contain("PickSingleFolderAsync()");
        code.Should().Contain("InitializeWithWindow.Initialize(picker, hwnd)");
        code.Should().Contain("State.ContextPath = folder.Path;");
        code.Should().Contain("State.DismissStatus();");
        code.Should().Contain("new MaskedMultilineInput(BuildArgumentsBox)");

        masked.Should().Contain("MaskedInputEditor.MaskBuildArguments");
        masked.Should().Contain("MaskedInputEditor.ApplyMaskedSelectionEdit");
        masked.Should().NotContain("ImageBuildForm.");
        masked.Should().Contain("edited.CaretIndex");
        masked.Should().NotContain("insertedLength");
        masked.Should().Contain("BeforeTextChanging");
    }

    [Fact]
    public void ImageBuildDialog_ShouldKeepDialogCodeThinAndUseStateAdapterBindings()
    {
        var page = ImagesPageCode();
        var xaml = ImageBuildDialogXaml();
        var code = ImageBuildDialogCode();
        var state = ImageBuildDialogState();
        var presenter = DialogPresenter();

        page.Should().NotContain("ImageBuildForm.Parse");
        page.Should().NotContain("FormatDialogErrorTitle");
        page.Should().NotContain("FormatDialogOutput");
        page.Should().NotContain("HttpStatusCode");
        page.Should().NotContain("catch (ImageBuildApiException");
        page.Should().NotContain("ShowStatus(");
        page.Should().Contain("new ImageBuildDialogPresenter(");
        page.Should().Contain("_viewModel.BuildImageAsync");
        page.Should().Contain("App.Services.GetRequiredService<ILogger<ImageBuildDialogPresenter>>()");

        code.Should().NotContain("ImageBuildForm.Parse");
        code.Should().NotContain("FormatDialogErrorTitle");
        code.Should().NotContain("FormatDialogOutput");
        code.Should().NotContain("HttpStatusCode");
        code.Should().NotContain("catch (ImageBuildApiException");
        code.Should().NotContain("ApplyState");
        code.Should().NotContain("IsPrimaryButtonEnabled");
        code.Should().NotContain("progressBar");
        code.Should().NotContain("statusBar");
        code.Should().NotContain("outputScroll");
        code.Should().NotContain("inputControls");
        code.Should().NotContain("new TextBox");
        code.Should().NotContain("new Button");
        code.Should().NotContain("new CheckBox");
        code.Should().NotContain("new StackPanel");
        code.Should().NotContain("new ScrollViewer");
        code.Should().NotContain("new InfoBar");
        code.Should().NotContain("new ProgressBar");
        code.Should().NotContain("new TextBlock");
        code.Should().NotContain("new ContentDialog");
        code.Should().Contain("State = new ImageBuildDialogState(presenter);");

        state.Should().Contain("public sealed class ImageBuildDialogState : INotifyPropertyChanged");
        state.Should().Contain("OnPresenterStateChanged");
        state.Should().Contain("SyncStatusFromPresenter");
        state.Should().Contain("public ImageBuildFormInput ToFormInput(string buildArguments)");
        state.Should().Contain("public void ShowError(string title, string message)");
        state.Should().NotContain("Microsoft.UI.Xaml");

        xaml.Should().Contain("IsPrimaryButtonEnabled=\"{x:Bind State.CanSubmit, Mode=OneWay}\"");
        xaml.Should().Contain("IsOpen=\"{x:Bind State.IsStatusOpen, Mode=OneWay}\"");
        xaml.Should().Contain("Severity=\"{x:Bind State.StatusKind, Mode=OneWay, Converter={StaticResource StatusSeverityConverter}}\"");
        xaml.Should().Contain("Title=\"{x:Bind State.StatusTitle, Mode=OneWay}\"");
        xaml.Should().Contain("Message=\"{x:Bind State.StatusMessage, Mode=OneWay}\"");
        xaml.Should().Contain("Text=\"{x:Bind State.OutputText, Mode=OneWay}\"");
        xaml.Should().Contain("Text=\"{x:Bind State.ProgressText, Mode=OneWay}\"");
        xaml.Should().Contain("Text=\"{x:Bind State.ContextPath, Mode=OneWay}\"");
        xaml.Should().Contain("Text=\"{x:Bind State.Dockerfile, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"");
        xaml.Should().Contain("Text=\"{x:Bind State.Tag, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"");
        xaml.Should().Contain("Text=\"{x:Bind State.Target, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"");
        xaml.Should().Contain("Text=\"{x:Bind State.Labels, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"");
        xaml.Should().Contain("IsChecked=\"{x:Bind State.NoCache, Mode=TwoWay}\"");
        xaml.Should().Contain("IsChecked=\"{x:Bind State.Pull, Mode=TwoWay}\"");

        foreach (var inputName in new[]
        {
            "ContextBox", "BrowseButton", "DockerfileBox", "TagBox", "BuildArgumentsBox",
            "TargetBox", "LabelsBox", "NoCacheCheckBox", "PullCheckBox"
        })
        {
            ExtractXamlElement(xaml, inputName)
                .Should().Contain("IsEnabled=\"{x:Bind State.CanSubmit, Mode=OneWay}\"");
        }

        presenter.Should().Contain("ImageBuildForm.Parse(input)");
        presenter.Should().Contain("ImageBuildPresentation.FormatDialogOutput(result)");
        presenter.Should().Contain("ImageBuildPresentation.FormatDialogErrorTitle(result.FailureKind)");
        presenter.Should().Contain("catch (ImageBuildApiException ex)");
        presenter.Should().Contain("HttpStatusCode.BadRequest");
        presenter.Should().Contain("ImageBuildPresentation.DescribeFailure(exception.FailureKind)");
        presenter.Should().Contain("IsBuilding = true");
        presenter.Should().NotContain("Microsoft.UI.Xaml");
    }

    [Fact]
    public void ImageBuildDialogPresenter_ShouldCatchSpecificFailuresAndLogRedactedUnexpectedFailures()
    {
        var presenter = DialogPresenter();

        presenter.Should().Contain("catch (ImageBuildApiException ex)");
        presenter.Should().Contain("catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException)");
        presenter.Should().Contain("catch (OperationCanceledException)");
        presenter.Should().Contain("catch (HttpRequestException)");
        presenter.Should().Contain("catch (Exception ex)");
        presenter.Should().Contain("ILogger<ImageBuildDialogPresenter>");
        presenter.Should().Contain("_logger.LogError(");
        presenter.Should().Contain("ImageBuildService.RedactBuildArgumentValues(");
        presenter.Should().Contain("Build cancelled");
        presenter.Should().Contain("Build timed out");
        presenter.Should().Contain("Connection error");
        presenter.Should().NotContain("Build failed\", ex.Message");
        presenter.Should().NotContain("Status = new ImageBuildDialogStatus(ImageBuildDialogStatusKind.Error, \"Build failed\", ex.Message)");
    }

    [Theory]
    [InlineData("ContextBox", "Build Context")]
    [InlineData("BrowseButton", "Browse for Build Context")]
    [InlineData("DockerfileBox", "Dockerfile path")]
    [InlineData("TagBox", "Image tag")]
    [InlineData("BuildArgumentsBox", "Build Arguments")]
    [InlineData("TargetBox", "Target")]
    [InlineData("LabelsBox", "Labels")]
    [InlineData("NoCacheCheckBox", "No cache")]
    [InlineData("PullCheckBox", "Pull base image")]
    [InlineData("CancelButton", "Cancel build")]
    [InlineData("OutputBox", "Build output")]
    public void ImageBuildDialog_ShouldNameEveryInteractiveControl(string control, string accessibleName)
    {
        var element = ExtractXamlElement(ImageBuildDialogXaml(), control);

        element.Should().Contain($"AutomationProperties.Name=\"{accessibleName}\"");
    }

    [Fact]
    public void ImageBuildDialog_ShouldUseGlossaryTermsInUserFacingText()
    {
        foreach (var source in new[]
        {
            ImagesPageXaml(), ImagesPageCode(), ImageBuildDialogXaml(),
            ImageBuildDialogCode(), ImageBuildDialogState()
        })
        {
            source.Should().NotContain("build context");
            source.Should().NotContain("build args");
        }
    }

    [Fact]
    public void ImageBuildDialog_ShouldShowIndeterminateProgressAndScrollableReadOnlyOutput()
    {
        var xaml = ImageBuildDialogXaml();
        var code = ImageBuildDialogCode();

        ExtractXamlElement(xaml, "BuildProgressBar").Should().Contain("IsIndeterminate=\"True\"");
        ExtractXamlElement(xaml, "BuildProgressBar")
            .Should().Contain("Visibility=\"{x:Bind State.IsBuilding, Mode=OneWay, Converter={StaticResource BoolToVisibilityConverter}}\"");
        ExtractXamlElement(xaml, "ProgressText")
            .Should().Contain("Visibility=\"{x:Bind State.IsBuilding, Mode=OneWay, Converter={StaticResource BoolToVisibilityConverter}}\"");
        xaml.Should().Contain("InfoBar");
        ExtractXamlElement(xaml, "StatusBar").Should().Contain("IsClosable=\"False\"");
        xaml.Should().Contain("ScrollViewer");
        xaml.Should().Contain("MaxHeight=\"240\"");
        xaml.Should().Contain("MaxHeight=\"620\"");
        xaml.Should().Contain("VerticalScrollBarVisibility=\"Auto\"");
        ExtractXamlElement(xaml, "OutputScroll")
            .Should().Contain("Visibility=\"{x:Bind State.HasOutput, Mode=OneWay, Converter={StaticResource BoolToVisibilityConverter}}\"");
        ExtractXamlElement(xaml, "OutputBox").Should().Contain("IsReadOnly=\"True\"");
        ExtractXamlElement(xaml, "OutputBox").Should().Contain("FontFamily=\"Consolas\"");

        code.Should().Contain("args.Cancel = true;");
        code.Should().Contain("args.Cancel = State.IsBuilding;");
        xaml.Should().Contain("PrimaryButtonClick=\"OnPrimaryButtonClick\"");
        xaml.Should().Contain("Closing=\"OnClosing\"");

        var presenter = DialogPresenter();
        presenter.Should().Contain("IsBuilding");
        presenter.Should().Contain("ProgressText = $\"Building image {request.Tag}...\"");
    }

    private static void AssertHandlerWrapsFullBodyInTryCatch(
        string handler,
        string awaitedCall,
        bool expectsDialogError)
    {
        var tryIndex = handler.IndexOf("try", StringComparison.Ordinal);
        var awaitIndex = handler.IndexOf(awaitedCall, StringComparison.Ordinal);
        var catchIndex = handler.IndexOf("catch (Exception ex)", StringComparison.Ordinal);

        tryIndex.Should().BeGreaterThanOrEqualTo(0, "handler should contain a try block");
        awaitIndex.Should().BeGreaterThan(tryIndex, "awaited work should be inside the try block");
        catchIndex.Should().BeGreaterThan(awaitIndex, "catch should follow the awaited work");

        var catchBlock = handler[catchIndex..];
        catchBlock.Should().Contain("ReportBuildDialogFailure(");
        catchBlock.Should().NotContain("ex.Message");
        catchBlock.Should().NotContain("ex.ToString()");
        catchBlock.Should().NotContain("BuildArguments");
        if (expectsDialogError)
            catchBlock.Should().Contain("State.ShowError(");
    }

    [Fact]
    public void ImagesPage_BuildFromDockerfileClick_ShouldWrapDialogOpenInTryCatch()
    {
        var handler = ExtractMember(
            ImagesPageCode(),
            "private async void BuildFromDockerfile_Click",
            "private async Task ShowBuildFromDockerfileDialogAsync");

        AssertHandlerWrapsFullBodyInTryCatch(
            handler,
            "await ShowBuildFromDockerfileDialogAsync();",
            expectsDialogError: false);
    }

    [Fact]
    public void ImageBuildDialogFolderPicker_ShouldWrapAsyncHandlerInTryCatch()
    {
        var handler = ExtractMember(
            ImageBuildDialogCode(),
            "private async void OnBrowseClick",
            "private async void OnPrimaryButtonClick");

        AssertHandlerWrapsFullBodyInTryCatch(
            handler,
            "await picker.PickSingleFolderAsync();",
            expectsDialogError: true);
    }

    [Fact]
    public void ImageBuildDialogSubmit_ShouldWrapAsyncHandlerInTryCatch()
    {
        var handler = ExtractMember(
            ImageBuildDialogCode(),
            "private async void OnPrimaryButtonClick",
            "internal static void ReportBuildDialogFailure");

        AssertHandlerWrapsFullBodyInTryCatch(
            handler,
            "await _presenter.SubmitAsync(input, onRequestAccepted: () => _buildArgumentsInput.Clear());",
            expectsDialogError: true);
    }

    [Fact]
    public void ImageBuildDialog_ShouldShowSafeErrorsInDialogWithoutLeakingBuildArguments()
    {
        var state = ImageBuildDialogState();
        var code = ImageBuildDialogCode();

        state.Should().Contain("public void ShowError(string title, string message)");
        state.Should().Contain("_statusKind = ImageBuildDialogStatusKind.Error;");
        state.Should().Contain("_isStatusOpen = true;");

        code.Should().Contain("State.ShowError(\"Folder selection failed\", \"Could not open the folder picker. Try again.\");");
        code.Should().Contain("State.ShowError(\"Build failed\", \"Could not start the image build. Try again.\");");
        code.Should().Contain("ReportBuildDialogFailure(\"Could not open the folder picker.\", ex);");
        code.Should().Contain("ReportBuildDialogFailure(\"Could not start the image build.\", ex);");

        var folderHandler = ExtractMember(
            ImageBuildDialogCode(),
            "private async void OnBrowseClick",
            "private async void OnPrimaryButtonClick");
        var submitHandler = ExtractMember(
            ImageBuildDialogCode(),
            "private async void OnPrimaryButtonClick",
            "internal static void ReportBuildDialogFailure");
        folderHandler.Should().NotContain("ex.Message");
        submitHandler.Should().NotContain("ex.Message");
    }

    [Fact]
    public void ImageBuildDialog_ShouldMaskAndClearBuildArgumentsAfterSubmission()
    {
        var code = ImageBuildDialogCode();
        var state = ImageBuildDialogState();
        var xaml = ImageBuildDialogXaml();

        code.Should().Contain("new MaskedMultilineInput(BuildArgumentsBox)");
        code.Should().Contain("State.ToFormInput(_buildArgumentsInput.ActualText)");
        code.Should().Contain("await _presenter.SubmitAsync(input, onRequestAccepted: () => _buildArgumentsInput.Clear());");
        code.Should().NotContain("ApplicationData");
        code.Should().NotContain("LocalSettings");
        state.Should().NotContain("ApplicationData");
        state.Should().NotContain("LocalSettings");
        state.Should().NotContain("_buildArguments");
        state.Should().NotContain("BuildArguments { get");
        ExtractXamlElement(xaml, "BuildArgumentsBox").Should().NotContain("Text=\"{x:Bind");
    }

    [Fact]
    public void ImageBuildDialog_ShouldLookUpThemeAwareSecondaryTextStyleOnceFromXaml()
    {
        var xaml = ImageBuildDialogXaml();

        xaml.Should().Contain("x:Key=\"SecondaryTextBlockStyle\"");
        var style = ExtractMember(xaml, "x:Key=\"SecondaryTextBlockStyle\"", "</Style>");
        style.Should().Contain("TargetType=\"TextBlock\"");
        style.Should().Contain("Property=\"Foreground\"");
        style.Should().Contain("{ThemeResource TextFillColorSecondaryBrush}");

        // The dialog must not snapshot theme brushes through a static resource lookup/cast.
        foreach (var source in new[] { ImagesPageCode(), ImageBuildDialogCode(), ImageBuildDialogState() })
        {
            source.Should().NotContain("TextFillColorSecondaryBrush");
            source.Should().NotContain("Application.Current.Resources");
            source.Should().NotContain("SolidColorBrush");
        }

        ExtractXamlElement(xaml, "BuildArgumentsHintText")
            .Should().Contain("Style=\"{StaticResource SecondaryTextBlockStyle}\"");
        ExtractXamlElement(xaml, "ProgressText")
            .Should().Contain("Style=\"{StaticResource SecondaryTextBlockStyle}\"");
        ImagesPageXaml().Should().NotContain("SecondaryTextBlockStyle");
    }

    [Fact]
    public void ServiceContract_ShouldDeclareTypedBuildMethodWithCancellation()
    {
        var contract = ServiceContract();
        var client = ServiceClient();
        var method = ExtractMember(client, "public async Task<ImageBuildResult> BuildImageAsync", "public async Task<string> RunContainerAsync");

        contract.Should().Contain("using WinContainers.Core;");
        contract.Should().Contain("Task<ImageBuildResult> BuildImageAsync(ImageBuildRequest request, CancellationToken ct = default);");

        method.Should().Contain("CancellationToken ct = default");
        method.Should().Contain("HttpMethod.Post");
        method.Should().Contain("\"/api/images/build\"");
        method.Should().Contain("JsonContent.Create");
        method.Should().Contain("tag = request.Tag");
        method.Should().Contain("contextPath = request.ContextPath");
        method.Should().Contain("dockerfile = request.Dockerfile");
        method.Should().Contain("buildArgs = request.BuildArgs");
        method.Should().Contain("target = request.Target");
        method.Should().Contain("labels = request.Labels");
        method.Should().Contain("noCache = request.NoCache");
        method.Should().Contain("pull = request.Pull");
        method.Should().Contain("SendAndReadBodyAsync(httpRequest, includeResponseBodyPreview: false, ct: ct)");
        method.Should().Contain("ExtractField(json, \"failureKind\")");
        method.Should().Contain("ExtractField(json, \"error\")");
        method.Should().Contain("new ImageBuildApiException(");
        method.Should().Contain("Deserialize<ImageBuildResult>");

        var send = ExtractMember(client, "private async Task<(string Body", "private bool ShouldLogRequest");
        send.Should().Contain("CancellationToken ct = default");
        send.Should().Contain("_http.SendAsync(request, ct)");
        send.Should().Contain("ReadAsStringAsync(ct)");
    }

    [Fact]
    public void ImagesViewModel_BuildImageAsync_ShouldRefreshOnSuccessAndWriteValueFreeSummary()
    {
        var source = ImagesViewModel();
        var method = ExtractMember(source, "public async Task<ImageBuildResult> BuildImageAsync", "public async Task LoadInspectAsync");

        method.Should().Contain("public async Task<ImageBuildResult> BuildImageAsync(ImageBuildRequest request, CancellationToken ct = default)");
        method.Should().Contain("_serviceClient.BuildImageAsync(request, ct)");
        method.Should().Contain("ImageBuildPresentation.FormatOutputPaneSummary");
        method.Should().Contain("await LoadImagesAsync()");
        method.Should().Contain("ex.FailureKind");
        method.Should().NotContain("result.Output");
        method.Should().NotContain("request.BuildArguments");
        method.Should().NotContain("request.BuildArgs");
        method.Should().NotContain("ex.Message");
    }

    [Fact]
    public void ImagesViewModel_BuildImageAsync_ShouldWriteValueFreeCancelledSummary()
    {
        var source = ImagesViewModel();
        var method = ExtractMember(source, "public async Task<ImageBuildResult> BuildImageAsync", "public async Task LoadInspectAsync");

        method.Should().Contain("catch (OperationCanceledException) when (ct.IsCancellationRequested)");
        method.Should().Contain("ImageBuildPresentation.FormatCancelledSummary(request.Tag)");
        method.Should().Contain("RestoreAfterBuild();");
        method.Should().Contain("throw;");
        method.Should().NotContain("request.BuildArgs");
        method.Should().NotContain("request.BuildArguments");
    }

    [Fact]
    public void ImageBuildDialog_ShouldExposeCancelActionWhileBuildingAndWireItToPresenter()
    {
        var xaml = ImageBuildDialogXaml();
        var code = ImageBuildDialogCode();
        var cancelButton = ExtractXamlElement(xaml, "CancelButton");

        cancelButton.Should().Contain("Content=\"Cancel\"");
        cancelButton.Should().Contain("AutomationProperties.Name=\"Cancel build\"");
        cancelButton.Should().Contain("Click=\"OnCancelClick\"");
        cancelButton.Should().Contain("Visibility=\"{x:Bind State.IsBuilding, Mode=OneWay, Converter={StaticResource BoolToVisibilityConverter}}\"");
        cancelButton.Should().Contain("IsEnabled=\"{x:Bind State.CanCancel, Mode=OneWay}\"");
        code.Should().Contain("private void OnCancelClick");
        code.Should().Contain("_presenter.Cancel();");

        var state = ImageBuildDialogState();
        state.Should().Contain("public bool CanCancel => _presenter.CanCancel;");
        state.Should().Contain("public bool IsBuilding => _presenter.IsBuilding;");

        var converter = StatusSeverityConverter();
        converter.Should().Contain("ImageBuildDialogStatusKind.Success => InfoBarSeverity.Success");
        converter.Should().Contain("ImageBuildDialogStatusKind.Cancelled => InfoBarSeverity.Informational");
        converter.Should().Contain("_ => InfoBarSeverity.Error");
    }

    [Fact]
    public void ImageBuildDialogPresenter_ShouldOwnCancellationStateAndPassTokenToBuild()
    {
        var presenter = DialogPresenter();
        var page = ImagesPageCode();

        presenter.Should().Contain("Func<ImageBuildRequest, CancellationToken, Task<ImageBuildResult>>");
        presenter.Should().Contain("public bool IsCancelling");
        presenter.Should().Contain("public bool CanCancel => IsBuilding && !IsCancelling;");
        presenter.Should().Contain("public void Cancel()");
        presenter.Should().Contain("CancellationTokenSource? _buildCancellation;");
        presenter.Should().Contain("await _buildImageAsync(request, cancellation.Token)");
        presenter.Should().Contain("ImageBuildDialogStatusKind.Cancelled");
        presenter.Should().Contain("\"Build cancelled\"");
        page.Should().Contain("_viewModel.BuildImageAsync");
    }

    [Fact]
    public void BuildImageWiring_ShouldNotPersistBuildArgumentsOrOutputPaneValues()
    {
        var page = ImagesPageCode();
        var dialogCode = ImageBuildDialogCode();
        var state = ImageBuildDialogState();
        var viewModel = ImagesViewModel();
        var client = ServiceClient();

        page.Should().NotContain("LocalSettings");
        page.Should().NotContain("ApplicationData");
        dialogCode.Should().NotContain("LocalSettings");
        dialogCode.Should().NotContain("ApplicationData");
        state.Should().NotContain("LocalSettings");
        state.Should().NotContain("ApplicationData");
        viewModel.Should().NotContain("LocalSettings");
        viewModel.Should().NotContain("request.BuildArgs");
        viewModel.Should().NotContain("BuildArguments");
        client.Should().NotContain("BuildArgs}");

        // API request logging stays method/URI based and never logs the request body or values.
        var send = ExtractMember(client, "private async Task<(string Body", "private bool ShouldLogRequest");
        send.Should().Contain("[API][Request] {request.Method} {request.RequestUri}");
        send.Should().NotContain("request.Content");
    }

    [Fact]
    public void BuildImageClient_ShouldNeverLogResponseBodyPreview()
    {
        var client = ServiceClient();
        var build = ExtractMember(
            client,
            "public async Task<ImageBuildResult> BuildImageAsync",
            "public async Task<string> RunContainerAsync");

        build.Should().Contain("SendAndReadBodyAsync(httpRequest, includeResponseBodyPreview: false, ct: ct)");
        build.Should().NotContain("_output");
        build.Should().NotContain("ReadAsStringAsync");

        var send = ExtractMember(client, "private async Task<(string Body", "private bool ShouldLogRequest");
        send.Should().Contain("bool includeResponseBodyPreview = true");
        send.Should().Contain("CancellationToken ct = default");
        send.Should().Contain("_http.SendAsync(request, ct)");
        send.Should().Contain("ReadAsStringAsync(ct)");

        var previewBranchStart = send.IndexOf("if (includeResponseBodyPreview)", StringComparison.Ordinal);
        previewBranchStart.Should().BeGreaterThanOrEqualTo(0);
        var previewBranchEnd = send.IndexOf("else", previewBranchStart, StringComparison.Ordinal);
        previewBranchEnd.Should().BeGreaterThan(previewBranchStart);
        var previewBranch = send[previewBranchStart..previewBranchEnd];
        previewBranch.Should().Contain("[API][Response] {(int)response.StatusCode} {response.ReasonPhrase}: {preview}");

        var statusOnlyLogEnd = send.IndexOf("LogLevel.Debug);", previewBranchEnd, StringComparison.Ordinal);
        statusOnlyLogEnd.Should().BeGreaterThan(previewBranchEnd);
        var statusOnlyBranch = send[previewBranchEnd..statusOnlyLogEnd];
        statusOnlyBranch.Should().Contain("[API][Response] {(int)response.StatusCode} {response.ReasonPhrase}\"");
        statusOnlyBranch.Should().NotContain("preview");
        statusOnlyBranch.Should().NotContain("body");
    }

    [Fact]
    public void ServiceClient_OtherEndpoints_ShouldKeepResponseBodyPreviewLoggingByDefault()
    {
        var client = ServiceClient();
        var images = ExtractMember(
            client,
            "public async Task<string> GetImagesAsync",
            "public async Task<string> PullImageAsync");
        var pull = ExtractMember(
            client,
            "public async Task<string> PullImageAsync",
            "public async Task<ImageBuildResult> BuildImageAsync");
        var send = ExtractMember(client, "private async Task<(string Body", "private bool ShouldLogRequest");

        // Non-build endpoints keep the default parameter and the existing response preview log line.
        images.Should().Contain("SendAndReadBodyAsync(request)");
        pull.Should().Contain("SendAndReadBodyAsync(request)");
        send.Should().Contain("bool includeResponseBodyPreview = true");
        send.Should().Contain("CancellationToken ct = default");
        send.Should().Contain(
            "if (includeResponseBodyPreview)",
            "the default path still logs the response body preview");
        send.Should().Contain("[API][Response] {(int)response.StatusCode} {response.ReasonPhrase}: {preview}");
    }
}
