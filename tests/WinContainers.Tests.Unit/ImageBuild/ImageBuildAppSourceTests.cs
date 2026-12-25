using FluentAssertions;

namespace WinContainers.Tests.Unit.ImageBuild;

/// <summary>
/// Source-contract tests for the Images page Build from Dockerfile dialog and its thin adapter
/// wiring. Pure parsing/validation/formatting behavior is covered by ImageBuildFormTests.
/// </summary>
public sealed class ImageBuildAppSourceTests
{
    private static string ImagesPageXaml() => AppSource.Read("Pages/ImagesPage.xaml");
    private static string ImagesPageCode() => AppSource.Read("Pages/ImagesPage.xaml.cs");
    private static string ImagesViewModel() => AppSource.Read("ViewModels/ImagesViewModel.cs");
    private static string ServiceContract() => AppSource.Read("Services/IWslcServiceClient.cs");
    private static string ServiceClient() => AppSource.Read("Services/WslcServiceClient.cs");
    private static string MaskedInput() => AppSource.Read("Services/MaskedMultilineInput.cs");
    private static string DialogPresenter() => AppSource.Read("Services/ImageBuildDialogPresenter.cs");

    private static string ExtractMember(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, $"expected to find '{startMarker}'");
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start, $"expected to find '{endMarker}' after '{startMarker}'");
        return source[start..end];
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
    public void ImagesPage_BuildDialog_ShouldExposeAgreedFieldsAndFolderPicker()
    {
        var code = ImagesPageCode();
        var masked = MaskedInput();

        code.Should().Contain("new FolderPicker()");
        code.Should().Contain("PickSingleFolderAsync()");
        code.Should().Contain("InitializeWithWindow.Initialize(picker, hwnd)");
        code.Should().Contain("\"Build Context\"");
        code.Should().Contain("\"Choose a Build Context...\"");
        code.Should().Contain("\"Dockerfile (relative to Build Context)\"");
        code.Should().Contain("\"Dockerfile");
        code.Should().Contain("optional");
        code.Should().Contain("\"Image tag\"");
        code.Should().Contain("\"Build Arguments");
        code.Should().Contain("AcceptsReturn = true");
        code.Should().Contain("TextWrapping = TextWrapping.Wrap");
        code.Should().Contain("\"Target (optional)\"");
        code.Should().Contain("\"Labels");
        code.Should().Contain("\"No cache\"");
        code.Should().Contain("\"Pull");
        code.Should().Contain("new CheckBox");
        code.Should().Contain("new MaskedMultilineInput(buildArgumentsBox)");

        masked.Should().Contain("ImageBuildForm.MaskBuildArguments");
        masked.Should().Contain("ImageBuildForm.ApplyMaskedSelectionEdit");
        masked.Should().Contain("edited.CaretIndex");
        masked.Should().NotContain("insertedLength");
        masked.Should().Contain("BeforeTextChanging");
    }

    [Theory]
    [InlineData("contextBox", "Build Context")]
    [InlineData("browseButton", "Browse for Build Context")]
    [InlineData("dockerfileBox", "Dockerfile path")]
    [InlineData("tagBox", "Image tag")]
    [InlineData("buildArgumentsBox", "Build Arguments")]
    [InlineData("targetBox", "Target")]
    [InlineData("labelsBox", "Labels")]
    [InlineData("noCacheCheckBox", "No cache")]
    [InlineData("pullCheckBox", "Pull base image")]
    [InlineData("cancelButton", "Cancel build")]
    [InlineData("outputBox", "Build output")]
    public void ImagesPage_BuildDialog_ShouldNameEveryInteractiveControl(string control, string accessibleName)
    {
        var code = ImagesPageCode();

        code.Should().Contain($"AutomationProperties.SetName({control}, \"{accessibleName}\")");
    }

    [Fact]
    public void ImagesPage_BuildDialog_ShouldUseGlossaryTermsInUserFacingText()
    {
        var code = ImagesPageCode();

        code.Should().NotContain("build context");
        code.Should().NotContain("build args");
    }

    [Fact]
    public void ImagesPage_BuildDialog_ShouldKeepWorkflowAndDisplayPolicyOutOfCodeBehind()
    {
        var page = ImagesPageCode();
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

        presenter.Should().Contain("ImageBuildForm.Parse(input)");
        presenter.Should().Contain("ImageBuildPresentation.FormatDialogOutput(result)");
        presenter.Should().Contain("ImageBuildPresentation.FormatDialogErrorTitle(result.FailureKind)");
        presenter.Should().Contain("catch (ImageBuildApiException ex)");
        presenter.Should().Contain("HttpStatusCode.BadRequest");
        presenter.Should().Contain("ImageBuildFailureKinds.Describe(exception.FailureKind)");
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

    [Fact]
    public void ImagesPage_BuildDialog_ShouldShowIndeterminateProgressAndScrollableReadOnlyOutput()
    {
        var code = ImagesPageCode();

        code.Should().Contain("new ProgressBar");
        code.Should().Contain("IsIndeterminate = true");
        code.Should().Contain("new InfoBar");
        code.Should().Contain("InfoBarSeverity.Error");
        code.Should().Contain("new ScrollViewer");
        code.Should().Contain("IsReadOnly = true");
        code.Should().Contain("Visibility.Collapsed");
        code.Should().Contain("Visibility.Visible");
        code.Should().Contain("dialog.PrimaryButtonClick");
        code.Should().Contain("args.Cancel = true");
        code.Should().Contain("presenter.IsBuilding");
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
            catchBlock.Should().Contain("ShowBuildError(");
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
    public void ImagesPage_BuildDialogFolderPicker_ShouldWrapAsyncHandlerInTryCatch()
    {
        var method = ExtractMember(
            ImagesPageCode(),
            "private async Task ShowBuildFromDockerfileDialogAsync",
            "private async void RefreshImages_Click");
        var handler = ExtractMember(
            method,
            "browseButton.Click += async (_, _) =>",
            "dialog.PrimaryButtonClick += async");

        AssertHandlerWrapsFullBodyInTryCatch(
            handler,
            "await picker.PickSingleFolderAsync();",
            expectsDialogError: true);
    }

    [Fact]
    public void ImagesPage_BuildDialogSubmit_ShouldWrapAsyncHandlerInTryCatch()
    {
        var method = ExtractMember(
            ImagesPageCode(),
            "private async Task ShowBuildFromDockerfileDialogAsync",
            "private async void RefreshImages_Click");
        var handler = ExtractMember(
            method,
            "dialog.PrimaryButtonClick += async (_, args) =>",
            "await ShowDialogAsync(dialog);");

        AssertHandlerWrapsFullBodyInTryCatch(
            handler,
            "await presenter.SubmitAsync(input, onRequestAccepted: () => buildArgumentsInput.Clear());",
            expectsDialogError: true);
    }

    [Fact]
    public void ImagesPage_BuildDialog_ShouldShowSafeErrorsInDialogWithoutLeakingBuildArguments()
    {
        var method = ExtractMember(
            ImagesPageCode(),
            "private async Task ShowBuildFromDockerfileDialogAsync",
            "private async void RefreshImages_Click");

        method.Should().Contain("void ShowBuildError(string title, string message)");
        method.Should().Contain("statusBar.Severity = InfoBarSeverity.Error;");
        method.Should().Contain("statusBar.Title = title;");
        method.Should().Contain("statusBar.Message = message;");
        method.Should().Contain("statusBar.IsOpen = true;");
        method.Should().Contain("ReportBuildDialogFailure(");
    }

    [Fact]
    public void ImagesPage_BuildDialog_ShouldMaskAndClearBuildArgumentsAfterSubmission()
    {
        var code = ImagesPageCode();
        var method = ExtractMember(code, "ShowBuildFromDockerfileDialogAsync", "private async void RefreshImages_Click");

        var clearIndex = method.IndexOf("buildArgumentsInput.Clear()", StringComparison.Ordinal);
        clearIndex.Should().BeGreaterThanOrEqualTo(0);
        method.Should().Contain("await presenter.SubmitAsync(input, onRequestAccepted: () => buildArgumentsInput.Clear());");
        method.Should().Contain("BuildArguments: buildArgumentsInput.ActualText");
        method.Should().NotContain("ApplicationData.Current");
    }

    [Fact]
    public void ImagesPage_BuildDialog_SecondaryText_ShouldUseThemeAwareStyleInsteadOfStaticBrushLookup()
    {
        var xaml = ImagesPageXaml();
        var code = ImagesPageCode();
        var method = ExtractMember(
            code,
            "private async Task ShowBuildFromDockerfileDialogAsync",
            "private async void RefreshImages_Click");

        xaml.Should().Contain("x:Key=\"SecondaryTextBlockStyle\"");
        var style = ExtractMember(xaml, "x:Key=\"SecondaryTextBlockStyle\"", "</Style>");
        style.Should().Contain("TargetType=\"TextBlock\"");
        style.Should().Contain("Property=\"Foreground\"");
        style.Should().Contain("{ThemeResource TextFillColorSecondaryBrush}");

        // The dialog must not snapshot theme brushes through a static resource lookup/cast.
        code.Should().NotContain("TextFillColorSecondaryBrush");
        code.Should().NotContain("Application.Current.Resources");
        code.Should().NotContain("SolidColorBrush");

        var styleLookup = "var secondaryTextStyle = (Style)Resources[\"SecondaryTextBlockStyle\"];";
        method.Should().Contain(styleLookup);
        var firstLookup = method.IndexOf(styleLookup, StringComparison.Ordinal);
        method.IndexOf(styleLookup, firstLookup + styleLookup.Length, StringComparison.Ordinal)
            .Should().Be(-1, "the shared secondary text style should be looked up once");

        var hint = ExtractMember(method, "var buildArgumentsHint = new TextBlock", "};");
        var progress = ExtractMember(method, "var progressText = new TextBlock", "};");
        hint.Should().Contain("Style = secondaryTextStyle");
        progress.Should().Contain("Style = secondaryTextStyle");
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
    public void ImagesPage_BuildDialog_ShouldExposeCancelActionWhileBuildingAndWireItToPresenter()
    {
        var page = ImagesPageCode();
        var method = ExtractMember(page, "ShowBuildFromDockerfileDialogAsync", "private async void RefreshImages_Click");

        method.Should().Contain("var cancelButton = new Button");
        method.Should().Contain("Content = \"Cancel\"");
        method.Should().Contain("AutomationProperties.SetName(cancelButton, \"Cancel build\")");
        method.Should().Contain("cancelButton.Click += (_, _) => presenter.Cancel();");
        method.Should().Contain("cancelButton.Visibility = presenter.IsBuilding ? Visibility.Visible : Visibility.Collapsed;");
        method.Should().Contain("cancelButton.IsEnabled = presenter.CanCancel;");
        method.Should().Contain("form.Children.Add(cancelButton);");
        method.Should().Contain("ImageBuildDialogStatusKind.Cancelled => InfoBarSeverity.Informational");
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
        var viewModel = ImagesViewModel();
        var client = ServiceClient();

        page.Should().NotContain("LocalSettings");
        page.Should().NotContain("ApplicationData");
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
