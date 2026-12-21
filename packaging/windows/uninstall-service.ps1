#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Stops and removes the NetworkMonitorDaemon service or Scheduled Task on Windows.
.DESCRIPTION
    Optionally rolls back NetworkMonitor Windows Defender Firewall rules (via netmon-cli.exe down
    or Remove-NetFirewallRule fallback) and optionally removes the configuration directory.
#>
[CmdletBinding()]
param(
    [string]$InstallDir = $PSScriptRoot,
    [string]$ConfigDir = $(if ($env:PROGRAMDATA) { Join-Path $env:PROGRAMDATA "NetworkMonitor" } else { "C:\ProgramData\NetworkMonitor" }),
    [string]$ServiceName = "NetworkMonitorDaemon",
    [switch]$RollbackFirewall,
    [switch]$RemoveConfig
)

$ErrorActionPreference = "Continue"

# Stop and remove Windows service if registered
$svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($null -ne $svc) {
    Write-Host "Stopping Windows service '$ServiceName'..."
    if ($svc.Status -ne "Stopped") {
        & sc.exe stop $ServiceName *> $null
        $deadline = (Get-Date).AddSeconds(10)
        while ((Get-Date) -lt $deadline) {
            $svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
            if ($null -eq $svc -or $svc.Status -eq "Stopped") { break }
            Start-Sleep -Milliseconds 500
        }
    }
    Write-Host "Deleting Windows service '$ServiceName'..."
    & sc.exe delete $ServiceName *> $null
}

# Stop and remove Scheduled Task fallback if registered
if (Get-Command Unregister-ScheduledTask -ErrorAction SilentlyContinue) {
    $task = Get-ScheduledTask -TaskName $ServiceName -ErrorAction SilentlyContinue
    if ($null -ne $task) {
        Write-Host "Stopping and removing Scheduled Task '$ServiceName'..."
        Stop-ScheduledTask -TaskName $ServiceName -ErrorAction SilentlyContinue
        Unregister-ScheduledTask -TaskName $ServiceName -Confirm:$false -ErrorAction SilentlyContinue
    }
} else {
    & schtasks.exe /Query /TN $ServiceName *> $null
    if ($LASTEXITCODE -eq 0) {
        Write-Host "Stopping and removing Scheduled Task '$ServiceName'..."
        & schtasks.exe /End /TN $ServiceName *> $null
        & schtasks.exe /Delete /TN $ServiceName /F *> $null
    }
}

# Stop any remaining netmon-daemon process
$procs = Get-Process -Name "netmon-daemon" -ErrorAction SilentlyContinue
if ($null -ne $procs) {
    Write-Host "Stopping lingering netmon-daemon process(es)..."
    $procs | Stop-Process -Force -ErrorAction SilentlyContinue
}

# Roll back firewall rules if requested
if ($RollbackFirewall) {
    $CliExe = Join-Path $InstallDir "netmon-cli.exe"
    if (Test-Path -LiteralPath $CliExe -PathType Leaf) {
        Write-Host "Rolling back firewall rules via netmon-cli.exe down..."
        & $CliExe down --config-dir $ConfigDir
        if ($LASTEXITCODE -ne 0) {
            Write-Warning "netmon-cli.exe down exited with code $LASTEXITCODE; attempting direct firewall cleanup."
            Get-NetFirewallRule -DisplayName "NetworkMonitor-*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
        }
    } else {
        Write-Host "netmon-cli.exe not found; removing NetworkMonitor-* Windows Firewall rules directly..."
        Get-NetFirewallRule -DisplayName "NetworkMonitor-*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
    }
}

# Optionally remove configuration directory
if ($RemoveConfig -and (Test-Path -LiteralPath $ConfigDir)) {
    Write-Host "Removing configuration directory '$ConfigDir'..."
    Remove-Item -LiteralPath $ConfigDir -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "NetworkMonitorDaemon uninstall complete."
