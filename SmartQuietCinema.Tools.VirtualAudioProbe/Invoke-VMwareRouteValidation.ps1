#Requires -Version 5.1
<#
.SYNOPSIS
Runs one native PCM baseline and one production DSP route in the isolated VMware lab.
.DESCRIPTION
Verifies the existing signed v7 bundle and installed driver, reads endpoint identities and WPR state,
then keeps the same owned Idle-priority workers in both streaming windows. Exports evidence even if
the baseline, route, or cleanup fails. Run manually from an elevated console in the designated guest.
.PARAMETER ProbeArchive
Verified route update ZIP next to the extraction.
.PARAMETER ExpectedProbeSha256
ZIP digest from the independent host handoff.
.PARAMETER Telemetry
Opt-in: records route telemetry during the production route and adds route-telemetry.csv, its schema and the underflow
timeline summary to the evidence. Acceptance criteria are identical with and without telemetry. The summary always records a
telemetry status and reason (complete, truncated, missing, not-exported, or not-run), also after a child timeout.
.PARAMETER RenderWarmupMs
Opt-in diagnostic: the route renders silence to HDA for this time before its unchanged startup sequence. Zero (default) keeps the
original command line. Stimulus, acceptance window and criteria are identical; warm-up counters are recorded separately.
.PARAMETER NoBusyVcpu
Opt-in condition: runs the baseline and the route without the artificial CPU load workers. Audio acceptance criteria and the baseline
gate are identical. The summary names the condition and leaves the worker results empty instead of reporting them as verified.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ProbeArchive,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-fA-F]{64}\z')][string]$ExpectedProbeSha256,
    [switch]$Telemetry,
    [ValidateRange(0, 30000)][int]$RenderWarmupMs = 0,
    [switch]$NoBusyVcpu
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Get-WorkerSamples {
    <# .SYNOPSIS
    Samples each owned process against the same monotonic clock used by Probe.
    #>
    param([Collections.IList]$Workers)
    foreach ($worker in $Workers) {
        $worker.Refresh()
        if ($worker.HasExited) { throw "Laboratory worker $($worker.Id) exited during the run." }
        $affinity = [long]$worker.ProcessorAffinity
        $priority = [string]$worker.PriorityClass
        $cpu = $worker.TotalProcessorTime.TotalSeconds
        [pscustomobject]@{ Id = $worker.Id; Ticks = [Diagnostics.Stopwatch]::GetTimestamp(); CpuSeconds = $cpu; Priority = $priority; Affinity = $affinity }
    }
}

function Assert-WorkerWindow {
    <# .SYNOPSIS
    Requires every original worker to retain its affinity, Idle priority, and meaningful CPU activity inside the actual stream window.
    #>
    param([object[]]$Samples, [int[]]$WorkerIds, [long]$Start, [long]$End, [long]$Frequency)
    $minimumCpuShare = 0.5
    $minimumWindowCoverage = 0.5
    if ($Start -le 0 -or $End -le $Start -or $Frequency -ne [Diagnostics.Stopwatch]::Frequency -or !$WorkerIds.Count) { throw 'Invalid streaming clock or worker list.' }
    $window = @($Samples | Where-Object { $_.Ticks -ge $Start -and $_.Ticks -le $End })
    for ($i = 0; $i -lt $WorkerIds.Count; $i++) {
        $id = $WorkerIds[$i]
        $mask = [long]1 -shl $i
        $group = @($window | Where-Object Id -eq $id)
        if ($group.Count -lt 2 -or @($group | Where-Object { $_.Priority -ne 'Idle' -or $_.Affinity -ne $mask }).Count) { throw "Insufficient or invalid in-window worker observations for PID $id." }
        $span = $group[-1].Ticks - $group[0].Ticks
        $cpu = $group[-1].CpuSeconds - $group[0].CpuSeconds
        if ($span -lt ($End - $Start) * $minimumWindowCoverage -or $cpu -lt ($span / $Frequency) * $minimumCpuShare) { throw "Worker $id did not sustain the laboratory condition during the stream." }
    }
}

function Get-WorkerWindowStatus {
    <# .SYNOPSIS
    Returns true after the worker window passed its strict check, or null without artificial load, where there is nothing to verify.
    Rejects workers or worker samples that exist although the no-load condition was selected.
    #>
    param([bool]$NoLoad, [object[]]$Samples, [int[]]$WorkerIds, [hashtable]$Window)
    if ($NoLoad) {
        if ($WorkerIds.Count -or $Samples.Count) { throw 'Artificial load workers were observed in the no-load condition.' }
        return $null
    }
    Assert-WorkerWindow $Samples $WorkerIds $Window.Start $Window.End $Window.Frequency
    return $true
}

function Get-StreamWindow {
    <# .SYNOPSIS
    Converts Probe's native baseline or route timing record into absolute QPC ticks for worker evidence.
    #>
    param([string[]]$Lines, [switch]$Baseline)
    $pattern = if ($Baseline) {
        '^Stopwatch: frequency_hz=(?<hz>\d+), origin_ticks=(?<origin>\d+), .*second_play_ticks=(?<start>\d+), stop_request_ticks=(?<end>\d+),'
    } else {
        '^RouteTiming: frequency_hz=(?<hz>\d+), steady_start_ticks=(?<start>\d+), steady_end_ticks=(?<end>\d+)$'
    }
    $found = @($Lines | Select-String -Pattern $pattern)
    if ($found.Count -ne 1) { throw 'Probe did not produce one streaming window.' }
    $groups = $found[0].Matches[0].Groups
    $origin = if ($Baseline) { [long]$groups['origin'].Value } else { 0L }
    $start = [long]$groups['start'].Value
    $end = [long]$groups['end'].Value
    if ($start -le 0 -or $end -le $start) { throw 'Probe did not start and complete a streaming window.' }
    return @{ Start = $origin + $start; End = $origin + $end; Frequency = [long]$groups['hz'].Value }
}

function Get-RouteArguments {
    <# .SYNOPSIS
    Builds the production route command line; telemetry and a nonzero render warm-up only add their opt-in options and never change the acceptance options.
    #>
    param([string]$Source, [string]$Hda, [string]$Output, [bool]$RecordTelemetry, [int]$WarmupMs = 0)
    $routeSeconds = '20'
    $arguments = @('route-run', $Source, $Hda, $routeSeconds, '--stimulus', '--verify-output')
    if ($RecordTelemetry) { $arguments += '--telemetry' }
    if ($WarmupMs -gt 0) { $arguments += @('--render-warmup-ms', [string]$WarmupMs) }
    return $arguments + @('--evidence', $Output)
}

function Get-TelemetryStatus {
    <# .SYNOPSIS
    Reads the Probe telemetry line and reports complete, truncated, missing or not-exported telemetry with a reason. The telemetry
    underflow count covers the whole session (startup priming included); the steady acceptance-window count comes from the route counters.
    #>
    param([string[]]$Lines, [string]$Termination)
    $steadyLine = @($Lines | Select-String -Pattern '^Startup priming silence=\d+; steady: .*underflow events=(\d+),')
    $steady = if ($steadyLine.Count -eq 1) { [long]$steadyLine[0].Matches[0].Groups[1].Value } else { $null }
    $status = [ordered]@{ Status = 'missing'; Reason = $null; Records = $null; Dropped = $null; Unpublished = $null; Failed = $null; SessionUnderflows = $null; CompleteTimelines = $null; SteadyUnderflows = $steady }
    $notExported = @($Lines | Select-String -Pattern '^RouteTelemetry: (not exported|export failed)')
    $found = @($Lines | Select-String -Pattern '^RouteTelemetry: records=(\d+), capacity=(\d+), dropped=(\d+), complete=(True|False), underflows=(\d+), unpublished=(\d+), complete_timelines=(\d+), failed=(\d+)$')
    if ($notExported.Count) {
        $status.Status = 'not-exported'
        $status.Reason = $notExported[0].Line
    } elseif ($found.Count -eq 1) {
        $groups = $found[0].Matches[0].Groups
        $status.Status = if ($groups[4].Value -eq 'True') { 'complete' } else { 'truncated' }
        $status.Records = [long]$groups[1].Value
        $status.Dropped = [long]$groups[3].Value
        $status.SessionUnderflows = [int]$groups[5].Value
        $status.Unpublished = [long]$groups[6].Value
        $status.CompleteTimelines = [int]$groups[7].Value
        $status.Failed = [long]$groups[8].Value
    } else {
        $status.Reason = if ($Termination) { "No telemetry line was printed. $Termination" } else { 'No telemetry line was printed.' }
    }
    return $status
}

function Resolve-TelemetryStatus {
    <# .SYNOPSIS
    Gives requested telemetry an explicit status when the route did not return normally: not launched, or timed out or terminated
    abnormally, in which case the preserved partial stdout is parsed.
    #>
    param([string]$Stdout, [bool]$Launched)
    if (!$Launched) { return [ordered]@{ Status = 'not-run'; Reason = 'The production route was not launched because an earlier step failed.'; Records = $null; Dropped = $null; Unpublished = $null; Failed = $null; SessionUnderflows = $null; CompleteTimelines = $null; SteadyUnderflows = $null } }
    $lines = if (Test-Path -LiteralPath $Stdout) { @(Get-Content -LiteralPath $Stdout -Encoding UTF8) } else { @() }
    return Get-TelemetryStatus $lines 'The route child timed out or terminated abnormally; its partial stdout and evidence were preserved.'
}

function Invoke-RouteChild {
    <# .SYNOPSIS
    Captures child output and worker observations, and reaps only the process started here on timeout or error.
    #>
    param([string]$Executable, [string[]]$Arguments, [string]$Label, [Collections.IList]$Workers)
    $stdout = Join-Path $runRoot "$Label.stdout.txt"
    $stderr = Join-Path $runRoot "$Label.stderr.txt"
    $argumentsLine = ($Arguments | ForEach-Object { '"' + ($_ -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"' }) -join ' '
    $childTimeoutSeconds = 120
    $samplePeriodMilliseconds = 250
    $samples = [Collections.Generic.List[object]]::new()
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $child = Start-Process -FilePath $Executable -ArgumentList $argumentsLine -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru -WindowStyle Hidden
    try {
        [void]$child.Handle
        while (!$child.WaitForExit($samplePeriodMilliseconds)) {
            if ($clock.Elapsed.TotalSeconds -ge $childTimeoutSeconds) { throw "$Label exceeded $childTimeoutSeconds seconds." }
            if ($Workers) { $samples.AddRange([object[]]@(Get-WorkerSamples $Workers)) }
        }
        $lines = @(Get-Content -LiteralPath $stdout -Encoding UTF8)
        return @{ ExitCode = $child.ExitCode; Lines = $lines; Samples = $samples.ToArray() }
    } finally {
        try {
            if (!$child.HasExited) {
                $child.Kill()
                if (!$child.WaitForExit(5000)) { throw "Owned child $($child.Id) did not exit." }
            }
        } finally {
            $child.Dispose()
            if ($samples.Count) { $samples | Export-Csv -LiteralPath (Join-Path $runRoot "$Label.workers.csv") -NoTypeInformation -Encoding UTF8 }
        }
    }
}

function Assert-WprOff {
    <# .SYNOPSIS
    Records WPR and ETW status without starting, stopping, or cancelling any trace.
    #>
    param([string]$Stage)
    $wpr = (Get-Command wpr.exe -CommandType Application).Path
    $status = Invoke-RouteChild $wpr @('-status') "wpr-$Stage"
    $sessions = Invoke-RouteChild (Join-Path $env:SystemRoot 'System32\logman.exe') @('query', '-ets') "etl-$Stage"
    if ($status.ExitCode -ne 0 -or !($status.Lines -match '\bWPR is not recording\b') -or
        $sessions.ExitCode -ne 0 -or ($sessions.Lines -match 'WPR_initiated_')) { throw "WPR Off could not be verified at stage $Stage." }
}

function Confirm-InstalledDriver {
    <# .SYNOPSIS
    Verifies a present, healthy experimental PnP device and hashes the on-disk image named by its running service.
    #>
    param([string]$Stage)
    $hardwareId = 'ROOT\SmartQuietCinemaVirtualAudio'
    $name = 'SmartQuietCinemaVirtualAudio'
    $devices = @(Get-PnpDevice -PresentOnly -Class MEDIA | Where-Object {
        $ids = Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName 'DEVPKEY_Device_HardwareIds' -ErrorAction SilentlyContinue
        $ids -and $ids.Data -contains $hardwareId
    })
    if ($devices.Count -ne 1) { throw 'Exactly one present experimental MEDIA device is required.' }
    $device = $devices[0]
    $service = (Get-PnpDeviceProperty -InstanceId $device.InstanceId -KeyName 'DEVPKEY_Device_Service').Data
    $problem = (Get-PnpDeviceProperty -InstanceId $device.InstanceId -KeyName 'DEVPKEY_Device_ProblemCode').Data
    $inf = (Get-PnpDeviceProperty -InstanceId $device.InstanceId -KeyName 'DEVPKEY_Device_DriverInfPath').Data
    $instance = Get-CimInstance Win32_SystemDriver -Filter "Name = '$name'"
    if (!$instance -or !$instance.PathName) { throw 'The experimental driver service has no image path.' }
    $reportedPath = $instance.PathName
    $path = [Environment]::ExpandEnvironmentVariables($reportedPath.Trim('"')) -replace '^\\\?\?\\', ''
    if ($path -match '^\\SystemRoot\\(.+)$' -or $path -match '^System32\\(.+)$') {
        $relative = if ($path.StartsWith('\')) { $Matches[1] } else { $path }
        $path = Join-Path $env:SystemRoot $relative
    }
    if ($path -notmatch '^[A-Za-z]:\\') { throw "Unsupported driver image path: $reportedPath" }
    $path = [IO.Path]::GetFullPath($path)
    $system32 = (Join-Path $env:SystemRoot 'System32') + '\'
    if (!$path.StartsWith($system32, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($path) -ne "$name.sys") { throw "Unexpected service image path: $path" }
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
    $record = [ordered]@{ HardwareId = $hardwareId; InstanceId = $device.InstanceId; Status = $device.Status; ProblemCode = $problem; PublishedInf = $inf
        PnpService = $service; ServiceName = $instance.Name; State = $instance.State; Started = $instance.Started; ReportedPath = $reportedPath; ImagePath = $path; Sha256 = $hash; ExpectedSha256 = $driverSysSha256 }
    $record | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $runRoot "installed-v7-$Stage.json") -Encoding UTF8
    if ($device.Status -ne 'OK' -or $null -eq $problem -or $problem -ne 0 -or $service -ne $name -or $inf -notmatch '\Aoem\d+\.inf\z' -or
        $instance.State -ne 'Running' -or !$instance.Started -or $hash -ne $driverSysSha256) { throw "The running service and on-disk v7 identity did not pass at stage $Stage." }
    return $record
}

$guest = Get-CimInstance -ClassName Win32_ComputerSystem
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if ($guest.Manufacturer -notlike 'VMware*' -or $guest.Model -notlike 'VMware*' -or !$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run from an elevated Windows PowerShell console in the designated VMware guest.'
}
$logicalProcessors = 4
if ([Environment]::ProcessorCount -ne $logicalProcessors -or $guest.NumberOfLogicalProcessors -ne $logicalProcessors) { throw 'The matched laboratory condition requires the existing four-vCPU guest.' }

$driverRoot = 'C:\Test\SmartQuietCinema-VMware-v7'
$driverArchive = Join-Path $driverRoot 'SmartQuietCinema-VMware-Test-GuestVerification.zip'
$driverArchiveSha256 = '95E0AF56CB770279053261EB7E666CB5E4C99FC78975F9EE2713CACBC9D4DE18'
$driverSysSha256 = 'A8AC5A867410266437899B03329F51D6F62257E9D0419B9C05EA544BE2EC2CFB'
$probe = Join-Path $PSScriptRoot 'Probe\SmartQuietCinema.Tools.VirtualAudioProbe.exe'
$verifier = Join-Path $PSScriptRoot 'Invoke-VMwareProbeUpdate.ps1'
$shell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$runRoot = Join-Path 'C:\Test' ('SqcRouteEvidence-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($runRoot)
$workers = [Collections.Generic.List[Diagnostics.Process]]::new()
$failures = [Collections.Generic.List[string]]::new()
$routeLaunched = $false
# Worker results start as false and must be proven; without artificial load they stay null because there is nothing to verify.
$workersUnverified = if ($NoBusyVcpu) { $null } else { $false }
$summary = [ordered]@{ Condition = $(if ($NoBusyVcpu) { 'NoBusyVcpu, WPR Off' } else { 'BusyVcpu, WPR Off' }); BusyVcpu = !$NoBusyVcpu; Telemetry = $Telemetry.IsPresent; TelemetryStatus = $null; RenderWarmupMs = $RenderWarmupMs; RenderWarmup = $null; RunRoot = $runRoot; ProbeSha256 = $ExpectedProbeSha256; DriverArchiveSha256 = $driverArchiveSha256
    PackageGate = $null; DriverBefore = $null; DriverAfter = $null; WprOff = @(); DefaultsUnchanged = $false; DefaultBefore = $null; Source = $null; Hda = $null
    Baseline = $null; Route = $null; WorkerIds = @(); Cleanup = @(); CleanupVerified = $workersUnverified; Verdict = 'FAIL'; Errors = @() }
try {
    $gate = Invoke-RouteChild $shell @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $verifier, '-Check', 'Endpoint', '-ProbeArchive', $ProbeArchive,
        '-ExpectedProbeSha256', $ExpectedProbeSha256, '-DriverPackage', (Join-Path $driverRoot 'Extracted'), '-DriverArchive', $driverArchive,
        '-ExpectedDriverSha256', $driverArchiveSha256, '-EvidenceDirectory', (Join-Path $runRoot 'package-gate')) 'package-gate'
    $summary.PackageGate = $gate.ExitCode
    if ($gate.ExitCode -ne 0) { throw 'Existing signature, catalog, manifest, or endpoint verification failed. See package-gate logs.' }
    . (Join-Path $PSScriptRoot 'VMwareBusyWorkers.ps1')
    $summary.DriverBefore = Confirm-InstalledDriver 'before'
    Assert-WprOff 'before'
    $summary.WprOff += 'before'
    $defaults = Invoke-RouteChild $probe @('defaults') 'defaults-before'
    if ($defaults.ExitCode -ne 0 -or $defaults.Lines.Count -ne 3) { throw 'Could not snapshot all default playback roles.' }
    $summary.DefaultBefore = $defaults.Lines -join "\n"

    $list = Invoke-RouteChild $probe @('list', '--diagnostics') 'endpoints'
    if ($list.ExitCode -ne 0) { throw 'Endpoint discovery failed.' }
    $sources = @($list.Lines | Where-Object { $_ -match '\t\[SmartQuietCinema experiment\]$' } | ForEach-Object { ($_ -split '\t')[0] })
    $targets = @($list.Lines | Where-Object { $_ -match '\t\[other render endpoint\]$' } | ForEach-Object { ($_ -split '\t')[0] })
    if ($sources.Count -ne 1) { throw 'Exactly one experimental endpoint is required.' }
    $summary.Source = $sources[0]
    $routeTargets = @(for ($i = 0; $i -lt $targets.Count; $i++) {
        $preflight = Invoke-RouteChild $probe @('route-check', $summary.Source, $targets[$i]) "route-check-$i"
        if ($preflight.ExitCode -eq 0) { $targets[$i] }
    })
    if ($routeTargets.Count -ne 1) { throw 'Exactly one eligible HDA route target is required. See route-check logs.' }
    $summary.Hda = $routeTargets[0]
    if (!$NoBusyVcpu) { Start-BusyVcpu $logicalProcessors $workers }
    $summary.WorkerIds = @($workers | ForEach-Object Id)
    Write-Host "Running one native 48 kHz baseline. Condition: $($summary.Condition)."
    $baseline = Invoke-RouteChild $probe @('probe-sequence', $summary.Source, '48000', '--trace', (Join-Path $runRoot 'baseline.csv')) 'baseline' $workers
    $summary.Baseline = @{ ExitCode = $baseline.ExitCode; Window = $null; WorkerWindowVerified = $workersUnverified }
    if ($baseline.ExitCode -ne 0 -or !($baseline.Lines -match '^QPC observations: regressions=0, repeated=0$')) { throw 'Native 48 kHz baseline failed. The DSP route was not launched.' }
    $summary.Baseline.Window = Get-StreamWindow $baseline.Lines -Baseline
    $frameLine = @($baseline.Lines | Select-String -Pattern '^Captured frames=(\d+),')
    $baselineRateHz = 48000
    $frameTolerance = 0.05
    $window = $summary.Baseline.Window
    $expectedFrames = ($window.End - $window.Start) / $window.Frequency * $baselineRateHz
    if ($frameLine.Count -ne 1 -or [Math]::Abs([long]$frameLine[0].Matches[0].Groups[1].Value - $expectedFrames) -gt $expectedFrames * $frameTolerance) {
        throw 'Native baseline PCM duration did not match the streaming window. The DSP route was not launched.'
    }
    $summary.Baseline.WorkerWindowVerified = Get-WorkerWindowStatus $NoBusyVcpu.IsPresent $baseline.Samples $summary.WorkerIds $summary.Baseline.Window
    Assert-WprOff 'between'
    $summary.WprOff += 'between'

    Write-Host "Running the 20-second production route. Condition: $($summary.Condition)."
    if ($RenderWarmupMs) { Write-Host "Diagnostic HDA warm-up with silence: $RenderWarmupMs ms before the stimulus." }
    $output = Join-Path $runRoot 'route-output'
    [void][IO.Directory]::CreateDirectory($output)
    $routeLaunched = $true
    $route = Invoke-RouteChild $probe (Get-RouteArguments $summary.Source $summary.Hda $output $Telemetry.IsPresent $RenderWarmupMs) 'route' $workers
    if ($Telemetry) { $summary.TelemetryStatus = Get-TelemetryStatus $route.Lines "The route child exited with code $($route.ExitCode)." }
    # Get-Content attaches PSDrive and PSProvider to every line. The cast drops them; otherwise ConvertTo-Json expands their object graph without a practical end.
    if ($RenderWarmupMs) { $summary.RenderWarmup = @($route.Lines | Where-Object { $_ -match '^(RenderWarmup|RouteStartup): ' } | ForEach-Object { [string]$_ }) }
    $summary.Route = @{ ExitCode = $route.ExitCode; Window = $null; WorkerWindowVerified = $workersUnverified }
    $summary.Route.Window = Get-StreamWindow $route.Lines
    $summary.Route.WorkerWindowVerified = Get-WorkerWindowStatus $NoBusyVcpu.IsPresent $route.Samples $summary.WorkerIds $summary.Route.Window
    if ($route.ExitCode -ne 0 -or !($route.Lines -ceq 'PASS: route transport and HDA DSP-reference content.')) { throw 'The route did not pass both transport and processed-content acceptance.' }
} catch {
    $failures.Add($_.ToString())
} finally {
    try {
        if ($workers.Count) { $summary.Cleanup = @(Stop-BusyVcpu $workers) }
        if (!$NoBusyVcpu) { $summary.CleanupVerified = $summary.Cleanup.Count -eq $workers.Count }
    }
    catch { $failures.Add($_.ToString()) }
    if (!$NoBusyVcpu -and !$summary.CleanupVerified) { $failures.Add('Worker cleanup was not verified.') }
    if ($summary.PackageGate -eq 0 -and $null -ne $summary.PackageGate) {
        try {
            $summary.DriverAfter = Confirm-InstalledDriver 'after'
            if ($summary.DriverBefore -and ($summary.DriverBefore.InstanceId -ne $summary.DriverAfter.InstanceId -or
                $summary.DriverBefore.ImagePath -ne $summary.DriverAfter.ImagePath)) { throw 'The installed device or service image path changed during the run.' }
        } catch { $failures.Add($_.ToString()) }
        try { Assert-WprOff 'after'; $summary.WprOff += 'after' } catch { $failures.Add($_.ToString()) }
        try {
            $after = Invoke-RouteChild $probe @('defaults') 'defaults-after'
            $summary.DefaultsUnchanged = $after.ExitCode -eq 0 -and $null -ne $summary.DefaultBefore -and ($after.Lines -join "\n") -ceq $summary.DefaultBefore
            if (!$summary.DefaultsUnchanged) { throw 'Default playback roles could not be confirmed unchanged.' }
        } catch { $failures.Add($_.ToString()) }
    }
    # Requested telemetry always gets a status and reason; it never affects the verdict below.
    if ($Telemetry -and $null -eq $summary.TelemetryStatus) { $summary.TelemetryStatus = Resolve-TelemetryStatus (Join-Path $runRoot 'route.stdout.txt') $routeLaunched }
    if ($Telemetry -and $summary.TelemetryStatus.Status -ne 'complete') { Write-Host "WARNING: route telemetry is $($summary.TelemetryStatus.Status). $($summary.TelemetryStatus.Reason)" }
    if (!$failures.Count -and $summary.Route -and ($NoBusyVcpu -or $summary.Route.WorkerWindowVerified) -and $summary.DefaultsUnchanged) { $summary.Verdict = 'PASS' }
    $summary.Errors = $failures.ToArray()
    $summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $runRoot 'condition-summary.json') -Encoding UTF8
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = "$runRoot.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($runRoot, $archive)
    $digest = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
    "$digest  $([IO.Path]::GetFileName($archive))" | Set-Content -LiteralPath "$archive.sha256" -Encoding ASCII
    Write-Host "$($summary.Verdict)  $archive"
    Write-Host "SHA-256  $digest"
}
if ($summary.Verdict -ne 'PASS') { throw ($failures -join [Environment]::NewLine) }
