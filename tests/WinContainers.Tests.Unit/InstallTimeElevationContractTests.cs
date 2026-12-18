using System.Text.RegularExpressions;
using FluentAssertions;

namespace WinContainers.Tests.Unit;

public sealed class InstallTimeElevationContractTests
{
    [Fact]
    public void MainWindowXaml_ShouldNotContainAdministratorWarningBanner()
    {
        var source = ReadSource("src", "WinContainers.App", "MainWindow.xaml");
        var lower = source.ToLowerInvariant();

        source.Should().NotContain("AdminWarningBar");
        lower.Should().NotContain("not running as administrator");
        lower.Should().NotContain("run as administrator");
    }

    [Fact]
    public void MainWindowXaml_ShouldShowInformationalAdministratorSessionNotice()
    {
        var source = ReadSource("src", "WinContainers.App", "MainWindow.xaml");
        var notice = ExtractInfoBar(source, "AdminSessionNoticeBar");

        notice.Should().Contain("Severity=\"Informational\"");
        Regex.IsMatch(notice, @"\bTitle\s*=").Should().BeTrue();
        Regex.IsMatch(notice, @"\bMessage\s*=").Should().BeTrue();

        var lower = notice.ToLowerInvariant();
        lower.Should().Contain("elevated");
        lower.Should().MatchRegex("administrator[- ]session store");
        lower.Should().MatchRegex("not shown|not visible");
        lower.Should().MatchRegex("nothing (?:was|has been) deleted|no (?:containers|data) (?:were|have been) deleted|not deleted");
    }

    [Fact]
    public void MainWindowCodeBehind_ShouldRemoveRuntimeAdministratorDetectionAndBanner()
    {
        var source = ReadSource("src", "WinContainers.App", "MainWindow.xaml.cs");

        source.Should().NotContain("using System.Security.Principal");
        source.Should().NotContain("WindowsPrincipal");
        source.Should().NotContain("IsInRole");
        source.Should().NotContain("IsRunningAsAdmin");
        source.Should().NotContain("AdminWarningBar");
        source.Should().Contain("ShowAdministratorSessionNoticeIfNeeded()");
        source.Should().Contain("GetAdministratorSessionDirectory()");
    }

    [Fact]
    public void MainWindowCodeBehind_ShouldMakeAdministratorSessionNoticeExistenceGatedOneTimePersistedAndNonDestructive()
    {
        var source = ReadSource("src", "WinContainers.App", "MainWindow.xaml.cs");
        var notice = ExtractMethod(source, "ShowAdministratorSessionNoticeIfNeeded");
        var directory = ExtractMethod(source, "GetAdministratorSessionDirectory");

        notice.Should().Contain("Directory.Exists");
        notice.Should().Contain("GetAdministratorSessionDirectory()");
        notice.Should().Contain("_settings.AdministratorSessionNoticeShown");
        notice.Should().Contain("AdministratorSessionNoticeShown = true");
        notice.Should().Contain("_settingsService.Save(_settings)");
        notice.Should().Contain("AdminSessionNoticeBar.Visibility = Visibility.Visible");
        notice.Should().Contain("AdminSessionNoticeBar.IsOpen = true");

        var existsIndex = notice.IndexOf("Directory.Exists", StringComparison.Ordinal);
        var markIndex = notice.IndexOf("AdministratorSessionNoticeShown = true", StringComparison.Ordinal);
        var saveIndex = notice.IndexOf("_settingsService.Save(_settings)", StringComparison.Ordinal);
        existsIndex.Should().BeGreaterThanOrEqualTo(0);
        markIndex.Should().BeGreaterThan(existsIndex, "the notice is only marked shown after the directory exists");
        saveIndex.Should().BeGreaterThan(markIndex, "the setting is persisted only after it is marked shown");

        notice.Should().NotContain("Directory.Enumerate");
        notice.Should().NotContain("Directory.Delete");
        notice.Should().NotContain("File.Delete");
        notice.Should().NotContain("Remove-Item");
        Regex.IsMatch(notice, @"\b(TryDelete|Cleanup)\w*\s*\(").Should().BeFalse();

        Regex.Matches(source, @"\bShowAdministratorSessionNoticeIfNeeded\b").Count
            .Should().BeGreaterThanOrEqualTo(2, "the constructor must invoke the one-time notice");
        Regex.Matches(source, @"\bGetAdministratorSessionDirectory\b").Count
            .Should().BeGreaterThanOrEqualTo(2, "the notice must use the administrator-session directory helper");

        var directoryLower = directory.ToLowerInvariant();
        directoryLower.Should().MatchRegex("localapplicationdata|localappdata");
        directoryLower.Should().Contain("wslc");
        directoryLower.Should().Contain("sessions");
        directoryLower.Should().Contain("wslc-cli-admin-");
    }

    [Fact]
    public void AppSettings_ShouldDefaultAdministratorSessionNoticeShownToFalse()
    {
        var source = ReadSource("src", "WinContainers.App", "Services", "AppSettings.cs");

        source.Should().Contain("public bool AdministratorSessionNoticeShown { get; set; }");
        Regex.IsMatch(source, @"AdministratorSessionNoticeShown\s*\{[^}]*\}\s*=\s*true").Should().BeFalse();
    }

    [Fact]
    public void OnboardingViewModel_ShouldCallSharedElevatedCommandRunnerForBothPrerequisiteActions()
    {
        var source = ReadSource("src", "WinContainers.App", "ViewModels", "OnboardingViewModel.cs");
        var installWsl2 = ExtractMethod(source, "InstallWsl2Async");
        var fixVirtualization = ExtractMethod(source, "FixVirtualizationAsync");

        installWsl2.Should().Contain("await ElevatedCommandRunner.RunAsync(");
        fixVirtualization.Should().Contain("await ElevatedCommandRunner.RunAsync(");
        source.Should().NotContain("-Verb RunAs");
        source.Should().NotContain("-EncodedCommand");
        source.Should().NotContain("RunElevatedCommandAsync");
        source.Should().NotContain("TryDeleteTempDirectory");
    }

    [Fact]
    public void AppSources_ShouldRequestElevationOnlyThroughSharedElevatedCommandRunner()
    {
        var appRoot = GetRepositoryPath("src", "WinContainers.App");
        var elevationPattern = new Regex(
            "(?i)(-Verb\\s+RunAs|Verb\\s*=\\s*['\"]runas['\"])",
            RegexOptions.Compiled);
        var matches = Directory.EnumerateFiles(appRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .Where(path => elevationPattern.IsMatch(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(appRoot, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        matches.Should().Equal("Services/ElevatedCommandRunner.cs");

        ReadSource("src", "WinContainers.App", "ViewModels", "OnboardingViewModel.cs")
            .Should().Contain("ElevatedCommandRunner.RunAsync(");
        ReadSource("src", "WinContainers.App", "Services", "WslcUpdateService.cs")
            .Should().Contain("ElevatedCommandRunner.RunAsync(");
    }

    [Fact]
    public void SettingsPageUpdateWslcButton_ShouldRequireConfirmationBeforeStartingTheUpdate()
    {
        var source = ReadSource("src", "WinContainers.App", "Pages", "SettingsPage.xaml.cs");
        var handler = ExtractMethod(source, "UpdateWslcButton_Click");

        handler.Should().Contain("new ContentDialog");
        Regex.IsMatch(handler, @"Title\s*=\s*""Update WSLC""").Should().BeTrue();
        Regex.IsMatch(handler, @"PrimaryButtonText\s*=\s*""Continue""").Should().BeTrue();
        Regex.IsMatch(handler, @"CloseButtonText\s*=\s*""Cancel""").Should().BeTrue();
        Regex.IsMatch(handler, @"\bContent\s*=").Should().BeTrue();

        var lower = handler.ToLowerInvariant();
        lower.Should().Contain("administrator approval");
        lower.Should().Contain("elevated");
        lower.Should().Contain("installer");

        handler.Should().Contain("ShowAsync");
        Regex.Matches(handler, @"_viewModel\.UpdateWslcAsync\s*\(").Count
            .Should().Be(1, "only the confirmed Continue path may start the update");

        var primaryIndex = handler.IndexOf("ContentDialogResult.Primary", StringComparison.Ordinal);
        var showIndex = handler.IndexOf("ShowAsync", StringComparison.Ordinal);
        var updateIndex = handler.IndexOf("_viewModel.UpdateWslcAsync(", StringComparison.Ordinal);
        showIndex.Should().BeGreaterThanOrEqualTo(0);
        primaryIndex.Should().BeGreaterThan(showIndex);
        updateIndex.Should().BeGreaterThan(primaryIndex);

        var returnMatch = Regex.Match(handler[primaryIndex..], @"\)\s*\{?\s*return\s*;");
        returnMatch.Success.Should().BeTrue("cancelling or closing the dialog must return without starting the update");
        var guardIndex = primaryIndex + returnMatch.Index;
        updateIndex.Should().BeGreaterThan(guardIndex);

        var disabledIndex = handler.IndexOf(".IsEnabled = false", StringComparison.Ordinal);
        if (disabledIndex >= 0)
        {
            disabledIndex.Should().BeGreaterThan(
                guardIndex,
                "cancelling the confirmation must leave the update controls unchanged");
        }
    }

    [Fact]
    public void SettingsViewModelUpdateWslcAsync_ShouldReportCancellationWithoutErrorLogOrRetry()
    {
        var source = ReadSource("src", "WinContainers.App", "ViewModels", "SettingsViewModel.cs");
        var update = ExtractMethod(source, "UpdateWslcAsync");

        var cancellation = Regex.Match(
            update,
            @"catch\s*\(\s*OperationCanceledException\b[^)]*\)\s*\{(?<body>[^{}]*)\}",
            RegexOptions.Singleline);
        cancellation.Success.Should().BeTrue("UpdateWslcAsync must handle a declined UAC prompt as cancellation");
        var cancellationBody = cancellation.Groups["body"].Value;

        Regex.IsMatch(cancellationBody, @"WslcUpdateStatus\s*=\s*""Update cancelled\.""")
            .Should().BeTrue("cancellation must report Update cancelled");
        cancellationBody.Should().NotContain("LogLevel.Error");
        cancellationBody.Should().NotContain("WSLC update failed");
        cancellationBody.Should().NotContain("UpdateWslcAsync");

        Regex.Matches(update, @"_wslcUpdateService\.InstallAsync\s*\(").Count
            .Should().Be(1, "a declined prompt reports cancellation without retrying");
        Regex.IsMatch(update, @"\b(for|foreach|while)\s*\(|\bdo\s*\{")
            .Should().BeFalse("the update must not retry automatically");
    }

    [Fact]
    public void Readme_ShouldDescribeInstallTimeOnlyElevationAndNonElevatedDefaultSession()
    {
        var readme = ReadSource("README.md");
        var lower = readme.ToLowerInvariant();

        lower.Should().NotContain("privileged_host_port");
        lower.Should().NotContain("launched elevated");
        lower.Should().NotContain("no `--session`");

        lower.Should().Contain("install-time");
        lower.Should().Contain("elevation");
        Regex.IsMatch(readme, @"(?is)(install-time[^\n]{0,120}(elevation|only)|elevation[^\n]{0,120}install-time)")
            .Should().BeTrue("README should describe elevation as install-time-only");
        Regex.IsMatch(lower, @"non-elevated[^\n]{0,100}default|default[^\n]{0,100}non-elevated")
            .Should().BeTrue("README should describe the non-elevated default session");
        readme.Should().Contain("wslc-cli-<user>");
        readme.Should().Contain("wslc-cli-admin-<user>");
        readme.Should().Contain("wslc --session");
        readme.Should().Contain("ERROR_ELEVATION_REQUIRED");
        readme.Should().Contain("not migrated");
    }

    [Fact]
    public void DeploymentSkill_ShouldDescribeNonElevatedSessionAndAdministratorStoreWithoutRunAsWorkflow()
    {
        var skill = ReadSource(".github", "skills", "deploying-to-wincontainer", "SKILL.md");
        var lower = skill.ToLowerInvariant();

        lower.Should().NotContain("elevated admin session");
        lower.Should().NotContain("admin session");
        lower.Should().NotContain("no `--session`");
        lower.Should().NotContain("-verb runas");
        lower.Should().NotContain("load the tar and run the container in the admin session");

        skill.Should().Contain("non-elevated");
        skill.Should().Contain("wslc-cli-<user>");
        skill.Should().Contain("wslc-cli-admin-<user>");
        skill.Should().Contain("wslc --session");
        skill.Should().Contain("ERROR_ELEVATION_REQUIRED");
        skill.Should().Contain("not migrated");
    }

    [Fact]
    public void McpServerInstructions_ShouldDirectSessionVisibilityToDeploymentSkillWithoutElevationHint()
    {
        var instructions = WinContainers.Service.Mcp.WincontainerSkillCatalog.ServerInstructions;

        instructions.Should().Contain("session-visibility troubleshooting");
        instructions.Should().NotContain("elevated-session troubleshooting");
        instructions.Should().Contain("skill://wincontainer/deploying-to-wincontainer/SKILL.md");
        instructions.Should().Contain(WinContainers.Service.Mcp.WincontainerSkillCatalog.DeploymentSkillUri);
    }

    private static string ExtractInfoBar(string source, string name)
    {
        var nameIndex = source.IndexOf($"x:Name=\"{name}\"", StringComparison.Ordinal);
        nameIndex.Should().BeGreaterThanOrEqualTo(0, $"{name} element should exist");
        var start = source.LastIndexOf("<InfoBar", nameIndex, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0);
        var selfClose = source.IndexOf("/>", nameIndex, StringComparison.Ordinal);
        var close = source.IndexOf("</InfoBar>", nameIndex, StringComparison.Ordinal);
        var end = selfClose >= 0 && (close < 0 || selfClose < close)
            ? selfClose + 2
            : close + "</InfoBar>".Length;
        return source[start..end];
    }

    private static string ReadSource(params string[] segments)
        => File.ReadAllText(GetRepositoryPath(segments));

    private static bool IsBuildOutput(string path)
    {
        var segments = path.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(segment =>
            string.Equals(segment, "bin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(segment, "obj", StringComparison.OrdinalIgnoreCase));
    }

    private static string GetRepositoryPath(params string[] segments)
    {
        var pathParts = new List<string>
        {
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "..",
            ".."
        };
        pathParts.AddRange(segments);
        return Path.GetFullPath(Path.Combine(pathParts.ToArray()));
    }

    private static string ExtractMethod(string source, string methodName)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        var signature = new Regex($@"\b{Regex.Escape(methodName)}\s*\(");
        for (var index = 0; index < lines.Length; index++)
        {
            var trimmed = lines[index].TrimStart();
            if (trimmed.Length == lines[index].Length ||
                !(trimmed.StartsWith("private ", StringComparison.Ordinal)
                  || trimmed.StartsWith("public ", StringComparison.Ordinal)
                  || trimmed.StartsWith("internal ", StringComparison.Ordinal)
                  || trimmed.StartsWith("protected ", StringComparison.Ordinal)
                  || trimmed.StartsWith("static ", StringComparison.Ordinal))
                || !signature.IsMatch(lines[index]))
            {
                continue;
            }

            var indent = lines[index][..(lines[index].Length - trimmed.Length)];
            var closing = indent + "}";
            for (var end = index + 1; end < lines.Length; end++)
            {
                if (lines[end].TrimEnd() == closing)
                {
                    return string.Join("\n", lines[index..(end + 1)]);
                }
            }
        }

        throw new InvalidOperationException($"Method '{methodName}' was not found in the source.");
    }
}
