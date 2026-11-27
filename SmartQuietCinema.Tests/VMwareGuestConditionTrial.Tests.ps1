#Requires -Version 5.1
<# .SYNOPSIS
Exercises the guest condition trial's output parsing, verdict rules, child-process handling and spinner lifecycle without calling
timeBeginPeriod or starting any audio stream. The host must never change its timer resolution, so only helper functions are loaded
from the script's AST. The spinner check runs one Idle-priority spinner on one processor for about a second.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$scriptPath = Join-Path (Split-Path $PSScriptRoot -Parent) 'SmartQuietCinema.Tools.VirtualAudioProbe\Invoke-VMwareGuestConditionTrial.ps1'
$tokens = $null
$parserErrors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref]$tokens, [ref]$parserErrors)
if ($parserErrors) { throw ($parserErrors | Out-String) }
foreach ($definition in $ast.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
    if ($definition.Name -in 'ConvertFrom-ProbeSummary', 'Get-TrialVerdict', 'Invoke-ProbeCheck', 'Start-BusyVcpu', 'Stop-BusyVcpu') { . ([scriptblock]::Create($definition.Extent.Text)) }
}

# Same values as the script's predefined criteria.
$confirmMaxFlags = 3
$refuteMinFlags = 234
$passed = 0

function Assert-Equal {
    <# .SYNOPSIS
    Fails the test run when two values differ and counts the passing assertion otherwise.
    #>
    param($Expected, $Actual, [string]$Message)
    if ($Expected -ne $Actual) { throw "$Message Expected '$Expected', got '$Actual'." }
    $script:passed++
}

function New-Lines {
    <# .SYNOPSIS
    Builds probe-like output for the given cases, each as Case, Flags, Mismatches, ExitCode.
    #>
    param([object[][]]$Cases)
    foreach ($case in $Cases) {
        'Captured frames=139200, packets=290, empty reads=0, silent frames=0'
        "Transport: discontinuities after startup=$($case[1]), position mismatches=$($case[2]), native timestamp-error flags=0, invalid positions=0"
        'Transport: FAIL'
        "$($case[0]) exit code: $($case[3]). Stderr: C:\Test\x.stderr.txt"
    }
}

# Parsing: one record per case with the counts of its own transport line, including control cases.
$lines = New-Lines @(@('experimental-48000-sequence-r1', 116, 45, 1), @('experimental-44100-sequence-r1', 107, 37, 1), @('control-48000-sequence-r4', 3, 3, 1))
$cases = @(ConvertFrom-ProbeSummary $lines)
Assert-Equal 3 $cases.Count 'Every case is parsed once.'
Assert-Equal 116 $cases[0].Flags 'Flags come from the preceding transport line.'
Assert-Equal 37 $cases[1].Mismatches 'Mismatches come from the preceding transport line.'
Assert-Equal 'control' $cases[2].Endpoint 'Control cases are labeled.'
Assert-Equal 48000 $cases[2].RateHz 'The source rate is parsed.'

# A case without its own transport line must not inherit counts from the previous case.
$cases = @(ConvertFrom-ProbeSummary @((New-Lines @(, @('experimental-48000-sequence-r1', 5, 1, 1))) + 'experimental-48000-sequence-r2 exit code: 1. Stderr: x'))
Assert-Equal $null $cases[1].Flags 'Counts are not carried into the next case.'

# Verdicts for the 48 kHz experimental total over four trials.
$quiet = @(ConvertFrom-ProbeSummary (New-Lines @(1..4 | ForEach-Object { , @("experimental-48000-sequence-r$_", ($(if ($_ -eq 1) { 3 } else { 0 })), 0, 0) })))
Assert-Equal 'Confirmed' (Get-TrialVerdict $quiet $null 4).Split(':')[0] 'Three flags confirm.'
$noisy = @(ConvertFrom-ProbeSummary (New-Lines @(1..4 | ForEach-Object { , @("experimental-48000-sequence-r$_", 117, 45, 1) })))
Assert-Equal 'Refuted' (Get-TrialVerdict $noisy $null 4).Split(':')[0] 'The v7 baseline level refutes.'
$middle = @(ConvertFrom-ProbeSummary (New-Lines @(1..4 | ForEach-Object { , @("experimental-48000-sequence-r$_", 10, 2, 1) })))
Assert-Equal 'Inconclusive' (Get-TrialVerdict $middle $null 4).Split(':')[0] 'A partial reduction is inconclusive.'
Assert-Equal 'Invalid' (Get-TrialVerdict $quiet 'condition lost' 4).Split(':')[0] 'A condition that did not hold invalidates the run.'
Assert-Equal 'Invalid' (Get-TrialVerdict @($quiet[0..2]) $null 4).Split(':')[0] 'A missing 48 kHz case invalidates the run.'

# Regression: the real runner ends a failed experiment with a stderr error and exit code 1. Under the script's Stop preference
# that stderr once aborted the whole trial after the first check, so the control check never ran. A fake runner reproduces it.
$temporary = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('sqc-condition-test-' + [guid]::NewGuid().ToString('N')))).FullName
try {
    $ProbeRunner = Join-Path $temporary 'FakeRunner.ps1'
    $RunRoot = $temporary
    $Repeat = 1; $DriverPackage = $temporary
    $ExpectedDriverSha256 = 'A' * 64; $ExpectedProbeSha256 = 'B' * 64
    Set-Content -LiteralPath $ProbeRunner -Encoding ASCII -Value @(
        'param([string]$Check, [switch]$Sequence, [int]$Repeat, [string]$DriverPackage, [string]$ExpectedDriverSha256, [string]$ExpectedProbeSha256, [string]$EvidenceDirectory, [string]$ControlEndpointId)',
        "'Transport: discontinuities after startup=7, position mismatches=2, native timestamp-error flags=0, invalid positions=0'",
        "'experimental-48000-sequence-r1 exit code: 1. Stderr: x'",
        "throw 'PCM validation failed for: experimental-48000-sequence-r1.'")
    $returned = Invoke-ProbeCheck 'Pcm' @() 6>$null
    $cases = @(ConvertFrom-ProbeSummary $returned)
    Assert-Equal 1 $cases.Count 'A failing child run still returns its parsed case.'
    Assert-Equal 7 $cases[0].Flags 'Output before the child error is preserved.'
    Assert-Equal 'Stop' $ErrorActionPreference 'The caller keeps its Stop preference after the child check.'
} finally {
    [IO.Directory]::Delete($temporary, $true)
}

# Spinner lifecycle: one pinned Idle-priority spinner consumes CPU and is terminated by Stop-BusyVcpu.
$spinners = Start-BusyVcpu 1
try {
    Assert-Equal 'Idle' ([string]$spinners[0].PriorityClass) 'The spinner runs at Idle priority.'
    Assert-Equal 1 ([long]$spinners[0].ProcessorAffinity) 'The first spinner is pinned to processor 0.'
    Start-Sleep -Milliseconds 1500
} finally {
    $report = @(Stop-BusyVcpu $spinners)
}
Assert-Equal $true $report[0].AliveAtEnd 'The spinner was running until stopped.'
Assert-Equal $true ($report[0].CpuSeconds -gt 0.2) 'The spinner consumed CPU time.'
$spinners[0].Refresh()
Assert-Equal $true $spinners[0].HasExited 'Stop-BusyVcpu terminates the spinner.'

Write-Output "VMware guest condition trial tests: $passed passed, 0 failed, 0 skipped."
