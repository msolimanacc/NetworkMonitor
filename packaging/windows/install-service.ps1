#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Installs and starts the NetworkMonitorDaemon background service on Windows.
.DESCRIPTION
    Registers NetworkMonitorDaemon as a Windows service via sc.exe (with automatic
    recovery), and safely falls back to a SYSTEM-level Scheduled Task running at
    startup if the binary does not answer the Win32 Service Control Manager (error 1053).
#>
[CmdletBinding()]
param(
    [string]$InstallDir = $PSScriptRoot,
    [string]$ConfigDir = $(if ($env:PROGRAMDATA) { Join-Path $env:PROGRAMDATA "NetworkMonitor" } else { "C:\ProgramData\NetworkMonitor" }),
    [string]$ServiceName = "NetworkMonitorDaemon",
    [string]$DisplayName = "NetworkMonitor DNS Lock Daemon",
    [string]$PipePath = "\\.\pipe\NetworkMonitorDaemon",
    [string]$DnsIp = "",
    [string[]]$ProtectedIp = @(),
    [switch]$AllowInsecureHttp,
    [switch]$ForceScheduledTask,
    [switch]$SkipStart
)

$ErrorActionPreference = "Stop"

$DaemonExe = Join-Path $InstallDir "netmon-daemon.exe"
if (-not (Test-Path -LiteralPath $DaemonExe -PathType Leaf)) {
    throw "netmon-daemon.exe not found at '$DaemonExe'."
}

# Ensure configuration directory exists with SYSTEM + Administrators only ACLs
if (-not (Test-Path -LiteralPath $ConfigDir)) {
    New-Item -ItemType Directory -Path $ConfigDir -Force | Out-Null
}
& icacls.exe $ConfigDir /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" | Out-Null
if ($LASTEXITCODE -ne 0) {
    Write-Warning "Failed to restrict ACL on '$ConfigDir' (icacls exit code $LASTEXITCODE)."
}

# Build netmon-daemon argument list
$argParts = @(
    "--config-dir `"$ConfigDir`"",
    "--socket `"$PipePath`""
)
if (-not [string]::IsNullOrWhiteSpace($DnsIp)) {
    $argParts += "--dns-ip `"$DnsIp`""
}
foreach ($ip in $ProtectedIp) {
    if (-not [string]::IsNullOrWhiteSpace($ip)) {
        $argParts += "--protected-ip `"$ip`""
    }
}
if ($AllowInsecureHttp) {
    $argParts += "--allow-insecure-http"
}
$daemonArgs = $argParts -join " "
$binPathCmd = "`"$DaemonExe`" $daemonArgs"

$CredsPath = Join-Path $ConfigDir "credentials.json"
$HasCredentials = Test-Path -LiteralPath $CredsPath -PathType Leaf
if (-not $HasCredentials) {
    Write-Warning "No credentials found at '$CredsPath'. Enroll first with: netmon-cli.exe up --server https://<SERVER> --setup-key-file <KEYFILE>"
}

function Remove-ExistingService {
    param([string]$Name)
    $svc = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if ($null -ne $svc) {
        if ($svc.Status -ne "Stopped") {
            & sc.exe stop $Name | Out-Null
            Start-Sleep -Seconds 2
        }
        & sc.exe delete $Name | Out-Null
        Start-Sleep -Seconds 1
    }
}

function Remove-ExistingTask {
    param([string]$Name)
    if (Get-Command Unregister-ScheduledTask -ErrorAction SilentlyContinue) {
        $task = Get-ScheduledTask -TaskName $Name -ErrorAction SilentlyContinue
        if ($null -ne $task) {
            Stop-ScheduledTask -TaskName $Name -ErrorAction SilentlyContinue
            Unregister-ScheduledTask -TaskName $Name -Confirm:$false -ErrorAction SilentlyContinue
        }
    } else {
        & schtasks.exe /Query /TN $Name *> $null
        if ($LASTEXITCODE -eq 0) {
            & schtasks.exe /End /TN $Name *> $null
            & schtasks.exe /Delete /TN $Name /F *> $null
        }
    }
}

function Install-ScheduledTaskFallback {
    param(
        [string]$Name,
        [string]$Executable,
        [string]$Arguments,
        [string]$WorkDir,
        [bool]$StartNow
    )
    Write-Host "Registering '$Name' as a SYSTEM startup Scheduled Task..."
    Remove-ExistingTask -Name $Name

    if (Get-Command Register-ScheduledTask -ErrorAction SilentlyContinue) {
        $action = New-ScheduledTaskAction -Execute $Executable -Argument $Arguments -WorkingDirectory $WorkDir
        $trigger = New-ScheduledTaskTrigger -AtStartup
        $principal = New-ScheduledTaskPrincipal -UserId "NT AUTHORITY\SYSTEM" -LogonType ServiceAccount -RunLevel Highest
        $settings = New-ScheduledTaskSettingsSet `
            -AllowStartIfOnBatteries `
            -DontStopIfGoingOnBatteries `
            -StartWhenAvailable `
            -RestartCount 999 `
            -RestartInterval (New-TimeSpan -Minutes 1) `
            -ExecutionTimeLimit (New-TimeSpan -Seconds 0)

        Register-ScheduledTask `
            -TaskName $Name `
            -Description "NetworkMonitor DNS Lock and Firewall Daemon" `
            -Action $action `
            -Trigger $trigger `
            -Principal $principal `
            -Settings $settings `
            -Force | Out-Null

        if ($StartNow) {
            Start-ScheduledTask -TaskName $Name
            Write-Host "Started Scheduled Task '$Name'."
        }
    } else {
        $tr = "`"$Executable`" $Arguments"
        & schtasks.exe /Create /F /RU "SYSTEM" /RL HIGHEST /SC ONSTART /TN $Name /TR $tr | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to create Scheduled Task '$Name' via schtasks.exe (exit code $LASTEXITCODE)."
        }
        if ($StartNow) {
            & schtasks.exe /Run /TN $Name | Out-Null
            Write-Host "Started Scheduled Task '$Name' via schtasks.exe."
        }
    }
    Write-Host "Scheduled Task '$Name' registered successfully."
}

$shouldStart = (-not $SkipStart) -and $HasCredentials

if ($ForceScheduledTask) {
    Remove-ExistingService -Name $ServiceName
    Install-ScheduledTaskFallback -Name $ServiceName -Executable $DaemonExe -Arguments $daemonArgs -WorkDir $InstallDir -StartNow $shouldStart
    exit 0
}

Write-Host "Registering Windows service '$ServiceName'..."
Remove-ExistingTask -Name $ServiceName
Remove-ExistingService -Name $ServiceName

& sc.exe create $ServiceName binPath= $binPathCmd start= auto obj= LocalSystem DisplayName= $DisplayName | Out-Null
if ($LASTEXITCODE -ne 0) {
    Write-Warning "sc.exe create failed (exit code $LASTEXITCODE). Falling back to Scheduled Task."
    Install-ScheduledTaskFallback -Name $ServiceName -Executable $DaemonExe -Arguments $daemonArgs -WorkDir $InstallDir -StartNow $shouldStart
    exit 0
}

& sc.exe description $ServiceName "Enforces NetworkMonitor default-deny DNS policies and manages local Windows Defender Firewall rules." | Out-Null
& sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null

if (-not $shouldStart) {
    Write-Host "Service '$ServiceName' registered (not started). Start it after enrolling with: sc.exe start $ServiceName"
    exit 0
}

Write-Host "Starting Windows service '$ServiceName'..."
$startOutput = & sc.exe start $ServiceName 2>&1
$startExit = $LASTEXITCODE
Start-Sleep -Seconds 3
$svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue

if ($startExit -eq 0 -and $null -ne $svc -and $svc.Status -eq "Running") {
    Write-Host "Windows service '$ServiceName' is running."
    exit 0
}

# Console binaries without Win32 SCM dispatcher return error 1053 (service did not respond in time)
Write-Warning "Service '$ServiceName' did not enter Running state via SCM (exit $startExit). Output: $($startOutput -join ' ')"
Write-Warning "Falling back to a SYSTEM startup Scheduled Task so netmon-daemon runs reliably."
Remove-ExistingService -Name $ServiceName
Install-ScheduledTaskFallback -Name $ServiceName -Executable $DaemonExe -Arguments $daemonArgs -WorkDir $InstallDir -StartNow $true
