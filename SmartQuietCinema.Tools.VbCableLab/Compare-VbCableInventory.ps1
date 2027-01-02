#Requires -Version 5.1
<#
.SYNOPSIS
Compares two inventories of the laboratory. It reads only the two files and works on every computer.
.PARAMETER Before
The earlier inventory.json, or its evidence folder.
.PARAMETER After
The later inventory.json, or its evidence folder.
.PARAMETER Output
Optional new JSON file for the differences. An existing file is never replaced.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Before, [Parameter(Mandatory)][string]$After, [string]$Output)

. (Join-Path $PSScriptRoot 'VbCableLab.ps1')
try {
    $files = @(foreach ($path in $Before, $After) { if (Test-Path -LiteralPath $path -PathType Container) { Join-Path $path 'inventory.json' } else { $path } })
    $comparison = Compare-CableInventory (Read-LabJson $files[0]) (Read-LabJson $files[1])
    Write-LabComparison $comparison
    if ($comparison.Changes.Count -gt 0 -or $comparison.NotRead.Count -gt 0) { Write-Lab 'REVIEW REQUIRED: this comparison does not evaluate the differences.' 'Yellow' } else { Write-Lab 'No difference in the compared parts.' }
    if ($Output) { Save-LabJson ($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)) $comparison }
    exit 0
}
catch { Write-Host "STOPPED: $($_.Exception.Message)" -ForegroundColor Red; exit 2 }
