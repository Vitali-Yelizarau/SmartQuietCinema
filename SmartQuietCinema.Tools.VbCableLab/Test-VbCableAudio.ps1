#Requires -Version 5.1
<#
.SYNOPSIS
Experiments D and E: plays a short synthetic signal to CABLE Input, records it from CABLE Output and compares the samples. It runs only in the virtual machine.
.DESCRIPTION
Only the two endpoints of VB-CABLE are opened, always by their ID. No default device, volume or setting of the driver is changed, no speaker and no microphone is used, and
no program of the manufacturer is started. The evidence is written to the evidence folder of the laboratory package, so that its export includes it.
.PARAMETER Label
A name for the observation, for example D-audio-before-restart or E-audio-after-restart.
.PARAMETER LabDirectory
The folder with the installed laboratory scripts, by default the folder of this script. Its scripts are only read.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Label, [string]$LabDirectory)

if (!$LabDirectory) { $LabDirectory = $PSScriptRoot } # Windows PowerShell 5.1 does not know the folder yet when it evaluates a default value.
$isPlaying = $false
try {
    . (Join-Path $LabDirectory 'VbCableLab.ps1')
    . (Join-Path $PSScriptRoot 'VbCableAudio.ps1')
    $machine = Assert-VMwareGuest
    Assert-LabSession
    Import-LabNative
    Import-AudioAnalysis
    Expand-AudioProbe
    $directory = New-EvidenceDirectory $Label
    Write-Lab "Evidence: $directory"
    Write-Lab 'Virtual machine: VMware guest confirmed' 'Green'
    Write-Lab 'State before the audio test' 'White'
    $before = Save-CableInventory (New-Item -ItemType Directory -Path (Join-Path $directory 'before')).FullName "$Label-before" $machine
    if ($before.Diagnostics.State -ne 'Usable') { Save-LabConsole $directory; throw "VB-CABLE is not usable: $($before.Diagnostics.State). No audio was played." }
    $cable = Select-CableEndpoint $before.Inventory
    $installation = Get-InstallationComparison $before.Inventory
    Write-Lab "  Windows restarted since the installation: $(if ($null -eq $installation -or $null -eq $installation.WasRestarted) { 'unknown' } else { $installation.WasRestarted })"
    $consent = Get-MicrophoneConsent
    Write-Lab "  Windows permission to record: apps=$($consent.Apps), desktop apps=$($consent.DesktopApps)"
    $volumeBefore = @(Get-CableVolume $cable)
    foreach ($line in $volumeBefore) { Write-Lab "  $line" }

    Write-Lab 'Audio test, about 20 seconds. Nothing is audible, because the signal stays inside VB-CABLE.' 'White'
    $isPlaying = $true
    $loopback = Invoke-AudioRun $directory 'loopback-input' "control-sequence $($cable.Playback.Id) 48000"
    Write-AudioRun $loopback
    $runs = @(foreach ($number in 1..$CableRunCount) { $run = Invoke-AudioRun $directory "input-to-output-$number" "cable-sequence $($cable.Playback.Id) $($cable.Recording.Id)"; Write-AudioRun $run; $run })
    # Opening both endpoints again shows that the runs released them. These streams are never started.
    $answers = @(foreach ($endpoint in $cable.Playback, $cable.Recording) { [SqcVbCableLab.SystemReader]::TryOpenPlayback($endpoint.Id) })
    Write-Lab "  Opening both endpoints again after the test: $(Format-LabList $answers)"

    Write-Lab 'State after the audio test' 'White'
    $volumeAfter = @(Get-CableVolume $cable)
    $after = Save-CableInventory (New-Item -ItemType Directory -Path (Join-Path $directory 'after')).FullName "$Label-after" $machine
    $comparison = Compare-CableInventory $before.Inventory $after.Inventory
    $verdict = Get-AudioVerdict $runs $comparison $volumeBefore $volumeAfter $answers (Test-CableAudible $volumeBefore $consent)
    $roles = @($comparison.Changes | Where-Object { $_.Item -like 'Default: *' }).Count
    Write-Lab "  Default roles changed: $roles of $(@($after.Inventory.Defaults.PSObject.Properties).Count)"
    foreach ($text in $verdict.Changes) { Write-Lab "  CHANGED: $text" 'Red' }
    foreach ($text in $verdict.Reviews) { Write-Lab "  REVIEW:  $text" 'Yellow' }
    $files = @(foreach ($path in $PSCommandPath, (Join-Path $PSScriptRoot 'VbCableAudio.ps1'), $AnalysisSource, $ProbeArchive, (Join-Path $LabDirectory 'VbCableLab.ps1')) { "$((Get-FileHash -LiteralPath $path).Hash)  $(Split-Path $path -Leaf)" })
    Save-LabJson (Join-Path $directory 'audio.json') ([pscustomobject][ordered]@{
        Format = 1; Label = $Label; Playback = $cable.Playback; Recording = $cable.Recording; Consent = $consent; VolumeBefore = $volumeBefore; VolumeAfter = $volumeAfter; SinceInstallation = $installation
        Loopback = $loopback; Runs = $runs; OpenedAgain = $answers; Comparison = $comparison; Verdict = $verdict; Files = $files })
    $result = $AudioResults[$verdict.Result]
    Write-Lab "Runs with the test signal: $($verdict.Delivered) of $($verdict.Runs)"
    Write-Lab $result.Text $result.Color
    Save-LabConsole $directory
    exit $result.ExitCode
}
catch {
    Write-Host "STOPPED: $($_.Exception.Message)" -ForegroundColor Red
    if ($isPlaying) { Write-Host 'The audio test had started and is incomplete. Keep the evidence and do not repeat it before the evaluation.' -ForegroundColor Yellow }
    exit 2
}
