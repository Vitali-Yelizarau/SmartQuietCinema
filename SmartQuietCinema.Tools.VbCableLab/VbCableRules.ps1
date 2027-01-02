#Requires -Version 5.1
<#
.SYNOPSIS
The documented rules that evaluate an experiment of the VB-CABLE laboratory. VbCableLab.ps1 loads this file. It only calculates: it reads nothing and starts nothing.
.DESCRIPTION
Every difference and every observation becomes one finding with a phase, a class and the number of its rule. README.md lists the rules. A difference that no rule names
gets rule D0 and needs a review, so it can never disappear behind a good result.
#>

# The results with their exit codes. The order is the order of importance.
$Results = [ordered]@{
    Inconclusive       = @{ ExitCode = 4; Color = 'Yellow'; Text = 'RESULT: INCONCLUSIVE. Something is unknown or not finished. Do not end the setup, do not restart, do not repeat the experiment.' }
    Unexpected         = @{ ExitCode = 1; Color = 'Red'; Text = 'RESULT: UNEXPECTED. At least one observation contradicts the expectation of this experiment.' }
    ExpectedWithReview = @{ ExitCode = 3; Color = 'Yellow'; Text = 'RESULT: EXPECTED, REVIEW REQUIRED. The expected result was seen, but the observations above have to be examined first.' }
    Expected           = @{ ExitCode = 0; Color = 'Green'; Text = 'RESULT: EXPECTED. Every difference fits a documented rule. This does not prove that the audio works.' }
    Blocked            = @{ ExitCode = 2; Color = 'Red'; Text = 'RESULT: BLOCKED BEFORE EXECUTION. The setup was not started.' }
}
$UnclearStates = @('Unknown', 'InspectionFailed', 'InsufficientPermissions', 'NoReport', 'AmbiguousIdentity')
$TimeoutOutcomes = @('NoAnswer', 'StillRunning', 'ChildrenStillRunning')
$FailedStarts = @('AccessDenied', 'LaunchFailed')

function New-Finding {
    <# .SYNOPSIS
    Creates one finding. #>
    param([ValidateSet('Preparation', 'Setup', 'Restart')][string]$Phase, [ValidateSet('Expected', 'Review', 'Unexpected', 'Inconclusive')][string]$Class, [string]$Rule, [string]$Text)
    [pscustomobject][ordered]@{ Phase = $Phase; Class = $Class; Rule = $Rule; Text = $Text }
}

function Format-LabChange {
    <# .SYNOPSIS
    Describes one difference in one line. #>
    param($Change)
    switch ($Change.Change) { 'Added' { "+ $($Change.Item): $($Change.After)" } 'Removed' { "- $($Change.Item): $($Change.Before)" } default { "* $($Change.Item): $($Change.Before) -> $($Change.After)" } }
}

function Format-CertificateChange {
    <# .SYNOPSIS
    Adds to a changed certificate what Windows recorded about it. The time of the store and the times of the events are separate facts and can differ.
    .PARAMETER RequestedAt
    When the start of the setup was requested, or null. #>
    param($Change, $Before, $After, $RequestedAt)
    $thumbprint = ($Change.Item -split ' ')[-1]
    $entry = @(@($After.Certificates) + @($Before.Certificates) | Where-Object { $_.Thumbprint -eq $thumbprint })[0]
    $events = @($After.CertificateEvents | Where-Object { $_.Values -contains $thumbprint })
    $text = "$(Format-LabChange $Change); in crypt32.dll: $($entry.IsInCrypt32); store time: $(if ($entry.LastChange) { $entry.LastChange } else { 'unknown' }); events: $(if ($events.Count -eq 0) { 'none' } else { @($events | ForEach-Object { "$($_.Id) at $($_.Time) by process $($_.ProcessId) ($(if ($_.Services) { $_.Services } else { 'unknown' }))" }) -join ', ' })"
    if ($RequestedAt -and $entry.LastChange) { $text += "; store time before the start request: $([datetime]$entry.LastChange -lt [datetime]$RequestedAt)" }
    $text
}

function Test-CableChange {
    <# .SYNOPSIS
    Tells whether a difference belongs to VB-CABLE itself. #>
    param($Change)
    $Change.Item -match '^(CableDevices|Driver|File|Registry): ' -or ($Change.Item -match '^(Endpoint|Package): ' -and "$($Change.Before) $($Change.After)" -match 'cable=True')
}

function Get-ChangeFinding {
    <# .SYNOPSIS
    Applies the rules D0 to D9 to one difference. Exactly one finding is returned for every difference.
    .PARAMETER Settings
    The scenario from $Scenarios. Its CableChanges name which changes of VB-CABLE the setup is expected to make. #>
    param($Settings, [string]$Phase, $Change, $Before, $After, $RequestedAt)
    $text = Format-LabChange $Change
    $isSetupExpectedToRun = $Phase -eq 'Setup' -and !$Settings.IsDeclined
    if ($Change.Item -match '^(Certificate|Certificate time|Certificate event|Trusted publisher|Root certificates)\b') {
        if ($Change.Item -match '^Certificate( time)?: ') { $text = Format-CertificateChange $Change $Before $After $RequestedAt }
        return New-Finding $Phase 'Review' 'D1' $text
    }
    if (Test-CableChange $Change) {
        if ($Phase -eq 'Restart') { return New-Finding $Phase 'Review' 'D5' $text }
        if (!$isSetupExpectedToRun) { return New-Finding $Phase 'Unexpected' 'D2' $text }
        if ($Settings.CableChanges -contains $Change.Change) { return New-Finding $Phase 'Expected' 'D3' $text }
        # Windows keeps a record of a removed device and of its endpoints.
        if ($Settings.CableChanges -contains 'Removed' -and $Change.Change -eq 'Changed' -and "$($Change.After)" -match 'present=False|state=NotPresent') { return New-Finding $Phase 'Expected' 'D3' $text }
        if ($Change.Change -eq 'Changed') { return New-Finding $Phase 'Review' 'D5' $text }
        return New-Finding $Phase 'Unexpected' 'D4' $text
    }
    if ($Change.Item -like 'Default: *') { return New-Finding $Phase $(if ($isSetupExpectedToRun -or $Phase -eq 'Restart') { 'Review' } else { 'Unexpected' }) 'D6' $text }
    if ($Change.Item -match '^(OtherDevices|Package): ') { return New-Finding $Phase $(if ($Phase -eq 'Restart') { 'Review' } else { 'Unexpected' }) 'D7' $text }
    if ($Change.Item -like 'System: *' -and $Change.Item -ne 'System: Build') { return New-Finding $Phase 'Unexpected' 'D8' $text }
    if ($Change.Item -like 'Restart: *') {
        $isCleared = $Phase -eq 'Restart' -and @('False', '0', '') -contains "$($Change.After)"
        return New-Finding $Phase $(if ($isCleared) { 'Expected' } else { 'Review' }) 'D9' $text
    }
    New-Finding $Phase 'Review' 'D0' "No rule for this difference: $text"
}

function Get-ComparisonFinding {
    <# .SYNOPSIS
    Evaluates all differences of one phase. #>
    param($Settings, [string]$Phase, $Comparison, $Before, $After, $RequestedAt)
    foreach ($change in @($Comparison.Changes)) { Get-ChangeFinding $Settings $Phase $change $Before $After $RequestedAt }
    foreach ($item in @($Comparison.NotRead)) { New-Finding $Phase 'Inconclusive' 'S4' "A part could not be read, so nothing is proven for it: $item" }
}

function Get-ProcessFinding {
    <# .SYNOPSIS
    Applies the rules P1 to P6 to the observed setup. #>
    param($Settings, $Observation)
    $outcome = $Observation.Outcome
    $startError = if ($null -eq $Observation.StartError) { 'none' } else { $Observation.StartError }
    if ($TimeoutOutcomes -contains $outcome) { New-Finding 'Setup' 'Inconclusive' 'P1' "The observation ended before the setup did: $outcome. Do not end the setup and do not restart. Wait, then make a new inventory." }
    elseif ($FailedStarts -contains $outcome) { New-Finding 'Setup' 'Unexpected' 'P1' "The setup did not start: $outcome, Windows error $startError. This was no answer No in the UAC dialog." }
    elseif ($outcome -eq 'ElevationDeclined') { New-Finding 'Setup' $(if ($Settings.IsDeclined) { 'Expected' } else { 'Unexpected' }) 'P1' "The elevation was declined, Windows error $startError. The setup did not start." }
    elseif ($outcome -eq 'Exited') { if (!$Settings.IsDeclined) { New-Finding 'Setup' 'Expected' 'P1' 'The setup started and ended. This alone says nothing about its success.' } }
    else { New-Finding 'Setup' 'Inconclusive' 'P1' "It is unknown what happened to the setup: $outcome, error $startError." }
    if ($Settings.IsDeclined -and $Observation.WasSetupStarted -eq $true) { New-Finding 'Setup' 'Unexpected' 'P2' 'The elevation was granted and the setup started, although this experiment needs the answer No.' }
    if ($Observation.WasSetupStarted -ne $true -and $Observation.WasSetupSeen) { New-Finding 'Setup' 'Inconclusive' 'P2' 'Windows reported no start, but a process of the setup was seen.' }

    if ($outcome -eq 'Exited' -or $outcome -eq 'ChildrenStillRunning') {
        if ($null -eq $Observation.ExitCode) { New-Finding 'Setup' 'Review' 'P3' "Windows did not give the exit code: $($Observation.ExitCodeError)." }
        elseif ($Observation.ExitCode -ne 0) { New-Finding 'Setup' 'Review' 'P3' "The exit code is $($Observation.ExitCode). The manufacturer does not document its meaning." }
    }
    foreach ($window in @($Observation.Windows | Where-Object { $_.IsVisible })) {
        if ($window.IsOfSetup) { New-Finding 'Setup' 'Unexpected' 'P4' "The setup showed a window although it was started hidden: '$($window.Title)'." }
        else { New-Finding 'Setup' 'Review' 'P5' "Another program showed a new window: $($window.Process) '$($window.Title)'." }
    }
    if (!$Observation.WasUacDialogSeen) { New-Finding 'Setup' 'Review' 'P6' 'The process of the UAC dialog was not seen.' }
}

function Get-StateFinding {
    <# .SYNOPSIS
    Applies the rules S1 to S5 to the state after the setup or after a restart. The state is read independently of the exit code. #>
    param($Settings, [string]$Phase, $State)
    $name = $State.Diagnostics.State
    if ($UnclearStates -contains $name) { New-Finding $Phase 'Inconclusive' 'S1' "The diagnostic tool gave no clear result: $name." }
    elseif ($name -eq $Settings.After) { New-Finding $Phase 'Expected' 'S1' "The diagnostic tool reports $name." }
    elseif ($Settings.AfterReview -contains $name -and !($Phase -eq 'Restart' -and $name -eq 'RestartRequired')) { New-Finding $Phase 'Review' 'S1' "The diagnostic tool reports $name instead of $($Settings.After)." }
    else { New-Finding $Phase 'Unexpected' 'S1' "The diagnostic tool reports $name instead of $($Settings.After)." }

    $present = @($State.Inventory.CableDevices | Where-Object { $_.IsPresent })
    $packages = @($State.Inventory.Packages | Where-Object { $_.IsCable })
    if ($present.Count -gt 1) { New-Finding $Phase 'Unexpected' 'S2' "Windows has $($present.Count) VB-CABLE devices." }
    if ($packages.Count -gt 1) { New-Finding $Phase 'Unexpected' 'S2' "Windows has $($packages.Count) VB-CABLE driver packages." }
    foreach ($device in $present) {
        if ($device.ProblemCode -ne 0) { New-Finding $Phase 'Unexpected' 'S3' "Windows reports problem $($device.ProblemCode) for the device." }
        if ($device.DriverVersion -ne $CableVersion) { New-Finding $Phase 'Unexpected' 'S3' "Unexpected driver version: $($device.DriverVersion)." }
    }
    if (@($State.Inventory.SetupProcesses).Count -gt 0) { New-Finding $Phase 'Inconclusive' 'S5' "A program of VB-CABLE still runs: $(@($State.Inventory.SetupProcesses) -join ', ')." }
}

function Get-LabResult {
    <# .SYNOPSIS
    Combines all findings to one result. An unknown part is the most important one, because it can make the others wrong. No finding at all is no good result. #>
    param([object[]]$Findings)
    $classes = @($Findings | Where-Object { $_ } | ForEach-Object { $_.Class })
    if ($classes.Count -eq 0 -or $classes -contains 'Inconclusive') { return 'Inconclusive' }
    if ($classes -contains 'Unexpected') { return 'Unexpected' }
    if ($classes -contains 'Review') { return 'ExpectedWithReview' }
    'Expected'
}
