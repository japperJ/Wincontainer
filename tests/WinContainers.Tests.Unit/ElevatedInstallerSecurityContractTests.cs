using FluentAssertions;

namespace WinContainers.Tests.Unit;

public sealed class ElevatedInstallerSecurityContractTests
{
    [Fact]
    public void OnboardingElevatedCommand_ShouldEncodeScriptsWithoutStagingExecutableFiles()
    {
        var source = ReadSource("src", "WinContainers.App", "ViewModels", "OnboardingViewModel.cs");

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
    public void OnboardingMsiInstall_ShouldStageUnderRestrictedProgramDataDirectoryAndHoldReadHandle()
    {
        var source = ReadSource("src", "WinContainers.App", "ViewModels", "OnboardingViewModel.cs");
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
        var staging = ReadSource("src", "WinContainers.App", "Services", "ElevatedInstallerStaging.cs");

        source.Should().NotContain("Path.GetTempPath()");
        source.Should().Contain("ElevatedInstallerStaging.PrepareScript");
        source.Should().Contain("FileShare]::Read");
        source.Should().Contain("-EncodedCommand");
        source.Should().Contain("await installer.WaitForExitAsync(cancellationToken)");
        AssertProtectedStagingRoot(staging);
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
        return File.ReadAllText(Path.GetFullPath(Path.Combine(pathParts.ToArray())));
    }
}
