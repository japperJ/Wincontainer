namespace WinContainers_App.Services;

internal static class ElevatedInstallerStaging
{
    /// <summary>
    /// Prepares an admin-owned staging root under the machine-wide ProgramData folder and rejects
    /// reparse points so an unprivileged process cannot redirect the installer path with a junction.
    /// Leaves the root protected and returns a per-run staging directory in <c>$stageDir</c>.
    /// </summary>
    public const string PrepareScript =
        "$ErrorActionPreference = 'Stop'; " +
        "$programData = [System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::CommonApplicationData); " +
        "$root = Join-Path $programData 'WinContainers'; " +
        "function Assert-RealDirectory([string]$p) { if (Test-Path -LiteralPath $p) { " +
        "$item = Get-Item -LiteralPath $p -Force; " +
        "if (-not $item.PSIsContainer) { throw ('Staging path is not a directory: ' + $p) }; " +
        "if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw ('Staging path is a reparse point: ' + $p) } } }; " +
        "Assert-RealDirectory $programData; " +
        "if (-not (Test-Path -LiteralPath $root)) { New-Item -ItemType Directory -Path $root -Force | Out-Null }; " +
        "Assert-RealDirectory $root; " +
        "& icacls.exe $root /setowner '*S-1-5-32-544' | Out-Null; if ($LASTEXITCODE -ne 0) { throw 'Failed to set staging root owner.' }; " +
        "& icacls.exe $root /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)(F)' '*S-1-5-18:(OI)(CI)(F)' | Out-Null; if ($LASTEXITCODE -ne 0) { throw 'Failed to secure staging root.' }; " +
        "Assert-RealDirectory $root; " +
        "$stageDir = Join-Path $root ('wslc-' + [guid]::NewGuid().ToString('N')); " +
        "New-Item -ItemType Directory -Path $stageDir -Force | Out-Null; " +
        "Assert-RealDirectory $stageDir; " +
        "& icacls.exe $stageDir /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)(F)' '*S-1-5-18:(OI)(CI)(F)' | Out-Null; if ($LASTEXITCODE -ne 0) { throw 'Failed to secure staging directory.' }; " +
        "Assert-RealDirectory $stageDir; ";
}
