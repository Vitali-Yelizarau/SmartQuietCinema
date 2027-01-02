#Requires -Version 5.1
<# .SYNOPSIS
Exercises Check-Log.ps1 with synthetic logs in temporary directories. Several cases are logs that the version of acceptance package v14 accepted by mistake.
The log of the installed application is never read.
#>

$ErrorActionPreference = 'Stop'
$checker = Join-Path $PSScriptRoot '..\SmartQuietCinema.Tools.AudioTestBench\Check-Log.ps1'
$results = [Collections.Generic.List[bool]]::new()
$base = Join-Path ([IO.Path]::GetTempPath()) "sqc-check-log-$([guid]::NewGuid().ToString('N'))"
$speakers = 'Speakers (\"Main\")'
$script:number = 0

# Hides the processes of the computer from the script, so a running application does not decide about the result.
function Get-Process { }

# Builds one entry. The sentence is different text in every call and contains misleading identifiers, because the checks must not read it.
function New-Entry([string]$Id, [string]$Fields = '', [string]$Severity = 'INF') {
    $script:number++
    $time = ([datetimeoffset]'2027-01-02T10:00:00+01:00').AddMilliseconds($script:number).ToString('yyyy-MM-ddTHH:mm:ss.fffzzz')
    $sentence = @("Textvariante RTE-002 $script:number (Console).", "Нейкі сказ RTE-004 $script:number {role}.", "Any sentence $script:number.")[$script:number % 3]
    "$time [$Severity] [$Id] $sentence$(if ($Fields) { " {$Fields}" })"
}

# Entries of the activation. Every parameter replaces or removes a part.
function New-Activation([string]$Console = 'RTE-002', [string]$Multimedia = 'RTE-010', [string[]]$Apps = @(), [string]$MissingAppRole, [int]$Selected = $Apps.Count) {
    if ($Apps.Count) { New-Entry 'APR-001' "selected=`"$Selected`"" }
    New-Entry 'DSP-001'
    New-Entry 'RTE-001' "console=`"$speakers`"; multimedia=`"$speakers`""
    if ($Console) { New-Entry $Console 'role="Console"; output="CABLE Input"' }
    if ($Multimedia) { New-Entry $Multimedia 'role="Multimedia"; output="CABLE Input"' }
    New-Entry 'RTE-003'
    foreach ($app in $Apps) {
        New-Entry 'APR-003' "application=`"$app`"; roles=`"Console, Multimedia`""
        foreach ($role in 'Console', 'Multimedia') { if ("$app/$role" -ne $MissingAppRole) { New-Entry 'APR-004' "application=`"$app`"; role=`"$role`"; original=`"$app-output`"" } }
    }
    New-Entry 'DSP-002'
}

# Entries of the end of processing.
function New-Deactivation([string]$Console = 'RTE-004', [string]$Multimedia = 'RTE-011', [string[]]$Apps = @(), [string]$MissingAppRole, [string]$Output = $speakers, [string]$AppEvent = 'APR-007') {
    foreach ($app in $Apps) { foreach ($role in 'Console', 'Multimedia') { if ("$app/$role" -ne $MissingAppRole) { New-Entry $AppEvent "application=`"$app`"; role=`"$role`"; output=`"$app-output`"" } } }
    if ($Console) { New-Entry $Console "role=`"Console`"; output=`"$Output`"; original=`"$speakers`"" }
    if ($Multimedia) { New-Entry $Multimedia "role=`"Multimedia`"; output=`"$Output`"; original=`"$speakers`"" }
    New-Entry 'DSP-003'
}

# Runs the script on a log and compares its exit code and the codes of its findings. An expected empty list means success.
function Test-Log([string]$Name, [string[]]$Log, [string[]]$Expected = @(), [hashtable]$Arguments = @{ Step = 'processing' }, [string[]]$Labels = @(), [switch]$WithoutStart, [switch]$Marker) {
    try {
        $root = Join-Path $base ([guid]::NewGuid().ToString('N'))
        $null = [IO.Directory]::CreateDirectory((Join-Path $root 'Logs'))
        if ($Marker) { $null = [IO.Directory]::CreateDirectory((Join-Path $root 'Session')); [IO.File]::WriteAllText((Join-Path $root 'Session\session.json'), '{}') }
        $start = if (-not $WithoutStart) { New-Entry 'APP-001' 'version="1.0"; windows="10"; process="1"; revision="0123456-modified"; build="89abcdef"' }
        [IO.File]::WriteAllText((Join-Path $root 'Logs\application.log'), ((@($start) + $Log | Where-Object { $_ }) -join "`r`n") + "`r`n")
        $output = @(& $checker -Root $root @Arguments)
        $code = $LASTEXITCODE
        $text = $output -join "`n"
        if (($code -ne 0) -ne ($Expected.Count -gt 0)) { throw "exit code $code`n$text" }
        $found = @($output | Where-Object { $_ -match '^(        |  ERROR )\[(?<code>[a-z-]+)\]' } | ForEach-Object { $null = $_ -match '\[(?<code>[a-z-]+)\]'; $Matches.code } | Sort-Object -Unique)
        if (($found -join ',') -ne (@($Expected | Sort-Object -Unique) -join ',')) { throw "expected '$($Expected -join ',')', found '$($found -join ',')'`n$text" }
        # A number that is right must not have a label that sounds like a failure.
        foreach ($label in $Labels) { if (-not ($output -match "^  да +\[$label\]")) { throw "no successful line with the label '$label'`n$text" } }
        if (-not $Expected.Count -and $output -match '\[no-') { throw "a successful check has a negative label`n$text" }
        $results.Add($true)
        "PASS: $Name"
    } catch {
        $results.Add($false)
        [Console]::Error.WriteLine("FAIL: ${Name}: $($_.Exception.Message)")
    }
}

try {
    # One complete cycle with every legitimate combination.
    Test-Log 'one cycle with a coupled role' ((New-Activation) + (New-Deactivation)) -Labels 'cycle-count'
    Test-Log 'one cycle with two own changes' ((New-Activation -Multimedia 'RTE-002') + (New-Deactivation -Multimedia 'RTE-004'))
    Test-Log 'one cycle without any own change' ((New-Activation -Console 'RTE-010') + (New-Deactivation -Console 'RTE-011'))
    Test-Log 'several cycles' ((New-Activation) + (New-Deactivation) + (New-Activation) + (New-Deactivation))
    Test-Log 'an interruption of the output inside a cycle' ((New-Activation) + (New-Entry 'DSP-004' -Severity 'WRN') + (New-Entry 'DSP-002') + (New-Deactivation))
    Test-Log 'a sleep inside a cycle' ((New-Activation) + (New-Entry 'DSP-004' -Severity 'WRN') + @(New-Deactivation | Select-Object -First 2) + @(New-Activation | Select-Object -Skip 1) + (New-Deactivation))

    # False positives of package v14.
    Test-Log 'two incomplete cycles do not add up' ((New-Activation -Multimedia '') + (New-Deactivation -Multimedia '') + (New-Activation -Multimedia '') + (New-Deactivation -Multimedia '')) 'role-missing'
    Test-Log 'an earlier good cycle does not hide a later bad one' ((New-Activation) + (New-Deactivation) + (New-Activation) + (New-Deactivation -Multimedia '')) 'role-missing'
    Test-Log 'a later good cycle does not hide an earlier bad one' ((New-Activation) + (New-Deactivation -Console '') + (New-Activation) + (New-Deactivation)) 'role-missing'
    Test-Log 'a repeated role does not replace the other one' ((New-Activation -Multimedia '') + (New-Deactivation)) 'role-missing', 'order'
    $twice = @(New-Activation)
    Test-Log 'a repeated entry of one role' ($twice[0..2] + (New-Entry 'RTE-002' 'role="Console"; output="CABLE Input"') + $twice[4..5] + (New-Deactivation)) 'duplicate', 'order', 'role-missing'
    Test-Log 'an unfinished last cycle' ((New-Activation) + (New-Deactivation) + (New-Activation)) 'incomplete'
    Test-Log 'a request without a start' ((New-Activation) + (New-Deactivation) + (New-Entry 'DSP-001')) 'incomplete', 'role-missing'
    Test-Log 'a failed start' (@(New-Activation | Select-Object -First 2) + (New-Entry 'RTE-011' "role=`"Console`"; output=`"$speakers`"") + (New-Entry 'RTE-011' "role=`"Multimedia`"; output=`"$speakers`"") + (New-Entry 'DSP-005' -Severity 'ERR')) 'failed'
    Test-Log 'no cycle' @(New-Entry 'DIA-002') 'cycle-count'
    Test-Log 'an interrupted session before this one' ((New-Activation) + (New-Entry 'APP-001' 'version="1.0"; revision="0123456"; build="89abcdef"')) 'cycle-count'
    Test-Log 'entries without values' (((New-Activation) + (New-Deactivation)) -replace ' \{[^{}]*="[^{}]*\}$', '') 'old-format', 'role-missing'

    # Results of the restoration.
    Test-Log 'the wrong output' ((New-Activation) + (New-Deactivation -Output 'Television')) 'wrong-output'
    Test-Log 'a role that changed after its restoration' ((New-Activation) + (New-Deactivation -Multimedia 'RTE-004') + (New-Entry 'RTE-012' "role=`"Console`"; output=`"Television`"; original=`"$speakers`"" 'WRN')) 'role-kept'
    Test-Log 'another output was kept' ((New-Activation) + (New-Deactivation -Multimedia 'RTE-005')) 'role-kept'
    Test-Log 'another output was kept on purpose' ((New-Activation) + (New-Deactivation -Multimedia 'RTE-005')) @() @{ Step = 'processing'; AllowKept = $true }
    Test-Log 'a missing output that still waits' ((New-Activation) + (New-Entry 'DSP-003') + (New-Entry 'RTE-006' 'outputs="Speakers"' 'WRN')) 'role-waiting'
    Test-Log 'a missing output that returned later' ((New-Activation) + (New-Entry 'DSP-003') + (New-Entry 'RTE-006' 'outputs="Speakers"' 'WRN') + @(New-Deactivation | Select-Object -First 2))
    Test-Log 'a start without a verification' (@(New-Activation | Where-Object { $_ -notmatch '\[RTE-003\]' }) + (New-Deactivation)) 'order'

    # Applications.
    $apps = @{ Step = 'apps' }
    Test-Log 'one application' ((New-Activation -Apps 'Player') + (New-Deactivation -Apps 'Player')) @() $apps
    Test-Log 'several applications' ((New-Activation -Apps 'Player', 'Browser') + (New-Deactivation -Apps 'Player', 'Browser')) @() $apps
    Test-Log 'an application that had its output already' ((New-Activation -Apps 'Player') + (New-Deactivation -Apps 'Player' -AppEvent 'APR-020')) @() $apps
    Test-Log 'an application that is restored later' ((New-Activation -Apps 'Player') + (New-Entry 'APR-010' 'application="Player"; reason="NotRunning"' 'WRN') + (New-Deactivation) + @(New-Deactivation -Apps 'Player' -AppEvent 'APR-008' | Select-Object -First 2)) @() $apps
    Test-Log 'no application in the last cycle' ((New-Activation -Apps 'Player') + (New-Deactivation -Apps 'Player') + (New-Activation) + (New-Deactivation)) 'app-count' $apps
    Test-Log 'a missing redirection of one role' ((New-Activation -Apps 'Player' -MissingAppRole 'Player/Multimedia') + (New-Deactivation -Apps 'Player' -MissingAppRole 'Player/Multimedia')) 'app-role-missing' $apps
    Test-Log 'a missing restoration of one role' ((New-Activation -Apps 'Player') + (New-Deactivation -Apps 'Player' -MissingAppRole 'Player/Console')) 'app-role-missing' $apps
    Test-Log 'another application does not replace a missing one' ((New-Activation -Apps 'Player', 'Browser') + (New-Deactivation -Apps 'Player', 'Player')) 'app-role-missing', 'duplicate' $apps
    Test-Log 'an earlier cycle does not hide a missing application' ((New-Activation -Apps 'Player') + (New-Deactivation -Apps 'Player') + (New-Activation -Apps 'Player') + (New-Deactivation)) 'app-role-missing' $apps
    Test-Log 'a selected application without entries' ((New-Activation -Apps 'Player' -Selected 2) + (New-Deactivation -Apps 'Player')) 'app-missing' $apps
    Test-Log 'an application that still waits' ((New-Activation -Apps 'Player') + (New-Entry 'APR-010' 'application="Player"; reason="NotRunning"' 'WRN') + (New-Deactivation)) 'app-waiting' $apps
    Test-Log 'the wrong output of an application' ((New-Activation -Apps 'Player') + @((New-Deactivation -Apps 'Player') -replace 'output="Player-output"', 'output="Television"')) 'wrong-output' $apps

    # Recovery after an interrupted session.
    $interrupted = @(New-Entry 'APP-009' -Severity 'WRN')
    $roles = @(New-Entry 'RTE-004' 'role="Console"; output="Speakers"') + (New-Entry 'RTE-011' 'role="Multimedia"; output="Speakers"')
    $complete = New-Entry 'REC-002' 'roles="2"; applications="0"; switched="1"'
    $waiting = @(New-Entry 'APR-011' 'application="Player"; reason="OwnershipUncertain"' 'WRN') + (New-Entry 'REC-003' 'roles="0"; applications="1"' 'WRN')
    $later = @(foreach ($role in 'Console', 'Multimedia') { New-Entry 'APR-008' "application=`"Player`"; role=`"$role`"; output=`"Headset`"" })
    $end = New-Entry 'REC-007'
    Test-Log 'a complete recovery' ($interrupted + $roles + $complete) @() @{ Step = 'recovery'; Expect = 'complete' }
    Test-Log 'a complete recovery with a wrong number' ($interrupted + $roles + ($complete -replace 'switched="1"', 'switched="2"')) 'counts' @{ Step = 'recovery'; Expect = 'complete' }
    Test-Log 'a complete recovery with a superfluous end' ($interrupted + $roles + $complete + $end) 'final' @{ Step = 'recovery'; Expect = 'complete' }
    Test-Log 'a waiting recovery' ($interrupted + $roles + $waiting) @() @{ Step = 'recovery'; Expect = 'waiting' }
    Test-Log 'a finished recovery' ($interrupted + $roles + $waiting + $later + $end) @() @{ Step = 'recovery'; Expect = 'finished' }
    Test-Log 'a finished recovery without its end' ($interrupted + $roles + $waiting + $later) 'result', 'final' @{ Step = 'recovery'; Expect = 'finished' }
    Test-Log 'a repeated end' ($interrupted + $roles + $waiting + $later + $end + $end) 'final' @{ Step = 'recovery'; Expect = 'finished' }
    Test-Log 'an end without the restoration' ($interrupted + $roles + $waiting + $end) 'app-restored' @{ Step = 'recovery'; Expect = 'finished' }
    Test-Log 'an end after a refusal' ($interrupted + $roles + $waiting + (New-Entry 'APR-012' 'application="Player"') + (New-Entry 'REC-008' 'restored="2"; kept="0"; abandoned="2"')) @() @{ Step = 'recovery'; Expect = 'ended' }
    $partial = New-Entry 'REC-008' 'restored="1"; kept="1"; abandoned="0"'
    Test-Log 'a partial recovery at once' ($interrupted + $roles + $partial) @() @{ Step = 'recovery'; Expect = 'ended' }
    Test-Log 'a partial recovery is not complete' ($interrupted + $roles + $partial) 'result', 'final' @{ Step = 'recovery'; Expect = 'complete' }
    Test-Log 'an ordinary start is no recovery' @(New-Entry 'REC-001') 'interrupted', 'result' @{ Step = 'recovery'; Expect = 'complete' }

    # The steps of the session itself. Each of them expects exactly one entry, which Windows PowerShell 5.1 returns without a count.
    $language = New-Entry 'APP-002' 'language="ru"'
    $changes = @(New-Entry 'CFG-001' 'language="de"') + (New-Entry 'CFG-001' 'language="ru"')
    $closed = New-Entry 'APP-003'
    Test-Log 'a running session' @($language) @() @{ Step = 'start' } -Marker
    Test-Log 'a start without a language and without a marker' @(New-Entry 'REC-001') 'language', 'marker' @{ Step = 'start' }
    Test-Log 'two changes of the language' $changes @() @{ Step = 'language' }
    Test-Log 'one change of the language' @($changes[0]) 'language' @{ Step = 'language' }
    Test-Log 'a closed session' @($closed) @() @{ Step = 'closed' }
    Test-Log 'an interrupted session is not closed' @($language) 'closed', 'marker' @{ Step = 'closed' } -Marker
} finally {
    if (Test-Path -LiteralPath $base) { Remove-Item -LiteralPath $base -Recurse -Force }
}
if ($results.Contains($false) -or $results.Count -eq 0) { "FAILED: $(@($results | Where-Object { -not $_ }).Count) of $($results.Count)"; exit 1 }
"All $($results.Count) cases passed."
