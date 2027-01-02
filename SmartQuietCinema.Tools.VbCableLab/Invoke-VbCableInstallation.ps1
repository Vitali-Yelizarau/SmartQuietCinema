#Requires -Version 5.1
<#
.SYNOPSIS
Starts the original VB-CABLE setup with the undocumented options -i -h inside a VMware guest and records what happens.
.DESCRIPTION
CHANGES THE VIRTUAL MACHINE. The script refuses every computer that is not certainly a VMware guest, asks for a typed confirmation, and leaves the UAC dialog and all
questions of Windows to the operator. It never restarts Windows and never ends the setup.
.PARAMETER Scenario
DeclinedElevation, FreshInstall, RepeatedInstall or Reinstall. There is no default.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('DeclinedElevation', 'FreshInstall', 'RepeatedInstall', 'Reinstall')][string]$Scenario)

. (Join-Path $PSScriptRoot 'VbCableLab.ps1')
try { exit (Invoke-SetupExperiment $Scenario) }
catch { exit (Write-LabFailure $_.Exception.Message) }
