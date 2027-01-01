#requires -Version 5.1
<#
.SYNOPSIS
Checks WinContainers prerequisites on Windows 11 x64. The default is read-only.
.DESCRIPTION
Run in 64-bit PowerShell. Use -Fix -WhatIf to preview repairs. To apply them,
run as administrator with -Fix and approve each command. Never reboots.
Repairs are blocked if virtualization or Virtual Machine Platform cannot be verified.
Exit codes: 0 ready, 1 action needed, 2 incomplete checks, 3010 restart needed.
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact='High')]
param([switch]$Fix)

function Get-WslVersion([string]$Text) {
    $text = $Text.Replace("`0", '')
    if ($text -match '(?im)^[^\r\n]*?\bWSL\b[^\d\r\n]*(\d+\.\d+\.\d+(?:\.\d+)?)\b') {
        return [version]$Matches[1]
    }
}

function Get-WslAction($Version, [bool]$Present, [string]$Failure) {
    if (!$Present -or (!$Version -and $Failure -match '\bwsl(?:\.exe)?\s+--install\b')) {
        return '--install --no-distribution'
    }
    if ($Version -and $Version -lt [version]'2.9.3') { return '--update' }
}

function Get-VirtualizationState($Model, $Hypervisor, $Firmware, $Slat) {
    if ($Firmware -eq $true -and $Slat -eq $true) { return 'Enabled' }
    if ($Hypervisor -eq $true) {
        if (!$Model -or $Model -match 'virtual|vmware|kvm|qemu|xen|hvm|hyper-v|parallels|amazon ec2|google compute|sandbox') {
            return 'Unknown'
        }
        return 'Enabled'
    }
    if ($Hypervisor -eq $false -and $Firmware -eq $false) { return 'Disabled' }
    return 'Unknown'
}

function Read-Version($Path) {
    $p = New-Object System.Diagnostics.Process
    try {
        $p.StartInfo.FileName = $Path
        $p.StartInfo.Arguments = '--version'
        $p.StartInfo.UseShellExecute = $false
        $p.StartInfo.RedirectStandardInput = $true
        $p.StartInfo.RedirectStandardOutput = $true
        $p.StartInfo.RedirectStandardError = $true
        $null = $p.Start()
        $p.StandardInput.Close()
        $output = $p.StandardOutput.ReadToEndAsync()
        $errors = $p.StandardError.ReadToEndAsync()
        if (!$p.WaitForExit(10000)) {
            $p.Kill()
            throw 'Version check timed out.'
        }
        if ($p.ExitCode -ne 0) {
            $detail = ($errors.Result + $output.Result).Replace("`0",'').Trim()
            throw "Version check exited with code $($p.ExitCode). $detail"
        }
        return $output.Result.Replace("`0",'').Trim()
    } finally { $p.Dispose() }
}

if ($MyInvocation.InvocationName -eq '.') { return }
$ErrorActionPreference = 'Stop'
Write-Output 'WinContainers setup check'
if ($env:OS -ne 'Windows_NT' -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') {
    Write-Output '[ACTION] Use 64-bit PowerShell on Windows 11 x64.'
    exit 1
}
try {
    # Keep the CIM module's internal alias setup out of the repair preview.
    $preview = $WhatIfPreference
    try {
        $WhatIfPreference = $false
        Import-Module CimCmdlets -Scope Local
    } finally { $WhatIfPreference = $preview }
    $os = Get-CimInstance Win32_OperatingSystem
    if ($os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000) {
        Write-Output '[ACTION] This release requires Windows 11 x64, not Windows Server or Windows 10.'
        exit 1
    }
    Write-Output "[OK] $($os.Caption), build $($os.BuildNumber), x64"
} catch {
    Write-Output "[UNKNOWN] Cannot verify Windows: $_"
    exit 2
}

$unknown = $false
$blocked = $false
$repairs = @()
try {
    $machine = Get-CimInstance Win32_ComputerSystem
    $cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
    $state = Get-VirtualizationState $machine.Model $machine.HypervisorPresent $cpu.VirtualizationFirmwareEnabled $cpu.SecondLevelAddressTranslationExtensions
    switch ($state) {
        Enabled { Write-Output '[OK] Virtualization available' }
        Disabled {
            $blocked = $true
            Write-Output '[ACTION] Enable Intel VT-x or AMD-V in BIOS/UEFI. For a VM, enable nested virtualization on its host.'
        }
        Unknown {
            $unknown = $true
            Write-Output '[UNKNOWN] Cannot confirm virtualization. In a VM, check nested virtualization on the host; otherwise check firmware and SLAT support.'
        }
    }
} catch {
    $unknown = $true
    Write-Output "[UNKNOWN] Virtualization check failed: $_"
}

$system = Join-Path $env:SystemRoot 'System32'
try {
    $feature = Get-CimInstance Win32_OptionalFeature -Filter "Name='VirtualMachinePlatform'"
    if ($feature.InstallState -eq 1) {
        Write-Output '[OK] Virtual Machine Platform enabled'
    } elseif ($feature.InstallState -in 2,3) {
        Write-Output '[ACTION] Virtual Machine Platform is not enabled.'
        $repairs += 'dism.exe /Online /Enable-Feature /FeatureName:VirtualMachinePlatform /All /NoRestart'
    } else {
        $unknown = $true
        Write-Output '[UNKNOWN] Cannot determine Virtual Machine Platform state.'
    }
} catch {
    $unknown = $true
    Write-Output "[UNKNOWN] Virtual Machine Platform check failed: $_"
}

if ($unknown -or $blocked) {
    Write-Output '[STOP] Automatic repairs blocked. Windows must report virtualization support and a known Virtual Machine Platform state before WSL setup.'
    Write-Output 'In Windows Sandbox, do not retry WSL setup here. Run this check on the Windows 11 host or a full VM with nested virtualization enabled.'
    Write-Output 'On a full Windows installation, check Virtual Machine Platform in Windows Features and rerun this check.'
    if ($unknown) { exit 2 }
    exit 1
}

$wsl = Join-Path $system 'wsl.exe'
$present = Test-Path -LiteralPath $wsl
$version = $null
$failure = ''
if ($present) {
    try {
        $version = Get-WslVersion (Read-Version $wsl)
        if (!$version) { throw 'Unrecognized wsl --version output.' }
    } catch {
        $failure = $_.Exception.Message
    }
}
$action = Get-WslAction $version $present $failure
if (!$present) {
    $blocked = $true
    Write-Output "[ACTION] WSL launcher missing. Install WSL from Microsoft, then run wsl $action."
} elseif ($action) {
    if ($version) { Write-Output "[ACTION] WSL $version is too old. Minimum: 2.9.3." }
    else { Write-Output '[ACTION] WSL is not installed.' }
    $repairs += "wsl.exe $action"
} elseif ($version) {
    Write-Output "[OK] WSL $version (minimum 2.9.3)"
} else {
    $unknown = $true
    Write-Output "[UNKNOWN] Check wsl --version manually. $failure"
}

$wslc = @((Join-Path $env:ProgramFiles 'WSL\wslc.exe'), (Join-Path $system 'wslc.exe')) |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (!$wslc) {
    Write-Output '[SETUP] WSLC not found. WinContainers can install it on first launch.'
} else {
    try {
        $info = Read-Version $wslc
        if (!$info) { throw 'Empty version output.' }
        Write-Output "[OK] WSLC: $($info.Split("`n")[0])"
    } catch {
        $unknown = $true
        Write-Output "[UNKNOWN] WSLC check failed: $_"
    }
}

foreach ($repair in $repairs) { Write-Output "Administrator command: $repair" }
if ($Fix -and $repairs.Count) {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $admin = ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (!$admin -and !$WhatIfPreference) {
        Write-Output '[ACTION] Open PowerShell as administrator to use -Fix.'
        exit 1
    }
    foreach ($repair in $repairs) {
        if ($PSCmdlet.ShouldProcess($env:COMPUTERNAME, $repair)) {
            $exe, $arguments = $repair.Split(' ')
            & (Join-Path $system $exe) @arguments
            if ($LASTEXITCODE -eq 3010) {
                Write-Output '[ACTION] Restart Windows manually, then rerun this check.'
                exit 3010
            }
            if ($LASTEXITCODE -ne 0) {
                Write-Output "[ERROR] $repair failed with code $LASTEXITCODE."
                exit 1
            }
            Write-Output 'Command completed. Rerun the check before installing.'
        }
    }
}
if ($blocked -or $repairs.Count) {
    Write-Output 'Resolve the actions above, then run this check again. No automatic restart.'
    exit 1
}
if ($unknown) { exit 2 }
Write-Output 'Ready to install WinContainers. Complete any remaining setup on first launch.'
exit 0
