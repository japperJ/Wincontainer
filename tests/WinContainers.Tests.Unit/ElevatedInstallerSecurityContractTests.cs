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
    }

    [Fact]
    public void OnboardingMsiInstall_ShouldStageUnderRestrictedProgramDataDirectoryAndHoldReadHandle()
    {
        var source = ReadSource("src", "WinContainers.App", "ViewModels", "OnboardingViewModel.cs");

        source.Should().Contain("$env:ProgramData");
        source.Should().Contain("[guid]::NewGuid().ToString('N')");
        source.Should().Contain("icacls.exe");
        source.Should().Contain("S-1-5-32-544");
        source.Should().Contain("S-1-5-18");
        source.Should().Contain("/inheritance:r /grant:r");
        source.Should().Contain("Remove-Item -LiteralPath $path -Force");
        source.Should().Contain("[System.IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)");
        source.Should().Contain("$file.Dispose()");
        source.Should().Contain("Remove-Item -LiteralPath $stageDir -Recurse -Force");
    }

    [Fact]
    public void WslcUpdateService_ShouldStageInRestrictedDirectoryAndHoldReadHandleThroughInstallerExit()
    {
        var source = ReadSource("src", "WinContainers.App", "Services", "WslcUpdateService.cs");

        source.Should().NotContain("Path.GetTempPath()");
        source.Should().Contain("$env:ProgramData");
        source.Should().Contain("[guid]::NewGuid().ToString('N')");
        source.Should().Contain("icacls.exe");
        source.Should().Contain("S-1-5-32-544");
        source.Should().Contain("S-1-5-18");
        source.Should().Contain("FileShare]::Read");
        source.Should().Contain("-EncodedCommand");
        source.Should().Contain("await installer.WaitForExitAsync(cancellationToken)");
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
