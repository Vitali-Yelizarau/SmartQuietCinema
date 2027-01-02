#Requires -Version 5.1
<#
.SYNOPSIS
Records the audio state of the virtual machine. It only reads and never starts a program of the manufacturer.
.PARAMETER Label
A name for the observation, for example A-baseline or E-after-restart. Letters, digits and hyphens.
.PARAMETER AfterExperiment
Only after a restart of Windows by the operator: compares with the state at the end of the newest run of this experiment and evaluates the differences.
.PARAMETER CheckPlayback
Also asks the audio engine whether a stream could be opened on CABLE Input. The stream is never started, and nothing is played.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Label, [ValidateSet('DeclinedElevation', 'FreshInstall', 'RepeatedInstall', 'Reinstall', 'Removal')][string]$AfterExperiment, [switch]$CheckPlayback)

. (Join-Path $PSScriptRoot 'VbCableLab.ps1')
try {
    $machine = Assert-VMwareGuest
    Assert-LabSession
    $directory = New-EvidenceDirectory $Label
    Write-Lab "Evidence: $directory"
    Write-Lab 'Virtual machine: VMware guest confirmed' 'Green'
    $result = Save-CableInventory $directory $Label $machine
    $system = $result.Inventory.System
    Write-Lab "  Windows:         $($system.Windows) $($system.Build) $($system.Architecture), started $($system.LastBoot), boot $($system.BootId)"
    Write-Lab "  Protection:      Secure Boot=$($system.SecureBoot) signature enforcement=$($system.SignatureEnforcement) test signing=$($system.TestSigning) memory integrity=$($system.MemoryIntegrity) Smart App Control=$($system.SmartAppControl)"
    Write-Lab "  UAC:             enabled=$($system.Uac.EnableLua) admin prompt=$($system.Uac.ConsentPromptBehaviorAdmin) secure desktop=$($system.Uac.PromptOnSecureDesktop)"
    foreach ($role in $result.Inventory.Defaults.PSObject.Properties) { Write-Lab "  $($role.Name): $(@($result.Inventory.Endpoints | Where-Object { $_.Id -eq $role.Value } | ForEach-Object { $_.Name }) -join '')" }
    $restarts = @(Get-RestartEvent ((Get-Date).AddHours(-12)))
    Save-LabJson (Join-Path $directory 'restarts.json') $restarts
    Write-Lab "  Requested restarts of the last 12 hours: $(Format-LabList @($restarts | ForEach-Object { "$($_.Time) $($_.Program)" }))"
    if ($CheckPlayback) {
        foreach ($endpoint in @($result.Inventory.Endpoints | Where-Object { $_.IsCable -and $_.Flow -eq 'Playback' -and $_.State -eq 'Active' -and $_.FormFactor -eq $PlaybackFormFactor })) {
            $answer = [SqcVbCableLab.SystemReader]::TryOpenPlayback($endpoint.Id)
            Write-NewFile (Join-Path $directory 'playback-check.txt') $answer
            Write-Lab "  Opening a stream on $($endpoint.Name): $answer"
        }
    }
    $unclean = @($result.Inventory.CableDevices).Count + @($result.Inventory.Files).Count + @($result.Inventory.Registry).Count + @($result.Inventory.Packages | Where-Object { $_.IsCable }).Count
    Write-Lab "  Traces of VB-CABLE: $(if ($unclean -eq 0 -and $result.Inventory.Failures.Count -eq 0) { 'none found' } else { "$unclean found" })"
    $code = 0
    if ($AfterExperiment) { $code = $Results[(Compare-RestartedState $AfterExperiment $result $directory)].ExitCode }
    elseif ($result.Inventory.Failures.Count -gt 0) { $code = $Results.Inconclusive.ExitCode }
    if ($result.Inventory.Failures.Count -gt 0) { Write-Lab 'INCOMPLETE: the inventory was saved, but a part could not be read. Nothing was changed.' 'Yellow' } else { Write-Lab 'OK: the inventory was saved. Nothing was changed.' 'Green' }
    Save-LabConsole $directory
    exit $code
}
catch { Write-Host "STOPPED: $($_.Exception.Message)" -ForegroundColor Red; exit 2 }
