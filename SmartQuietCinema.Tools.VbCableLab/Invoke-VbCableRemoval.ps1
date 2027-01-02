#Requires -Version 5.1
<#
.SYNOPSIS
Starts the original VB-CABLE setup with the undocumented options -u -h inside a VMware guest and records what happens.
.DESCRIPTION
CHANGES THE VIRTUAL MACHINE. The same protection as in Invoke-VbCableInstallation.ps1 applies.
.PARAMETER Scenario
Only Removal. It has to be written, so that no call without a decision can remove anything.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('Removal')][string]$Scenario)

. (Join-Path $PSScriptRoot 'VbCableLab.ps1')
try { exit (Invoke-SetupExperiment $Scenario) }
catch { exit (Write-LabFailure $_.Exception.Message) }
