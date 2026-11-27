#Requires -Version 5.1
<# .SYNOPSIS
Checks route timing and worker acceptance using fixtures, without launching audio or workers.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$source = Join-Path (Split-Path $PSScriptRoot -Parent) 'SmartQuietCinema.Tools.VirtualAudioProbe\Invoke-VMwareRouteValidation.ps1'
$tokens = $null
$parseErrors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$tokens, [ref]$parseErrors)
if ($parseErrors) { throw ($parseErrors | Out-String) }
foreach ($definition in $ast.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
    if ($definition.Name -in 'Get-StreamWindow', 'Assert-WorkerWindow', 'Assert-WprOff', 'Invoke-RouteChild') { . ([scriptblock]::Create($definition.Extent.Text)) }
}

$passed = 0
function Assert-Outcome {
    <# .SYNOPSIS
    Checks success or failure and requires an expected error substring to rule out incidental exceptions.
    #>
    param([scriptblock]$Action, [string]$ExpectedError)
    $message = ''
    try { & $Action } catch { $message = $_.Exception.Message }
    if (($ExpectedError -and !$message.Contains($ExpectedError)) -or (!$ExpectedError -and $message)) {
        throw "Expected error '$ExpectedError', received '$message'."
    }
    $script:passed++
}

$frequency = [Diagnostics.Stopwatch]::Frequency
Assert-Outcome {
    $window = Get-StreamWindow @("Stopwatch: frequency_hz=$frequency, origin_ticks=10000, origin_utc=UTC, capture_start_ticks=10, first_play_ticks=100, second_play_ticks=200, stop_request_ticks=900, joined_ticks=950") -Baseline
    if ($window.Start -ne 10200 -or $window.End -ne 10900 -or $window.Frequency -ne $frequency) { throw 'Incorrect conversion of relative native timing.' }
}
Assert-Outcome {
    $window = Get-StreamWindow @("RouteTiming: frequency_hz=$frequency, steady_start_ticks=5000, steady_end_ticks=30000")
    if ($window.Start -ne 5000 -or $window.End -ne 30000 -or $window.Frequency -ne $frequency) { throw 'Incorrect absolute route timing.' }
}
Assert-Outcome { Get-StreamWindow @("RouteTiming: frequency_hz=$frequency, steady_start_ticks=0, steady_end_ticks=0") } 'did not start and complete'
Assert-Outcome { Get-StreamWindow @('malformed timing') } 'produce one streaming window'

$start = 10 * $frequency
$end = 12 * $frequency
$workers = @(
    [pscustomobject]@{ Id = 12; Ticks = $start; CpuSeconds = 4.0; Priority = 'Idle'; Affinity = 1 }
    [pscustomobject]@{ Id = 13; Ticks = $start; CpuSeconds = 7.0; Priority = 'Idle'; Affinity = 2 }
    [pscustomobject]@{ Id = 12; Ticks = $end; CpuSeconds = 5.6; Priority = 'Idle'; Affinity = 1 }
    [pscustomobject]@{ Id = 13; Ticks = $end; CpuSeconds = 8.5; Priority = 'Idle'; Affinity = 2 }
)
Assert-Outcome { Assert-WorkerWindow $workers @(12, 13) $start $end $frequency }
Assert-Outcome { Assert-WorkerWindow $workers @(12, 14) $start $end $frequency } 'observations for PID 14.'
Assert-Outcome { Assert-WorkerWindow $workers @(12, 13) ($start + 1) $end $frequency } 'in-window worker observations'
$workers[3].CpuSeconds = 7.2
Assert-Outcome { Assert-WorkerWindow $workers @(12, 13) $start $end $frequency } 'did not sustain'
$workers[3].Affinity = 1
Assert-Outcome { Assert-WorkerWindow $workers @(12, 13) $start $end $frequency } 'invalid in-window worker observations'

$runRoot = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('sqc-route-child-' + [guid]::NewGuid().ToString('N')))).FullName
try {
    $shell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    Assert-Outcome {
        $child = Invoke-RouteChild $shell @('-NoProfile', '-Command', '[Console]::Out.WriteLine("captured"); [Console]::Error.WriteLine("diagnostic"); exit 7') 'native'
        if ($child.ExitCode -ne 7 -or $child.Lines -cne 'captured' -or $child.Samples.Count -ne 0 -or
            (Get-Content -LiteralPath (Join-Path $runRoot 'native.stderr.txt')) -cne 'diagnostic') { throw 'Child status or redirected output was lost.' }
    }
} finally {
    foreach ($file in Get-ChildItem -LiteralPath $runRoot -File) { [IO.File]::Delete($file.FullName) }
    [IO.Directory]::Delete($runRoot)
}

function Invoke-RouteChild {
    <# .SYNOPSIS
    Supplies read-only WPR and ETW fixture results without executing the commands.
    #>
    param($Executable, $Arguments, $Label)
    if ($Arguments[0] -eq '-status') { return @{ ExitCode = 0; Lines = @($script:wprStatus) } }
    return @{ ExitCode = 0; Lines = @($script:etlStatus) }
}

$wprStatus = 'WPR is not recording'
$etlStatus = 'Regular Windows event log session'
if (Get-Command wpr.exe -CommandType Application -ErrorAction SilentlyContinue) {
    Assert-Outcome { Assert-WprOff 'clean' }
    $etlStatus = 'WPR_initiated_ForeignCollector'
    Assert-Outcome { Assert-WprOff 'foreign' } 'could not be verified'
    $etlStatus = 'Regular Windows event log session'
    $wprStatus = 'Unexpected status'
    Assert-Outcome { Assert-WprOff 'unknown' } 'could not be verified'
} else { throw 'The Windows WPR command is required for the read-only status fixtures.' }
Write-Output "$passed route validation assertions passed."
