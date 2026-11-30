[CmdletBinding()]
param(
    [ValidateSet('cold', 'warm', 'visible', 'idle')]
    [string]$State,
    [ValidateRange(1, 100)]
    [int]$Runs = 10,
    [string]$LogPath = (Join-Path $env:LOCALAPPDATA 'Nitrous\logs\nitrous.log'),
    [switch]$ComparePublish
)

$ErrorActionPreference = 'Stop'

function Invoke-PublishComparison {
    $root = Join-Path $env:TEMP ("Nitrous-startup-publish-" + [guid]::NewGuid().ToString('N'))
    $variants = @(
        [pscustomobject]@{ Name = 'Default single-file'; Extra = @() },
        [pscustomobject]@{ Name = 'ReadyToRun'; Extra = @('-p:PublishReadyToRun=true') },
        [pscustomobject]@{ Name = 'TieredPGO false'; Extra = @('-p:TieredPGO=false') }
    )

    $results = foreach ($variant in $variants) {
        $output = Join-Path $root ($variant.Name -replace '[^A-Za-z0-9-]', '-')
        $publishArgs = @(
            'publish', 'app\Nitrous.csproj', '-c', 'Release', '-r', 'win-x64',
            '--self-contained', 'false', '-p:PublishSingleFile=true',
            '-p:IncludeNativeLibrariesForSelfExtract=true', '-o', $output
        ) + $variant.Extra

        Write-Host "Publishing $($variant.Name) to $output"
        & dotnet @publishArgs
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish failed for $($variant.Name) with exit code $LASTEXITCODE."
        }

        $exe = Get-Item -LiteralPath (Join-Path $output 'Nitrous.exe')
        [pscustomobject]@{
            Variant = $variant.Name
            Path = $exe.FullName
            Bytes = $exe.Length
        }
    }

    $defaultBytes = ($results | Where-Object Variant -eq 'Default single-file').Bytes
    $results | ForEach-Object {
        [pscustomobject]@{
            Variant = $_.Variant
            Bytes = $_.Bytes
            DeltaBytes = $_.Bytes - $defaultBytes
            Path = $_.Path
        }
    } | Format-Table -AutoSize
    Write-Host "Temporary publish outputs remain under $root"
}

function Get-TraceRecords([string[]]$Lines) {
    foreach ($line in $Lines) {
        if ($line -match '\[startup\] (?<name>.+?) t0_ticks=(?<t0>\d+) ticks=(?<ticks>\d+) elapsed_ms=(?<elapsed>[\d.]+) phase_ms=(?<phase>[\d.]+)') {
            $eventName = $Matches.name
            $t0Ticks = $Matches.t0
            $elapsedMs = [double]::Parse($Matches.elapsed, [Globalization.CultureInfo]::InvariantCulture)
            $phaseMs = [double]::Parse($Matches.phase, [Globalization.CultureInfo]::InvariantCulture)
            $role = 'unknown'
            $processId = 0
            if ($line -match '\[(?<role>tray|dashboard):(?<pid>\d+)\]') {
                $role = $Matches.role
                $processId = [int]$Matches.pid
            }

            [pscustomobject]@{
                Name = $eventName
                T0 = $t0Ticks
                ElapsedMs = $elapsedMs
                PhaseMs = $phaseMs
                Role = $role
                Pid = $processId
            }
        }
    }
}

function Get-LatestDashboardProcess([string[]]$Lines) {
    for ($index = $Lines.Count - 1; $index -ge 0; $index--) {
        if ($Lines[$index] -match '\[dashboard:(?<pid>\d+)\]') {
            return (Get-Process -Id ([int]$Matches.pid) -ErrorAction SilentlyContinue)
        }
    }
    return $null
}

function Show-ProcessMemory($Process) {
    if ($null -eq $Process) {
        Write-Warning 'No live dashboard PID was found in the log; working set was not sampled.'
        return
    }

    $Process.Refresh()
    [pscustomobject]@{
        DashboardPid = $Process.Id
        WorkingSetMB = [math]::Round($Process.WorkingSet64 / 1MB, 2)
        PrivateBytesMB = [math]::Round($Process.PrivateMemorySize64 / 1MB, 2)
    } | Format-List
}

if ($ComparePublish) {
    Invoke-PublishComparison
    return
}

if ([string]::IsNullOrWhiteSpace($State)) {
    $State = Read-Host 'State (cold, warm, visible, idle)'
}
$State = $State.ToLowerInvariant()
if ($State -notin @('cold', 'warm', 'visible', 'idle')) {
    throw 'Choose cold, warm, visible, or idle.'
}

if ($State -eq 'idle') {
    $lines = @(Get-Content -LiteralPath $LogPath)
    $dashboard = Get-LatestDashboardProcess $lines
    if ($null -eq $dashboard) {
        throw 'No live dashboard PID was found in the Nitrous log.'
    }

    Write-Host 'Leave the dashboard visible and idle. This reads the dashboard process only; it does not change it.'
    Read-Host 'Press Enter to begin the 60-second idle sample' | Out-Null
    $dashboard.Refresh()
    $startCpu = $dashboard.TotalProcessorTime.TotalSeconds
    $startPrivate = $dashboard.PrivateMemorySize64
    $startWorking = $dashboard.WorkingSet64
    $clock = [Diagnostics.Stopwatch]::StartNew()
    Start-Sleep -Seconds 60
    $clock.Stop()
    $dashboard.Refresh()
    $cpuSeconds = $dashboard.TotalProcessorTime.TotalSeconds - $startCpu
    $cpuPercent = 100.0 * $cpuSeconds / $clock.Elapsed.TotalSeconds / [Environment]::ProcessorCount

    [pscustomobject]@{
        DashboardPid = $dashboard.Id
        SampleSeconds = [math]::Round($clock.Elapsed.TotalSeconds, 2)
        AverageMachineCpuPercent = [math]::Round($cpuPercent, 3)
        StartWorkingSetMB = [math]::Round($startWorking / 1MB, 2)
        EndWorkingSetMB = [math]::Round($dashboard.WorkingSet64 / 1MB, 2)
        StartPrivateBytesMB = [math]::Round($startPrivate / 1MB, 2)
        EndPrivateBytesMB = [math]::Round($dashboard.PrivateMemorySize64 / 1MB, 2)
    } | Format-List
    return
}

if (-not (Test-Path -LiteralPath $LogPath)) {
    throw "Nitrous log not found at '$LogPath'. Launch the traced build with NITROUS_TRACE=1, then retry."
}

$beforeLines = @(Get-Content -LiteralPath $LogPath)
Write-Host "Collecting $Runs real Nitro-key presses for '$State'. Do not use a simulated key or start/stop any process from this script."
switch ($State) {
    'cold' { Write-Host 'For each run, make sure the dashboard was closed before pressing the physical Nitro key.' }
    'warm' { Write-Host 'Keep the dashboard process running and minimized before each physical Nitro-key press.' }
    'visible' { Write-Host 'Keep the dashboard visible before each physical Nitro-key press.' }
}
Read-Host "Press Enter after completing $Runs physical Nitro-key presses" | Out-Null

$allLines = @(Get-Content -LiteralPath $LogPath)
if ($allLines.Count -lt $beforeLines.Count) {
    Write-Warning 'The log rotated during capture; parsing the current log from the beginning.'
    $newLines = $allLines
} else {
    $newLines = @($allLines | Select-Object -Skip $beforeLines.Count)
}

$records = @(Get-TraceRecords $newLines)
$keyTicks = @($records | Where-Object Name -eq 'key detected' | Select-Object -ExpandProperty T0 -Unique)
if ($keyTicks.Count -lt $Runs) {
    Write-Warning "Found $($keyTicks.Count) traced key presses; expected $Runs. Confirm NITROUS_TRACE=1 was set before starting the engine."
}
$selectedTicks = @($keyTicks | Select-Object -Last $Runs)
$selectedRecords = @($records | Where-Object { $selectedTicks -contains $_.T0 })

$summary = foreach ($name in ($selectedRecords | Select-Object -ExpandProperty Name -Unique)) {
    $values = @(
        $selectedRecords |
            Where-Object Name -eq $name |
            Group-Object T0 |
            ForEach-Object { ($_.Group | Select-Object -First 1).PhaseMs } |
            Sort-Object
    )
    if ($values.Count -eq 0) { continue }

    $middle = [math]::Floor($values.Count / 2)
    $median = if (($values.Count % 2) -eq 0) {
        ($values[$middle - 1] + $values[$middle]) / 2
    } else {
        $values[$middle]
    }
    $p90Index = [int][math]::Max(0, [math]::Ceiling(0.9 * $values.Count) - 1)

    [pscustomobject]@{
        Phase = $name
        Samples = $values.Count
        MedianMs = [math]::Round($median, 3)
        P90Ms = [math]::Round($values[$p90Index], 3)
    }
}

Write-Host "Phase deltas for '$State' (each phase_ms is the interval since the preceding mark in that process):"
$summary | Format-Table -AutoSize
Show-ProcessMemory (Get-LatestDashboardProcess $allLines)
