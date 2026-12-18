using System.Diagnostics;
using WinContainers.Core;
using WinContainers.Runtime;
using WinContainers_App.Services;
using LogLevel = WinContainers_App.Services.LogLevel;

namespace WinContainers_App.ViewModels;

public partial class OnboardingViewModel : ViewModelBase
{
    private readonly IOutputService _output;
    private bool _hcsServiceUnavailable;
    private bool _virtualizationFeaturesKnown;
    private bool _virtualMachinePlatformEnabled = true;
    private bool _wslOptionalFeatureEnabled = true;

    public bool VirtualizationNeedsAction => _hcsServiceUnavailable
        || (_virtualizationFeaturesKnown
            && (!_virtualMachinePlatformEnabled || !_wslOptionalFeatureEnabled));

    public string VirtualizationActionLabel =>
        _virtualizationFeaturesKnown && _virtualMachinePlatformEnabled && _wslOptionalFeatureEnabled
            ? "Repair"
            : "Enable";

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

    public OnboardingViewModel(IOutputService output)
    {
        _output = output;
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
        await CheckVirtualizationAsync();
        OnPropertyChanged(nameof(AllPrerequisitesMet));
    }

    private async Task CheckWslcAsync()
    {
        _hcsServiceUnavailable = false;
        try
        {
            var wslcPath = RuntimeTools.ResolveExecutablePath("wslc");
            if (string.IsNullOrEmpty(wslcPath))
            {
                WslcAvailable = false;
                WslcStatus = "wslc is not available - update WSL from the WSL card (wslc is included with WSL)";
                return;
            }

            var result = await RunCommandAsync($"\"{wslcPath}\" --version");
            var output = NormalizeCommandOutput(result.Output);
            if (result.ExitCode != 0)
            {
                WslcAvailable = false;
                WslcStatus = $"wslc is not available ({output}) - update WSL from the WSL card";
                return;
            }

            var runtimeResult = await RunCommandAsync($"\"{wslcPath}\" {WslcCommands.ContainerPs()}");
            var runtimeOutput = NormalizeCommandOutput(runtimeResult.Output);
            WslcAvailable = runtimeResult.ExitCode == 0;
            if (WslcAvailable)
            {
                WslcStatus = FormatWslcStatus(output);
                return;
            }

            _hcsServiceUnavailable = IsHcsServiceUnavailable(runtimeOutput);
            WslcStatus = _hcsServiceUnavailable
                ? "WSLC is installed with WSL, but the Host Compute Service is unavailable. Enable or repair Virtual Machine Platform, restart Windows, then check again. (HCS_E_SERVICE_NOT_AVAILABLE)"
                : $"WSLC runtime is unavailable ({runtimeOutput})";
        }
        catch
        {
            WslcAvailable = false;
            WslcStatus = "WSLC is not available";
        }
    }

    private static bool IsHcsServiceUnavailable(string output) =>
        output.Contains("HCS_E_SERVICE_NOT_AVAILABLE", StringComparison.OrdinalIgnoreCase)
        || output.Contains("required feature is not installed", StringComparison.OrdinalIgnoreCase)
        || output.Contains("0x80370114", StringComparison.OrdinalIgnoreCase);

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
            var hardwareReady = !firmwareDisabled && (firmwareEnabled || platformReady);

            var features = await CheckWindowsVirtualizationFeaturesAsync();
            _virtualizationFeaturesKnown = features.Known;
            if (features.Known)
            {
                _virtualMachinePlatformEnabled = features.VirtualMachinePlatformEnabled;
                _wslOptionalFeatureEnabled = features.WslFeatureEnabled;
            }

            if (firmwareDisabled)
            {
                VirtualizationAvailable = false;
                VirtualizationStatus = "Virtualization is disabled in firmware/BIOS";
            }
            else if (!hardwareReady)
            {
                VirtualizationAvailable = false;
                VirtualizationStatus = "Virtualization is not available; enable Virtual Machine Platform and BIOS virtualization";
            }
            else if (features.Known && !features.VirtualMachinePlatformEnabled)
            {
                VirtualizationAvailable = false;
                VirtualizationStatus = "Virtual Machine Platform is disabled - enable it and restart Windows";
            }
            else if (features.Known && !features.WslFeatureEnabled)
            {
                VirtualizationAvailable = false;
                VirtualizationStatus = "Windows Subsystem for Linux feature is disabled - enable it and restart Windows";
            }
            else if (_hcsServiceUnavailable)
            {
                VirtualizationAvailable = false;
                VirtualizationStatus = "Host Compute Service unavailable - restart Windows or repair Virtual Machine Platform";
            }
            else
            {
                VirtualizationAvailable = true;
                VirtualizationStatus = "Virtualization is enabled";
            }
        }
        catch
        {
            VirtualizationAvailable = false;
            VirtualizationStatus = "Unable to check virtualization status";
        }
    }

    private static async Task<(bool Known, bool VirtualMachinePlatformEnabled, bool WslFeatureEnabled)> CheckWindowsVirtualizationFeaturesAsync()
    {
        var script =
            "$names = 'VirtualMachinePlatform','Microsoft-Windows-Subsystem-Linux'; " +
            "foreach ($name in $names) { " +
            "$feature = Get-CimInstance -ClassName Win32_OptionalFeature -Filter ('Name=''' + $name + '''') -ErrorAction SilentlyContinue; " +
            "if ($null -eq $feature) { Write-Output ($name + '=Absent') } else { Write-Output ($name + '=' + $feature.InstallState) } }";
        var result = await RunPowerShellCommandAsync(script);
        if (result.ExitCode != 0)
        {
            return (false, true, true);
        }

        var output = NormalizeCommandOutput(result.Output);
        var vmpState = ParseFeatureState(output, "VirtualMachinePlatform");
        var wslState = ParseFeatureState(output, "Microsoft-Windows-Subsystem-Linux");
        if (vmpState is null || wslState is null)
        {
            return (false, true, true);
        }

        return (true, vmpState == "1", wslState == "1");
    }

    private static string? ParseFeatureState(string output, string featureName)
    {
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var prefix = featureName + "=";
            if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return line[prefix.Length..].Trim();
            }
        }

        return null;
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
            var result = await ElevatedCommandRunner.RunAsync(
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

    public async Task FixVirtualizationAsync()
    {
        var repairOnlyVirtualMachinePlatform =
            _virtualizationFeaturesKnown && _virtualMachinePlatformEnabled && _wslOptionalFeatureEnabled;
        IsInstalling = true;
        InstallProgress = repairOnlyVirtualMachinePlatform
            ? "Repairing Virtual Machine Platform (this may take several minutes)..."
            : "Enabling Virtual Machine Platform and Windows Subsystem for Linux features...";
        _output.Write(InstallProgress, LogLevel.Info);

        try
        {
            var script = repairOnlyVirtualMachinePlatform
                ? "$ErrorActionPreference = 'Continue'; " +
                  "$out = & dism.exe /online /disable-feature /featurename:VirtualMachinePlatform /norestart 2>&1 | Out-String; $disable = $LASTEXITCODE; " +
                  "if ($disable -notin @(0, 3010)) { Write-Output $out; exit $disable }; " +
                  "$out = & dism.exe /online /enable-feature /featurename:VirtualMachinePlatform /all /norestart 2>&1 | Out-String; $enable = $LASTEXITCODE; " +
                  "Write-Output ('Virtual Machine Platform repair exit code: ' + $enable); if ($enable -notin @(0, 3010)) { Write-Output $out }; " +
                  "if ($enable -in @(0, 3010)) { exit 0 }; exit $enable"
                : "$ErrorActionPreference = 'Continue'; " +
                  "$out = & dism.exe /online /enable-feature /featurename:VirtualMachinePlatform /all /norestart 2>&1 | Out-String; $vmp = $LASTEXITCODE; " +
                  "if ($vmp -notin @(0, 3010)) { Write-Output $out; exit $vmp }; " +
                  "$out = & dism.exe /online /enable-feature /featurename:Microsoft-Windows-Subsystem-Linux /all /norestart 2>&1 | Out-String; $wsl = $LASTEXITCODE; " +
                  "Write-Output ('DISM exit codes: VirtualMachinePlatform=' + $vmp + ', WSL=' + $wsl); if ($wsl -notin @(0, 3010)) { Write-Output $out }; " +
                  "if ($wsl -in @(0, 3010)) { exit 0 }; exit $wsl";
            var result = await ElevatedCommandRunner.RunAsync(script, 600);
            _output.Write(result.Output, LogLevel.Info);

            if (result.ExitCode == 0)
            {
                InstallProgress = "Windows virtualization features updated. Restart Windows, then click Check Again.";
                _output.Write("Windows virtualization features updated. Restart Windows before using containers.", LogLevel.Info);
            }
            else
            {
                InstallProgress = "Windows virtualization feature change failed. Check output for details.";
                _output.Write($"Windows virtualization feature change failed (exit {result.ExitCode}): {result.Output}", LogLevel.Error);
            }
        }
        catch (Exception ex)
        {
            InstallProgress = $"Windows virtualization feature error: {ex.Message}";
            _output.Write($"Windows virtualization feature error: {ex.Message}", LogLevel.Error);
        }
        finally
        {
            await RecheckWslcAsync();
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

    private static string NormalizeCommandOutput(string output) =>
        output.Replace("\0", string.Empty, StringComparison.Ordinal).Trim();
}
