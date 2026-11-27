#Requires -Version 5.1
<#
.SYNOPSIS
Repeats the native aperiodic PCM sequence cases under one guest condition that may explain the WPR observer effect.
.DESCRIPTION
Each condition tests one hypothesis about why the experimental endpoint reports DATA_DISCONTINUITY flags in the VMware guest:
- TimerPeriod: coarse timer expiration. This process holds a 1 ms timeBeginPeriod request.
- BusyVcpu: schedule sensitivity. One Idle-priority spinning process is pinned to each logical processor to add runnable work.
  The transport result does not measure vCPU halt or wake-up latency.
The script runs the existing Invoke-VMwareProbeUpdate.ps1 for the experimental endpoint and the HDA control with -Sequence,
cleans up owned workers on normal exit and PowerShell errors, and reports the result against the predefined transport thresholds.
Run it only in the designated VMware guest, from a visible elevated console window. It never performs a PnP action and never
changes the driver. Both conditions can affect timing of guest workloads while active.
.PARAMETER Condition
The guest condition to apply during the probe checks.
.PARAMETER RunRoot
New directory under an existing parent. Evidence directories and the summary are written here.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('TimerPeriod', 'BusyVcpu')][string]$Condition,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-fA-F]{64}\z')][string]$ExpectedDriverSha256,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-fA-F]{64}\z')][string]$ExpectedProbeSha256,
    [string]$DriverPackage = 'C:\Test\SmartQuietCinema-VMware-v7\Extracted',
    [string]$ProbeRunner = 'C:\Test\SmartQuietCinema-PCM-Native\Extracted\Invoke-VMwareProbeUpdate.ps1',
    [string]$RunRoot = ('C:\Test\SmartQuietCinema-VMware-v7\Condition-' + [guid]::NewGuid().ToString('N')),
    [string]$ControlEndpointId = '{0.0.0.00000000}.{87c87844-2978-4fbe-ba24-62d5ff2dbc96}',
    [ValidateRange(1, 5)][int]$Repeat = 4
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Requested period in milliseconds and the matching NtQueryTimerResolution value in 100 ns units.
# 1 ms is the period the driver's EX_TIMER_HIGH_RESOLUTION timer nominally uses.
$requestedPeriodMs = 1
$requestedResolution100ns = 10000

# Predefined criteria for the 48 kHz experimental cases, fixed before the run.
# Confirmation matches the earlier WPR-on result; refutation is half of the 469 flags observed for v7 without any condition.
$confirmMaxFlags = 3
$refuteMinFlags = 234

function Get-TimerResolution {
    <# .SYNOPSIS
    Returns the system timer interval reported by NtQueryTimerResolution, in 100 ns units.
    #>
    $maximum = [uint32]0; $minimum = [uint32]0; $current = [uint32]0
    $status = [SqcTimerPeriod]::NtQueryTimerResolution([ref]$maximum, [ref]$minimum, [ref]$current)
    return [pscustomobject]@{ Status = ('0x{0:X8}' -f $status); Coarsest = $maximum; Finest = $minimum; Current = $current; Utc = [DateTime]::UtcNow.ToString('o') }
}

function ConvertFrom-ProbeSummary {
    <# .SYNOPSIS
    Extracts per-case transport counts from Invoke-VMwareProbeUpdate output.
    .DESCRIPTION
    The probe prints a "Transport: discontinuities after startup=N, position mismatches=M" line before each "<case> exit code: X" line.
    Each case is reported once, with the counts from the closest preceding transport line.
    #>
    param([string[]]$Lines)

    $flags = $null; $mismatches = $null
    foreach ($line in $Lines) {
        if ($line -match 'Transport: discontinuities after startup=(\d+), position mismatches=(\d+)') { $flags = [int]$Matches[1]; $mismatches = [int]$Matches[2]; continue }
        if ($line -match '\A((experimental|control)-(\d+)-sequence-r(\d+)) exit code: (-?\d+)') {
            [pscustomobject]@{ Case = $Matches[1]; Endpoint = $Matches[2]; RateHz = [int]$Matches[3]; Trial = [int]$Matches[4]; ExitCode = [int]$Matches[5]; Flags = $flags; Mismatches = $mismatches }
            $flags = $null; $mismatches = $null
        }
    }
}

function Get-TrialVerdict {
    <# .SYNOPSIS
    Applies the predefined criteria to the parsed cases.
    .DESCRIPTION
    The result is Invalid when the condition was not in effect for the whole run (passed as a reason) or when a 48 kHz case
    is missing, because the hypothesis was then not exercised. Otherwise the 48 kHz experimental flag total decides.
    #>
    param([object[]]$Cases, [string]$InvalidReason, [int]$ExpectedTrials)

    if ($InvalidReason) { return "Invalid: $InvalidReason" }
    $experimental = @($Cases | Where-Object { $_.Endpoint -eq 'experimental' -and $_.RateHz -eq 48000 -and $null -ne $_.Flags })
    if ($experimental.Count -ne $ExpectedTrials) { return "Invalid: expected $ExpectedTrials experimental 48 kHz cases, parsed $($experimental.Count)." }
    $total = ($experimental | Measure-Object -Property Flags -Sum).Sum
    if ($total -le $confirmMaxFlags) { return "Confirmed: $total flags at 48 kHz (<= $confirmMaxFlags)." }
    if ($total -ge $refuteMinFlags) { return "Refuted: $total flags at 48 kHz (>= $refuteMinFlags)." }
    return "Inconclusive: $total flags at 48 kHz (between $confirmMaxFlags and $refuteMinFlags)."
}

function Invoke-ProbeCheck {
    <# .SYNOPSIS
    Runs one Invoke-VMwareProbeUpdate check in a child Windows PowerShell process, echoes its output, and returns the lines.
    .DESCRIPTION
    A nonzero child exit code is expected when transport fails and does not stop the trial.
    #>
    param([string]$Check, [string[]]$Extra)

    $evidence = Join-Path $RunRoot ('PcmEvidence-' + [guid]::NewGuid().ToString('N'))
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $ProbeRunner, '-Check', $Check, '-Sequence', '-Repeat', "$Repeat", '-DriverPackage', $DriverPackage,
        '-ExpectedDriverSha256', $ExpectedDriverSha256, '-ExpectedProbeSha256', $ExpectedProbeSha256, '-EvidenceDirectory', $evidence) + $Extra
    $shell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    # Windows PowerShell 5.1 turns redirected native stderr into a terminating NativeCommandError under the script's
    # Stop preference. The runner reports failed cases on stderr, so the child must be read with Continue.
    $ErrorActionPreference = 'Continue'
    $lines = @(& $shell @arguments 2>&1 | ForEach-Object { "$_" })
    # Echo to the host only: anything written to the pipeline here would be mixed into the returned lines.
    $lines | Out-Host
    Write-Host "$Check child exit code: $LASTEXITCODE"
    return , $lines
}

function Start-BusyVcpu {
    <# .SYNOPSIS
    Starts one hidden spinning Windows PowerShell process per logical processor, each pinned to its processor at Idle priority.
    .DESCRIPTION
    The caller owns the list before setup, including workers started before an affinity or priority assignment fails.
    Affinity masks use bit i for processor i in the first group of up to 64 logical processors.
    #>
    param([int]$ProcessorCount, [Collections.IList]$Spinners)

    $shell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    for ($processor = 0; $processor -lt [Math]::Min($ProcessorCount, 64); $processor++) {
        $process = Start-Process -FilePath $shell -ArgumentList '-NoProfile -NonInteractive -Command "while ($true) { }"' -WindowStyle Hidden -PassThru
        [void]$Spinners.Add($process)
        $process.PriorityClass = [Diagnostics.ProcessPriorityClass]::Idle
        $process.ProcessorAffinity = [IntPtr]([long]1 -shl $processor)
    }
}

function Stop-BusyVcpu {
    <# .SYNOPSIS
    Records cumulative worker CPU time, attempts to reap every owned worker, and rejects cleanup failures.
    #>
    param([Collections.IList]$Spinners)

    $exitTimeoutMs = 5000
    $errors = [Collections.Generic.List[string]]::new()
    foreach ($process in $Spinners) {
        try {
            $process.Refresh()
            $alive = !$process.HasExited
            $affinity = if ($alive) { $process.ProcessorAffinity } else { 0 }
            $priority = if ($alive) { [string]$process.PriorityClass } else { '' }
            [pscustomobject]@{ Id = $process.Id; Affinity = ('0x{0:X}' -f [long]$affinity); Priority = $priority; AliveAtEnd = $alive; CpuSeconds = [Math]::Round($process.TotalProcessorTime.TotalSeconds, 3) }
        } catch { $errors.Add("Worker accounting failed: $_") }
        try {
            if (!$process.HasExited) {
                $process.Kill()
                if (!$process.WaitForExit($exitTimeoutMs)) { throw "Worker $($process.Id) did not exit within $exitTimeoutMs ms." }
            }
        } catch { $errors.Add("Worker cleanup failed: $_") }
        finally { $process.Dispose() }
    }
    if ($errors.Count) { throw ($errors -join ' ') }
}

$computer = Get-CimInstance -ClassName Win32_ComputerSystem
if ($computer.Manufacturer -notlike 'VMware*' -or $computer.Model -notlike 'VMware*') { throw 'Run this condition only inside the designated VMware guest.' }
if (Test-Path -LiteralPath $RunRoot) { throw "Choose an unused run directory: $RunRoot" }
foreach ($path in $ProbeRunner, $DriverPackage) { if (!(Test-Path -LiteralPath $path)) { throw "Missing required path: $path" } }
[void][IO.Directory]::CreateDirectory($RunRoot)

Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class SqcTimerPeriod
{
    [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint uPeriod);
    [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint uPeriod);
    [DllImport("ntdll.dll")] public static extern int NtQueryTimerResolution(out uint MaximumTime, out uint MinimumTime, out uint CurrentTime);
}
'@

$observations = [ordered]@{ Before = Get-TimerResolution }
$output = [Collections.Generic.List[string]]::new()
$spinners = [Collections.Generic.List[Diagnostics.Process]]::new()
$spinnerReport = @()
$started = [Diagnostics.Stopwatch]::StartNew()
if ($Condition -eq 'TimerPeriod') {
    $began = [SqcTimerPeriod]::timeBeginPeriod($requestedPeriodMs)
    if ($began -ne 0) { throw "timeBeginPeriod($requestedPeriodMs) returned $began." }
}
try {
    if ($Condition -eq 'BusyVcpu') { Start-BusyVcpu ([Environment]::ProcessorCount) $spinners }
    $observations.DuringStart = Get-TimerResolution
    Write-Output "Condition: $Condition. Logical processors: $([Environment]::ProcessorCount). Timer resolution before/during: $($observations.Before.Current) / $($observations.DuringStart.Current) x 100 ns"
    $output.AddRange([string[]](Invoke-ProbeCheck 'Pcm' @()))
    $observations.BetweenChecks = Get-TimerResolution
    $output.AddRange([string[]](Invoke-ProbeCheck 'Control' @('-ControlEndpointId', $ControlEndpointId)))
    $observations.DuringEnd = Get-TimerResolution
} finally {
    if ($Condition -eq 'TimerPeriod') { [void][SqcTimerPeriod]::timeEndPeriod($requestedPeriodMs) }
    if ($spinners.Count) { $spinnerReport = @(Stop-BusyVcpu $spinners) }
    $observations.AfterRelease = Get-TimerResolution
}
$elapsedSeconds = $started.Elapsed.TotalSeconds

# These are coarse run-level checks. Worker activity and timer resolution within individual audio windows are not sampled here.
$invalidReason = $null
if (@($observations.Values | Where-Object { $_.Status -ne '0x00000000' -or $_.Current -lt $_.Finest -or $_.Current -gt $_.Coarsest }).Count) {
    $invalidReason = 'a timer resolution sample was invalid.'
} elseif ($Condition -eq 'TimerPeriod') {
    $worst = [Math]::Max([Math]::Max($observations.DuringStart.Current, $observations.BetweenChecks.Current), $observations.DuringEnd.Current)
    if ($worst -gt $requestedResolution100ns) { $invalidReason = 'the 1 ms request was not reflected by NtQueryTimerResolution.' }
} else {
    # Each spinner should have consumed CPU for a substantial share of the run; half the wall time allows for preemption by the probe.
    $minimumCpuShare = 0.5
    $weak = @($spinnerReport | Where-Object { !$_.AliveAtEnd -or $_.Priority -ne 'Idle' -or $_.CpuSeconds -lt $elapsedSeconds * $minimumCpuShare })
    if ($spinnerReport.Count -ne [Math]::Min([Environment]::ProcessorCount, 64) -or $weak.Count) { $invalidReason = "a spinner exited early, had unexpected priority, or ran less than $($minimumCpuShare * 100)% of the time." }
}

$cases = @(ConvertFrom-ProbeSummary $output.ToArray())
$verdict = Get-TrialVerdict $cases $invalidReason $Repeat
$summary = [ordered]@{ Condition = $Condition; ElapsedSeconds = [Math]::Round($elapsedSeconds, 3); TimerResolution = $observations; Spinners = $spinnerReport; Cases = $cases; Verdict = $verdict }
$summaryPath = Join-Path $RunRoot 'condition-summary.json'
$summary | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $summaryPath -Encoding UTF8
$cases | Format-Table Case, ExitCode, Flags, Mismatches -AutoSize | Out-String -Width 160 | Write-Output
if ($spinnerReport) { $spinnerReport | Format-Table -AutoSize | Out-String -Width 160 | Write-Output }
Write-Output ("Timer resolution x 100 ns: before={0}, during={1}/{2}/{3}, after release={4}" -f $observations.Before.Current, $observations.DuringStart.Current, $observations.BetweenChecks.Current, $observations.DuringEnd.Current, $observations.AfterRelease.Current)
Write-Output "Verdict: $verdict"
Write-Output "Summary: $summaryPath"
