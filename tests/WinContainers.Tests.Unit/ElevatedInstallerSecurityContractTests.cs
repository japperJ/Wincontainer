using System.Text.RegularExpressions;
using FluentAssertions;

namespace WinContainers.Tests.Unit;

public sealed class ElevatedInstallerSecurityContractTests
{
    [Fact]
    public void OnboardingElevatedCommand_ShouldEncodeScriptsWithoutStagingExecutableFiles()
    {
        var source = ReadSource("src", "WinContainers.App", "Services", "ElevatedCommandRunner.cs");

        source.Should().NotContain("command.ps1");
        source.Should().NotContain("launcher.ps1");
        source.Should().Contain("Encoding.Unicode.GetBytes(command)");
        source.Should().Contain("-EncodedCommand");
        source.Should().Contain("Convert.ToBase64String(Encoding.Unicode.GetBytes(launcher))");
        source.Should().Contain("File.ReadAllTextAsync(logPath)");
        source.Should().Contain("startInfo.ArgumentList.Add(\"-Command\")");
        source.Should().NotContain("Encoding.Unicode.GetBytes(elevatedCommand)");
    }

    [Fact]
    public void WslcUpdateMsiInstall_ShouldStageUnderRestrictedProgramDataDirectoryAndHoldReadHandle()
    {
        var source = ReadSource("src", "WinContainers.App", "Services", "WslcUpdateService.cs");
        var staging = ReadSource("src", "WinContainers.App", "Services", "ElevatedInstallerStaging.cs");

        source.Should().Contain("ElevatedInstallerStaging.PrepareScript");
        source.Should().Contain("Remove-Item -LiteralPath $path -Force");
        source.Should().Contain("[System.IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)");
        source.Should().Contain("$file.Dispose()");
        source.Should().Contain("Remove-Item -LiteralPath $stageDir -Recurse -Force");
        AssertProtectedStagingRoot(staging);
    }

    [Fact]
    public void WslcUpdateService_ShouldStageInRestrictedDirectoryAndHoldReadHandleThroughInstallerExit()
    {
        var source = ReadSource("src", "WinContainers.App", "Services", "WslcUpdateService.cs");
        var runner = ReadSource("src", "WinContainers.App", "Services", "ElevatedCommandRunner.cs");
        var staging = ReadSource("src", "WinContainers.App", "Services", "ElevatedInstallerStaging.cs");

        source.Should().NotContain("Path.GetTempPath()");
        source.Should().Contain("ElevatedInstallerStaging.PrepareScript");
        source.Should().Contain("FileShare]::Read");
        source.Should().Contain("ComputeHash");
        source.Should().Contain("msiexec");
        source.Should().Contain("await ElevatedCommandRunner.RunAsync(script, 1200, cancellationToken)");

        runner.Should().Contain("-EncodedCommand");
        runner.Should().Contain("$p.WaitForExit()");
        runner.Should().Contain("$child = [System.Diagnostics.Process]::Start($psi)");
        runner.Should().Contain("exit $p.ExitCode");
        runner.Should().Contain("File.ReadAllTextAsync(logPath)");
        runner.Should().Contain("TryDeleteTempDirectory(invocationDir)");
        AssertProtectedStagingRoot(staging);
    }

    [Fact]
    public void AppManifest_ShouldKeepAsInvokerExecutionLevel()
    {
        var manifest = ReadSource("src", "WinContainers.App", "app.manifest");

        manifest.Should().Contain("level=\"asInvoker\"");
        manifest.Should().NotContain("requireAdministrator");
        manifest.Should().NotContain("highestAvailable");
    }

    [Fact]
    public void OnboardingViewModel_ShouldKeepElevationScopedToPrerequisiteInstallActions()
    {
        var source = ReadSource("src", "WinContainers.App", "ViewModels", "OnboardingViewModel.cs");
        var runner = ReadSource("src", "WinContainers.App", "Services", "ElevatedCommandRunner.cs");
        var installWsl2 = ExtractMethod(source, "InstallWsl2Async");
        var fixVirtualization = ExtractMethod(source, "FixVirtualizationAsync");

        installWsl2.Should().Contain("await ElevatedCommandRunner.RunAsync(");
        fixVirtualization.Should().Contain("await ElevatedCommandRunner.RunAsync(");
        source.Should().NotContain("-Verb RunAs");
        source.Should().NotContain("-EncodedCommand");
        source.Should().NotContain("RunElevatedCommandAsync");
        source.Should().NotContain("TryDeleteTempDirectory");

        runner.Should().Contain("$psi.Verb = 'runas'");
        runner.Should().Contain("-EncodedCommand");
        runner.Should().Contain("Encoding.Unicode.GetBytes(command)");
        runner.Should().Contain("Encoding.Unicode.GetBytes(launcher)");
        runner.Should().Contain("startInfo.ArgumentList.Add(\"-Command\")");
        runner.Should().Contain("File.ReadAllTextAsync(logPath)");

        Regex.Matches(source, @"\bElevatedCommandRunner\.RunAsync\s*\(").Count
            .Should().Be(2, "the shared helper is called only by the two prerequisite install actions");
    }

    [Fact]
    public void OnboardingPage_ShouldNotOfferSeparateWslcInstall()
    {
        var page = ReadSource("src", "WinContainers.App", "Pages", "OnboardingPage.xaml");
        var pageCode = ReadSource("src", "WinContainers.App", "Pages", "OnboardingPage.xaml.cs");
        var viewModel = ReadSource("src", "WinContainers.App", "ViewModels", "OnboardingViewModel.cs");

        page.Should().NotContain("InstallWslcButton");
        pageCode.Should().NotContain("InstallWslc");
        viewModel.Should().NotContain("InstallWslcAsync");
        viewModel.Should().Contain("Win32_OptionalFeature");
        viewModel.Should().Contain("HCS_E_SERVICE_NOT_AVAILABLE");
        viewModel.Should().Contain("FixVirtualizationAsync");
        viewModel.Should().NotContain("Microsoft-Windows-Subsystem-Linux");
    }

    [Fact]
    public void ElevatedCommandRunner_ShouldEncodeOnlyTwoScriptLayers()
    {
        var source = ReadSource("src", "WinContainers.App", "Services", "ElevatedCommandRunner.cs");

        source.Should().NotContain("elevatedLauncher");
        source.Should().NotContain("encodedElevatedLauncher");
        Regex.Matches(source, @"Convert\.ToBase64String\(").Count
            .Should().Be(2, "triple base64 encoding pushes the outer powershell command line past Windows' 32,767-character limit");
    }

    [Fact]
    public void AppSources_ShouldRequestElevationOnlyInSharedElevatedCommandRunner()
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
    }

    [Fact]
    public void ElevatedCommandRunner_ShouldRequestElevationThroughANonElevatedOuterPowerShell()
    {
        var source = ReadSource("src", "WinContainers.App", "Services", "ElevatedCommandRunner.cs");
        var run = ExtractMethod(source, "RunAsync");

        source.Should().NotContain("UseShellExecute = true");
        source.Should().NotContain("Verb = \"runas\"");
        Regex.IsMatch(source, @"(?i)Verb\s*=\s*""runas""").Should().BeFalse();

        run.Should().Contain("UseShellExecute = false");
        run.Should().Contain("CreateNoWindow = true");
        run.Should().Contain("startInfo.ArgumentList.Add(\"-Command\")");
        run.Should().Contain("powershell.exe");
        run.Should().Contain("-EncodedCommand");
        run.Should().Contain("ProcessStartInfo");
        run.Should().Contain("$psi.UseShellExecute = $true");
        run.Should().Contain("$psi.Verb = 'runas'");
        run.Should().Contain("$p = [System.Diagnostics.Process]::Start($psi)");
        run.Should().Contain("$p.WaitForExit()");
        run.Should().Contain("exit $p.ExitCode");
        run.Should().Contain("File.ReadAllTextAsync(logPath)");
        run.Should().Contain("TryDeleteTempDirectory(invocationDir)");
    }

    [Fact]
    public void ElevatedCommandRunner_ShouldMapOnlyDeclinedUacToExitCode1223()
    {
        var source = ReadSource("src", "WinContainers.App", "Services", "ElevatedCommandRunner.cs");
        var run = ExtractMethod(source, "RunAsync");

        run.Should().Contain("$psi.Verb = 'runas'");
        run.Should().Contain("if ($null -eq $p)");
        run.Should().Contain("$exception -is [System.ComponentModel.Win32Exception]");
        run.Should().Contain("$code = $exception.NativeErrorCode");
        run.Should().Contain("if ($code -eq 1223) { exit 1223 }");
        run.Should().Contain("exit 1");
        run.Should().Contain("Out-File -FilePath '{escapedLogPath}' -Append");
        Regex.Matches(run, @"\bexit 1223\b").Count.Should().Be(1);
        Regex.Matches(run, @"\bexit 1\b").Count.Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public void ElevatedCommandRunner_ShouldKillTimedOutProcessTreeAndCleanupOnEveryExitPath()
    {
        var source = ReadSource("src", "WinContainers.App", "Services", "ElevatedCommandRunner.cs");
        var run = ExtractMethod(source, "RunAsync");

        run.Should().Contain("var invocationDir = Path.Combine");
        run.Should().Contain("Directory.CreateDirectory(invocationDir)");
        run.Should().Contain("output.log");
        run.Should().Contain("var cancelFlagPath = Path.Combine(invocationDir, \"cancel.flag\")");
        run.Should().Contain("cancellationToken.Register");
        run.Should().Contain("Test-Path -LiteralPath '{escapedCancelFlagPath}'");
        run.Should().Contain("taskkill.exe /PID $child.Id /T /F");
        run.Should().Contain("$child.WaitForExit(10000)");
        run.Should().Contain("exit 124");
        run.Should().Contain("await process.WaitForExitAsync()");
        run.Should().Contain("Command timed out after {timeoutSeconds} seconds.");
        run.Should().Contain("finally");
        run.Should().Contain("TryDeleteTempDirectory(invocationDir)");
        source.Should().NotContain("Kill(entireProcessTree: true)");
    }

    [Fact]
    public void WslcUpdateService_ShouldRunElevatedInstallThroughSharedHelperWithoutDirectProcessStart()
    {
        var source = ReadSource("src", "WinContainers.App", "Services", "WslcUpdateService.cs");
        var install = ExtractMethod(source, "InstallAsync");

        source.Should().NotContain("Process.Start");
        source.Should().NotContain("UseShellExecute = true");
        source.Should().NotContain("Verb = \"runas\"");
        Regex.IsMatch(source, @"(?i)Verb\s*=\s*""runas""").Should().BeFalse();
        source.Should().NotContain("-Verb RunAs");
        source.Should().NotContain("-EncodedCommand");
        source.Should().NotContain("TryKill");

        install.Should().Contain("await ElevatedCommandRunner.RunAsync(script, 1200, cancellationToken)");
        install.Should().Contain("ElevatedInstallerStaging.PrepareScript");
        install.Should().Contain("FileShare]::Read");
        install.Should().Contain("ComputeHash");
        install.Should().Contain("hash verification failed");
        install.Should().Contain("msiexec");
        install.Should().Contain("Remove-Item");
        install.Should().Contain("0, 3010");
    }

    [Fact]
    public void WslcUpdateService_ShouldTreatDeclinedUacAsCancelledAndAllowSuccessExitCodesWithoutRetry()
    {
        var source = ReadSource("src", "WinContainers.App", "Services", "WslcUpdateService.cs");
        var runner = ReadSource("src", "WinContainers.App", "Services", "ElevatedCommandRunner.cs");
        var install = ExtractMethod(source, "InstallAsync");

        install.Should().Contain("1223");
        Regex.IsMatch(install, @"throw\s+new\s+OperationCanceledException").Should().BeTrue();
        install.Should().Contain("Update cancelled");
        install.Should().Contain("InvalidOperationException");
        install.Should().Contain("result.Output");
        install.Should().Contain("await ElevatedCommandRunner.RunAsync(script, 1200, cancellationToken)");
        Regex.IsMatch(install, @"0\s+or\s+3010|\[\s*0\s*,\s*3010\s*\]|@\(\s*0\s*,\s*3010\s*\)")
            .Should().BeTrue("exit codes 0 and 3010 are successful installer exits");
        Regex.IsMatch(install, @"\b(for|foreach|while)\s*\(|\bdo\s*\{")
            .Should().BeFalse("the update must not retry automatically");
        source.Should().NotContain("WaitForExit");
        runner.Should().Contain("await process.WaitForExitAsync(");
    }

    private static void AssertProtectedStagingRoot(string staging)
    {
        staging.Should().Contain("System.Environment+SpecialFolder]::CommonApplicationData");
        staging.Should().Contain("Join-Path $programData 'WinContainers'");
        staging.Should().Contain("[IO.FileAttributes]::ReparsePoint");
        staging.Should().Contain("Assert-RealDirectory $root");
        staging.Should().Contain("Assert-RealDirectory $stageDir");
        staging.Should().Contain("/setowner");
        staging.Should().Contain("icacls.exe");
        staging.Should().Contain("S-1-5-32-544");
        staging.Should().Contain("S-1-5-18");
        staging.Should().Contain("/inheritance:r /grant:r");
        staging.Should().Contain("[guid]::NewGuid().ToString('N')");
    }

    private static string ReadSource(params string[] segments)
        => File.ReadAllText(GetRepositoryPath(segments));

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

    private static bool IsBuildOutput(string path)
    {
        var segments = path.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(segment =>
            string.Equals(segment, "bin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(segment, "obj", StringComparison.OrdinalIgnoreCase));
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
