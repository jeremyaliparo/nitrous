[CmdletBinding()]
param(
    [switch]$SkipStart
)

$ErrorActionPreference = 'Stop'

$repoRoot = $PSScriptRoot
$installDirectory = 'C:\Users\Gyan\Nitrous-Install\app'
$stagingDirectory = 'C:\Users\Gyan\Nitrous-Install\staging'
$installedExe = Join-Path $installDirectory 'Nitrous.exe'
$legacyInstalledExe = 'C:\Users\Gyan\Nitrous\app\Nitrous.exe'
$initialRepoExe = Join-Path $repoRoot 'bin\Debug\net10.0-windows\Nitrous.exe'
$shutdownTimeout = [TimeSpan]::FromSeconds(60)
$script:DeployLogPath = 'C:\Users\Gyan\Nitrous-Install\deploy.log'
$quitExe = $null
$previousExe = $null
$backupExe = $null
$engineStoppedAt = $null
$shutdownRequestedAt = $null
$deploymentSucceeded = $false

try {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $script:DeployLogPath) | Out-Null
}
catch {
    Write-Host "Could not create the deployment log folder: $($_.Exception.Message)"
    exit 1
}

function Write-DeployLog {
    param([Parameter(Mandatory)][string]$Message)

    $timestamp = Get-Date -Format 'yyyy-MM-dd HH:mm:ss.fff zzz'
    $line = "[$timestamp] $Message"
    Write-Host $line
    try {
        Add-Content -LiteralPath $script:DeployLogPath -Value $line -Encoding utf8
    }
    catch {
        Write-Host "Could not write $($script:DeployLogPath): $($_.Exception.Message)"
        throw
    }
}

function Get-NitrousProcesses {
    param(
        [string[]]$Roots = @(),
        [string[]]$ExactPaths = @()
    )

    $prefixes = foreach ($root in $Roots) {
        $fullRoot = [IO.Path]::GetFullPath($root).TrimEnd([char]'\')
        "$fullRoot$([IO.Path]::DirectorySeparatorChar)"
    }
    $exact = @($ExactPaths | ForEach-Object { [IO.Path]::GetFullPath($_) })
    $found = [Collections.Generic.List[object]]::new()

    foreach ($row in @(Get-CimInstance -ClassName Win32_Process -ErrorAction Stop)) {
        $imagePath = [string]$row.ExecutablePath
        if ([string]::IsNullOrWhiteSpace($imagePath)) { continue }

        $matched = $false
        foreach ($prefix in $prefixes) {
            if ($imagePath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
                $matched = $true
                break
            }
        }
        if (-not $matched) {
            foreach ($path in $exact) {
                if ([string]::Equals($imagePath, $path, [StringComparison]::OrdinalIgnoreCase)) {
                    $matched = $true
                    break
                }
            }
        }
        if ($matched) { $found.Add($row) }
    }

    return $found.ToArray()
}

function Wait-NitrousProcesses {
    param(
        [string[]]$Roots,
        [string[]]$ExactPaths,
        [TimeSpan]$Timeout
    )

    $waitClock = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        $running = @(Get-NitrousProcesses -Roots $Roots -ExactPaths $ExactPaths)
        if ($running.Count -eq 0) { return @() }

        $remainingMilliseconds = [int]($Timeout.TotalMilliseconds - $waitClock.Elapsed.TotalMilliseconds)
        if ($remainingMilliseconds -le 0) { return $running }

        foreach ($row in $running) {
            $remainingMilliseconds = [int]($Timeout.TotalMilliseconds - $waitClock.Elapsed.TotalMilliseconds)
            if ($remainingMilliseconds -le 0) { break }

            $process = $null
            try {
                $process = [Diagnostics.Process]::GetProcessById([int]$row.ProcessId)
            }
            catch [ArgumentException] {
                continue
            }

            try {
                [void]$process.WaitForExit($remainingMilliseconds)
            }
            catch {
                Write-DeployLog "Could not wait for PID $($row.ProcessId) in session $($row.SessionId): $($_.Exception.Message)"
                throw "Could not wait for Nitrous PID $($row.ProcessId). No process was force-stopped."
            }
            finally {
                if ($null -ne $process) { $process.Dispose() }
            }
        }
    }
}

function Start-AndVerifyNitrous {
    param(
        [Parameter(Mandatory)][string]$Executable,
        [Parameter(Mandatory)][string]$ExpectedPath,
        [Parameter(Mandatory)][string]$LogLabel
    )

    $started = Start-Process -FilePath $Executable `
        -WorkingDirectory (Split-Path -Parent $Executable) -PassThru
    Write-DeployLog "${LogLabel}: PID $($started.Id) $Executable"
    [Threading.Thread]::Sleep(3000)
    $started.Refresh()
    $stillAlive = -not $started.HasExited
    $pathMatch = @(Get-CimInstance -ClassName Win32_Process -ErrorAction Stop | Where-Object {
        [int]$_.ProcessId -eq $started.Id -and
        [string]::Equals([string]$_.ExecutablePath, $ExpectedPath, [StringComparison]::OrdinalIgnoreCase)
    })
    $started.Dispose()

    if (-not $stillAlive -or $pathMatch.Count -eq 0) {
        throw "$LogLabel did not remain alive at '$ExpectedPath' after 3 seconds."
    }

    Write-DeployLog "$LogLabel verified alive after 3 s: PID $($pathMatch[0].ProcessId) $ExpectedPath"
    return [int]$pathMatch[0].ProcessId
}

function Restore-PreviousInstallation {
    param(
        [string]$InstalledPath,
        [string]$BackupPath,
        [string]$PreviousPath,
        [string]$InstallRoot
    )

    $rollbackExecutable = $null
    if (-not [string]::IsNullOrWhiteSpace($BackupPath) -and (Test-Path -LiteralPath $BackupPath -PathType Leaf)) {
        if (Test-Path -LiteralPath $InstalledPath -PathType Leaf) {
            $failedNewExe = "$InstalledPath.failed-$(Get-Date -Format 'yyyyMMddHHmmss')"
            Move-Item -LiteralPath $InstalledPath -Destination $failedNewExe
            Write-DeployLog "Rollback: moved the failed new executable to '$failedNewExe'."
        }

        Move-Item -LiteralPath $BackupPath -Destination $InstalledPath
        Write-DeployLog "Rollback: restored the previous executable to '$InstalledPath'."
        $rollbackExecutable = $InstalledPath
    }
    elseif (-not [string]::IsNullOrWhiteSpace($PreviousPath) -and
            -not [string]::Equals($PreviousPath, $InstalledPath, [StringComparison]::OrdinalIgnoreCase) -and
            (Test-Path -LiteralPath $PreviousPath -PathType Leaf)) {
        $rollbackExecutable = $PreviousPath
    }
    elseif (Test-Path -LiteralPath $InstalledPath -PathType Leaf) {
        $rollbackExecutable = $InstalledPath
    }

    if ([string]::IsNullOrWhiteSpace($rollbackExecutable)) {
        throw 'The previous executable could not be found for rollback.'
    }

    $active = @(Get-NitrousProcesses -Roots @($InstallRoot) -ExactPaths @($rollbackExecutable))
    if ($active.Count -gt 0) {
        $pids = @($active | ForEach-Object { $_.ProcessId }) -join ', '
        Write-DeployLog "Rollback: an installation process is already running (PID(s) $pids); did not start another copy."
        return
    }

    $null = Start-AndVerifyNitrous -Executable $rollbackExecutable `
        -ExpectedPath $rollbackExecutable -LogLabel 'Rollback previous Nitrous'
}

Write-DeployLog "Installed exe: $installedExe"
Write-DeployLog "Staging directory: $stagingDirectory"

# Re-enter elevated before touching the staging or install directories.
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
$isElevated = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if ($isElevated) {
    Write-DeployLog 'Running elevated: yes'
    Write-DeployLog 'already elevated, no prompt expected'
}
else {
    Write-DeployLog 'Running elevated: no'
    $currentPowerShell = (Get-Process -Id $PID).Path
    $childArguments = @(
        '-NoProfile'
        '-ExecutionPolicy'
        'Bypass'
        '-File'
        ('"{0}"' -f $PSCommandPath)
    )
    if ($SkipStart) { $childArguments += '-SkipStart' }

    Write-DeployLog 'Requesting elevation with the current PowerShell executable.'
    try {
        $elevated = Start-Process -FilePath $currentPowerShell `
            -ArgumentList ($childArguments -join ' ') -Verb RunAs -PassThru -Wait
    }
    catch {
        Write-DeployLog "Elevation failed or was declined: $($_.Exception.Message)"
        Write-DeployLog 'Elevation was declined or failed. Nitrous was not stopped and nothing was published.'
        exit 1
    }
    Write-DeployLog "Elevated deployment exited with code $($elevated.ExitCode)."
    if ($elevated.ExitCode -ne 0) {
        Write-DeployLog "Deployment failed in the elevated process with exit code $($elevated.ExitCode)."
    }
    exit $elevated.ExitCode
}

Push-Location $repoRoot
try {
    # Publish into a clean sibling folder while the current installation is still running.
    if (Test-Path -LiteralPath $stagingDirectory) {
        Get-ChildItem -LiteralPath $stagingDirectory -Force | Remove-Item -Recurse -Force
    }
    else {
        New-Item -ItemType Directory -Force -Path $stagingDirectory | Out-Null
    }
    Write-DeployLog "Staging cleaned: $stagingDirectory"

    $publishOutput = @(& dotnet publish app\Nitrous.csproj -c Release -r win-x64 --self-contained false `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=none -p:DebugSymbols=false -o $stagingDirectory 2>&1)
    $publishExitCode = $LASTEXITCODE
    foreach ($line in $publishOutput) { Write-DeployLog "dotnet publish: $line" }
    if ($publishExitCode -ne 0) {
        Write-DeployLog "Publish output: $stagingDirectory, unavailable (publish exit code $publishExitCode)."
        throw "dotnet publish failed with exit code $publishExitCode. The live installation was not stopped or changed."
    }
    $stagedExe = Join-Path $stagingDirectory 'Nitrous.exe'
    if (-not (Test-Path -LiteralPath $stagedExe -PathType Leaf)) {
        Write-DeployLog "Publish output: $stagedExe, missing."
        throw "Publish completed without producing '$stagedExe'. The live installation was not stopped or changed."
    }
    $stagedInfo = Get-Item -LiteralPath $stagedExe
    Write-DeployLog "Publish output: $stagedExe, $($stagedInfo.Length) bytes"

    if (Test-Path -LiteralPath $installedExe -PathType Leaf) {
        $quitExe = $installedExe
    }
    elseif (Test-Path -LiteralPath $legacyInstalledExe -PathType Leaf) {
        $quitExe = $legacyInstalledExe
        Write-DeployLog 'New install Nitrous.exe not found; using the previous install path for graceful shutdown.'
    }
    elseif (Test-Path -LiteralPath $initialRepoExe -PathType Leaf) {
        $quitExe = $initialRepoExe
        Write-DeployLog 'Stable Nitrous.exe not found; using the current repo Debug executable for the first graceful shutdown.'
    }
    else {
        throw "Cannot find a Nitrous.exe to send --quit. Checked '$installedExe', '$legacyInstalledExe', and '$initialRepoExe'. The live installation was not stopped or changed."
    }
    $previousExe = $quitExe

    $waitRoots = @($installDirectory)
    $waitExactPaths = @()
    if (-not [string]::Equals($quitExe, $installedExe, [StringComparison]::OrdinalIgnoreCase)) {
        $waitExactPaths += $quitExe
    }

    $shutdownClock = [Diagnostics.Stopwatch]::StartNew()
    $shutdownRequestedAt = Get-Date
    Write-DeployLog "Requesting graceful shutdown with '$quitExe --quit'."
    try {
        $quitSender = Start-Process -FilePath $quitExe -ArgumentList '--quit' `
            -WorkingDirectory (Split-Path -Parent $quitExe) -PassThru
    }
    catch {
        Write-DeployLog "Quit result: not completed (could not start helper: $($_.Exception.Message))."
        throw
    }
    if (-not $quitSender.WaitForExit([int]$shutdownTimeout.TotalMilliseconds)) {
        $quitSender.Dispose()
        Write-DeployLog 'Quit result: timed out (the --quit helper did not exit within 60 seconds).'
        throw 'The --quit helper timed out. No process was force-stopped.'
    }
    $quitExitCode = $quitSender.ExitCode
    $quitSender.Dispose()
    if ($quitExitCode -ne 0) {
        Write-DeployLog "Quit result: exited (helper exit code $quitExitCode)."
        throw "The --quit helper returned exit code $quitExitCode. No process was force-stopped."
    }

    $remainingShutdownTime = $shutdownTimeout - $shutdownClock.Elapsed
    if ($remainingShutdownTime.TotalMilliseconds -le 0) {
        $remainingProcesses = @(Get-NitrousProcesses -Roots $waitRoots -ExactPaths $waitExactPaths)
    }
    else {
        $remainingProcesses = @(Wait-NitrousProcesses -Roots $waitRoots -ExactPaths $waitExactPaths -Timeout $remainingShutdownTime)
    }
    if ($remainingProcesses.Count -gt 0) {
        $remainingPids = @($remainingProcesses | ForEach-Object { $_.ProcessId }) -join ', '
        Write-DeployLog "Quit result: timed out (Nitrous PID(s) $remainingPids remain in any session)."
        throw "Timed out waiting for Nitrous PID(s) $remainingPids. Close them normally, then run deploy.ps1 again. No process was force-stopped."
    }
    Write-DeployLog 'Quit result: exited'
    Write-DeployLog 'All Nitrous processes under the install folder have exited in every session.'
    $engineStoppedAt = Get-Date

    $processesBeforeRename = @(Get-NitrousProcesses -Roots $waitRoots -ExactPaths $waitExactPaths)
    if ($processesBeforeRename.Count -gt 0) {
        $racedPids = @($processesBeforeRename | ForEach-Object { $_.ProcessId }) -join ', '
        Write-DeployLog "Quit result: a Nitrous process reappeared before swap (PID(s) $racedPids)."
        throw "Nitrous PID(s) $racedPids restarted before the swap. No executable was replaced."
    }

    New-Item -ItemType Directory -Force -Path $installDirectory | Out-Null
    $stamp = Get-Date -Format 'yyyyMMddHHmmss'
    $backupExe = "$installedExe.old-$stamp"
    if (Test-Path -LiteralPath $backupExe) {
        $backupExe = "$installedExe.old-$stamp-$(Get-Random -Minimum 1000 -Maximum 9999)"
    }

    if (Test-Path -LiteralPath $installedExe -PathType Leaf) {
        Move-Item -LiteralPath $installedExe -Destination $backupExe
        Write-DeployLog "Swap: renamed the previous executable to '$backupExe'."
    }
    else {
        $backupExe = $null
        Write-DeployLog 'Swap: no previous stable executable existed; this is the first stable install.'
    }

    $moveSucceeded = $false
    for ($attempt = 1; $attempt -le 5; $attempt++) {
        try {
            Move-Item -LiteralPath $stagedExe -Destination $installedExe
            $moveSucceeded = $true
            break
        }
        catch {
            Write-DeployLog "Swap: staged exe move attempt $attempt/5 failed: $($_.Exception.Message)"
            if ($attempt -lt 5) { [Threading.Thread]::Sleep(1000) }
        }
    }
    if (-not $moveSucceeded) {
        throw 'Could not move the staged Nitrous.exe into place after 5 attempts.'
    }
    Write-DeployLog "Swap: installed staged executable at '$installedExe'."

    if (-not $SkipStart) {
        $null = Start-AndVerifyNitrous -Executable $installedExe `
            -ExpectedPath $installedExe -LogLabel 'Started'
        $deploymentSucceeded = $true
        Write-DeployLog "Previous executable preserved for rollback: $backupExe"
        Write-DeployLog 'After the first launch, open Setup and toggle Start with Windows off, then on, to update the registered task to this stable path.'
    }
    else {
        $deploymentSucceeded = $true
        Write-DeployLog "Started: skipped (-SkipStart), $installedExe"
        Write-DeployLog 'Publish complete; -SkipStart left Nitrous stopped.'
    }

    $downtime = ((Get-Date) - $engineStoppedAt).TotalSeconds
    if ($SkipStart) {
        Write-DeployLog ("engine downtime: {0:N1} s (still stopped because -SkipStart was supplied)" -f $downtime)
    }
    else {
        Write-DeployLog ("engine downtime: {0:N1} s (new executable alive after 3 s)" -f $downtime)
    }
}
catch {
    $failure = $_.Exception.Message
    if ($null -eq $engineStoppedAt -and $null -ne $shutdownRequestedAt) {
        try {
            $afterFailure = @(Get-NitrousProcesses -Roots @($installDirectory) -ExactPaths @($quitExe))
            if ($afterFailure.Count -eq 0) {
                $engineStoppedAt = $shutdownRequestedAt
                Write-DeployLog 'Recovery check: no Nitrous process is running after the quit request.'
            }
        }
        catch {
            Write-DeployLog "Recovery check: could not query Win32_Process ($($_.Exception.Message))."
        }
    }
    if ($null -ne $engineStoppedAt -and -not $deploymentSucceeded) {
        try {
            Write-DeployLog 'Deployment failed after shutdown; restoring and starting the previous installation.'
            Restore-PreviousInstallation -InstalledPath $installedExe -BackupPath $backupExe `
                -PreviousPath $previousExe -InstallRoot $installDirectory
            $downtime = ((Get-Date) - $engineStoppedAt).TotalSeconds
            Write-DeployLog ("engine downtime: {0:N1} s (rollback attempted)" -f $downtime)
        }
        catch {
            Write-DeployLog "Rollback failed: $($_.Exception.Message)"
            if ($backupExe -and (Test-Path -LiteralPath $backupExe)) {
                Write-DeployLog "Previous executable remains at '$backupExe'."
            }
            $downtime = ((Get-Date) - $engineStoppedAt).TotalSeconds
            Write-DeployLog ("engine downtime: {0:N1} s (rollback did not complete)" -f $downtime)
        }
    }
    elseif ($null -eq $engineStoppedAt) {
        Write-DeployLog 'engine downtime: 0.0 s (failure occurred before the install was stopped).'
    }

    try { Write-DeployLog "Deployment failed: $failure" }
    catch { Write-Host "Deployment failed and the log could not be written: $failure" -ForegroundColor Red }
    Write-Host "Deployment failed: $failure. See $($script:DeployLogPath)." -ForegroundColor Red
    exit 1
}
finally {
    Pop-Location
}
