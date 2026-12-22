param(
    [string]$InstallDir = '',
    [switch]$Elevated
)

# QuickWheel uninstall cleanup. Runs from Inno Setup before files are removed.
# Removes only QuickWheel-owned machine/user startup state and relocation copies:
#   * HKCU\...\Run\QuickWheel (current-user normal auto-start)
#   * Scheduled task "QuickWheel Autostart" (admin auto-start)
#   * <LocalAppData|ProgramData|Public>\...\QuickWheel\app fingerprint copies
# The user's %APPDATA%\QuickWheel config/logs are intentionally preserved.

$ErrorActionPreference = 'SilentlyContinue'
$taskName = 'QuickWheel Autostart'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runValue = 'QuickWheel'
$logPath = Join-Path $env:TEMP 'QuickWheel-uninstall-cleanup.log'
$scriptPath = $PSCommandPath

function Write-CleanupLog([string]$message) {
    try {
        Add-Content -LiteralPath $logPath -Value ("{0} {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $message) -Encoding UTF8
    } catch { }
}

function Remove-DirectoryWithRetry([string]$path) {
    if ([string]::IsNullOrWhiteSpace($path)) { return $true }
    for ($i = 0; $i -lt 12; $i++) {
        if (-not (Test-Path -LiteralPath $path)) { return $true }
        try { Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction Stop } catch { }
        if (-not (Test-Path -LiteralPath $path)) { return $true }
        Start-Sleep -Milliseconds 500
    }
    return -not (Test-Path -LiteralPath $path)
}

function Get-RelocationRoots {
    $roots = New-Object System.Collections.Generic.List[string]
    if ($env:LOCALAPPDATA) { $roots.Add((Join-Path $env:LOCALAPPDATA 'Programs\QuickWheel\app')) }
    if ($env:ProgramData) { $roots.Add((Join-Path $env:ProgramData 'QuickWheel\app')) }
    if ($env:PUBLIC) { $roots.Add((Join-Path $env:PUBLIC 'QuickWheel\app')) }
    return $roots
}

function Get-TaskPresent {
    try { return ($null -ne (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue)) }
    catch { return $false }
}

function Get-RemainingRoots {
    $remaining = @()
    foreach ($root in (Get-RelocationRoots)) {
        if (Test-Path -LiteralPath $root) { $remaining += $root }
    }
    return $remaining
}

function Invoke-ElevatedCleanup {
    if ($Elevated) { return $false }
    try {
        $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $scriptPath + '"'), '-Elevated')
        $process = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') `
            -ArgumentList $arguments -Verb RunAs -PassThru -WindowStyle Hidden
        if ($null -eq $process) { return $false }
        [void]$process.WaitForExit(45000)
        try { $process.Refresh() } catch { }
        if (-not $process.HasExited) { try { $process.Kill() } catch { }; return $false }
        return ($process.ExitCode -eq 0)
    }
    catch {
        Write-CleanupLog ("elevated cleanup unavailable: " + $_.Exception.Message)
        return $false
    }
}

Write-CleanupLog ("start elevated=" + [bool]$Elevated + " installDir=" + $InstallDir)

if ($Elevated) {
    # Already elevated: only remove the admin task and protection-level relocation roots.
    if (Get-TaskPresent) {
        try { Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction Stop; Write-CleanupLog 'task removed' }
        catch { Write-CleanupLog ("task remove failed: " + $_.Exception.Message) }
    }
    foreach ($root in (Get-RelocationRoots)) {
        if (Test-Path -LiteralPath $root) {
            if (Remove-DirectoryWithRetry $root) { Write-CleanupLog ("removed " + $root) }
            else { Write-CleanupLog ("could not remove " + $root) }
        }
    }
    $remaining = @(Get-RemainingRoots)
    $ok = (-not (Get-TaskPresent)) -and ($remaining.Count -eq 0)
    Write-CleanupLog ("elevated result=" + $ok)
    exit $(if ($ok) { 0 } else { 1 })
}

# Normal uninstall path.
if (-not [string]::IsNullOrWhiteSpace($InstallDir)) {
    $installedExe = Join-Path $InstallDir 'QuickWheel.exe'
    if (Test-Path -LiteralPath $installedExe) {
        try {
            $exitProcess = Start-Process -FilePath $installedExe -ArgumentList '--exit' -PassThru -WindowStyle Hidden
            [void]$exitProcess.WaitForExit(5000)
        } catch { }
        Start-Sleep -Milliseconds 900
    }
}

# Current-user ordinary auto-start: no elevation needed.
try {
    $key = Get-Item -LiteralPath $runKey -ErrorAction Stop
    if ($null -ne $key.GetValue($runValue, $null)) {
        Remove-ItemProperty -LiteralPath $runKey -Name $runValue -ErrorAction Stop
        Write-CleanupLog 'removed HKCU Run QuickWheel'
    }
} catch { Write-CleanupLog ("HKCU Run cleanup: " + $_.Exception.Message) }

# Admin auto-start: try without elevation first (works when uninstaller is already elevated).
if (Get-TaskPresent) {
    try { Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction Stop; Write-CleanupLog 'task removed' }
    catch { Write-CleanupLog 'task removal requires elevation' }
}

foreach ($root in (Get-RelocationRoots)) {
    if (Test-Path -LiteralPath $root) {
        if (Remove-DirectoryWithRetry $root) { Write-CleanupLog ("removed " + $root) }
        else { Write-CleanupLog ("needs elevation " + $root) }
    }
}

$remainingRoots = @(Get-RemainingRoots)
$remainingTask = Get-TaskPresent
if ($remainingRoots.Count -gt 0 -or $remainingTask) {
    Write-CleanupLog ("requesting elevation: task=" + $remainingTask + " roots=" + ($remainingRoots -join ';'))
    [void](Invoke-ElevatedCleanup)
    $remainingRoots = @(Get-RemainingRoots)
    $remainingTask = Get-TaskPresent
}

$clean = (-not $remainingTask) -and ($remainingRoots.Count -eq 0)
Write-CleanupLog ("result=" + $clean)
exit $(if ($clean) { 0 } else { 1 })
