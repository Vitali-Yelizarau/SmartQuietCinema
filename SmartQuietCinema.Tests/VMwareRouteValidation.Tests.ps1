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
    if ($definition.Name -in 'Get-StreamWindow', 'Assert-WorkerWindow', 'Assert-WprOff', 'Invoke-RouteChild', 'Get-RouteArguments', 'Get-TelemetryStatus', 'Resolve-TelemetryStatus') { . ([scriptblock]::Create($definition.Extent.Text)) }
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

# Telemetry only appends its flag; the acceptance options and their order stay identical in both modes.
Assert-Outcome {
    $plain = Get-RouteArguments 'src' 'hda' 'C:\out' $false
    $traced = Get-RouteArguments 'src' 'hda' 'C:\out' $true
    if (($plain -join ' ') -cne 'route-run src hda 20 --stimulus --verify-output --evidence C:\out') { throw 'The non-telemetry route command changed.' }
    if (($traced -join ' ') -cne 'route-run src hda 20 --stimulus --verify-output --telemetry --evidence C:\out') { throw 'The telemetry route command is wrong.' }
}
# The warm-up defaults to zero, which keeps the original command line; a nonzero value adds one option and changes nothing else.
Assert-Outcome {
    $parameter = @($ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'RenderWarmupMs' })
    if ($parameter.Count -ne 1 -or $parameter[0].DefaultValue.Extent.Text -ne '0') { throw 'The warm-up must be optional and default to zero.' }
    $call = @($ast.FindAll({ param($node) $node -is [Management.Automation.Language.CommandAst] -and $node.GetCommandName() -eq 'Get-RouteArguments' }, $true))
    if ($call.Count -ne 1 -or $call[0].CommandElements[-1].Extent.Text -ne '$RenderWarmupMs') { throw 'The runner does not forward the warm-up.' }
    if (((Get-RouteArguments 'src' 'hda' 'C:\out' $true 0) -join ' ') -cne 'route-run src hda 20 --stimulus --verify-output --telemetry --evidence C:\out') { throw 'A zero warm-up changed the route command.' }
    if (((Get-RouteArguments 'src' 'hda' 'C:\out' $true 5000) -join ' ') -cne 'route-run src hda 20 --stimulus --verify-output --telemetry --render-warmup-ms 5000 --evidence C:\out') { throw 'The warm-up route command is wrong.' }
}

# The summary must hold plain warm-up lines. Get-Content attaches provider objects to each line, and serializing them at the runner's depth never finished in the guest.
# A shallow depth keeps this check fast even if the defect returns. The lines are the output of the successful December 27, 2026 guest run.
Assert-Outcome {
    $jsonDepth = 3
    $warmupLine = 'RenderWarmup: requested_ms=3000, start_ticks=5518934874, end_ticks=5549148675, silence=157920, captured=0, rendered=0, underflows=0, capture_idle=True'
    $startupLine = 'RouteStartup: captured=24480, rendered=23520, silence=13440, underflows=0, capture_discontinuities=1'
    $otherLines = @('Startup priming silence=13440; steady: captured=968160, rendered=968160, underflow events=0, re-prime silence=0, overflow drops=0, capture discontinuities=0, timestamp errors=0',
        'RouteTelemetry: records=21754, capacity=131072, dropped=0, complete=True, underflows=0, unpublished=0, complete_timelines=0, failed=0', 'PASS: route transport and HDA DSP-reference content.')
    $assignment = @($ast.FindAll({ param($node) $node -is [Management.Automation.Language.IfStatementAst] -and $node.Extent.Text.Contains('$summary.RenderWarmup =') -and $node.Extent.Text.StartsWith('if ($RenderWarmupMs)') }, $true))
    if ($assignment.Count -ne 1) { throw 'The warm-up summary statement was not found.' }
    $capture = Join-Path ([IO.Path]::GetTempPath()) ('sqc-route-warmup-' + [guid]::NewGuid().ToString('N') + '.txt')
    try {
        # Current output, output of a Probe without warm-up lines, and a disabled warm-up.
        foreach ($case in @{ Ms = 3000; Lines = @($warmupLine) + $startupLine + $otherLines; Expected = '["' + $warmupLine + '","' + $startupLine + '"]' },
            @{ Ms = 3000; Lines = $otherLines; Expected = '[]' }, @{ Ms = 0; Lines = $otherLines; Expected = 'null' }) {
            [IO.File]::WriteAllLines($capture, [string[]]$case.Lines)
            $RenderWarmupMs = $case.Ms
            $route = @{ Lines = @(Get-Content -LiteralPath $capture -Encoding UTF8) }
            $summary = [ordered]@{ RenderWarmup = $null; TelemetryStatus = Get-TelemetryStatus $route.Lines }
            . ([scriptblock]::Create($assignment[0].Extent.Text))
            $json = $summary | ConvertTo-Json -Depth $jsonDepth -Compress
            if (!$json.StartsWith('{"RenderWarmup":' + $case.Expected + ',"TelemetryStatus":{"Status":"complete",') -or $json.Contains('PSProvider')) { throw 'The warm-up summary is not limited to plain lines.' }
        }
    } finally { if (Test-Path -LiteralPath $capture) { [IO.File]::Delete($capture) } }
}
Assert-Outcome {
    $complete = Get-TelemetryStatus @('Startup priming silence=1440; steady: captured=1, rendered=1, underflow events=0, re-prime silence=0, overflow drops=0', 'RouteTelemetry: records=1200, capacity=131072, dropped=0, complete=True, underflows=2, unpublished=0, complete_timelines=2, failed=0')
    $truncated = Get-TelemetryStatus @('RouteTelemetry: records=131072, capacity=131072, dropped=55, complete=False, underflows=9, unpublished=0, complete_timelines=0, failed=0')
    $missing = Get-TelemetryStatus @('no telemetry line') 'The route child exited with code 3.'
    $refused = Get-TelemetryStatus @('RouteTelemetry: not exported; a consistent snapshot cannot be obtained. endpoint stop failed')
    if ($complete.Status -ne 'complete' -or $complete.SessionUnderflows -ne 2 -or $complete.SteadyUnderflows -ne 0 -or $complete.CompleteTimelines -ne 2 -or $complete.Failed -ne 0 -or
        $truncated.Status -ne 'truncated' -or $truncated.Dropped -ne 55 -or $null -ne $truncated.SteadyUnderflows -or
        $missing.Status -ne 'missing' -or !$missing.Reason.Contains('code 3') -or $refused.Status -ne 'not-exported' -or !$refused.Reason.Contains('consistent snapshot')) { throw 'Telemetry status parsing failed.' }
}

# A route child that timed out keeps an explicit status from its partial stdout; a route that was never launched is reported as not-run.
Assert-Outcome {
    $partial = Join-Path ([IO.Path]::GetTempPath()) ('sqc-route-partial-' + [guid]::NewGuid().ToString('N') + '.txt')
    try {
        [IO.File]::WriteAllLines($partial, [string[]]@('Route: capture a -> playback b', 't=1s: state=Running'))
        $timedOut = Resolve-TelemetryStatus $partial $true
        $absent = Resolve-TelemetryStatus (Join-Path ([IO.Path]::GetTempPath()) 'sqc-no-such-route.stdout.txt') $true
        $notRun = Resolve-TelemetryStatus $partial $false
        if ($timedOut.Status -ne 'missing' -or !$timedOut.Reason.Contains('timed out') -or $absent.Status -ne 'missing' -or $notRun.Status -ne 'not-run' -or !$notRun.Reason) { throw 'Timeout telemetry status is not explicit.' }
        [IO.File]::AppendAllText($partial, "RouteTelemetry: export failed (0x80070050): IOException: exists`r`n")
        if ((Resolve-TelemetryStatus $partial $true).Status -ne 'not-exported') { throw 'Partial export failure status was lost.' }
    } finally { if (Test-Path -LiteralPath $partial) { [IO.File]::Delete($partial) } }
}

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
