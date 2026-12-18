using System.Diagnostics;
using System.Text;
using WinContainers.Core;
using WinContainers.Runtime;
using WinContainers_App.Services;
using LogLevel = WinContainers_App.Services.LogLevel;

namespace WinContainers_App.ViewModels;

public partial class OnboardingViewModel : ViewModelBase
{
    private readonly IOutputService _output;
    private readonly WslcUpdateService _wslcUpdates;

    private bool _wsl2Available;
    public bool Wsl2Available
    {
        get => _wsl2Available;
        set => SetProperty(ref _wsl2Available, value);
    }

    private string _wsl2Status = "Checking...";
    public string Wsl2Status
    {
        get => _wsl2Status;
        set => SetProperty(ref _wsl2Status, value);
    }

    private bool _wsl2UpdateRequired;
    public bool Wsl2UpdateRequired
    {
        get => _wsl2UpdateRequired;
        set => SetProperty(ref _wsl2UpdateRequired, value);
    }

    public string Wsl2ActionLabel => Wsl2UpdateRequired ? "Update" : "Install";

    private bool _wslcAvailable;
    public bool WslcAvailable
    {
        get => _wslcAvailable;
        set => SetProperty(ref _wslcAvailable, value);
    }

    private string _wslcStatus = "Checking...";
    public string WslcStatus
    {
        get => _wslcStatus;
        set => SetProperty(ref _wslcStatus, value);
    }

    private bool _virtualizationAvailable;
    public bool VirtualizationAvailable
    {
        get => _virtualizationAvailable;
        set => SetProperty(ref _virtualizationAvailable, value);
    }

    private string _virtualizationStatus = "Checking...";
    public string VirtualizationStatus
    {
        get => _virtualizationStatus;
        set => SetProperty(ref _virtualizationStatus, value);
    }

    private bool _windowsVersionOk = true;
    public bool WindowsVersionOk
    {
        get => _windowsVersionOk;
        set => SetProperty(ref _windowsVersionOk, value);
    }

    private string _windowsVersionStatus = "Windows 11 detected";
    public string WindowsVersionStatus
    {
        get => _windowsVersionStatus;
        set => SetProperty(ref _windowsVersionStatus, value);
    }

    private bool _isChecking;
    public bool IsChecking
    {
        get => _isChecking;
        set => SetProperty(ref _isChecking, value);
    }

    private bool _isInstalling;
    public bool IsInstalling
    {
        get => _isInstalling;
        set => SetProperty(ref _isInstalling, value);
    }

    private string _installProgress = "";
    public string InstallProgress
    {
        get => _installProgress;
        set => SetProperty(ref _installProgress, value);
    }

    public bool AllPrerequisitesMet => Wsl2Available && WslcAvailable;

    public OnboardingViewModel(IOutputService output, WslcUpdateService wslcUpdates)
    {
        _output = output;
        _wslcUpdates = wslcUpdates;
    }

    public async Task CheckAllAsync()
    {
        IsChecking = true;
        _output.Write("Checking prerequisites...", LogLevel.Info);

        await CheckWsl2Async();
        await CheckWslcAsync();
        await CheckVirtualizationAsync();
        CheckWindowsVersion();

        OnPropertyChanged(nameof(AllPrerequisitesMet));
        IsChecking = false;

        if (AllPrerequisitesMet)
        {
            _output.Write("All prerequisites met!", LogLevel.Info);
        }
        else
        {
            _output.Write("Some prerequisites are missing. Install them to continue.", LogLevel.Warning);
        }
    }

    private async Task CheckWsl2Async()
    {
        try
        {
            if (string.IsNullOrEmpty(RuntimeTools.ResolveExecutablePath("wsl")))
            {
                MarkWslNotInstalled();
                return;
            }

            var result = await RunPowerShellCommandAsync("wsl --version");
            var output = NormalizeCommandOutput(result.Output);
            var version = result.ExitCode == 0 ? WslVersionParser.Parse(output) : null;
            if (version is null)
            {
                if (!await IsWslInstalledAsync())
                {
                    MarkWslNotInstalled();
                    return;
                }

                MarkWslVersionUndetermined();
                return;
            }

            Wsl2Available = WslVersionParser.IsSupported(version);
            Wsl2UpdateRequired = !Wsl2Available;
            Wsl2Status = Wsl2Available
                ? $"WSL {version} detected"
                : $"WSL {version} is older than {WslVersionParser.MinimumVersion} — update required (run wsl --update)";
        }
        catch
        {
            MarkWslVersionUndetermined();
        }
    }

    private async Task<bool> IsWslInstalledAsync()
    {
        var status = await RunPowerShellCommandAsync("wsl --status");
        return status.ExitCode == 0;
    }

    private void MarkWslNotInstalled()
    {
        Wsl2Available = false;
        Wsl2UpdateRequired = false;
        Wsl2Status = "WSL not installed";
    }

    private void MarkWslVersionUndetermined()
    {
        Wsl2Available = false;
        Wsl2UpdateRequired = true;
        Wsl2Status = "Could not determine WSL version — update WSL";
    }

    private async Task RecheckWsl2Async()
    {
        try
        {
            await CheckWsl2Async();
        }
        catch
        {
            MarkWslVersionUndetermined();
        }

        OnPropertyChanged(nameof(AllPrerequisitesMet));
    }

    private async Task RecheckWslcAsync()
    {
        await CheckWslcAsync();
        OnPropertyChanged(nameof(AllPrerequisitesMet));
    }

    private async Task CheckWslcAsync()
    {
        try
        {
            var wslcPath = RuntimeTools.ResolveExecutablePath("wslc");
            if (string.IsNullOrEmpty(wslcPath))
            {
                WslcAvailable = false;
                WslcStatus = "WSLC is not installed or not on PATH";
                return;
            }

            var result = await RunCommandAsync($"\"{wslcPath}\" --version");
            var output = NormalizeCommandOutput(result.Output);
            if (result.ExitCode != 0)
            {
                WslcAvailable = false;
                WslcStatus = $"WSLC is not installed ({output})";
                return;
            }

            var runtimeResult = await RunCommandAsync($"\"{wslcPath}\" {WslcCommands.ContainerPs()}");
            var runtimeOutput = NormalizeCommandOutput(runtimeResult.Output);
            WslcAvailable = runtimeResult.ExitCode == 0;
            WslcStatus = WslcAvailable
                ? FormatWslcStatus(output)
                : $"WSLC runtime is unavailable ({runtimeOutput})";
        }
        catch
        {
            WslcAvailable = false;
            WslcStatus = "WSLC is not available";
        }
    }

    private static string FormatWslcStatus(string output) =>
        $"WSLC is installed: version {WslcVersionFormatter.Format(output)}";

    private async Task CheckVirtualizationAsync()
    {
        try
        {
            var result = await RunPowerShellCommandAsync("systeminfo");
            var output = NormalizeCommandOutput(result.Output);
            var firmwareDisabled = output.Contains("Virtualization Enabled In Firmware: No", StringComparison.OrdinalIgnoreCase);
            var firmwareEnabled = output.Contains("Virtualization Enabled In Firmware: Yes", StringComparison.OrdinalIgnoreCase);
            var platformReady = output.Contains("A hypervisor has been detected", StringComparison.OrdinalIgnoreCase);

            VirtualizationAvailable = !firmwareDisabled && (firmwareEnabled || platformReady);
            VirtualizationStatus = firmwareDisabled
                ? "Virtualization is disabled in firmware/BIOS"
                : VirtualizationAvailable
                    ? "Virtualization is enabled"
                    : "Virtualization is not available; enable Virtual Machine Platform and BIOS virtualization";
        }
        catch
        {
            VirtualizationAvailable = false;
            VirtualizationStatus = "Unable to check virtualization status";
        }
    }

    private void CheckWindowsVersion()
    {
        var version = Environment.OSVersion.Version;
        WindowsVersionOk = version.Major >= 10 && version.Build >= 22000;
        WindowsVersionStatus = WindowsVersionOk
            ? $"Windows 11 (build {version.Build}) detected"
            : $"Windows {version.Major}.{version.Minor} (build {version.Build}) - Windows 11 required";
    }

    private sealed record WslActionFlow(
        string StartProgress,
        string StartLog,
        string Command,
        string ElevatedStart,
        string ElevatedCompletion,
        string SuccessProgress,
        string SuccessLog,
        string FailureProgress,
        string FailureLogPrefix,
        string ErrorLogPrefix);

    private static readonly WslActionFlow InstallWsl2Flow = new(
        StartProgress: "Installing WSL2 (this may take several minutes)...",
        StartLog: "Installing WSL2... Downloading from Windows Update if needed.",
        Command: "wsl --install --no-distribution",
        ElevatedStart: "Write-Output 'Enabling WSL2 and Virtual Machine Platform features...'; ",
        ElevatedCompletion: "Write-Output 'WSL2 install command completed.'",
        SuccessProgress: "WSL2 installed. Checking status...",
        SuccessLog: "WSL2 installation completed. A reboot may be required.",
        FailureProgress: "WSL2 installation failed. Check output for details.",
        FailureLogPrefix: "WSL2 installation failed",
        ErrorLogPrefix: "WSL2 installation error");

    private static readonly WslActionFlow UpdateWslFlow = new(
        StartProgress: "Updating WSL (this may take several minutes)...",
        StartLog: "Updating WSL...",
        Command: "wsl --update",
        ElevatedStart: "Write-Output 'Updating WSL...'; ",
        ElevatedCompletion: "Write-Output 'WSL update command completed.'",
        SuccessProgress: "WSL updated. Checking status...",
        SuccessLog: "WSL update completed. Checking version...",
        FailureProgress: "WSL update failed. Check output for details.",
        FailureLogPrefix: "WSL update failed",
        ErrorLogPrefix: "WSL update error");

    public async Task InstallWsl2Async()
    {
        var flow = Wsl2UpdateRequired ? UpdateWslFlow : InstallWsl2Flow;
        IsInstalling = true;
        InstallProgress = flow.StartProgress;
        _output.Write(flow.StartLog, LogLevel.Info);

        var succeeded = false;
        try
        {
            var result = await RunElevatedCommandAsync(
                flow.ElevatedStart +
                "$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User'); " +
                $"{flow.Command}; $wslExitCode = $LASTEXITCODE; " +
                flow.ElevatedCompletion + "; exit $wslExitCode", 600);
            _output.Write(result.Output, LogLevel.Info);

            if (result.ExitCode == 0)
            {
                InstallProgress = flow.SuccessProgress;
                succeeded = true;
            }
            else
            {
                InstallProgress = flow.FailureProgress;
                _output.Write(
                    $"{flow.FailureLogPrefix} (exit {result.ExitCode}): {result.Output}",
                    LogLevel.Error);
            }
        }
        catch (Exception ex)
        {
            InstallProgress = $"Installation error: {ex.Message}";
            _output.Write($"{flow.ErrorLogPrefix}: {ex.Message}", LogLevel.Error);
        }
        finally
        {
            await RecheckWsl2Async();
            await RecheckWslcAsync();
            if (succeeded)
            {
                _output.Write(flow.SuccessLog, LogLevel.Info);
            }
            IsInstalling = false;
        }
    }

    public async Task InstallWslcAsync()
    {
        IsInstalling = true;
        InstallProgress = "Looking up the latest WSLC release...";
        _output.Write("Resolving the latest generally available WSLC release...", LogLevel.Info);

        WslcUpdateInfo? release;
        try
        {
            release = await _wslcUpdates.GetLatestReleaseAsync();
        }
        catch (Exception ex)
        {
            IsInstalling = false;
            InstallProgress = "Could not check for a WSLC release. Check your internet connection.";
            _output.Write($"WSLC release lookup failed: {ex.Message}", LogLevel.Error);
            return;
        }

        if (release is null)
        {
            IsInstalling = false;
            InstallProgress = "No generally available WSLC release was found.";
            _output.Write("No generally available WSLC release was found on GitHub.", LogLevel.Error);
            return;
        }

        InstallProgress = $"Installing WSLC {release.Version} (download + install can take several minutes)...";
        _output.Write($"Installing WSLC {release.Version} (WSL Containers)...", LogLevel.Info);

        try
        {
            var result = await RunElevatedCommandAsync(
                 ElevatedInstallerStaging.PrepareScript +
                 $"$url = '{EscapePowerShellString(release.DownloadUrl)}'; " +
                 "$path = Join-Path $stageDir 'wslc.msi'; " +
                 "try { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }; " +
                 $"$expected = '{release.Sha256.ToUpperInvariant()}'; " +
                 $"Write-Output 'Downloading WSL {release.Version} MSI...'; Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $path; " +
                 "$file = [System.IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read); " +
                 "try { $hashAlgorithm = [System.Security.Cryptography.SHA256]::Create(); " +
                 "try { $hash = [BitConverter]::ToString($hashAlgorithm.ComputeHash($file)).Replace('-', '') } finally { $hashAlgorithm.Dispose() }; " +
                 "if ($hash -ne $expected) { throw 'WSLC installer hash verification failed.' }; " +
                 $"Write-Output 'Installing WSL {release.Version} MSI (this can take several minutes)...'; " +
                "$log = Join-Path $env:LOCALAPPDATA 'WinContainers\\wsl-install.log'; " +
                "$installer = Start-Process msiexec.exe -ArgumentList '/i', $path, '/qn', '/norestart', '/l*v', $log -Wait -PassThru; " +
                "if ($installer.ExitCode -notin @(0, 3010)) { exit $installer.ExitCode }; " +
                  $"Write-Output ('WSL {release.Version} installed. MSI exit code: ' + $installer.ExitCode); Write-Output ('MSI log: ' + $log); " +
                 "} finally { $file.Dispose() } } finally { Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue; Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue }", 1200);
            _output.Write(result.Output, LogLevel.Info);

            if (result.ExitCode == 0)
            {
                InstallProgress = "WSLC installed. Checking status...";
                await CheckWslcAsync();
                await RecheckWsl2Async();
                _output.Write("WSLC installation completed. Restart Windows if wslc is not available yet.", LogLevel.Info);
            }
            else
            {
                InstallProgress = "WSLC installation failed. Check output for details.";
                _output.Write($"WSLC installation failed (exit {result.ExitCode}): {result.Output}", LogLevel.Error);
            }
        }
        catch (Exception ex)
        {
            InstallProgress = $"Installation error: {ex.Message}";
            _output.Write($"WSLC installation error: {ex.Message}", LogLevel.Error);
        }
        finally
        {
            IsInstalling = false;
        }
    }

    public void MarkOnboardingComplete()
    {
        var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var markerPath = Path.Combine(appDataPath, "WinContainers", ".first-run-complete");
        var directory = Path.GetDirectoryName(markerPath);

        if (directory != null && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(markerPath, DateTime.UtcNow.ToString("O"));
        _output.Write("Onboarding marked as complete.", LogLevel.Info);
    }

    public static bool IsFirstRun()
    {
        var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var markerPath = Path.Combine(appDataPath, "WinContainers", ".first-run-complete");
        return !File.Exists(markerPath);
    }

    private static async Task<(int ExitCode, string Output)> RunPowerShellCommandAsync(string command, int timeoutSeconds = 15)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -Command \"$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User'); {command}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(stdoutTask, stderrTask);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException ex)
            {
                Debug.WriteLine($"[Onboarding] Timed-out process already exited: {ex.Message}");
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                Debug.WriteLine($"[Onboarding] Failed to kill timed-out process: {ex.Message}");
            }

            return (-1, $"Command timed out after {timeoutSeconds} seconds.");
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        var output = string.IsNullOrEmpty(stderr) ? stdout : $"{stdout}\n{stderr}";
        return (process.ExitCode, output.Trim());
    }

    private static async Task<(int ExitCode, string Output)> RunCommandAsync(string command, int timeoutSeconds = 15)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {command}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(stdoutTask, stderrTask);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException ex)
            {
                Debug.WriteLine($"[Onboarding] Timed-out process already exited: {ex.Message}");
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                Debug.WriteLine($"[Onboarding] Failed to kill timed-out process: {ex.Message}");
            }

            return (-1, $"Command timed out after {timeoutSeconds} seconds.");
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        var output = string.IsNullOrEmpty(stderr) ? stdout : $"{stdout}\n{stderr}";
        return (process.ExitCode, output.Trim());
    }

    private static async Task<(int ExitCode, string Output)> RunElevatedCommandAsync(string command, int timeoutSeconds)
    {
        var scriptDir = Path.Combine(Path.GetTempPath(), "WinContainers");
        var runId = Guid.NewGuid().ToString("N");
        var invocationDir = Path.Combine(scriptDir, $"elevated-{runId}");
        Directory.CreateDirectory(invocationDir);
        var logPath = Path.Combine(invocationDir, "output.log");

        try
        {
            var escapedLogPath = EscapePowerShellString(logPath);
            var encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
            var launcher = "$ErrorActionPreference = 'Stop'; " +
                "try {\n" +
            $"    & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand '{encodedScript}' *> '{escapedLogPath}'\n" +
                "    exit $LASTEXITCODE\n" +
            "} catch {\n" +
            $"    $_ | Out-File -FilePath '{escapedLogPath}' -Append\n" +
            "    exit 1\n" +
            "}\n";
            var encodedLauncher = Convert.ToBase64String(Encoding.Unicode.GetBytes(launcher));

            var elevatedCommand = $"$launcher = '{encodedLauncher}'; try {{ $p = Start-Process -FilePath 'powershell.exe' -ArgumentList @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-EncodedCommand',$launcher) -Verb RunAs -Wait -PassThru; exit $p.ExitCode }} catch {{ $_ | Out-File -FilePath '{escapedLogPath}' -Append; exit 1223 }}";

            var startInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-ExecutionPolicy");
            startInfo.ArgumentList.Add("Bypass");
            startInfo.ArgumentList.Add("-Command");
            startInfo.ArgumentList.Add(elevatedCommand);

            using var process = new Process { StartInfo = startInfo };

            process.Start();

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));

            try
            {
                await process.WaitForExitAsync(timeout.Token);
                await Task.WhenAll(stdoutTask, stderrTask);
            }
            catch (OperationCanceledException)
            {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException ex)
            {
                Debug.WriteLine($"[Onboarding] Elevated timed-out process already exited: {ex.Message}");
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                Debug.WriteLine($"[Onboarding] Failed to kill elevated timed-out process: {ex.Message}");
            }

            return (-1, $"Command timed out after {timeoutSeconds} seconds.");
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            var logOutput = File.Exists(logPath) ? await File.ReadAllTextAsync(logPath) : "";
            var combined = string.IsNullOrWhiteSpace(logOutput)
                ? (string.IsNullOrEmpty(stderr) ? stdout : $"{stdout}\n{stderr}")
                : logOutput;

            return (process.ExitCode, combined.Trim());
        }
        finally
        {
            TryDeleteTempDirectory(invocationDir);
        }
    }

    private static void TryDeleteTempDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException ex)
        {
            Debug.WriteLine($"[Onboarding] Failed to delete temp directory '{path}': {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            Debug.WriteLine($"[Onboarding] No permission to delete temp directory '{path}': {ex.Message}");
        }
    }

    private static string EscapePowerShellString(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);

    private static string NormalizeCommandOutput(string output) =>
        output.Replace("\0", string.Empty, StringComparison.Ordinal).Trim();
}
